using System.Collections.Generic;
using UnityEngine;

public struct MeshingContext
{
    public Vector3 origin;
    public Vector3 cell;
    public Vector3 worldScale;
    public Vector3 boundsCenter;
    public Vector3 boundsExtents;
    public Vector3 pivot;
    public float isoLevel;
    public float surfaceEpsilon;
    public float uvTilesPerMeter;
    public bool blendNormals;
    public bool smoothInnerNormals;
    public List<Vector4> impactCores;
}

public sealed class MarchingCubesMesher
{
    private interface IDensityField
    {
        int SizeX { get; }
        int SizeY { get; }
        int SizeZ { get; }
        float Get(int x, int y, int z);
    }

    private readonly struct CubicField : IDensityField
    {
        private readonly float[,,] data;

        public CubicField(float[,,] data)
        {
            this.data = data;
        }

        public int SizeX => data.GetLength(0);
        public int SizeY => data.GetLength(1);
        public int SizeZ => data.GetLength(2);
        public float Get(int x, int y, int z) => data[x, y, z];
    }

    private readonly struct FlatField : IDensityField
    {
        private readonly float[] data;
        private readonly int sizeX;
        private readonly int sizeY;
        private readonly int sizeZ;

        public FlatField(float[] data, int sizeX, int sizeY, int sizeZ)
        {
            this.data = data;
            this.sizeX = sizeX;
            this.sizeY = sizeY;
            this.sizeZ = sizeZ;
        }

        public int SizeX => sizeX;
        public int SizeY => sizeY;
        public int SizeZ => sizeZ;
        public float Get(int x, int y, int z) => data[x + sizeX * (y + sizeY * z)];
    }

    private readonly List<Vector3> vertices = new List<Vector3>(1 << 14);
    private readonly List<Vector3> normals = new List<Vector3>(1 << 14);
    private readonly List<Vector4> tangents = new List<Vector4>(1 << 14);
    private readonly List<Vector2> uvs = new List<Vector2>(1 << 14);
    private readonly List<Color> colors = new List<Color>(1 << 14);
    private readonly List<int> triangles = new List<int>(1 << 15);
    private readonly List<int> innerTriangles = new List<int>(1 << 14);
    private readonly Dictionary<Vector3Int, Vector3> normalSums = new Dictionary<Vector3Int, Vector3>(1 << 12);
    private readonly HashSet<int> innerVerts = new HashSet<int>();
    private readonly Vector3[] edgePos = new Vector3[12];
    private readonly float[] edgeT = new float[12];
    private readonly int[] edgeGrid = new int[36];

    private MeshingContext context;

    public int VertexCount => vertices.Count;

    public static float Noise3(Vector3 p)
    {
        return (Mathf.PerlinNoise(p.x, p.y) + Mathf.PerlinNoise(p.y, p.z) + Mathf.PerlinNoise(p.z, p.x)) / 3f;
    }

    public void Begin(in MeshingContext meshingContext)
    {
        context = meshingContext;
        vertices.Clear();
        normals.Clear();
        tangents.Clear();
        uvs.Clear();
        colors.Clear();
        triangles.Clear();
        innerTriangles.Clear();
    }

    public void Build(float[,,] density, Vector3Int min, Vector3Int max)
    {
        BuildCells(new CubicField(density), min, max);
    }

    public void Build(float[] density, int sizeX, int sizeY, int sizeZ)
    {
        BuildCells(new FlatField(density, sizeX, sizeY, sizeZ), Vector3Int.zero, new Vector3Int(sizeX - 1, sizeY - 1, sizeZ - 1));
    }

    public void Apply(Mesh mesh)
    {
        mesh.Clear();
        mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        SmoothInnerNormals();
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetTangents(tangents);
        mesh.SetUVs(0, uvs);
        mesh.SetColors(colors);
        mesh.subMeshCount = 1;
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
    }

