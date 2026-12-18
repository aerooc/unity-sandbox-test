using System.Collections.Generic;
using UnityEngine;

public class ConcreteSpallDestructible : MonoBehaviour, IDestructible
{
    [System.Serializable]
    private struct DebrisLayer
    {
        public int minCount;
        public int maxCount;
        public float sizeMin;
        public float sizeMax;
        public float flattenAlongNormal;
        public float mass;
        public float speedMultiplier;
        public float spreadAngle;
        public float torqueStrength;
        public float spawnOffsetRadius;
        public float downwardBias;
        public float tumbleBias;
    }

    [SerializeField] private int variantCount = 6;
    [SerializeField] private float markRadius = 0.08f;

    [SerializeField]
    private DebrisLayer slabs = new DebrisLayer
    {
        minCount = 2,
        maxCount = 4,
        sizeMin = 0.15f,
        sizeMax = 0.3f,
        flattenAlongNormal = 0.25f,
        mass = 1.5f,
        speedMultiplier = 0.08f,
        spreadAngle = 15f,
        torqueStrength = 1.5f,
        spawnOffsetRadius = 0.12f,
        downwardBias = 0f,
        tumbleBias = 0.8f
    };

    [SerializeField]
    private DebrisLayer crumbs = new DebrisLayer
    {
        minCount = 18,
        maxCount = 28,
        sizeMin = 0.04f,
        sizeMax = 0.1f,
        flattenAlongNormal = 0.7f,
        mass = 0.08f,
        speedMultiplier = 0.25f,
        spreadAngle = 50f,
        torqueStrength = 6f,
        spawnOffsetRadius = 0.1f,
        downwardBias = 0.35f,
        tumbleBias = 0f
    };

    [SerializeField]
    private DebrisLayer fastChips = new DebrisLayer
    {
        minCount = 12,
        maxCount = 20,
        sizeMin = 0.02f,
        sizeMax = 0.05f,
        flattenAlongNormal = 0.35f,
        mass = 0.01f,
        speedMultiplier = 1.2f,
        spreadAngle = 70f,
        torqueStrength = 25f,
        spawnOffsetRadius = 0.06f,
        downwardBias = 0f,
        tumbleBias = 0f
    };

    private static readonly int[][] CubeQuads =
    {
        new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 },
        new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 }
    };

    private Mesh[] chunkVariants;
    private Material sourceMaterial;

    private void Awake()
    {
        Renderer sourceRenderer = GetComponentInChildren<Renderer>();
        if (sourceRenderer != null) sourceMaterial = sourceRenderer.sharedMaterial;

        chunkVariants = new Mesh[Mathf.Max(1, variantCount)];
        for (int i = 0; i < chunkVariants.Length; i++)
        {
            chunkVariants[i] = BuildChunkMesh();

        }
    }

    public void ApplyImpact(Vector3 point, Vector3 normal, float force, float radius)
    {
        SpawnMark(point, normal);
        //GetComponent<ConcreteDustEffect>()?.Play(point, normal);
        SpawnLayer(slabs, point, normal, force, radius);
        SpawnLayer(crumbs, point, normal, force, radius);
        SpawnLayer(fastChips, point, normal, force, radius);
    }

    private void SpawnMark(Vector3 point, Vector3 normal)
    {
        GameObject mark = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        mark.name = "ImpactMark";
        mark.GetComponent<Collider>().enabled = false;
        mark.GetComponent<Renderer>().material.color = new Color(0.18f, 0.18f, 0.18f);

        Transform markTransform = mark.transform;
        markTransform.SetParent(transform, true);
        markTransform.SetPositionAndRotation(point + normal * 0.002f, Quaternion.FromToRotation(Vector3.up, normal));

        Vector3 worldScale = new Vector3(markRadius * 2f, markRadius * 0.3f, markRadius * 2f);
        Vector3 parentScale = transform.lossyScale;
        markTransform.localScale = new Vector3(
            worldScale.x / parentScale.x,
            worldScale.y / parentScale.y,
            worldScale.z / parentScale.z);
    }

    private void SpawnLayer(DebrisLayer layer, Vector3 point, Vector3 normal, float force, float radius)
    {
        int count = Random.Range(layer.minCount, layer.maxCount + 1);
        for (int i = 0; i < count; i++) SpawnPiece(layer, point, normal, force, radius);
    }

    private void SpawnPiece(DebrisLayer layer, Vector3 point, Vector3 normal, float force, float radius)
    {
        Mesh mesh = chunkVariants[Random.Range(0, chunkVariants.Length)];
        GameObject piece = new GameObject("ConcreteDebris");
        piece.AddComponent<MeshFilter>().sharedMesh = mesh;
        piece.AddComponent<MeshRenderer>().sharedMaterial = sourceMaterial;

        float size = Random.Range(layer.sizeMin, layer.sizeMax);
        float tilt = layer.spreadAngle * 0.3f;
        Quaternion align = Quaternion.AngleAxis(Random.Range(0f, 360f), normal) * Quaternion.FromToRotation(Vector3.up, normal);
        Vector3 scatter = Vector3.ProjectOnPlane(Random.insideUnitSphere, normal) * layer.spawnOffsetRadius * radius;

        Transform pieceTransform = piece.transform;
        pieceTransform.SetPositionAndRotation(
            point + normal * (size * 0.5f + 0.01f) + scatter,
            align * Quaternion.Euler(Random.Range(-tilt, tilt), 0f, Random.Range(-tilt, tilt)));
        pieceTransform.localScale = new Vector3(
            Random.Range(0.8f, 1.25f),
            Random.Range(0.8f, 1.25f) * layer.flattenAlongNormal,
            Random.Range(0.8f, 1.25f)) * size;

        MeshCollider pieceCollider = piece.AddComponent<MeshCollider>();
        pieceCollider.sharedMesh = mesh;
        pieceCollider.convex = true;

        Rigidbody body = piece.AddComponent<Rigidbody>();
        body.mass = layer.mass;
        body.maxAngularVelocity = 50f;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        float speed = force * layer.speedMultiplier * Random.Range(0.7f, 1.2f);
        Vector3 direction = (RandomConeDirection(normal, layer.spreadAngle) + Vector3.down * layer.downwardBias).normalized;
        body.AddForce(direction * speed * layer.mass, ForceMode.Impulse);

        Vector3 tumbleAxis = Vector3.Cross(Vector3.up, normal).normalized;
        Vector3 torqueAxis = Vector3.Lerp(Random.onUnitSphere, tumbleAxis, layer.tumbleBias);
        body.AddTorque(torqueAxis * layer.torqueStrength, ForceMode.VelocityChange);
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

        List<Vector3> vertices = new List<Vector3>(36);
        List<Vector2> uvs = new List<Vector2>(36);
        List<int> triangles = new List<int>(36);

        void AddTriangle(Vector3 a, Vector3 b, Vector3 c)
        {
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), a + b + c) < 0f) (b, c) = (c, b);
            foreach (Vector3 v in new[] { a, b, c })
            {
                triangles.Add(vertices.Count);
                vertices.Add(v);
                uvs.Add(new Vector2(v.x + v.z * 0.5f + 0.5f, v.y + v.z * 0.5f + 0.5f));
            }
        }

        foreach (int[] quad in CubeQuads)
        {
            AddTriangle(corners[quad[0]], corners[quad[1]], corners[quad[2]]);
            AddTriangle(corners[quad[0]], corners[quad[2]], corners[quad[3]]);
        }

        Mesh mesh = new Mesh { name = "ConcreteChunk" };
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }
}
