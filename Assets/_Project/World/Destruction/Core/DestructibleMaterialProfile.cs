using UnityEngine;

[System.Serializable]
public struct DebrisLayer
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

[CreateAssetMenu(menuName = "Destruction/Material Profile")]
public class DestructibleMaterialProfile : ScriptableObject
{
    [Header("Anyagok és UV")]
    [Tooltip("Üresen hagyva a szülő MeshRenderer anyaga.")]
    public Material outerMaterial;
    [Tooltip("Törmelék anyaga. Üresen hagyva megegyezik a külsővel.")]
    public Material innerMaterial;
    public float surfaceEpsilon = 0.015f;
    public float uvTilesPerMeter = 1f;
    [Tooltip("A sérült belső felületek normáljainak összesimítása (alapból kikapcsolva).")]
    public bool smoothInnerNormals;

    [Header("Fizika")]
    public float massPerCubicMeter = 2400f;
    public string debrisLayerName = "Debris";
    public string fragmentPrefix = "Concrete";

    [Header("Kráter forma")]
    public float holeRadiusScale = 1f;
    public float fragmentHoleRadiusScale = 0.4f;
    [Range(0f, 1.5f)] public float craterInset = 0.45f;
    public float depthSquash = 2.2f;
    [Range(0f, 0.8f)] public float edgeNoise = 0.35f;
    [Range(0.15f, 2f)] public float noiseFeatureScale = 0.6f;
    [Range(0.1f, 1.2f)] public float impactCoreScale = 0.55f;

    [Header("Törés (Voronoi)")]
    [Tooltip("Ennél kisebb szigetet egyben ejt le, a nagyobbat széttöri.")]
    public int minCellsForIsland = 1200;
    [Tooltip("Ennél kisebb sziget vagy darab nyom nélkül eltűnik.")]
    public int dustCells = 20;
    [Range(1, 8)] public int minFragments = 2;
    [Range(1, 8)] public int maxFragments = 4;
    [Tooltip("Darabszám = sziget mérete / ez az érték.")]
    public int cellsPerFragment = 2500;
    [Tooltip("A törési lapok szabálytalansága méterben (0 = sík vágás).")]
    public float fractureRoughness = 0.02f;
    [Tooltip("A törési zaj jellemző mérete méterben.")]
    public float fractureNoiseScale = 0.3f;

    [Header("Törmelék")]
    public DebrisLayer slabs = new DebrisLayer
    {
        minCount = 2, maxCount = 4, sizeMin = 0.15f, sizeMax = 0.3f, flattenAlongNormal = 0.25f,
        mass = 1.5f, speedMultiplier = 0.08f, spreadAngle = 15f, torqueStrength = 1.5f,
        spawnOffsetRadius = 0.12f, downwardBias = 0f, tumbleBias = 0.8f
    };

    public DebrisLayer crumbs = new DebrisLayer
    {
        minCount = 18, maxCount = 28, sizeMin = 0.04f, sizeMax = 0.1f, flattenAlongNormal = 0.7f,
        mass = 0.08f, speedMultiplier = 0.25f, spreadAngle = 50f, torqueStrength = 6f,
        spawnOffsetRadius = 0.1f, downwardBias = 0.35f, tumbleBias = 0f
    };

    public DebrisLayer fastChips = new DebrisLayer
    {
        minCount = 12, maxCount = 20, sizeMin = 0.02f, sizeMax = 0.05f, flattenAlongNormal = 0.35f,
        mass = 0.01f, speedMultiplier = 1.2f, spreadAngle = 70f, torqueStrength = 25f,
        spawnOffsetRadius = 0.06f, downwardBias = 0f, tumbleBias = 0f
    };

    public float referenceRadius = 1f;
    [Range(0.5f, 1.2f)] public float sizeScaleExponent = 0.85f;
    [Range(0f, 1f)] public float countScaleExponent = 0.35f;
    public float minPieceSize = 0.008f;
    public float minPieceMass = 0.0005f;
    public float debrisLifetime = 20f;
    public int variantCount = 6;
    [Tooltip("Ha meg van adva, az összes ezt használó fal közös keretből gazdálkodik.")]
    public DebrisBudget debrisBudget;
    [Tooltip("Falankénti korlát, ha nincs közös keret megadva.")]
    public int maxDebrisCount = 350;
    public float staticMinScale = 0.04f;

    private void OnValidate()
    {
        maxFragments = Mathf.Max(maxFragments, minFragments);
        cellsPerFragment = Mathf.Max(1, cellsPerFragment);
        dustCells = Mathf.Max(1, dustCells);
    }

    public Material[] BuildMaterials(Material fallback)
    {
        Material outer = outerMaterial != null ? outerMaterial : fallback;
        Material inner = innerMaterial != null ? innerMaterial : outer;
        return inner == outer ? new[] { outer } : new[] { outer, inner };
    }
}
