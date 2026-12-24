using System.Collections.Generic;
using UnityEngine;

public class DestructibleFragment : MonoBehaviour, IDestructible
{
    private float[] sub;
    private int sx, sy, sz;
    private Vector3 subOrigin;
    private Vector3 cellLocal;
    private Vector3 worldScale;
    private Vector3 centroidLocal;
    private Vector3 boundsCenter, boundsExtents;
    private float isoLevel;
    private float surfaceEpsilon, uvTilesPerMeter;
    private Material outerMat, innerMat;
    private int solidCells;
    private bool dirty;
    private ConcreteMarchingCubesDestructible owner;

    private Mesh mesh;
    private MeshFilter filter;
    private MeshCollider col;
    private Rigidbody body;

    private const int MinBreakableCells = 30; // Ennél kisebb darab már nem faragható tovább
    private const int DustCells = 10;

    // Marching Cubes bufferek
    private readonly List<Vector3> vertices = new List<Vector3>(1 << 11);
    private readonly List<Vector3> normals = new List<Vector3>(1 << 11);
    private readonly List<Vector4> tangents = new List<Vector4>(1 << 11);
    private readonly List<Vector2> uvs = new List<Vector2>(1 << 11);
    private readonly List<Color> colors = new List<Color>(1 << 11);
    private readonly List<int> triangles = new List<int>(1 << 12);
    private readonly List<int> innerTriangles = new List<int>(1 << 11);
    private readonly Dictionary<Vector3Int, Vector3> normalSums = new Dictionary<Vector3Int, Vector3>(1 << 10);
    private readonly HashSet<int> innerVerts = new HashSet<int>();
    private readonly Vector3[] edgePos = new Vector3[12];
    private readonly float[] edgeT = new float[12];
    private readonly int[] edgeGrid = new int[36];

    public bool CanBreak => solidCells > MinBreakableCells;

    public void Init(
        float[] densityData, int sizeX, int sizeY, int sizeZ,
        Vector3 origin, Vector3 cell, Vector3 scale, Vector3 centroid,
        Vector3 bCenter, Vector3 bExtents, float iso, float surfEps, float uvTiles,
        Material sourceMaterial, Material innerMaterial, int initialSolidCells, ConcreteMarchingCubesDestructible ownerRef)
    {
        int len = sizeX * sizeY * sizeZ;
        sub = new float[len];
        System.Array.Copy(densityData, sub, len);

        sx = sizeX; sy = sizeY; sz = sizeZ;
        subOrigin = origin;
        cellLocal = cell;
        worldScale = scale;
        centroidLocal = centroid;
        boundsCenter = bCenter;
        boundsExtents = bExtents;
        isoLevel = iso;
        surfaceEpsilon = surfEps;
        uvTilesPerMeter = uvTiles;
        outerMat = sourceMaterial;
        innerMat = innerMaterial;
        solidCells = initialSolidCells;
        owner = ownerRef;

        filter = GetComponent<MeshFilter>();
        col = GetComponent<MeshCollider>();
        body = GetComponent<Rigidbody>();
        mesh = filter.sharedMesh;
    }

