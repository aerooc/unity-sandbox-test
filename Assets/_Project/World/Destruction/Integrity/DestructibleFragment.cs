using System.Collections.Generic;
using UnityEngine;

public class DestructibleFragment : MonoBehaviour, IDestructible
{
    private const int MinBreakableCells = 30;
    private const int DustCells = 10;

    private float[] sub;
    private int sx, sy, sz;
    private MeshingContext meshing;
    private DestructionContext context;
    private int solidCells;
    private bool dirty;

    private Mesh mesh;
    private MeshFilter filter;
    private MeshCollider col;
    private Rigidbody body;

    public bool CanBreak => solidCells > MinBreakableCells;

    internal static GameObject CreateBody(
        string objectName, DestructionContext context, Vector3 position, Quaternion rotation, Vector3 scale,
        Mesh mesh, float volume, float minMass, float maxMass, float linearDamping, float angularDamping)
    {
        GameObject go = new GameObject(objectName);
        int layer = LayerMask.NameToLayer(context.profile.debrisLayerName);
        if (layer != -1) go.layer = layer;

        Transform t = go.transform;
        t.SetPositionAndRotation(position, rotation);
        t.localScale = scale;

        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterials = context.materials;

        MeshCollider meshCollider = go.AddComponent<MeshCollider>();
        meshCollider.convex = true;
        if (mesh.vertexCount > 0) meshCollider.sharedMesh = mesh;

        Rigidbody rb = go.AddComponent<Rigidbody>();
        rb.mass = Mathf.Clamp(volume * context.profile.massPerCubicMeter, minMass, maxMass);
        rb.linearDamping = linearDamping;
        rb.angularDamping = angularDamping;
        go.AddComponent<DebrisDustTrail>();
        return go;
    }

    internal void Init(
        float[] densityData, int sizeX, int sizeY, int sizeZ,
        in MeshingContext meshingContext, DestructionContext destructionContext, int initialSolidCells)
    {
        int len = sizeX * sizeY * sizeZ;
        sub = new float[len];
        System.Array.Copy(densityData, sub, len);

        sx = sizeX; sy = sizeY; sz = sizeZ;
        meshing = meshingContext;
        context = destructionContext;
        solidCells = initialSolidCells;

        filter = GetComponent<MeshFilter>();
        col = GetComponent<MeshCollider>();
        body = GetComponent<Rigidbody>();
        mesh = filter.sharedMesh;
    }

