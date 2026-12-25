using System.Collections.Generic;
using UnityEngine;

public sealed class DebrisSpawner
{
    private readonly DestructibleMaterialProfile profile;
    private readonly Material material;
    private readonly Mesh[] chunkVariants;
    private readonly DebrisQueue ownQueue = new DebrisQueue();
    private bool disposed;

    public DebrisSpawner(DestructibleMaterialProfile profile, Material material)
    {
        this.profile = profile;
        this.material = material;
        chunkVariants = new Mesh[Mathf.Max(1, profile.variantCount)];
        for (int i = 0; i < chunkVariants.Length; i++) chunkVariants[i] = BuildChunkMesh();
    }

    public void Dispose()
    {
        disposed = true;
        for (int i = 0; i < chunkVariants.Length; i++)
            if (chunkVariants[i] != null) Object.Destroy(chunkVariants[i]);
    }

    public void SpawnDebrisAt(Vector3 point, Vector3 normal, float force, float radius, float countMultiplier = 1f)
    {
        if (disposed) return;

        SpawnLayer(profile.slabs, point, normal, force, radius, countMultiplier);
        SpawnLayer(profile.crumbs, point, normal, force, radius, countMultiplier);
        SpawnLayer(profile.fastChips, point, normal, force, radius, countMultiplier);
    }

    private void SpawnLayer(in DebrisLayer layer, Vector3 point, Vector3 normal, float force, float radius, float countMultiplier)
    {
        float rel = Mathf.Clamp(radius / Mathf.Max(0.0001f, profile.referenceRadius), 0.02f, 4f);
        float sizeScale = Mathf.Pow(rel, profile.sizeScaleExponent);
        float countScale = Mathf.Pow(rel, profile.countScaleExponent) * countMultiplier;

        int floor = layer.minCount > 0 ? 1 : 0;
        int min = Mathf.Max(floor, Mathf.RoundToInt(layer.minCount * countScale));
        int max = Mathf.Max(min, Mathf.RoundToInt(layer.maxCount * countScale));

        int count = Random.Range(min, max + 1);
        for (int i = 0; i < count; i++) SpawnPiece(layer, point, normal, force, radius, sizeScale);
    }

    private void SpawnPiece(in DebrisLayer layer, Vector3 point, Vector3 normal, float force, float radius, float sizeScale)
    {
        Mesh chunk = chunkVariants[Random.Range(0, chunkVariants.Length)];
        GameObject piece = new GameObject(profile.fragmentPrefix + "Debris");
        Track(piece);

        int debrisLayer = LayerMask.NameToLayer(profile.debrisLayerName);
        if (debrisLayer != -1) piece.layer = debrisLayer;

        piece.AddComponent<MeshFilter>().sharedMesh = chunk;
        MeshRenderer pieceRenderer = piece.AddComponent<MeshRenderer>();
        pieceRenderer.sharedMaterial = material;
        pieceRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        float size = Mathf.Max(profile.minPieceSize, Random.Range(layer.sizeMin, layer.sizeMax) * sizeScale);
        float tilt = layer.spreadAngle * 0.3f;
        Quaternion align = Quaternion.AngleAxis(Random.Range(0f, 360f), normal) * Quaternion.FromToRotation(Vector3.up, normal);
        Vector3 scatter = Vector3.ProjectOnPlane(Random.insideUnitSphere, normal) * layer.spawnOffsetRadius * radius;

        Transform pieceTransform = piece.transform;
        float forwardOffset = size * 0.5f + Random.Range(0.04f, 0.14f);
        pieceTransform.SetPositionAndRotation(
            point + normal * forwardOffset + scatter,
            align * Quaternion.Euler(Random.Range(-tilt, tilt), 0f, Random.Range(-tilt, tilt)));
        pieceTransform.localScale = new Vector3(
            Random.Range(0.8f, 1.25f),
            Random.Range(0.8f, 1.25f) * layer.flattenAlongNormal,
            Random.Range(0.8f, 1.25f)) * size;

        MeshCollider pieceCollider = piece.AddComponent<MeshCollider>();
        pieceCollider.sharedMesh = chunk;
        pieceCollider.convex = true;

        float mass = Mathf.Max(profile.minPieceMass, layer.mass * sizeScale * sizeScale * sizeScale);

        Rigidbody body = piece.AddComponent<Rigidbody>();
        body.mass = mass;
        body.maxAngularVelocity = 50f;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.linearDamping = 0.5f;
        body.angularDamping = 2.5f;

        float speed = force * layer.speedMultiplier * Random.Range(0.7f, 1.2f);
        Vector3 direction = (RandomConeDirection(normal, layer.spreadAngle) + Vector3.down * layer.downwardBias).normalized;
        body.AddForce(direction * speed * mass, ForceMode.Impulse);

        Vector3 tumbleAxis = Vector3.Cross(Vector3.up, normal).normalized;
        Vector3 torqueAxis = Vector3.Lerp(Random.onUnitSphere, tumbleAxis, layer.tumbleBias);
        body.AddTorque(torqueAxis * layer.torqueStrength, ForceMode.VelocityChange);

        piece.AddComponent<DebrisFreezer>();
        piece.AddComponent<DebrisDustTrail>();

        if (profile.debrisLifetime > 0f) Object.Destroy(piece, profile.debrisLifetime);
    }