    public void ApplyImpact(Vector3 point, Vector3 normal, float force, float radius)
    {
        if (!CanBreak) return;

        float holeRadius = radius * 0.4f;

        // Átlépkedünk a konvex burok alatti üres részen, hogy a tényleges tömör felszínt faragjuk
        Vector3 localOrigin = transform.InverseTransformPoint(point) + centroidLocal;
        Vector3 localDir = transform.InverseTransformDirection(-normal).normalized;
        float step = Mathf.Min(cellLocal.x, Mathf.Min(cellLocal.y, cellLocal.z)) * 0.5f;
        float maxDist = Mathf.Max(boundsExtents.x, Mathf.Max(boundsExtents.y, boundsExtents.z)) * 2f;

        Vector3 surfaceHit = localOrigin;
        bool foundSolid = false;
        for (float d = 0f; d <= maxDist; d += step)
        {
            Vector3 p = localOrigin + localDir * d;
            int gx = Mathf.RoundToInt((p.x - subOrigin.x) / cellLocal.x);
            int gy = Mathf.RoundToInt((p.y - subOrigin.y) / cellLocal.y);
            int gz = Mathf.RoundToInt((p.z - subOrigin.z) / cellLocal.z);

            if (gx >= 1 && gx < sx - 1 && gy >= 1 && gy < sy - 1 && gz >= 1 && gz < sz - 1)
            {
                if (sub[gx + sx * (gy + sy * gz)] > isoLevel)
                {
                    surfaceHit = p;
                    foundSolid = true;
                    break;
                }
            }
        }

        if (!foundSolid) return;

        Vector3 carveCenter = surfaceHit + localDir * (holeRadius * 0.25f);
        bool changed = CarveSphere(carveCenter, holeRadius);
        if (!changed) return;

        if (owner != null)
            owner.SpawnDebrisAt(point, normal, force, radius);

        if (body != null) body.WakeUp();
        dirty = true;
    }

    private void LateUpdate()
    {
        if (!dirty) return;
        dirty = false;

        if (SplitIfDisconnected())
            return;

        if (solidCells < DustCells)
        {
            Destroy(gameObject);
            return;
        }

        RebuildMesh();
    }

    private bool CarveSphere(Vector3 hitInParentLocal, float radiusWorld)
    {
        Vector3 g = new Vector3(
            (hitInParentLocal.x - subOrigin.x) / cellLocal.x,
            (hitInParentLocal.y - subOrigin.y) / cellLocal.y,
            (hitInParentLocal.z - subOrigin.z) / cellLocal.z);
        Vector3 reach = new Vector3(
            radiusWorld / (worldScale.x * cellLocal.x),
            radiusWorld / (worldScale.y * cellLocal.y),
            radiusWorld / (worldScale.z * cellLocal.z));

        int x0 = Mathf.Max(1, Mathf.FloorToInt(g.x - reach.x));
        int x1 = Mathf.Min(sx - 2, Mathf.CeilToInt(g.x + reach.x));
        int y0 = Mathf.Max(1, Mathf.FloorToInt(g.y - reach.y));
        int y1 = Mathf.Min(sy - 2, Mathf.CeilToInt(g.y + reach.y));
        int z0 = Mathf.Max(1, Mathf.FloorToInt(g.z - reach.z));
        int z1 = Mathf.Min(sz - 2, Mathf.CeilToInt(g.z + reach.z));

        bool changed = false;
        int newSolid = 0;

        for (int z = z0; z <= z1; z++)
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            Vector3 p = SubPos(x, y, z);
            float dist = Vector3.Scale(p - hitInParentLocal, worldScale).magnitude;
            float v = dist - radiusWorld;
            int idx = x + sx * (y + sy * z);
            if (v < sub[idx])
            {
                sub[idx] = v;
                changed = true;
            }
        }

        if (changed)
        {
            for (int i = 0; i < sx * sy * sz; i++)
                if (sub[i] > isoLevel) newSolid++;
            solidCells = newSolid;
        }