    private void BuildCells<TField>(TField field, Vector3Int min, Vector3Int max) where TField : struct, IDensityField
    {
        for (int z = min.z; z < max.z; z++)
        for (int y = min.y; y < max.y; y++)
        for (int x = min.x; x < max.x; x++)
            PolygonizeCell(field, x, y, z);
    }

    private Vector3 SamplePosition(int x, int y, int z)
    {
        return context.origin + new Vector3(x * context.cell.x, y * context.cell.y, z * context.cell.z);
    }

    private static Vector3 Gradient<TField>(TField field, int x, int y, int z, Vector3 cell) where TField : struct, IDensityField
    {
        int xm = Mathf.Max(x - 1, 0), xp = Mathf.Min(x + 1, field.SizeX - 1);
        int ym = Mathf.Max(y - 1, 0), yp = Mathf.Min(y + 1, field.SizeY - 1);
        int zm = Mathf.Max(z - 1, 0), zp = Mathf.Min(z + 1, field.SizeZ - 1);
        return new Vector3(
            (field.Get(xp, y, z) - field.Get(xm, y, z)) / ((xp - xm) * cell.x),
            (field.Get(x, yp, z) - field.Get(x, ym, z)) / ((yp - ym) * cell.y),
            (field.Get(x, y, zp) - field.Get(x, y, zm)) / ((zp - zm) * cell.z));
    }

    private Vector3 SampleOutwardNormal<TField>(TField field, int e) where TField : struct, IDensityField
    {
        int px = edgeGrid[e * 3], py = edgeGrid[e * 3 + 1], pz = edgeGrid[e * 3 + 2];
        int axis = MarchingCubesTables.EdgeAxis[e];
        Vector3 g0 = Gradient(field, px, py, pz, context.cell);
        Vector3 g1 = Gradient(field, px + (axis == 0 ? 1 : 0), py + (axis == 1 ? 1 : 0), pz + (axis == 2 ? 1 : 0), context.cell);
        Vector3 n = -Vector3.Lerp(g0, g1, edgeT[e]);
        return n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up;
    }

