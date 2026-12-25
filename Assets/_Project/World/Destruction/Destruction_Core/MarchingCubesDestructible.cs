using System.Collections.Generic;
using UnityEngine;

public sealed class DestructionContext
{
    public DestructibleMaterialProfile profile;
    public MarchingCubesMesher mesher;
    public DebrisSpawner debris;
    public Material[] materials;
    public float maxInsetSquash;
}

[Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public class MarchingCubesDestructible : MonoBehaviour, IDestructible
{
    private sealed class SurfaceChunk
    {
        public MeshFilter filter;
        public MeshRenderer renderer;
        public MeshCollider collider;
        public Mesh mesh;
    }

    [SerializeField] private DestructibleMaterialProfile profile;

    [Header("Sűrűségmező / Chunkolt Marching Cubes")]
    [SerializeField, Range(1, 8)] private int chunksPerAxis = 4;
    [SerializeField, Range(4, 32)] private int cellsPerChunk = 16;
    [SerializeField] private float isoLevel = 0f;
    [SerializeField] private int maxImpactCores = 64;
    [SerializeField, Range(0f, 0.5f)] private float integrityCheckInterval = 0.15f;
    [SerializeField, Range(0.3f, 1.5f), Tooltip("A craterInset * depthSquash felső korlátja. 1 alatt a kráter biztosan megnyitja a felületet.")]
    private float maxInsetSquash = 0.75f;
    
    
    private float nextIntegrityCheckTime;
    private bool integrityPending;

    private readonly List<Vector4> impactCores = new List<Vector4>(64);

    private float[,,] density;
    private int N;
    private Vector3 boundsMin;
    private Vector3 boundsExtents;
    private Vector3 boundsCenter;
    private Vector3 cell;
    private Vector3 worldScale;

    private SurfaceChunk[,,] chunks;
    private bool[,,] dirtyChunks;
    private bool anyDirty;

    private DestructionContext context;
    private StructuralIntegritySplitter splitter;

    internal float[,,] Density => density;
    internal int GridSize => N;
    internal float IsoLevel => isoLevel;
    internal DestructionContext Context => context;

    private void Awake()
    {
        if (profile == null)
        {
            Debug.LogWarning($"{name}: nincs DestructibleMaterialProfile, az alapértékek lépnek életbe.", this);
            profile = ScriptableObject.CreateInstance<DestructibleMaterialProfile>();
        }

        splitter = GetComponent<StructuralIntegritySplitter>();
        MeshFilter meshFilter = GetComponent<MeshFilter>();
        MeshRenderer parentRenderer = GetComponent<MeshRenderer>();
        Material[] materials = profile.BuildMaterials(parentRenderer.sharedMaterial);

        parentRenderer.enabled = false;
        foreach (Collider c in GetComponents<Collider>())
        {
            c.enabled = false;
            Destroy(c);
        }

        int resolution = chunksPerAxis * cellsPerChunk;
        Bounds b = meshFilter.sharedMesh != null ? meshFilter.sharedMesh.bounds : new Bounds(Vector3.zero, Vector3.one);
        boundsMin = b.min;
        boundsExtents = b.extents;
        boundsCenter = b.center;
        cell = new Vector3(b.size.x / resolution, b.size.y / resolution, b.size.z / resolution);

        Vector3 s = transform.lossyScale;
        worldScale = new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));

        N = resolution + 2;

        context = new DestructionContext
        {
            profile = profile,
            mesher = new MarchingCubesMesher(),
            debris = new DebrisSpawner(profile, materials[materials.Length - 1]),
            materials = materials,
            maxInsetSquash = maxInsetSquash
        };

        CreateChunks(parentRenderer);

        impactCores.Clear();
        InitDensity();
        RebuildDirtyChunks();
    }

    private void OnDestroy()
    {
        if (chunks != null)
            foreach (SurfaceChunk c in chunks)
                if (c != null && c.mesh != null) Destroy(c.mesh);

        context?.debris.Dispose();
    }

        private void LateUpdate(){
                                    
    if (anyDirty)
    {
        RebuildDirtyChunks();
        integrityPending = true;
    }

    if (integrityPending && splitter != null && splitter.enabled && Time.time >= nextIntegrityCheckTime)
    {
        integrityPending = false;
        nextIntegrityCheckTime = Time.time + integrityCheckInterval;
        splitter.CheckIntegrity();
        if (anyDirty) RebuildDirtyChunks();
    }
}

    [ContextMenu("Reset Density Field")]
    private void ResetField()
    {
        InitDensity();
        RebuildDirtyChunks();
    }

    public void ApplyImpact(ImpactData data)
    {
        CraterShape shape = CraterShape.Resolve(data, profile);
        float holeRadius = data.radius * profile.holeRadiusScale;
        Vector3 craterCenterWorld = data.point - data.normal * (holeRadius * shape.ClampedInset(maxInsetSquash));
        Vector3 localCenter = transform.InverseTransformPoint(craterCenterWorld);
        Vector3 localNormal = transform.InverseTransformDirection(data.normal).normalized;

        CarveSphere(localCenter, localNormal, holeRadius, shape);

        if (impactCores.Count >= maxImpactCores) impactCores.RemoveAt(0);
        impactCores.Add(new Vector4(localCenter.x, localCenter.y, localCenter.z, holeRadius * profile.impactCoreScale));

        context.debris.SpawnDebrisAt(data.point, data.normal, data.force, data.DebrisRadius, data.DebrisAmount);
    }

    internal MeshingContext CreateMeshingContext()
    {
        return new MeshingContext
        {
            origin = SamplePosition(0, 0, 0),
            cell = cell,
            worldScale = worldScale,
            boundsCenter = boundsCenter,
            boundsExtents = boundsExtents,
            pivot = Vector3.zero,
            isoLevel = isoLevel,
            surfaceEpsilon = profile.surfaceEpsilon,
            uvTilesPerMeter = profile.uvTilesPerMeter,
            blendNormals = true,
            smoothInnerNormals = profile.smoothInnerNormals,
            impactCores = impactCores
        };
    }

    internal Vector3 SamplePosition(int x, int y, int z)
    {
        return new Vector3(
            boundsMin.x + (x - 0.5f) * cell.x,
            boundsMin.y + (y - 0.5f) * cell.y,
            boundsMin.z + (z - 0.5f) * cell.z);
    }

    internal void InvalidateSample(int x, int y, int z)
    {
        int cx0 = CellToChunk(Mathf.Max(x - 1, 0)), cx1 = CellToChunk(Mathf.Min(x, N - 2));
        int cy0 = CellToChunk(Mathf.Max(y - 1, 0)), cy1 = CellToChunk(Mathf.Min(y, N - 2));
        int cz0 = CellToChunk(Mathf.Max(z - 1, 0)), cz1 = CellToChunk(Mathf.Min(z, N - 2));

        for (int cz = cz0; cz <= cz1; cz++)
        for (int cy = cy0; cy <= cy1; cy++)
        for (int cx = cx0; cx <= cx1; cx++)
            dirtyChunks[cx, cy, cz] = true;

        anyDirty = true;
    }

    private void CreateChunks(MeshRenderer parentRenderer)
    {
        int cpa = chunksPerAxis;
        chunks = new SurfaceChunk[cpa, cpa, cpa];
        dirtyChunks = new bool[cpa, cpa, cpa];

        for (int z = 0; z < cpa; z++)
        for (int y = 0; y < cpa; y++)
        for (int x = 0; x < cpa; x++)
        {
            GameObject go = new GameObject($"Chunk_{x}_{y}_{z}");
            go.layer = gameObject.layer;
            go.tag = gameObject.tag;

            Transform t = go.transform;
            t.SetParent(transform, false);
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;

            SurfaceChunk c = new SurfaceChunk
            {
                filter = go.AddComponent<MeshFilter>(),
                renderer = go.AddComponent<MeshRenderer>(),
                collider = go.AddComponent<MeshCollider>()
            };
            c.renderer.sharedMaterials = context.materials;
            c.renderer.shadowCastingMode = parentRenderer.shadowCastingMode;
            c.renderer.receiveShadows = parentRenderer.receiveShadows;
            c.renderer.enabled = false;
            c.collider.convex = false;

            chunks[x, y, z] = c;
        }
    }

    private int CellToChunk(int cellIndex)
    {
        return Mathf.Min(cellIndex / cellsPerChunk, chunksPerAxis - 1);
    }

    private void MarkAllChunksDirty()
    {
        int cpa = chunksPerAxis;
        for (int z = 0; z < cpa; z++)
        for (int y = 0; y < cpa; y++)
        for (int x = 0; x < cpa; x++)
            dirtyChunks[x, y, z] = true;
        anyDirty = true;
    }

    private void RebuildDirtyChunks()
    {
        anyDirty = false;
        int cpa = chunksPerAxis;
        for (int z = 0; z < cpa; z++)
        for (int y = 0; y < cpa; y++)
        for (int x = 0; x < cpa; x++)
        {
            if (!dirtyChunks[x, y, z]) continue;
            dirtyChunks[x, y, z] = false;
            RebuildChunk(x, y, z);
        }
    }

    private void RebuildChunk(int cx, int cy, int cz)
    {
        int cpc = cellsPerChunk, last = chunksPerAxis - 1;
        Vector3Int min = new Vector3Int(cx * cpc, cy * cpc, cz * cpc);
        Vector3Int max = new Vector3Int(
            cx == last ? N - 1 : (cx + 1) * cpc,
            cy == last ? N - 1 : (cy + 1) * cpc,
            cz == last ? N - 1 : (cz + 1) * cpc);

        context.mesher.Begin(CreateMeshingContext());
        context.mesher.Build(density, min, max);
        ApplyToChunk(chunks[cx, cy, cz]);
    }

    private void ApplyToChunk(SurfaceChunk chunk)
    {
        if (context.mesher.VertexCount == 0)
        {
            if (chunk.mesh != null) chunk.mesh.Clear();
            chunk.renderer.enabled = false;
            chunk.collider.sharedMesh = null;
            return;
        }

        if (chunk.mesh == null)
        {
            chunk.mesh = new Mesh { name = chunk.filter.gameObject.name + "_Mesh" };
            chunk.mesh.MarkDynamic();
            chunk.filter.sharedMesh = chunk.mesh;
        }

        context.mesher.Apply(chunk.mesh);
        chunk.renderer.enabled = true;

        chunk.collider.sharedMesh = null;
        chunk.collider.sharedMesh = chunk.mesh;
    }

    private void InitDensity()
    {
        if (density == null || density.GetLength(0) != N) density = new float[N, N, N];

        for (int z = 0; z < N; z++)
        for (int y = 0; y < N; y++)
        for (int x = 0; x < N; x++)
        {
            Vector3 p = SamplePosition(x, y, z);
            float d = Mathf.Min(
                (boundsExtents.x - Mathf.Abs(p.x - boundsCenter.x)) * worldScale.x,
                Mathf.Min(
                    (boundsExtents.y - Mathf.Abs(p.y - boundsCenter.y)) * worldScale.y,
                    (boundsExtents.z - Mathf.Abs(p.z - boundsCenter.z)) * worldScale.z));

            bool padding = x == 0 || y == 0 || z == 0 || x == N - 1 || y == N - 1 || z == N - 1;
            if (padding) d = Mathf.Min(d, isoLevel - 0.0001f);
            density[x, y, z] = d;
        }
        MarkAllChunksDirty();
    }

    private void CarveSphere(Vector3 localCenter, Vector3 localNormal, float radiusWorld, in CraterShape shape)
    {
        float rMax = shape.MaxReach(radiusWorld);
        Vector3 g = new Vector3(
            (localCenter.x - boundsMin.x) / cell.x + 0.5f,
            (localCenter.y - boundsMin.y) / cell.y + 0.5f,
            (localCenter.z - boundsMin.z) / cell.z + 0.5f);
        Vector3 reach = new Vector3(
            rMax / (worldScale.x * cell.x),
            rMax / (worldScale.y * cell.y),
            rMax / (worldScale.z * cell.z));

        int x0 = Mathf.Max(1, Mathf.FloorToInt(g.x - reach.x)), x1 = Mathf.Min(N - 2, Mathf.CeilToInt(g.x + reach.x));
        int y0 = Mathf.Max(1, Mathf.FloorToInt(g.y - reach.y)), y1 = Mathf.Min(N - 2, Mathf.CeilToInt(g.y + reach.y));
        int z0 = Mathf.Max(1, Mathf.FloorToInt(g.z - reach.z)), z1 = Mathf.Min(N - 2, Mathf.CeilToInt(g.z + reach.z));

        Vector3 noiseOffset = CraterShape.RandomNoiseOffset();
        Quaternion noiseRotation = Random.rotationUniform;

        for (int z = z0; z <= z1; z++)
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            Vector3 d = Vector3.Scale(SamplePosition(x, y, z) - localCenter, worldScale);
            float v = shape.Distance(d, localNormal, radiusWorld, noiseRotation, noiseOffset);
            if (v < density[x, y, z])
            {
                density[x, y, z] = v;
                InvalidateSample(x, y, z);
            }
        }

        PruneThinSpikes(x0, x1, y0, y1, z0, z1, 3, 3);
    }

    private void PruneThinSpikes(int x0, int x1, int y0, int y1, int z0, int z1, int minNeighbors, int passes)
{
    int px0 = Mathf.Max(1, x0 - 1), px1 = Mathf.Min(N - 2, x1 + 1);
    int py0 = Mathf.Max(1, y0 - 1), py1 = Mathf.Min(N - 2, y1 + 1);
    int pz0 = Mathf.Max(1, z0 - 1), pz1 = Mathf.Min(N - 2, z1 + 1);
    float air = isoLevel - Mathf.Min(cell.x, Mathf.Min(cell.y, cell.z)) * worldScale.x;

    for (int pass = 0; pass < passes; pass++)
    {
        bool changed = false;
        for (int z = pz0; z <= pz1; z++)
        for (int y = py0; y <= py1; y++)
        for (int x = px0; x <= px1; x++)
        {
            if (density[x, y, z] <= isoLevel) continue;

            int neighbors = 0;
            if (density[x - 1, y, z] > isoLevel) neighbors++;
            if (density[x + 1, y, z] > isoLevel) neighbors++;
            if (density[x, y - 1, z] > isoLevel) neighbors++;
            if (density[x, y + 1, z] > isoLevel) neighbors++;
            if (density[x, y, z - 1] > isoLevel) neighbors++;
            if (density[x, y, z + 1] > isoLevel) neighbors++;

            if (neighbors < minNeighbors)
            {
                density[x, y, z] = air;
                InvalidateSample(x, y, z);
                changed = true;
            }
        }
        if (!changed) break;
    }
}
}