        return changed;
    }

    private bool SplitIfDisconnected()
    {
        int len = sx * sy * sz;
        int[] label = new int[len];
        int[] q = new int[len];
        List<int> counts = new List<int> { 0 };

        int nextLabel = 0;
        for (int z = 1; z < sz - 1; z++)
        for (int y = 1; y < sy - 1; y++)
        for (int x = 1; x < sx - 1; x++)
        {
            int start = x + sx * (y + sy * z);
            if (sub[start] <= isoLevel || label[start] != 0) continue;

            nextLabel++;
            label[start] = nextLabel;
            int head = 0, tail = 0;
            q[tail++] = start;
            int c = 0;

            while (head < tail)
            {
                int cur = q[head++];
                c++;
                int cx = cur % sx, t = cur / sx, cy = t % sy, cz = t / sy;

                if (cx > 1) TryVisit(cur - 1, nextLabel, label, q, ref tail);
                if (cx < sx - 2) TryVisit(cur + 1, nextLabel, label, q, ref tail);
                if (cy > 1) TryVisit(cur - sx, nextLabel, label, q, ref tail);
                if (cy < sy - 2) TryVisit(cur + sx, nextLabel, label, q, ref tail);
                if (cz > 1) TryVisit(cur - sx * sy, nextLabel, label, q, ref tail);
                if (cz < sz - 2) TryVisit(cur + sx * sy, nextLabel, label, q, ref tail);
            }
            counts.Add(c);
        }

        if (nextLabel <= 1) return false;

        int debrisLayer = LayerMask.NameToLayer("Debris");
        float air = isoLevel - Mathf.Min(cellLocal.x, Mathf.Min(cellLocal.y, cellLocal.z));

        for (int l = 1; l <= nextLabel; l++)
        {
            if (counts[l] < DustCells) continue;

            float[] part = new float[len];
            for (int i = 0; i < len; i++)
                part[i] = (label[i] == l) ? sub[i] : air;

            GameObject go = new GameObject(counts[l] > MinBreakableCells ? "ConcreteFragment" : "ConcreteDebris");
            if (debrisLayer != -1) go.layer = debrisLayer;
            go.transform.SetPositionAndRotation(transform.position, transform.rotation);
            go.transform.localScale = transform.localScale;

            Mesh partMesh = new Mesh { name = "FragmentPartMesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            go.AddComponent<MeshFilter>().sharedMesh = partMesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { outerMat, innerMat };
            if (counts[l] <= MinBreakableCells)
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            MeshCollider mc = go.AddComponent<MeshCollider>();
            mc.convex = true;

            Rigidbody rb = go.AddComponent<Rigidbody>();
            float vol = counts[l] * cellLocal.x * worldScale.x * cellLocal.y * worldScale.y * cellLocal.z * worldScale.z;
            rb.mass = Mathf.Clamp(vol * 2400f, 0.05f, 2000f);
            rb.linearDamping = 0.35f;
            rb.angularDamping = 1.6f;
            rb.AddForce(Random.insideUnitSphere * 0.6f, ForceMode.VelocityChange);

            go.AddComponent<DebrisFreezer>();

            var frag = go.AddComponent<DestructibleFragment>();
            frag.Init(part, sx, sy, sz, subOrigin, cellLocal, worldScale, centroidLocal,
                      boundsCenter, boundsExtents, isoLevel, surfaceEpsilon, uvTilesPerMeter,
                      outerMat, innerMat, counts[l], owner);
            frag.RebuildMesh();
        }

        Destroy(gameObject);
        return true;
    }

    private void TryVisit(int ni, int lbl, int[] label, int[] q, ref int tail)
    {
        if (sub[ni] <= isoLevel || label[ni] != 0) return;
        label[ni] = lbl;
        q[tail++] = ni;
    }

    public void RebuildMesh()
    {
        vertices.Clear();
        normals.Clear();
        tangents.Clear();
        uvs.Clear();
        colors.Clear();
        triangles.Clear();
        innerTriangles.Clear();

        for (int z = 0; z < sz - 1; z++)
        for (int y = 0; y < sy - 1; y++)
        for (int x = 0; x < sx - 1; x++)
            PolygonizeSubCell(x, y, z);

        if (vertices.Count == 0)
        {
            Destroy(gameObject);
            return;
        }

        if (mesh == null)
        {
            mesh = new Mesh { name = "ConcreteFragmentMesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            filter.sharedMesh = mesh;
        }

        mesh.Clear();
        SmoothInnerNormals();
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetTangents(tangents);
        mesh.SetUVs(0, uvs);
        mesh.SetColors(colors);
        mesh.subMeshCount = 1;
        mesh.SetTriangles(triangles, 0);

        if (col != null)
        {
            col.sharedMesh = null;
            col.sharedMesh = mesh;
        }
    }

    private float S(int x, int y, int z) => sub[x + sx * (y + sy * z)];
    private Vector3 SubPos(int x, int y, int z) => subOrigin + new Vector3(x * cellLocal.x, y * cellLocal.y, z * cellLocal.z);

    private Vector3 SubGradient(int x, int y, int z)
    {
        int xm = Mathf.Max(x - 1, 0), xp = Mathf.Min(x + 1, sx - 1);
        int ym = Mathf.Max(y - 1, 0), yp = Mathf.Min(y + 1, sy - 1);
        int zm = Mathf.Max(z - 1, 0), zp = Mathf.Min(z + 1, sz - 1);
        return new Vector3(
            (S(xp, y, z) - S(xm, y, z)) / ((xp - xm) * cellLocal.x),
            (S(x, yp, z) - S(x, ym, z)) / ((yp - ym) * cellLocal.y),
            (S(x, y, zp) - S(x, y, zm)) / ((zp - zm) * cellLocal.z));
    }

    private Vector3 SampleOutwardNormal(int e)
    {
        int px = edgeGrid[e * 3], py = edgeGrid[e * 3 + 1], pz = edgeGrid[e * 3 + 2];
        int axis = ConcreteMarchingCubesDestructible.EdgeAxis[e];
        Vector3 g0 = SubGradient(px, py, pz);
        Vector3 g1 = SubGradient(px + (axis == 0 ? 1 : 0), py + (axis == 1 ? 1 : 0), pz + (axis == 2 ? 1 : 0));
        Vector3 nrm = -Vector3.Lerp(g0, g1, edgeT[e]);
        return nrm.sqrMagnitude > 1e-12f ? nrm.normalized : Vector3.up;
    }

    private void PolygonizeSubCell(int x, int y, int z)
    {
        int idx = 0;
        if (S(x, y, z) > isoLevel) idx |= 1;
        if (S(x + 1, y, z) > isoLevel) idx |= 2;
        if (S(x + 1, y + 1, z) > isoLevel) idx |= 4;
        if (S(x, y + 1, z) > isoLevel) idx |= 8;
        if (S(x, y, z + 1) > isoLevel) idx |= 16;
        if (S(x + 1, y, z + 1) > isoLevel) idx |= 32;
        if (S(x + 1, y + 1, z + 1) > isoLevel) idx |= 64;
        if (S(x, y + 1, z + 1) > isoLevel) idx |= 128;

        int mask = ConcreteMarchingCubesDestructible.EdgeTable[idx];
        if (mask == 0) return;

        for (int e = 0; e < 12; e++)
        {
            if ((mask & (1 << e)) == 0) continue;
            Vector3Int bse = ConcreteMarchingCubesDestructible.EdgeBase[e];
            int ax = ConcreteMarchingCubesDestructible.EdgeAxis[e];
            int px = x + bse.x, py = y + bse.y, pz = z + bse.z;
            int qx = px + (ax == 0 ? 1 : 0), qy = py + (ax == 1 ? 1 : 0), qz = pz + (ax == 2 ? 1 : 0);

            float da = S(px, py, pz);
            float db = S(qx, qy, qz);
            float t = Mathf.Clamp01((isoLevel - da) / (db - da));

            edgePos[e] = Vector3.Lerp(SubPos(px, py, pz), SubPos(qx, qy, qz), t);
            edgeT[e] = t;
            edgeGrid[e * 3] = px; edgeGrid[e * 3 + 1] = py; edgeGrid[e * 3 + 2] = pz;
        }

        int[] tri = ConcreteMarchingCubesDestructible.TriTable[idx];
        for (int i = 0; i < tri.Length; i += 3)
        {
            int e0 = tri[i], e1 = tri[i + 1], e2 = tri[i + 2];
            Vector3 geo = Vector3.Cross(edgePos[e1] - edgePos[e0], edgePos[e2] - edgePos[e0]);
            if (geo.sqrMagnitude < 1e-14f) continue;

            float ax_ = Mathf.Abs(geo.x), ay_ = Mathf.Abs(geo.y), az_ = Mathf.Abs(geo.z);
            int proj = (ax_ >= ay_ && ax_ >= az_) ? 0 : (ay_ >= az_ ? 1 : 2);

            Vector3 refN = SampleOutwardNormal(e0) + SampleOutwardNormal(e1) + SampleOutwardNormal(e2);
            if (Vector3.Dot(geo, refN) < 0f) { int tmp = e1; e1 = e2; e2 = tmp; geo = -geo; }

            Vector3 flatNormal = geo.normalized;
            AddFlatVertex(e0, proj, GetBlendedNormal(e0, flatNormal));
            AddFlatVertex(e1, proj, GetBlendedNormal(e1, flatNormal));
            AddFlatVertex(e2, proj, GetBlendedNormal(e2, flatNormal));

            int baseIdx = vertices.Count - 3;
            triangles.Add(baseIdx);
            triangles.Add(baseIdx + 1);
            triangles.Add(baseIdx + 2);
        }
    }

    private Vector3 GetBlendedNormal(int e, Vector3 flatNormal)
    {
        Vector3 pos = edgePos[e];
        float dX = (boundsExtents.x - Mathf.Abs(pos.x - boundsCenter.x)) * worldScale.x;
        float dY = (boundsExtents.y - Mathf.Abs(pos.y - boundsCenter.y)) * worldScale.y;
        float dZ = (boundsExtents.z - Mathf.Abs(pos.z - boundsCenter.z)) * worldScale.z;
        float dMin = Mathf.Min(dX, Mathf.Min(dY, dZ));

        float maxAxisN = Mathf.Max(Mathf.Abs(flatNormal.x), Mathf.Max(Mathf.Abs(flatNormal.y), Mathf.Abs(flatNormal.z)));
        if (dMin <= surfaceEpsilon && maxAxisN > 0.98f)
            return flatNormal;

        return SampleOutwardNormal(e);
    }

    private void AddFlatVertex(int e, int proj, Vector3 n)
    {
        Vector3 pos = edgePos[e];
        Vector2 uv;
        Vector3 tAxis, bAxis;
        switch (proj)
        {
            case 0: uv = new Vector2(pos.z * worldScale.z, pos.y * worldScale.y); tAxis = Vector3.forward; bAxis = Vector3.up; break;
            case 1: uv = new Vector2(pos.x * worldScale.x, pos.z * worldScale.z); tAxis = Vector3.right; bAxis = Vector3.forward; break;
            default: uv = new Vector2(pos.x * worldScale.x, pos.y * worldScale.y); tAxis = Vector3.right; bAxis = Vector3.up; break;
        }
        uv *= uvTilesPerMeter;

        Vector3 tan = tAxis - n * Vector3.Dot(n, tAxis);
        tan = tan.sqrMagnitude > 1e-8f ? tan.normalized : Vector3.Cross(n, bAxis).normalized;
        float w = Vector3.Dot(Vector3.Cross(n, tan), bAxis) < 0f ? -1f : 1f;

        vertices.Add(pos - centroidLocal);
        normals.Add(n);
        tangents.Add(new Vector4(tan.x, tan.y, tan.z, w));
        uvs.Add(uv);

        float dX = (boundsExtents.x - Mathf.Abs(pos.x - boundsCenter.x)) * worldScale.x;
        float dY = (boundsExtents.y - Mathf.Abs(pos.y - boundsCenter.y)) * worldScale.y;
        float dZ = (boundsExtents.z - Mathf.Abs(pos.z - boundsCenter.z)) * worldScale.z;
        float dMin = Mathf.Min(dX, Mathf.Min(dY, dZ));

        float edgeBand = Mathf.Max(cellLocal.x * worldScale.x, Mathf.Max(cellLocal.y * worldScale.y, cellLocal.z * worldScale.z)) * 1.15f;
        int facesNear = (dX <= edgeBand ? 1 : 0) + (dY <= edgeBand ? 1 : 0) + (dZ <= edgeBand ? 1 : 0);
     
        float damage = facesNear >= 2 ? 0f : Mathf.InverseLerp(surfaceEpsilon * 0.1f, surfaceEpsilon * 1.5f, dMin);
        float core = 0f;
        colors.Add(new Color(damage, core, 0f, 1f));
    }

    private void OnDestroy()
    {
        if (mesh != null) Destroy(mesh);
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