    private void PolygonizeCell<TField>(TField field, int x, int y, int z) where TField : struct, IDensityField
    {
        float iso = context.isoLevel;

        int idx = 0;
        if (field.Get(x, y, z) > iso) idx |= 1;
        if (field.Get(x + 1, y, z) > iso) idx |= 2;
        if (field.Get(x + 1, y + 1, z) > iso) idx |= 4;
        if (field.Get(x, y + 1, z) > iso) idx |= 8;
        if (field.Get(x, y, z + 1) > iso) idx |= 16;
        if (field.Get(x + 1, y, z + 1) > iso) idx |= 32;
        if (field.Get(x + 1, y + 1, z + 1) > iso) idx |= 64;
        if (field.Get(x, y + 1, z + 1) > iso) idx |= 128;

        int mask = MarchingCubesTables.EdgeTable[idx];
        if (mask == 0) return;

        for (int e = 0; e < 12; e++)
        {
            if ((mask & (1 << e)) == 0) continue;

            Vector3Int bse = MarchingCubesTables.EdgeBase[e];
            int ax = MarchingCubesTables.EdgeAxis[e];
            int px = x + bse.x, py = y + bse.y, pz = z + bse.z;
            int qx = px + (ax == 0 ? 1 : 0), qy = py + (ax == 1 ? 1 : 0), qz = pz + (ax == 2 ? 1 : 0);

            float da = field.Get(px, py, pz);
            float db = field.Get(qx, qy, qz);
            float t = Mathf.Clamp01((iso - da) / (db - da));

            edgePos[e] = Vector3.Lerp(SamplePosition(px, py, pz), SamplePosition(qx, qy, qz), t);
            edgeT[e] = t;
            edgeGrid[e * 3] = px;
            edgeGrid[e * 3 + 1] = py;
            edgeGrid[e * 3 + 2] = pz;
        }

        int[] tri = MarchingCubesTables.TriTable[idx];
        for (int i = 0; i < tri.Length; i += 3)
        {
            int e0 = tri[i], e1 = tri[i + 1], e2 = tri[i + 2];
            Vector3 geo = Vector3.Cross(edgePos[e1] - edgePos[e0], edgePos[e2] - edgePos[e0]);
            if (geo.sqrMagnitude < 1e-14f) continue;

            float absX = Mathf.Abs(geo.x), absY = Mathf.Abs(geo.y), absZ = Mathf.Abs(geo.z);
            int proj = (absX >= absY && absX >= absZ) ? 0 : (absY >= absZ ? 1 : 2);

            Vector3 refN = SampleOutwardNormal(field, e0) + SampleOutwardNormal(field, e1) + SampleOutwardNormal(field, e2);
            if (Vector3.Dot(geo, refN) < 0f)
            {
                int tmp = e1; e1 = e2; e2 = tmp;
                geo = -geo;
            }

            Vector3 flatNormal = geo.normalized;
            AddFlatVertex(e0, proj, context.blendNormals ? GetBlendedNormal(field, e0, flatNormal) : flatNormal);
            AddFlatVertex(e1, proj, context.blendNormals ? GetBlendedNormal(field, e1, flatNormal) : flatNormal);
            AddFlatVertex(e2, proj, context.blendNormals ? GetBlendedNormal(field, e2, flatNormal) : flatNormal);

            int baseIdx = vertices.Count - 3;
            triangles.Add(baseIdx);
            triangles.Add(baseIdx + 1);
            triangles.Add(baseIdx + 2);

            if (context.smoothInnerNormals && SurfaceDistances((edgePos[e0] + edgePos[e1] + edgePos[e2]) / 3f, out _, out _, out _) > context.surfaceEpsilon)
            {
                innerTriangles.Add(baseIdx);
                innerTriangles.Add(baseIdx + 1);
                innerTriangles.Add(baseIdx + 2);
            }
        }
    }

    private float SurfaceDistances(Vector3 pos, out float dX, out float dY, out float dZ)
    {
        dX = (context.boundsExtents.x - Mathf.Abs(pos.x - context.boundsCenter.x)) * context.worldScale.x;
        dY = (context.boundsExtents.y - Mathf.Abs(pos.y - context.boundsCenter.y)) * context.worldScale.y;
        dZ = (context.boundsExtents.z - Mathf.Abs(pos.z - context.boundsCenter.z)) * context.worldScale.z;
        return Mathf.Min(dX, Mathf.Min(dY, dZ));
    }

    private Vector3 GetBlendedNormal<TField>(TField field, int e, Vector3 flatNormal) where TField : struct, IDensityField
    {
        float dMin = SurfaceDistances(edgePos[e], out _, out _, out _);
        float maxAxisN = Mathf.Max(Mathf.Abs(flatNormal.x), Mathf.Max(Mathf.Abs(flatNormal.y), Mathf.Abs(flatNormal.z)));
        if (dMin <= context.surfaceEpsilon && maxAxisN > 0.98f)
            return flatNormal;

        return SampleOutwardNormal(field, e);
    }

    private void AddFlatVertex(int e, int proj, Vector3 n)
    {
        Vector3 pos = edgePos[e];
        Vector3 scale = context.worldScale;

        Vector2 uv;
        Vector3 tAxis, bAxis;
        switch (proj)
        {
            case 0:
                uv = new Vector2(pos.z * scale.z, pos.y * scale.y);
                tAxis = Vector3.forward; bAxis = Vector3.up;
                break;
            case 1:
                uv = new Vector2(pos.x * scale.x, pos.z * scale.z);
                tAxis = Vector3.right; bAxis = Vector3.forward;
                break;
            default:
                uv = new Vector2(pos.x * scale.x, pos.y * scale.y);
                tAxis = Vector3.right; bAxis = Vector3.up;
                break;
        }
        uv *= context.uvTilesPerMeter;

        Vector3 tan = tAxis - n * Vector3.Dot(n, tAxis);
        tan = tan.sqrMagnitude > 1e-8f ? tan.normalized : Vector3.Cross(n, bAxis).normalized;
        float w = Vector3.Dot(Vector3.Cross(n, tan), bAxis) < 0f ? -1f : 1f;

        vertices.Add(pos - context.pivot);
        normals.Add(n);
        tangents.Add(new Vector4(tan.x, tan.y, tan.z, w));
        uvs.Add(uv);
        colors.Add(VertexColor(pos));
    }

