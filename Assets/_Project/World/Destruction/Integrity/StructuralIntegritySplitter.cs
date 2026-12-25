using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(MarchingCubesDestructible))]
public class StructuralIntegritySplitter : MonoBehaviour
{
    [Header("Rögzítés / szigetkeresés")]
    [Tooltip("Coarse grid lépés a BFS-hez: 1 = teljes felbontás, 2–4 = gyorsabb, de a 1-2 mintapontos réseket nem látja.")]
    [SerializeField, Range(1, 4)] private int coarseStep = 2;

    [Header("Fizika")]
    [SerializeField] private float minMass = 0.05f;
    [SerializeField] private float maxMass = 2000f;
    [Tooltip("Kezdeti lökés sebessége (m/s, tömegtől független).")]
    [SerializeField] private float pushSpeed = 0.6f;
    [Tooltip("0 = a sziget közepétől kifelé, 1 = egyenesen lefelé.")]
    [SerializeField, Range(0f, 1f)] private float downwardBias = 0.5f;
    [Tooltip("Kezdeti pörgés (rad/s).")]
    [SerializeField] private float spinSpeed = 0.6f;
    [Tooltip("Ennyi másodperc után a darab törlődik (0 = soha; a DebrisFreezer külön kezeli a megállást).")]
    [SerializeField] private float fragmentLifetime = 0f;
    [SerializeField] private PhysicsMaterial fragmentPhysicsMaterial;
    [SerializeField] private ParticleSystem scrapeParticles;

    private readonly IslandFinder islandFinder = new IslandFinder();
    private readonly VoronoiFracture fracture = new VoronoiFracture();
    private MarchingCubesDestructible target;

    public void CheckIntegrity()
    {
        if (target == null) target = GetComponent<MarchingCubesDestructible>();
        float[,,] density = target.Density;
        if (density == null) return;

        int n = target.GridSize;
        float iso = target.IsoLevel;
        islandFinder.Find(density, n, iso, coarseStep);

        foreach (Island island in islandFinder.Islands)
        {
            if (island.count >= target.Context.profile.dustCells) Fracture(island, density, n, iso);
            Remove(island, density, n, iso);
        }
    }

    private void Fracture(in Island island, float[,,] density, int n, float iso)
    {
        MeshingContext meshing = target.CreateMeshingContext();
        Vector3 cellMeters = Vector3.Scale(meshing.cell, meshing.worldScale);
        fracture.Prepare(islandFinder, island, n, cellMeters, target.Context.profile);

        for (int i = 0; i < fracture.PieceCount; i++)
            if (fracture.TryBuildPiece(i, density, iso, out FracturePiece piece))
                BuildFragment(piece, cellMeters);
    }

    private void Remove(in Island island, float[,,] density, int n, float iso)
    {
        float air = iso - 1f;
        for (int i = 0; i < island.count; i++)
        {
            int idx = islandFinder.Sample(island, i);
            int x = idx % n, t = idx / n, y = t % n, z = t / n;
            density[x, y, z] = air;
            target.InvalidateSample(x, y, z);
        }
    }

    private void BuildFragment(in FracturePiece piece, Vector3 cellMeters)
    {
        MeshingContext meshing = target.CreateMeshingContext();
        Vector3 gridOrigin = meshing.origin;
        Vector3 gridMin = new Vector3(piece.gridMin.x, piece.gridMin.y, piece.gridMin.z);
        meshing.origin = gridOrigin + Vector3.Scale(gridMin, meshing.cell);
        meshing.pivot = gridOrigin + Vector3.Scale(piece.gridCentroid, meshing.cell);
        meshing.impactCores = null;
        meshing.blendNormals = false;
        meshing.smoothInnerNormals = false;

        MarchingCubesMesher mesher = target.Context.mesher;
        mesher.Begin(meshing);
        mesher.Build(piece.density, piece.sizeX, piece.sizeY, piece.sizeZ);

        if (mesher.VertexCount == 0) return;

        meshing.blendNormals = true;
        meshing.smoothInnerNormals = target.Context.profile.smoothInnerNormals;

        float volume = piece.solidCells * cellMeters.x * cellMeters.y * cellMeters.z;
        Vector3 outwardMeters = Vector3.Scale(piece.gridCentroid, cellMeters) - fracture.Center;
        SpawnFragment(piece, meshing, volume, outwardMeters);
    }

    private void SpawnFragment(in FracturePiece piece, in MeshingContext meshing, float volume, Vector3 outwardMeters)
{
    DestructionContext context = target.Context;
    string prefix = context.profile.fragmentPrefix;

    Mesh mesh = new Mesh { name = prefix + "FragmentMesh" };
    context.mesher.Apply(mesh);

    Transform parent = target.transform;
    GameObject go = DestructibleFragment.CreateBody(
        prefix + "Fragment", context,
        parent.TransformPoint(meshing.pivot), parent.rotation, parent.localScale,
        mesh, volume, minMass, maxMass, 0.3f, 1.1f);

    Rigidbody body = go.GetComponent<Rigidbody>();
    body.collisionDetectionMode = CollisionDetectionMode.Continuous;
    body.linearDamping = 0.05f;
    body.angularDamping = 0.4f;

    MeshCollider mc = go.GetComponent<MeshCollider>();
    if (mc != null && fragmentPhysicsMaterial != null)
    {
        mc.material = fragmentPhysicsMaterial;
    }

    Vector3 outward = outwardMeters.sqrMagnitude > 1e-6f ? parent.rotation * outwardMeters.normalized : Vector3.zero;
    Vector3 dir = (outward * (1f - downwardBias) + Vector3.down * downwardBias + Random.insideUnitSphere * 0.15f).normalized;

    if (pushSpeed > 0f)
        body.AddForce(dir * pushSpeed * Random.Range(0.7f, 1.3f), ForceMode.VelocityChange);

    if (spinSpeed > 0f)
        body.AddTorque(Random.onUnitSphere * spinSpeed, ForceMode.VelocityChange);

    if (scrapeParticles != null)
        go.AddComponent<FragmentScrapeFX>().Init(scrapeParticles);


    go.AddComponent<ChunkScrapeDust>();
    go.AddComponent<DebrisFreezer>();
    go.AddComponent<DestructibleFragment>().Init(piece.density, piece.sizeX, piece.sizeY, piece.sizeZ, meshing, context, piece.solidCells);

    if (fragmentLifetime > 0f) Destroy(go, fragmentLifetime);
    }
}