    public void ApplyImpact(ImpactData data)
    {
        if (!CanBreak) return;

        float holeRadius = data.radius * context.profile.fragmentHoleRadiusScale;
        Vector3 cell = meshing.cell;
        Vector3 extents = meshing.boundsExtents;

        Vector3 localOrigin = transform.InverseTransformPoint(data.point) + meshing.pivot;
        Vector3 localDir = transform.InverseTransformDirection(-data.normal).normalized;
        float step = Mathf.Min(cell.x, Mathf.Min(cell.y, cell.z)) * 0.5f;
        float maxDist = Mathf.Max(extents.x, Mathf.Max(extents.y, extents.z)) * 2f;

        Vector3 surfaceHit = localOrigin;
        bool foundSolid = false;
        for (float d = 0f; d <= maxDist; d += step)
        {
            Vector3 p = localOrigin + localDir * d;
            int gx = Mathf.RoundToInt((p.x - meshing.origin.x) / cell.x);
            int gy = Mathf.RoundToInt((p.y - meshing.origin.y) / cell.y);
            int gz = Mathf.RoundToInt((p.z - meshing.origin.z) / cell.z);

            if (gx >= 1 && gx < sx - 1 && gy >= 1 && gy < sy - 1 && gz >= 1 && gz < sz - 1)
            {
                if (sub[gx + sx * (gy + sy * gz)] > meshing.isoLevel)
                {
                    surfaceHit = p;
                    foundSolid = true;
                    break;
                }
            }
        }

        if (!foundSolid) return;

        // Felülírás nélkül a darabok a korábbi, egyszerű gömböt kapják.
        CraterShape shape = data.overrideCrater
            ? CraterShape.Resolve(data, context.profile)
            : new CraterShape { depthSquash = 1f, craterInset = 0.25f };

        // A felületi pont mesh-térben (világléptékben) mért eltolása a kráter középpontjáig.
        Vector3 scale = meshing.worldScale;
        Vector3 inward = localDir * (holeRadius * shape.ClampedInset(context.maxInsetSquash));
        Vector3 carveCenter = surfaceHit + new Vector3(inward.x / scale.x, inward.y / scale.y, inward.z / scale.z);
        if (!CarveSphere(carveCenter, -localDir, holeRadius, shape)) return;

        context.debris.SpawnDebrisAt(data.point, data.normal, data.force, data.DebrisRadius, data.DebrisAmount);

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

    private void OnDestroy()
    {
        if (mesh != null) Destroy(mesh);
    }

    private bool CarveSphere(Vector3 hitInParentLocal, Vector3 localNormal, float radiusWorld, in CraterShape shape)
    {
        Vector3 cell = meshing.cell;
        Vector3 origin = meshing.origin;
        Vector3 scale = meshing.worldScale;

        Vector3 g = new Vector3(
            (hitInParentLocal.x - origin.x) / cell.x,
            (hitInParentLocal.y - origin.y) / cell.y,
            (hitInParentLocal.z - origin.z) / cell.z);
        float rMax = shape.MaxReach(radiusWorld);
        Vector3 reach = new Vector3(
            rMax / (scale.x * cell.x),
            rMax / (scale.y * cell.y),
            rMax / (scale.z * cell.z));

        int x0 = Mathf.Max(1, Mathf.FloorToInt(g.x - reach.x));
        int x1 = Mathf.Min(sx - 2, Mathf.CeilToInt(g.x + reach.x));
        int y0 = Mathf.Max(1, Mathf.FloorToInt(g.y - reach.y));
        int y1 = Mathf.Min(sy - 2, Mathf.CeilToInt(g.y + reach.y));
        int z0 = Mathf.Max(1, Mathf.FloorToInt(g.z - reach.z));
        int z1 = Mathf.Min(sz - 2, Mathf.CeilToInt(g.z + reach.z));

        Vector3 noiseOffset = CraterShape.RandomNoiseOffset();
        Quaternion noiseRotation = Random.rotationUniform;
        bool changed = false;

        for (int z = z0; z <= z1; z++)
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            Vector3 p = origin + new Vector3(x * cell.x, y * cell.y, z * cell.z);
            float v = shape.Distance(Vector3.Scale(p - hitInParentLocal, scale), localNormal, radiusWorld, noiseRotation, noiseOffset);
            int idx = x + sx * (y + sy * z);
            if (v < sub[idx])
            {
                sub[idx] = v;
                changed = true;
            }
        }

        if (changed)
        {
            int newSolid = 0;
            for (int i = 0; i < sx * sy * sz; i++)
                if (sub[i] > meshing.isoLevel) newSolid++;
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
            if (sub[start] <= meshing.isoLevel || label[start] != 0) continue;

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

        Vector3 cell = meshing.cell;
        Vector3 scale = meshing.worldScale;
        float air = meshing.isoLevel - Mathf.Min(cell.x, Mathf.Min(cell.y, cell.z));
        string prefix = context.profile.fragmentPrefix;

        for (int l = 1; l <= nextLabel; l++)
        {
            if (counts[l] < DustCells) continue;

            float[] part = new float[len];
            for (int i = 0; i < len; i++)
                part[i] = (label[i] == l) ? sub[i] : air;

            bool breakable = counts[l] > MinBreakableCells;
            float volume = counts[l] * cell.x * scale.x * cell.y * scale.y * cell.z * scale.z;
            Mesh partMesh = new Mesh { name = prefix + "FragmentPartMesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };

            GameObject go = CreateBody(
                prefix + (breakable ? "Fragment" : "Debris"), context,
                transform.position, transform.rotation, transform.localScale,
                partMesh, volume, 0.05f, 2000f, 0.35f, 1.6f);

            if (!breakable)
                go.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            go.GetComponent<Rigidbody>().AddForce(Random.insideUnitSphere * 0.6f, ForceMode.VelocityChange);
            go.AddComponent<DebrisFreezer>();

            DestructibleFragment fragment = go.AddComponent<DestructibleFragment>();
            fragment.Init(part, sx, sy, sz, meshing, context, counts[l]);
            fragment.RebuildMesh();
        }

        Destroy(gameObject);
        return true;
    }

    private void TryVisit(int ni, int lbl, int[] label, int[] q, ref int tail)
    {
        if (sub[ni] <= meshing.isoLevel || label[ni] != 0) return;
        label[ni] = lbl;
        q[tail++] = ni;
    }

    private void RebuildMesh()
    {
        MarchingCubesMesher mesher = context.mesher;
        mesher.Begin(meshing);
        mesher.Build(sub, sx, sy, sz);

        if (mesher.VertexCount == 0)
        {
            Destroy(gameObject);
            return;
        }

        if (mesh == null)
        {
            mesh = new Mesh { name = context.profile.fragmentPrefix + "FragmentMesh" };
            filter.sharedMesh = mesh;
        }

        mesher.Apply(mesh);

        if (col != null)
        {
            col.sharedMesh = null;
            col.sharedMesh = mesh;
        }
    }
}