    private Color VertexColor(Vector3 pos)
    {
        Vector3 scale = context.worldScale;
        Vector3 cell = context.cell;
        float dMin = SurfaceDistances(pos, out float dX, out float dY, out float dZ);

        float edgeBand = Mathf.Max(cell.x * scale.x, Mathf.Max(cell.y * scale.y, cell.z * scale.z)) * 1.15f;
        int facesNear = (dX <= edgeBand ? 1 : 0) + (dY <= edgeBand ? 1 : 0) + (dZ <= edgeBand ? 1 : 0);

        float damage = facesNear >= 2 ? 0f : Mathf.InverseLerp(context.surfaceEpsilon * 0.1f, context.surfaceEpsilon * 1.5f, dMin);
        float core = damage > 0.05f ? ImpactCore(pos) : 0f;
        return new Color(damage, core, 0f, 1f);
    }

    private float ImpactCore(Vector3 pos)
    {
        List<Vector4> cores = context.impactCores;
        if (cores == null) return 0f;

        Vector3 scale = context.worldScale;
        float core = 0f;
        for (int i = 0; i < cores.Count; i++)
        {
            Vector4 ic = cores[i];
            float dx = (pos.x - ic.x) * scale.x;
            float dy = (pos.y - ic.y) * scale.y;
            float dz = (pos.z - ic.z) * scale.z;
            float d2 = dx * dx + dy * dy + dz * dz;
            float r2 = ic.w * ic.w;
            if (d2 >= r2) continue;

            float c = 1f - d2 / Mathf.Max(0.00001f, r2);
            if (c > core) core = c;
        }
        return core;
    }

    private void SmoothInnerNormals()
    {
        if (innerTriangles.Count == 0) return;

        normalSums.Clear();
        innerVerts.Clear();

        for (int i = 0; i < innerTriangles.Count; i += 3)
        {
            int i0 = innerTriangles[i];
            int i1 = innerTriangles[i + 1];
            int i2 = innerTriangles[i + 2];

            Vector3 v0 = vertices[i0];
            Vector3 v1 = vertices[i1];
            Vector3 v2 = vertices[i2];

            Vector3 weightedN = Vector3.Cross(v1 - v0, v2 - v0);

            AddWeightedNormal(Quantize(v0), weightedN);
            AddWeightedNormal(Quantize(v1), weightedN);
            AddWeightedNormal(Quantize(v2), weightedN);

            innerVerts.Add(i0);
            innerVerts.Add(i1);
            innerVerts.Add(i2);
        }

        foreach (int idx in innerVerts)
        {
            if (normalSums.TryGetValue(Quantize(vertices[idx]), out Vector3 sum) && sum.sqrMagnitude > 1e-12f)
                normals[idx] = sum.normalized;
        }
    }

    private static Vector3Int Quantize(Vector3 v)
    {
        const float scale = 10000f;
        return new Vector3Int(
            Mathf.RoundToInt(v.x * scale),
            Mathf.RoundToInt(v.y * scale),
            Mathf.RoundToInt(v.z * scale));
    }

    private void AddWeightedNormal(Vector3Int key, Vector3 n)
    {
        if (normalSums.TryGetValue(key, out Vector3 existing))
            normalSums[key] = existing + n;
        else
            normalSums[key] = n;
    }
}