    private void Track(GameObject piece)
    {
        if (profile.debrisBudget != null) profile.debrisBudget.Track(piece);
        else ownQueue.Track(piece, profile.maxDebrisCount);
    }

    private static Vector3 RandomConeDirection(Vector3 normal, float spreadAngle)
    {
        Vector3 reference = Mathf.Abs(normal.y) < 0.99f ? Vector3.up : Vector3.right;
        Vector3 tangent = Vector3.Cross(normal, reference).normalized;
        Vector3 axis = Quaternion.AngleAxis(Random.Range(0f, 360f), normal) * tangent;
        return Quaternion.AngleAxis(Random.Range(0f, spreadAngle), axis) * normal;
    }

    private static Mesh BuildChunkMesh()
    {
        Vector3[] corners = new Vector3[8];
        for (int i = 0; i < corners.Length; i++)
        {
            Vector3 corner = new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f);
            corner = Vector3.Scale(corner, new Vector3(Random.Range(0.65f, 1.2f), Random.Range(0.65f, 1.2f), Random.Range(0.65f, 1.2f)));
            corner += Random.insideUnitSphere * 0.15f;
            if (Random.value < 0.35f) corner *= Random.Range(0.45f, 0.7f);
            corners[i] = corner;
        }

        List<Vector3> verts = new List<Vector3>(36);
        List<Vector2> uv = new List<Vector2>(36);
        List<int> tris = new List<int>(36);

        void AddTriangle(Vector3 a, Vector3 b, Vector3 c)
        {
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), a + b + c) < 0f) (b, c) = (c, b);
            foreach (Vector3 v in new[] { a, b, c })
            {
                tris.Add(verts.Count);
                verts.Add(v);
                uv.Add(new Vector2(v.x + v.z * 0.5f + 0.5f, v.y + v.z * 0.5f + 0.5f));
            }
        }

        foreach (int[] quad in MarchingCubesTables.CubeQuads)
        {
            AddTriangle(corners[quad[0]], corners[quad[1]], corners[quad[2]]);
            AddTriangle(corners[quad[0]], corners[quad[2]], corners[quad[3]]);
        }

        Mesh m = new Mesh { name = "DebrisChunk" };
        m.SetVertices(verts);
        m.SetUVs(0, uv);
        Color[] chunkColors = new Color[verts.Count];
        for (int i = 0; i < chunkColors.Length; i++) chunkColors[i] = new Color(1f, 0f, 0f, 1f);
        m.SetColors(chunkColors);
        m.subMeshCount = 1;
        m.SetTriangles(tris, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }
}