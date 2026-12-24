using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Chunkolt Marching Cubes alapú beton: a kocka belseje EGYETLEN közös float[,,] sűrűségmező
/// (pozitív = tömör beton, negatív = levegő, méterben mért előjeles távolság). Becsapódáskor egy zajos gömb
/// kivonódik a mezőből. A felület megjelenítése és fizikája chunksPerAxis^3 darab gyerek GameObject-re van
/// bontva (mindegyiknek saját MeshFilter / MeshRenderer / nem-konvex MeshCollider-e), a csúcsok mindig a
/// közös mezőből számolódnak, ezért a chunk-határokon nincs repedés.
///
/// Csak a módosult (dirty) chunkok épülnek újra, LateUpdate-ben: egy frame több találata = chunkonként 1 rebuild.
/// A ConcreteOctreeDestructible HELYETT kerül a kockára (ne legyen rajta egyszerre kettő IDestructible).
/// A szülő Cube MeshFilter-ét csak a befoglaló méretéhez olvassa; a szülő renderer/collider kikapcsolódik.
/// </summary>
[Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public class ConcreteMarchingCubesDestructible : MonoBehaviour, IDestructible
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

    // ------------------------------------------------------------------ Inspector

    [Header("Sűrűségmező / Chunkolt Marching Cubes")]
    [Tooltip("Hány chunkra van bontva a kocka egy élén (4 -> 4x4x4 = 64 gyerek GameObject).")]
    [SerializeField, Range(1, 8)] private int chunksPerAxis = 4;
    [Tooltip("Hány cella esik egy chunk élére. Effektív felbontás = chunksPerAxis * cellsPerChunk. Egy chunk rebuild-je ~cellsPerChunk^3 cellát dolgoz fel.")]
    [SerializeField, Range(4, 32)] private int cellsPerChunk = 16;
    [Tooltip("Ennél nagyobb sűrűség = tömör beton.")]
    [SerializeField] private float isoLevel = 0f;
    [Tooltip("Textúra ismétlés méterenként (dominant-axis vetítés).")]
    [SerializeField] private float uvTilesPerMeter = 1f;
    
    [Header("Anyagok (Külső / Belső)")]
    [Tooltip("A kilőtt kráter belsejének és a törmeléknek a materialja (érdes, sötétebb beton).")]
    [SerializeField] private Material innerMaterial;
    [Tooltip("Ennél közelebb az eredeti doboz falához még külső anyagnak számít (méterben).")]
    [SerializeField] private float surfaceEpsilon = 0.015f;

    [Header("Kitörés")]
    [Tooltip("A kitörés sugara = ApplyImpact radius * ez az érték.")]
    [SerializeField] private float holeRadiusScale = 1f;
    [Tooltip("A gömb középpontja ennyivel (a sugár törtrésze) kerül a felület alá -> homorú kráter.")]
    [SerializeField, Range(0f, 1.5f)] private float craterInset = 0.45f;
    [Tooltip("A kitörés szélének szabálytalansága a sugár arányában (0 = sima gömb).")]
    [SerializeField, Range(0f, 0.8f)] private float edgeNoise = 0.35f;
    [Tooltip("A zaj jellemző mérete a kitörés sugarához képest (kisebb = aprólékosabb cakkok).")]
    [SerializeField, Range(0.15f, 2f)] private float noiseFeatureScale = 0.6f;

    [Header("Törmelék skálázás")]
    [Tooltip("Ehhez a sugárhoz vannak hangolva az alábbi rétegméretek (az eredeti rendszerben 1 m).")]
    [SerializeField] private float referenceRadius = 1f;
    [Tooltip("Darabméret = (radius / referenceRadius) ^ ez. 1 = lineáris, kisebb = kis lövésnél relatíve nagyobb darabok.")]
    [SerializeField, Range(0.5f, 1.2f)] private float sizeScaleExponent = 0.85f;
    [Tooltip("Darabszám = (radius / referenceRadius) ^ ez. Kis lövésnél kevesebb darab hullik.")]
    [SerializeField, Range(0f, 1f)] private float countScaleExponent = 0.35f;
    [SerializeField] private float minPieceSize = 0.008f;
    [SerializeField] private float minPieceMass = 0.0005f;
    [Tooltip("Ennyi másodperc után a törmelék törlődik (0 = soha).")]
    [SerializeField] private float debrisLifetime = 20f;
    [SerializeField] private int variantCount = 6;
    [SerializeField] private int maxDebrisCount = 350;
    private readonly Queue<GameObject> debrisQueue = new Queue<GameObject>();
    [SerializeField, Range(0.1f, 1.2f)] private float impactCoreScale = 0.55f;
    [SerializeField] private int maxImpactCores = 64;
    private readonly List<Vector4> impactCores = new List<Vector4>(64); // xyz = localCenter, w = sugár méterben

    [SerializeField]
    private DebrisLayer slabs = new DebrisLayer
    {
        minCount = 2, maxCount = 4, sizeMin = 0.15f, sizeMax = 0.3f, flattenAlongNormal = 0.25f,
        mass = 1.5f, speedMultiplier = 0.08f, spreadAngle = 15f, torqueStrength = 1.5f,
        spawnOffsetRadius = 0.12f, downwardBias = 0f, tumbleBias = 0.8f
    };

    [SerializeField]
    private DebrisLayer crumbs = new DebrisLayer
    {
        minCount = 18, maxCount = 28, sizeMin = 0.04f, sizeMax = 0.1f, flattenAlongNormal = 0.7f,
        mass = 0.08f, speedMultiplier = 0.25f, spreadAngle = 50f, torqueStrength = 6f,
        spawnOffsetRadius = 0.1f, downwardBias = 0.35f, tumbleBias = 0f
    };

    [SerializeField]
    private DebrisLayer fastChips = new DebrisLayer
    {
        minCount = 12, maxCount = 20, sizeMin = 0.02f, sizeMax = 0.05f, flattenAlongNormal = 0.35f,
        mass = 0.01f, speedMultiplier = 1.2f, spreadAngle = 70f, torqueStrength = 25f,
        spawnOffsetRadius = 0.06f, downwardBias = 0f, tumbleBias = 0f
    };

    // ------------------------------------------------------------------ Marching Cubes táblák
    // A cella 8 sarka: 0:(0,0,0) 1:(1,0,0) 2:(1,1,0) 3:(0,1,0) 4:(0,0,1) 5:(1,0,1) 6:(1,1,1) 7:(0,1,1)
    // A cubeIndex i. bitje be van állítva, ha az i. sarok tömör (density > isoLevel).
    // 12 él: 0:0-1 1:1-2 2:2-3 3:3-0 4:4-5 5:5-6 6:6-7 7:7-4 8:0-4 9:1-5 10:2-6 11:3-7
    // A táblák az összes 256 esetet lefedik, a lapok oldalaira konzisztens (repedésmentes) felbontással,
    // a háromszögek a levegő felé néznek (Unity óramutató szerinti front face).

    // Az él alsó végpontja (cellán belüli eltolás) és az él iránya (0 = x, 1 = y, 2 = z).
    internal static readonly Vector3Int[] EdgeBase =
    {
        new Vector3Int(0, 0, 0),
        new Vector3Int(1, 0, 0),
        new Vector3Int(0, 1, 0),
        new Vector3Int(0, 0, 0),
        new Vector3Int(0, 0, 1),
        new Vector3Int(1, 0, 1),
        new Vector3Int(0, 1, 1),
        new Vector3Int(0, 0, 1),
        new Vector3Int(0, 0, 0),
        new Vector3Int(1, 0, 0),
        new Vector3Int(1, 1, 0),
        new Vector3Int(0, 1, 0)
    };

    internal static readonly int[] EdgeAxis = { 0, 1, 0, 1, 0, 1, 0, 1, 2, 2, 2, 2 };

    internal static readonly int[] EdgeTable =
    {
        0x000, 0x109, 0x203, 0x30A, 0x406, 0x50F, 0x605, 0x70C,
        0x80C, 0x905, 0xA0F, 0xB06, 0xC0A, 0xD03, 0xE09, 0xF00,
        0x190, 0x099, 0x393, 0x29A, 0x596, 0x49F, 0x795, 0x69C,
        0x99C, 0x895, 0xB9F, 0xA96, 0xD9A, 0xC93, 0xF99, 0xE90,
        0x230, 0x339, 0x033, 0x13A, 0x636, 0x73F, 0x435, 0x53C,
        0xA3C, 0xB35, 0x83F, 0x936, 0xE3A, 0xF33, 0xC39, 0xD30,
        0x3A0, 0x2A9, 0x1A3, 0x0AA, 0x7A6, 0x6AF, 0x5A5, 0x4AC,
        0xBAC, 0xAA5, 0x9AF, 0x8A6, 0xFAA, 0xEA3, 0xDA9, 0xCA0,
        0x460, 0x569, 0x663, 0x76A, 0x066, 0x16F, 0x265, 0x36C,
        0xC6C, 0xD65, 0xE6F, 0xF66, 0x86A, 0x963, 0xA69, 0xB60,
        0x5F0, 0x4F9, 0x7F3, 0x6FA, 0x1F6, 0x0FF, 0x3F5, 0x2FC,
        0xDFC, 0xCF5, 0xFFF, 0xEF6, 0x9FA, 0x8F3, 0xBF9, 0xAF0,
        0x650, 0x759, 0x453, 0x55A, 0x256, 0x35F, 0x055, 0x15C,
        0xE5C, 0xF55, 0xC5F, 0xD56, 0xA5A, 0xB53, 0x859, 0x950,
        0x7C0, 0x6C9, 0x5C3, 0x4CA, 0x3C6, 0x2CF, 0x1C5, 0x0CC,
        0xFCC, 0xEC5, 0xDCF, 0xCC6, 0xBCA, 0xAC3, 0x9C9, 0x8C0,
        0x8C0, 0x9C9, 0xAC3, 0xBCA, 0xCC6, 0xDCF, 0xEC5, 0xFCC,
        0x0CC, 0x1C5, 0x2CF, 0x3C6, 0x4CA, 0x5C3, 0x6C9, 0x7C0,
        0x950, 0x859, 0xB53, 0xA5A, 0xD56, 0xC5F, 0xF55, 0xE5C,
        0x15C, 0x055, 0x35F, 0x256, 0x55A, 0x453, 0x759, 0x650,
        0xAF0, 0xBF9, 0x8F3, 0x9FA, 0xEF6, 0xFFF, 0xCF5, 0xDFC,
        0x2FC, 0x3F5, 0x0FF, 0x1F6, 0x6FA, 0x7F3, 0x4F9, 0x5F0,
        0xB60, 0xA69, 0x963, 0x86A, 0xF66, 0xE6F, 0xD65, 0xC6C,
        0x36C, 0x265, 0x16F, 0x066, 0x76A, 0x663, 0x569, 0x460,
        0xCA0, 0xDA9, 0xEA3, 0xFAA, 0x8A6, 0x9AF, 0xAA5, 0xBAC,
        0x4AC, 0x5A5, 0x6AF, 0x7A6, 0x0AA, 0x1A3, 0x2A9, 0x3A0,
        0xD30, 0xC39, 0xF33, 0xE3A, 0x936, 0x83F, 0xB35, 0xA3C,
        0x53C, 0x435, 0x73F, 0x636, 0x13A, 0x033, 0x339, 0x230,
        0xE90, 0xF99, 0xC93, 0xD9A, 0xA96, 0xB9F, 0x895, 0x99C,
        0x69C, 0x795, 0x49F, 0x596, 0x29A, 0x393, 0x099, 0x190,
        0xF00, 0xE09, 0xD03, 0xC0A, 0xB06, 0xA0F, 0x905, 0x80C,
        0x70C, 0x605, 0x50F, 0x406, 0x30A, 0x203, 0x109, 0x000
    };

    internal static readonly int[][] TriTable =
    {
        new int[0] /*0*/,
        new[] { 0, 3, 8 } /*1*/,
        new[] { 0, 9, 1 } /*2*/,
        new[] { 1, 8, 9, 1, 3, 8 } /*3*/,
        new[] { 1, 10, 2 } /*4*/,
        new[] { 0, 3, 8, 1, 10, 2 } /*5*/,
        new[] { 0, 10, 2, 0, 9, 10 } /*6*/,
        new[] { 9, 3, 8, 9, 2, 3, 9, 10, 2 } /*7*/,
        new[] { 2, 11, 3 } /*8*/,
        new[] { 0, 11, 8, 0, 2, 11 } /*9*/,
        new[] { 0, 9, 1, 2, 11, 3 } /*10*/,
        new[] { 8, 2, 11, 8, 1, 2, 8, 9, 1 } /*11*/,
        new[] { 1, 11, 3, 1, 10, 11 } /*12*/,
        new[] { 11, 1, 10, 11, 0, 1, 11, 8, 0 } /*13*/,
        new[] { 10, 0, 9, 10, 3, 0, 10, 11, 3 } /*14*/,
        new[] { 8, 10, 11, 8, 9, 10 } /*15*/,
        new[] { 4, 8, 7 } /*16*/,
        new[] { 0, 7, 4, 0, 3, 7 } /*17*/,
        new[] { 0, 9, 1, 4, 8, 7 } /*18*/,
        new[] { 3, 9, 1, 3, 4, 9, 3, 7, 4 } /*19*/,
        new[] { 1, 10, 2, 4, 8, 7 } /*20*/,
        new[] { 0, 7, 4, 0, 3, 7, 1, 10, 2 } /*21*/,
        new[] { 0, 10, 2, 0, 9, 10, 4, 8, 7 } /*22*/,
        new[] { 2, 9, 10, 2, 4, 9, 2, 7, 4, 2, 3, 7 } /*23*/,
        new[] { 2, 11, 3, 4, 8, 7 } /*24*/,
        new[] { 0, 7, 4, 0, 11, 7, 0, 2, 11 } /*25*/,
        new[] { 0, 9, 1, 2, 11, 3, 4, 8, 7 } /*26*/,
        new[] { 1, 4, 9, 1, 7, 4, 1, 11, 7, 1, 2, 11 } /*27*/,
        new[] { 1, 11, 3, 1, 10, 11, 4, 8, 7 } /*28*/,
        new[] { 7, 10, 11, 7, 1, 10, 7, 0, 1, 7, 4, 0 } /*29*/,
        new[] { 10, 0, 9, 10, 3, 0, 10, 11, 3, 4, 8, 7 } /*30*/,
        new[] { 10, 4, 9, 10, 7, 4, 10, 11, 7 } /*31*/,
        new[] { 4, 5, 9 } /*32*/,
        new[] { 0, 3, 8, 4, 5, 9 } /*33*/,
        new[] { 0, 5, 1, 0, 4, 5 } /*34*/,
        new[] { 1, 4, 5, 1, 8, 4, 1, 3, 8 } /*35*/,
        new[] { 1, 10, 2, 4, 5, 9 } /*36*/,
        new[] { 0, 3, 8, 1, 10, 2, 4, 5, 9 } /*37*/,
        new[] { 0, 10, 2, 0, 5, 10, 0, 4, 5 } /*38*/,
        new[] { 2, 5, 10, 2, 4, 5, 2, 8, 4, 2, 3, 8 } /*39*/,
        new[] { 2, 11, 3, 4, 5, 9 } /*40*/,
        new[] { 0, 11, 8, 0, 2, 11, 4, 5, 9 } /*41*/,
        new[] { 0, 5, 1, 0, 4, 5, 2, 11, 3 } /*42*/,
        new[] { 4, 11, 8, 4, 2, 11, 4, 1, 2, 4, 5, 1 } /*43*/,
        new[] { 1, 11, 3, 1, 10, 11, 4, 5, 9 } /*44*/,
        new[] { 11, 1, 10, 11, 0, 1, 11, 8, 0, 4, 5, 9 } /*45*/,
        new[] { 3, 10, 11, 3, 5, 10, 3, 4, 5, 3, 0, 4 } /*46*/,
        new[] { 11, 5, 10, 11, 4, 5, 11, 8, 4 } /*47*/,
        new[] { 5, 8, 7, 5, 9, 8 } /*48*/,
        new[] { 7, 0, 3, 7, 9, 0, 7, 5, 9 } /*49*/,
        new[] { 5, 8, 7, 5, 0, 8, 5, 1, 0 } /*50*/,
        new[] { 1, 7, 5, 1, 3, 7 } /*51*/,
        new[] { 1, 10, 2, 5, 8, 7, 5, 9, 8 } /*52*/,
        new[] { 7, 0, 3, 7, 9, 0, 7, 5, 9, 1, 10, 2 } /*53*/,
        new[] { 10, 7, 5, 10, 8, 7, 10, 0, 8, 10, 2, 0 } /*54*/,
        new[] { 7, 2, 3, 7, 10, 2, 7, 5, 10 } /*55*/,
        new[] { 2, 11, 3, 5, 8, 7, 5, 9, 8 } /*56*/,
        new[] { 9, 7, 5, 9, 11, 7, 9, 2, 11, 9, 0, 2 } /*57*/,
        new[] { 5, 8, 7, 5, 0, 8, 5, 1, 0, 2, 11, 3 } /*58*/,
        new[] { 5, 11, 7, 5, 2, 11, 5, 1, 2 } /*59*/,
        new[] { 1, 11, 3, 1, 10, 11, 5, 8, 7, 5, 9, 8 } /*60*/,
        new[] { 7, 10, 11, 7, 1, 10, 7, 0, 1, 7, 9, 0, 7, 5, 9 } /*61*/,
        new[] { 10, 7, 5, 10, 8, 7, 10, 0, 8, 10, 3, 0, 10, 11, 3 } /*62*/,
        new[] { 5, 11, 7, 5, 10, 11 } /*63*/,
        new[] { 5, 6, 10 } /*64*/,
        new[] { 0, 3, 8, 5, 6, 10 } /*65*/,
        new[] { 0, 9, 1, 5, 6, 10 } /*66*/,
        new[] { 1, 8, 9, 1, 3, 8, 5, 6, 10 } /*67*/,
        new[] { 1, 6, 2, 1, 5, 6 } /*68*/,
        new[] { 0, 3, 8, 1, 6, 2, 1, 5, 6 } /*69*/,
        new[] { 2, 5, 6, 2, 9, 5, 2, 0, 9 } /*70*/,
        new[] { 5, 8, 9, 5, 3, 8, 5, 2, 3, 5, 6, 2 } /*71*/,
        new[] { 2, 11, 3, 5, 6, 10 } /*72*/,
        new[] { 0, 11, 8, 0, 2, 11, 5, 6, 10 } /*73*/,
        new[] { 0, 9, 1, 2, 11, 3, 5, 6, 10 } /*74*/,
        new[] { 8, 2, 11, 8, 1, 2, 8, 9, 1, 5, 6, 10 } /*75*/,
        new[] { 1, 11, 3, 1, 6, 11, 1, 5, 6 } /*76*/,
        new[] { 0, 11, 8, 0, 6, 11, 0, 5, 6, 0, 1, 5 } /*77*/,
        new[] { 0, 11, 3, 0, 6, 11, 0, 5, 6, 0, 9, 5 } /*78*/,
        new[] { 8, 6, 11, 8, 5, 6, 8, 9, 5 } /*79*/,
        new[] { 4, 8, 7, 5, 6, 10 } /*80*/,
        new[] { 0, 7, 4, 0, 3, 7, 5, 6, 10 } /*81*/,
        new[] { 0, 9, 1, 4, 8, 7, 5, 6, 10 } /*82*/,
        new[] { 3, 9, 1, 3, 4, 9, 3, 7, 4, 5, 6, 10 } /*83*/,
        new[] { 1, 6, 2, 1, 5, 6, 4, 8, 7 } /*84*/,
        new[] { 0, 7, 4, 0, 3, 7, 1, 6, 2, 1, 5, 6 } /*85*/,
        new[] { 2, 5, 6, 2, 9, 5, 2, 0, 9, 4, 8, 7 } /*86*/,
        new[] { 2, 5, 6, 2, 9, 5, 2, 4, 9, 2, 7, 4, 2, 3, 7 } /*87*/,
        new[] { 2, 11, 3, 4, 8, 7, 5, 6, 10 } /*88*/,
        new[] { 0, 7, 4, 0, 11, 7, 0, 2, 11, 5, 6, 10 } /*89*/,
        new[] { 0, 9, 1, 2, 11, 3, 4, 8, 7, 5, 6, 10 } /*90*/,
        new[] { 1, 4, 9, 1, 7, 4, 1, 11, 7, 1, 2, 11, 5, 6, 10 } /*91*/,
        new[] { 1, 11, 3, 1, 6, 11, 1, 5, 6, 4, 8, 7 } /*92*/,
        new[] { 0, 7, 4, 0, 11, 7, 0, 6, 11, 0, 5, 6, 0, 1, 5 } /*93*/,
        new[] { 0, 11, 3, 0, 6, 11, 0, 5, 6, 0, 9, 5, 4, 8, 7 } /*94*/,
        new[] { 11, 5, 6, 11, 9, 5, 11, 4, 9, 11, 7, 4 } /*95*/,
        new[] { 4, 10, 9, 4, 6, 10 } /*96*/,
        new[] { 0, 3, 8, 4, 10, 9, 4, 6, 10 } /*97*/,
        new[] { 4, 1, 0, 4, 10, 1, 4, 6, 10 } /*98*/,
        new[] { 10, 4, 6, 10, 8, 4, 10, 3, 8, 10, 1, 3 } /*99*/,
        new[] { 6, 9, 4, 6, 1, 9, 6, 2, 1 } /*100*/,
        new[] { 0, 3, 8, 6, 9, 4, 6, 1, 9, 6, 2, 1 } /*101*/,
        new[] { 0, 6, 2, 0, 4, 6 } /*102*/,
        new[] { 6, 8, 4, 6, 3, 8, 6, 2, 3 } /*103*/,
        new[] { 2, 11, 3, 4, 10, 9, 4, 6, 10 } /*104*/,
        new[] { 0, 11, 8, 0, 2, 11, 4, 10, 9, 4, 6, 10 } /*105*/,
        new[] { 4, 1, 0, 4, 10, 1, 4, 6, 10, 2, 11, 3 } /*106*/,
        new[] { 4, 11, 8, 4, 2, 11, 4, 1, 2, 4, 10, 1, 4, 6, 10 } /*107*/,
        new[] { 11, 4, 6, 11, 9, 4, 11, 1, 9, 11, 3, 1 } /*108*/,
        new[] { 11, 4, 6, 11, 9, 4, 11, 1, 9, 11, 0, 1, 11, 8, 0 } /*109*/,
        new[] { 4, 3, 0, 4, 11, 3, 4, 6, 11 } /*110*/,
        new[] { 4, 11, 8, 4, 6, 11 } /*111*/,
        new[] { 9, 6, 10, 9, 7, 6, 9, 8, 7 } /*112*/,
        new[] { 0, 10, 9, 0, 6, 10, 0, 7, 6, 0, 3, 7 } /*113*/,
        new[] { 0, 10, 1, 0, 6, 10, 0, 7, 6, 0, 8, 7 } /*114*/,
        new[] { 3, 10, 1, 3, 6, 10, 3, 7, 6 } /*115*/,
        new[] { 1, 6, 2, 1, 7, 6, 1, 8, 7, 1, 9, 8 } /*116*/,
        new[] { 6, 3, 7, 6, 0, 3, 6, 9, 0, 6, 1, 9, 6, 2, 1 } /*117*/,
        new[] { 2, 7, 6, 2, 8, 7, 2, 0, 8 } /*118*/,
        new[] { 2, 7, 6, 2, 3, 7 } /*119*/,
        new[] { 2, 11, 3, 9, 6, 10, 9, 7, 6, 9, 8, 7 } /*120*/,
        new[] { 0, 10, 9, 0, 6, 10, 0, 7, 6, 0, 11, 7, 0, 2, 11 } /*121*/,
        new[] { 0, 10, 1, 0, 6, 10, 0, 7, 6, 0, 8, 7, 2, 11, 3 } /*122*/,
        new[] { 1, 6, 10, 1, 7, 6, 1, 11, 7, 1, 2, 11 } /*123*/,
        new[] { 1, 11, 3, 1, 6, 11, 1, 7, 6, 1, 8, 7, 1, 9, 8 } /*124*/,
        new[] { 0, 1, 9, 6, 11, 7 } /*125*/,
        new[] { 0, 11, 3, 0, 6, 11, 0, 7, 6, 0, 8, 7 } /*126*/,
        new[] { 6, 11, 7 } /*127*/,
        new[] { 6, 7, 11 } /*128*/,
        new[] { 0, 3, 8, 6, 7, 11 } /*129*/,
        new[] { 0, 9, 1, 6, 7, 11 } /*130*/,
        new[] { 1, 8, 9, 1, 3, 8, 6, 7, 11 } /*131*/,
        new[] { 1, 10, 2, 6, 7, 11 } /*132*/,
        new[] { 0, 3, 8, 1, 10, 2, 6, 7, 11 } /*133*/,
        new[] { 0, 10, 2, 0, 9, 10, 6, 7, 11 } /*134*/,
        new[] { 9, 3, 8, 9, 2, 3, 9, 10, 2, 6, 7, 11 } /*135*/,
        new[] { 2, 7, 3, 2, 6, 7 } /*136*/,
        new[] { 2, 8, 0, 2, 7, 8, 2, 6, 7 } /*137*/,
        new[] { 0, 9, 1, 2, 7, 3, 2, 6, 7 } /*138*/,
        new[] { 1, 8, 9, 1, 7, 8, 1, 6, 7, 1, 2, 6 } /*139*/,
        new[] { 3, 6, 7, 3, 10, 6, 3, 1, 10 } /*140*/,
        new[] { 0, 7, 8, 0, 6, 7, 0, 10, 6, 0, 1, 10 } /*141*/,
        new[] { 0, 7, 3, 0, 6, 7, 0, 10, 6, 0, 9, 10 } /*142*/,
        new[] { 9, 7, 8, 9, 6, 7, 9, 10, 6 } /*143*/,
        new[] { 4, 11, 6, 4, 8, 11 } /*144*/,
        new[] { 4, 11, 6, 4, 3, 11, 4, 0, 3 } /*145*/,
        new[] { 0, 9, 1, 4, 11, 6, 4, 8, 11 } /*146*/,
        new[] { 9, 6, 4, 9, 11, 6, 9, 3, 11, 9, 1, 3 } /*147*/,
        new[] { 1, 10, 2, 4, 11, 6, 4, 8, 11 } /*148*/,
        new[] { 4, 11, 6, 4, 3, 11, 4, 0, 3, 1, 10, 2 } /*149*/,
        new[] { 0, 10, 2, 0, 9, 10, 4, 11, 6, 4, 8, 11 } /*150*/,
        new[] { 9, 6, 4, 9, 11, 6, 9, 3, 11, 9, 2, 3, 9, 10, 2 } /*151*/,
        new[] { 6, 3, 2, 6, 8, 3, 6, 4, 8 } /*152*/,
        new[] { 0, 6, 4, 0, 2, 6 } /*153*/,
        new[] { 0, 9, 1, 6, 3, 2, 6, 8, 3, 6, 4, 8 } /*154*/,
        new[] { 6, 1, 2, 6, 9, 1, 6, 4, 9 } /*155*/,
        new[] { 8, 6, 4, 8, 10, 6, 8, 1, 10, 8, 3, 1 } /*156*/,
        new[] { 4, 10, 6, 4, 1, 10, 4, 0, 1 } /*157*/,
        new[] { 6, 9, 10, 6, 0, 9, 6, 3, 0, 6, 8, 3, 6, 4, 8 } /*158*/,
        new[] { 4, 10, 6, 4, 9, 10 } /*159*/,
        new[] { 4, 5, 9, 6, 7, 11 } /*160*/,
        new[] { 0, 3, 8, 4, 5, 9, 6, 7, 11 } /*161*/,
        new[] { 0, 5, 1, 0, 4, 5, 6, 7, 11 } /*162*/,
        new[] { 1, 4, 5, 1, 8, 4, 1, 3, 8, 6, 7, 11 } /*163*/,
        new[] { 1, 10, 2, 4, 5, 9, 6, 7, 11 } /*164*/,
        new[] { 0, 3, 8, 1, 10, 2, 4, 5, 9, 6, 7, 11 } /*165*/,
        new[] { 0, 10, 2, 0, 5, 10, 0, 4, 5, 6, 7, 11 } /*166*/,
        new[] { 2, 5, 10, 2, 4, 5, 2, 8, 4, 2, 3, 8, 6, 7, 11 } /*167*/,
        new[] { 2, 7, 3, 2, 6, 7, 4, 5, 9 } /*168*/,
        new[] { 2, 8, 0, 2, 7, 8, 2, 6, 7, 4, 5, 9 } /*169*/,
        new[] { 0, 5, 1, 0, 4, 5, 2, 7, 3, 2, 6, 7 } /*170*/,
        new[] { 1, 4, 5, 1, 8, 4, 1, 7, 8, 1, 6, 7, 1, 2, 6 } /*171*/,
        new[] { 3, 6, 7, 3, 10, 6, 3, 1, 10, 4, 5, 9 } /*172*/,
        new[] { 0, 7, 8, 0, 6, 7, 0, 10, 6, 0, 1, 10, 4, 5, 9 } /*173*/,
        new[] { 0, 7, 3, 0, 6, 7, 0, 10, 6, 0, 5, 10, 0, 4, 5 } /*174*/,
        new[] { 8, 6, 7, 8, 10, 6, 8, 5, 10, 8, 4, 5 } /*175*/,
        new[] { 8, 5, 9, 8, 6, 5, 8, 11, 6 } /*176*/,
        new[] { 0, 5, 9, 0, 6, 5, 0, 11, 6, 0, 3, 11 } /*177*/,
        new[] { 0, 5, 1, 0, 6, 5, 0, 11, 6, 0, 8, 11 } /*178*/,
        new[] { 1, 6, 5, 1, 11, 6, 1, 3, 11 } /*179*/,
        new[] { 1, 10, 2, 8, 5, 9, 8, 6, 5, 8, 11, 6 } /*180*/,
        new[] { 0, 5, 9, 0, 6, 5, 0, 11, 6, 0, 3, 11, 1, 10, 2 } /*181*/,
        new[] { 0, 10, 2, 0, 5, 10, 0, 6, 5, 0, 11, 6, 0, 8, 11 } /*182*/,
        new[] { 5, 11, 6, 5, 3, 11, 5, 2, 3, 5, 10, 2 } /*183*/,
        new[] { 3, 9, 8, 3, 5, 9, 3, 6, 5, 3, 2, 6 } /*184*/,
        new[] { 2, 9, 0, 2, 5, 9, 2, 6, 5 } /*185*/,
        new[] { 5, 2, 6, 5, 3, 2, 5, 8, 3, 5, 0, 8, 5, 1, 0 } /*186*/,
        new[] { 1, 6, 5, 1, 2, 6 } /*187*/,
        new[] { 3, 9, 8, 3, 5, 9, 3, 6, 5, 3, 10, 6, 3, 1, 10 } /*188*/,
        new[] { 0, 5, 9, 0, 6, 5, 0, 10, 6, 0, 1, 10 } /*189*/,
        new[] { 0, 8, 3, 5, 10, 6 } /*190*/,
        new[] { 5, 10, 6 } /*191*/,
        new[] { 5, 11, 10, 5, 7, 11 } /*192*/,
        new[] { 0, 3, 8, 5, 11, 10, 5, 7, 11 } /*193*/,
        new[] { 0, 9, 1, 5, 11, 10, 5, 7, 11 } /*194*/,
        new[] { 1, 8, 9, 1, 3, 8, 5, 11, 10, 5, 7, 11 } /*195*/,
        new[] { 5, 2, 1, 5, 11, 2, 5, 7, 11 } /*196*/,
        new[] { 0, 3, 8, 5, 2, 1, 5, 11, 2, 5, 7, 11 } /*197*/,
        new[] { 11, 5, 7, 11, 9, 5, 11, 0, 9, 11, 2, 0 } /*198*/,
        new[] { 5, 8, 9, 5, 3, 8, 5, 2, 3, 5, 11, 2, 5, 7, 11 } /*199*/,
        new[] { 7, 10, 5, 7, 2, 10, 7, 3, 2 } /*200*/,
        new[] { 8, 5, 7, 8, 10, 5, 8, 2, 10, 8, 0, 2 } /*201*/,
        new[] { 0, 9, 1, 7, 10, 5, 7, 2, 10, 7, 3, 2 } /*202*/,
        new[] { 8, 5, 7, 8, 10, 5, 8, 2, 10, 8, 1, 2, 8, 9, 1 } /*203*/,
        new[] { 1, 7, 3, 1, 5, 7 } /*204*/,
        new[] { 5, 0, 1, 5, 8, 0, 5, 7, 8 } /*205*/,
        new[] { 7, 9, 5, 7, 0, 9, 7, 3, 0 } /*206*/,
        new[] { 5, 8, 9, 5, 7, 8 } /*207*/,
        new[] { 11, 4, 8, 11, 5, 4, 11, 10, 5 } /*208*/,
        new[] { 5, 11, 10, 5, 3, 11, 5, 0, 3, 5, 4, 0 } /*209*/,
        new[] { 0, 9, 1, 11, 4, 8, 11, 5, 4, 11, 10, 5 } /*210*/,
        new[] { 11, 1, 3, 11, 9, 1, 11, 4, 9, 11, 5, 4, 11, 10, 5 } /*211*/,
        new[] { 2, 8, 11, 2, 4, 8, 2, 5, 4, 2, 1, 5 } /*212*/,
        new[] { 4, 1, 5, 4, 2, 1, 4, 11, 2, 4, 3, 11, 4, 0, 3 } /*213*/,
        new[] { 2, 8, 11, 2, 4, 8, 2, 5, 4, 2, 9, 5, 2, 0, 9 } /*214*/,
        new[] { 2, 3, 11, 4, 9, 5 } /*215*/,
        new[] { 2, 8, 3, 2, 4, 8, 2, 5, 4, 2, 10, 5 } /*216*/,
        new[] { 0, 5, 4, 0, 10, 5, 0, 2, 10 } /*217*/,
        new[] { 0, 9, 1, 2, 8, 3, 2, 4, 8, 2, 5, 4, 2, 10, 5 } /*218*/,
        new[] { 4, 10, 5, 4, 2, 10, 4, 1, 2, 4, 9, 1 } /*219*/,
        new[] { 1, 8, 3, 1, 4, 8, 1, 5, 4 } /*220*/,
        new[] { 0, 5, 4, 0, 1, 5 } /*221*/,
        new[] { 3, 4, 8, 3, 5, 4, 3, 9, 5, 3, 0, 9 } /*222*/,
        new[] { 4, 9, 5 } /*223*/,
        new[] { 10, 7, 11, 10, 4, 7, 10, 9, 4 } /*224*/,
        new[] { 0, 3, 8, 10, 7, 11, 10, 4, 7, 10, 9, 4 } /*225*/,
        new[] { 1, 11, 10, 1, 7, 11, 1, 4, 7, 1, 0, 4 } /*226*/,
        new[] { 1, 11, 10, 1, 7, 11, 1, 4, 7, 1, 8, 4, 1, 3, 8 } /*227*/,
        new[] { 1, 11, 2, 1, 7, 11, 1, 4, 7, 1, 9, 4 } /*228*/,
        new[] { 0, 3, 8, 1, 11, 2, 1, 7, 11, 1, 4, 7, 1, 9, 4 } /*229*/,
        new[] { 0, 11, 2, 0, 7, 11, 0, 4, 7 } /*230*/,
        new[] { 2, 7, 11, 2, 4, 7, 2, 8, 4, 2, 3, 8 } /*231*/,
        new[] { 2, 7, 3, 2, 4, 7, 2, 9, 4, 2, 10, 9 } /*232*/,
        new[] { 10, 0, 2, 10, 8, 0, 10, 7, 8, 10, 4, 7, 10, 9, 4 } /*233*/,
        new[] { 7, 0, 4, 7, 1, 0, 7, 10, 1, 7, 2, 10, 7, 3, 2 } /*234*/,
        new[] { 1, 2, 10, 4, 7, 8 } /*235*/,
        new[] { 3, 4, 7, 3, 9, 4, 3, 1, 9 } /*236*/,
        new[] { 7, 9, 4, 7, 1, 9, 7, 0, 1, 7, 8, 0 } /*237*/,
        new[] { 0, 7, 3, 0, 4, 7 } /*238*/,
        new[] { 4, 7, 8 } /*239*/,
        new[] { 8, 10, 9, 8, 11, 10 } /*240*/,
        new[] { 10, 3, 11, 10, 0, 3, 10, 9, 0 } /*241*/,
        new[] { 11, 0, 8, 11, 1, 0, 11, 10, 1 } /*242*/,
        new[] { 1, 11, 10, 1, 3, 11 } /*243*/,
        new[] { 8, 1, 9, 8, 2, 1, 8, 11, 2 } /*244*/,
        new[] { 9, 2, 1, 9, 11, 2, 9, 3, 11, 9, 0, 3 } /*245*/,
        new[] { 0, 11, 2, 0, 8, 11 } /*246*/,
        new[] { 2, 3, 11 } /*247*/,
        new[] { 9, 2, 10, 9, 3, 2, 9, 8, 3 } /*248*/,
        new[] { 0, 10, 9, 0, 2, 10 } /*249*/,
        new[] { 10, 3, 2, 10, 8, 3, 10, 0, 8, 10, 1, 0 } /*250*/,
        new[] { 1, 2, 10 } /*251*/,
        new[] { 1, 8, 3, 1, 9, 8 } /*252*/,
        new[] { 0, 1, 9 } /*253*/,
        new[] { 0, 8, 3 } /*254*/,
        new int[0] /*255*/
    };

    private static readonly int[][] CubeQuads =
    {
        new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 },
        new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 }
    };

    // ------------------------------------------------------------------ Állapot

    /// <summary>Egy felület-chunk: saját gyerek GameObject, mesh és collider.</summary>
    private sealed class SurfaceChunk
    {
        public MeshFilter filter;
        public MeshRenderer renderer;
        public MeshCollider collider;
        public Mesh mesh; // lazán jön létre, az első nem üres build-nél
    }

    private float[,,] density;
    private int N;                       // mintapontok száma tengelyenként (felbontás + 2, a szélén 1 levegő-padding)
    private Vector3 boundsMin;           // az eredeti mesh lokális befoglalójának minimuma
    private Vector3 boundsExtents;
    private Vector3 boundsCenter;
    private Vector3 cell;                // cellaméret, lokális tér
    private Vector3 worldScale;          // |lossyScale|, a sűrűség méterben él

    private SurfaceChunk[,,] chunks;
    private bool[,,] dirtyChunks;
    private bool anyDirty;

    private MeshFilter meshFilter;       // a szülőn: csak a kezdő befoglaló lekérdezéséhez
    private Material[] chunkMaterials;

    // újrahasznosított bufferek (egyszerre mindig csak 1 chunkot építünk)
    private readonly List<Vector3> vertices = new List<Vector3>(1 << 14);
    private readonly List<Vector3> normals = new List<Vector3>(1 << 14);
    private readonly List<Vector4> tangents = new List<Vector4>(1 << 14);
    private readonly List<Vector2> uvs = new List<Vector2>(1 << 14);
    private readonly List<Color> colors = new List<Color>(1 << 14);
    private readonly List<int> triangles = new List<int>(1 << 15);
    private readonly List<int> innerTriangles = new List<int>(1 << 14);
    private readonly Dictionary<Vector3Int, Vector3> normalSums = new Dictionary<Vector3Int, Vector3>(1 << 12);
    private readonly HashSet<int> innerVerts = new HashSet<int>();

    // cellánkénti él-adatok (12 él)
    private readonly Vector3[] edgePos = new Vector3[12];
    private readonly float[] edgeT = new float[12];
    private readonly int[] edgeGrid = new int[36];

    private Mesh[] chunkVariants;
    private Material sourceMaterial;
    private StructuralIntegritySplitter splitter; // opcionális, ugyanazon az objektumon

    private int Resolution => chunksPerAxis * cellsPerChunk;

    // ------------------------------------------------------------------ StructuralIntegritySplitter bekötés
    internal float[,,] Density => density;
    internal int GridSize => N;
    internal float IsoLevel => isoLevel;
    internal Vector3 CellSize => cell;
    internal Vector3 WorldScale => worldScale;
    internal Vector3 BoundsCenter => boundsCenter;
    internal Vector3 BoundsExtents => boundsExtents;
    internal float SurfaceEpsilon => surfaceEpsilon;
    internal float UvTilesPerMeter => uvTilesPerMeter;
    internal Material SourceMaterial => sourceMaterial;
    internal Material InnerMaterial => innerMaterial;
    internal Vector3 SamplePosition(int x, int y, int z) => SamplePos(x, y, z);
    /// <summary>A splitter a sűrűségmező mintapontjának módosítása után ezzel jelöli újraépítendőre az érintett chunkokat.</summary>
    internal void InvalidateSample(int x, int y, int z) => MarkSampleDirty(x, y, z);

    // ------------------------------------------------------------------ Életciklus

    private void Awake()
    {
        splitter = GetComponent<StructuralIntegritySplitter>();
        meshFilter = GetComponent<MeshFilter>();
        MeshRenderer parentRenderer = GetComponent<MeshRenderer>();
        sourceMaterial = parentRenderer.sharedMaterial;

        if (innerMaterial == null) innerMaterial = sourceMaterial;
        chunkMaterials = new[] { sourceMaterial, innerMaterial };

        // A szülő ne rajzolódjon és ne ütközzön: ezt a chunk gyerekek veszik át.
        parentRenderer.enabled = false;
        foreach (Collider c in GetComponents<Collider>())
        {
            c.enabled = false;
            Destroy(c);
        }

        int resolution = Resolution;
        Bounds b = meshFilter.sharedMesh != null ? meshFilter.sharedMesh.bounds : new Bounds(Vector3.zero, Vector3.one);
        boundsMin = b.min;
        boundsExtents = b.extents;
        boundsCenter = b.center;
        cell = new Vector3(b.size.x / resolution, b.size.y / resolution, b.size.z / resolution);

        Vector3 s = transform.lossyScale;
        worldScale = new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));

        N = resolution + 2;

        CreateChunks();

        chunkVariants = new Mesh[Mathf.Max(1, variantCount)];
        for (int i = 0; i < chunkVariants.Length; i++) chunkVariants[i] = BuildChunkMesh();

        impactCores.Clear();
        InitDensity();
        RebuildDirtyChunks();
    }

    private void OnDestroy()
    {
        if (chunks != null)
            foreach (SurfaceChunk c in chunks)
                if (c != null && c.mesh != null) Destroy(c.mesh);

        if (chunkVariants != null)
            for (int i = 0; i < chunkVariants.Length; i++)
                if (chunkVariants[i] != null) Destroy(chunkVariants[i]);
    }

    private void LateUpdate()
    {
        if (!anyDirty) return;

        // A sűrűségmező módosult: előbb a lebegő részek leválasztása (ez további chunkokat jelölhet dirty-re),
        // utána egyetlen rebuild.
        if (splitter != null && splitter.enabled) splitter.CheckIntegrity();
        RebuildDirtyChunks();
    }

    [ContextMenu("Reset Density Field")]
    private void ResetField()
    {
        InitDensity();
        RebuildDirtyChunks();
    }

    /// <summary>Létrehozza a chunksPerAxis^3 gyerek GameObject-et (identitás lokális transzformmal,
    /// így a csúcsok a szülő lokális terében maradnak, mint az egyetlen mesh esetén).</summary>
    private void CreateChunks()
    {
        int cpa = chunksPerAxis;
        chunks = new SurfaceChunk[cpa, cpa, cpa];
        dirtyChunks = new bool[cpa, cpa, cpa];

        MeshRenderer parentRenderer = GetComponent<MeshRenderer>();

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
            c.renderer.sharedMaterials = chunkMaterials;
            c.renderer.shadowCastingMode = parentRenderer.shadowCastingMode;
            c.renderer.receiveShadows = parentRenderer.receiveShadows;
            c.renderer.enabled = false;
            c.collider.convex = false;

            chunks[x, y, z] = c;
        }
    }

    // ------------------------------------------------------------------ Chunk indexelés / dirty jelölés

    /// <summary>Cella indexből chunk index (az utolsó chunk veszi át a felesleges, N-2. cellát is).</summary>
    private int CellToChunk(int cellIndex)
    {
        return Mathf.Min(cellIndex / cellsPerChunk, chunksPerAxis - 1);
    }

    /// <summary>A mintapont a [s-1, s] indexű cellák sarka, ezért az ezeket tartalmazó chunkok (a chunk-határon
    /// átnyúlva a szomszéd chunk is) újraépítendők.</summary>
    private void MarkSampleDirty(int x, int y, int z)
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

    // ------------------------------------------------------------------ Sűrűségmező

    /// <summary>Mintapont lokális pozíciója. Az 1..resolution indexű pontok a kockán belül vannak,
    /// a 0 és N-1 indexű réteg a kockán kívüli levegő-padding (a lap pontosan közéjük esik).</summary>
    private Vector3 SamplePos(int x, int y, int z)
    {
        return new Vector3(
            boundsMin.x + (x - 0.5f) * cell.x,
            boundsMin.y + (y - 0.5f) * cell.y,
            boundsMin.z + (z - 0.5f) * cell.z);
    }

    private void InitDensity()
    {
        if (density == null || density.GetLength(0) != N) density = new float[N, N, N];

        for (int z = 0; z < N; z++)
        for (int y = 0; y < N; y++)
        for (int x = 0; x < N; x++)
        {
            Vector3 p = SamplePos(x, y, z);
            // Belső távolság a doboz lapjaitól méterben (pozitív bent, negatív kint).
            float d = Mathf.Min(
                (boundsExtents.x - Mathf.Abs(p.x - boundsCenter.x)) * worldScale.x,
                Mathf.Min(
                    (boundsExtents.y - Mathf.Abs(p.y - boundsCenter.y)) * worldScale.y,
                    (boundsExtents.z - Mathf.Abs(p.z - boundsCenter.z)) * worldScale.z));

            bool padding = x == 0 || y == 0 || z == 0 || x == N - 1 || y == N - 1 || z == N - 1;
            if (padding) d = Mathf.Min(d, isoLevel - 0.0001f); // a perem mindig levegő -> zárt külső felület
            density[x, y, z] = d;
        }
        MarkAllChunksDirty();
    }

    private static float Noise3(Vector3 p)
    {
        return (Mathf.PerlinNoise(p.x, p.y) + Mathf.PerlinNoise(p.y, p.z) + Mathf.PerlinNoise(p.z, p.x)) / 3f;
    }

    /// <summary>Zajos gömb kivonása a mezőből (csak csökkenthet, ezért a padding levegő marad).
    /// Minden ténylegesen megváltozott mintapontnál megjelöli az érintett chunkokat.</summary>
    private bool CarveSphere(Vector3 localCenter, Vector3 localNormal, float radiusWorld)
    {
        float rMax = radiusWorld * (1f + edgeNoise);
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

        Vector3 noiseOffset = new Vector3(Random.Range(100f, 900f), Random.Range(100f, 900f), Random.Range(100f, 900f));
        float noiseInv = 1f / Mathf.Max(0.0001f, radiusWorld * noiseFeatureScale);
        bool changed = false;

        for (int z = z0; z <= z1; z++)
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            Vector3 d = Vector3.Scale(SamplePos(x, y, z) - localCenter, worldScale); // méterben
            // Mélység lapítása a normál mentén (2.2 = kb. feleolyan mély, de ugyanolyan széles spall)
            const float depthSquash = 2.2f;
            float alongNormal = Vector3.Dot(d, localNormal);
            Vector3 dFlattened = d + localNormal * (alongNormal * (depthSquash - 1f));
            float dist = dFlattened.magnitude;

            float rn = radiusWorld;
            if (edgeNoise > 0f)
            {
                Vector3 q = d * noiseInv + noiseOffset;
                float n = (Noise3(q) + 0.5f * Noise3(q * 2.3f + new Vector3(17.3f, 5.1f, 9.7f))) / 1.5f;
                rn = radiusWorld * (1f + edgeNoise * Mathf.Clamp((n - 0.5f) * 3f, -1f, 1f));
            }

            float v = dist - rn; // negatív a gömbön belül
            if (v < density[x, y, z])
            {
                density[x, y, z] = v;
                MarkSampleDirty(x, y, z);
                changed = true;
            }
        }
        return changed;
    }

    // ------------------------------------------------------------------ IDestructible

public void ApplyImpact(Vector3 point, Vector3 normal, float force, float radius)
    {
        float holeRadius = radius * holeRadiusScale;
        Vector3 craterCenterWorld = point - normal * (holeRadius * craterInset);
        Vector3 localCenter = transform.InverseTransformPoint(craterCenterWorld);
        Vector3 localNormal = transform.InverseTransformDirection(normal).normalized;

        CarveSphere(localCenter, localNormal, holeRadius);

        if (impactCores.Count >= maxImpactCores) impactCores.RemoveAt(0);
        impactCores.Add(new Vector4(localCenter.x, localCenter.y, localCenter.z, holeRadius * impactCoreScale));

        SpawnLayer(slabs, point, normal, force, radius);
        SpawnLayer(crumbs, point, normal, force, radius);
        SpawnLayer(fastChips, point, normal, force, radius);
    }

    // ------------------------------------------------------------------ Marching Cubes

    private Vector3 Gradient(int x, int y, int z)
    {
        int xm = Mathf.Max(x - 1, 0), xp = Mathf.Min(x + 1, N - 1);
        int ym = Mathf.Max(y - 1, 0), yp = Mathf.Min(y + 1, N - 1);
        int zm = Mathf.Max(z - 1, 0), zp = Mathf.Min(z + 1, N - 1);
        return new Vector3(
            (density[xp, y, z] - density[xm, y, z]) / ((xp - xm) * cell.x),
            (density[x, yp, z] - density[x, ym, z]) / ((yp - ym) * cell.y),
            (density[x, y, zp] - density[x, y, zm]) / ((zp - zm) * cell.z));
    }

    /// <summary>Egy chunk celláinak felépítése a KÖZÖS sűrűségmezőből. Az utolsó chunk a plusz (N-2.) cellát is
    /// megkapja, így a teljes N-1 cellányi rács le van fedve.</summary>
    private void RebuildChunk(int cx, int cy, int cz)
    {
        vertices.Clear();
        normals.Clear();
        tangents.Clear();
        uvs.Clear();
        colors.Clear();
        triangles.Clear();
        innerTriangles.Clear();

        int cpc = cellsPerChunk, last = chunksPerAxis - 1;
        int x0 = cx * cpc, x1 = cx == last ? N - 1 : (cx + 1) * cpc;
        int y0 = cy * cpc, y1 = cy == last ? N - 1 : (cy + 1) * cpc;
        int z0 = cz * cpc, z1 = cz == last ? N - 1 : (cz + 1) * cpc;

        for (int z = z0; z < z1; z++)
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
            PolygonizeCell(x, y, z);

        ApplyToChunk(chunks[cx, cy, cz]);
    }

    private void PolygonizeCell(int x, int y, int z)
    {
        float iso = isoLevel;

        int idx = 0;
        if (density[x, y, z] > iso) idx |= 1;
        if (density[x + 1, y, z] > iso) idx |= 2;
        if (density[x + 1, y + 1, z] > iso) idx |= 4;
        if (density[x, y + 1, z] > iso) idx |= 8;
        if (density[x, y, z + 1] > iso) idx |= 16;
        if (density[x + 1, y, z + 1] > iso) idx |= 32;
        if (density[x + 1, y + 1, z + 1] > iso) idx |= 64;
        if (density[x, y + 1, z + 1] > iso) idx |= 128;

        int mask = EdgeTable[idx];
        if (mask == 0) return;

        // Aktív élek csúcsai lineáris interpolációval (az él alsó végpontjától felfelé).
        for (int e = 0; e < 12; e++)
        {
            if ((mask & (1 << e)) == 0) continue;

            Vector3Int bse = EdgeBase[e];
            int ax = EdgeAxis[e];
            int px = x + bse.x, py = y + bse.y, pz = z + bse.z;
            int qx = px + (ax == 0 ? 1 : 0), qy = py + (ax == 1 ? 1 : 0), qz = pz + (ax == 2 ? 1 : 0);

            float da = density[px, py, pz];
            float db = density[qx, qy, qz];
            float t = Mathf.Clamp01((iso - da) / (db - da));

            Vector3 pa = SamplePos(px, py, pz);
            Vector3 pb = SamplePos(qx, qy, qz);
            edgePos[e] = Vector3.Lerp(pa, pb, t);
            edgeT[e] = t;
            edgeGrid[e * 3] = px;
            edgeGrid[e * 3 + 1] = py;
            edgeGrid[e * 3 + 2] = pz;
        }

        int[] tri = TriTable[idx];
        for (int i = 0; i < tri.Length; i += 3)
        {
            int e0 = tri[i], e1 = tri[i + 1], e2 = tri[i + 2];
            Vector3 geo = Vector3.Cross(edgePos[e1] - edgePos[e0], edgePos[e2] - edgePos[e0]);
            if (geo.sqrMagnitude < 1e-14f) continue; // elfajult háromszög

            // Dominant tengely a háromszög geometriai normálja alapján (0 = X, 1 = Y, 2 = Z).
            float ax_ = Mathf.Abs(geo.x), ay_ = Mathf.Abs(geo.y), az_ = Mathf.Abs(geo.z);
            int proj = (ax_ >= ay_ && ax_ >= az_) ? 0 : (ay_ >= az_ ? 1 : 2);

            // Winding ellenőrzés a sűrűség-gradiens alapján (hogy biztosan kifelé nézzen a lap).
            Vector3 refN = SampleOutwardNormal(e0) + SampleOutwardNormal(e1) + SampleOutwardNormal(e2);
            if (Vector3.Dot(geo, refN) < 0f)
            {
                int tmp = e1; e1 = e2; e2 = tmp;
                geo = -geo;
            }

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

    /// <summary>A buffereket a chunk Mesh-ébe és MeshCollider-ébe írja (2 submesh: külső fal + belső törés).</summary>
    private void ApplyToChunk(SurfaceChunk chunk)
    {
        if (vertices.Count == 0)
        {
            if (chunk.mesh != null) chunk.mesh.Clear();
            chunk.renderer.enabled = false;
            chunk.collider.sharedMesh = null;
            return;
        }

        if (chunk.mesh == null)
        {
            chunk.mesh = new Mesh { name = chunk.filter.gameObject.name + "_Mesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            chunk.mesh.MarkDynamic();
            chunk.filter.sharedMesh = chunk.mesh;
        }

        Mesh m = chunk.mesh;
        m.Clear();
        m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        SmoothInnerNormals();
        m.SetVertices(vertices);
        m.SetNormals(normals);
        m.SetTangents(tangents);
        m.SetUVs(0, uvs);
        m.SetColors(colors);
        m.subMeshCount = 1;
        m.SetTriangles(triangles, 0);

        chunk.renderer.enabled = true;

        // Újrabake kikényszerítése.
        chunk.collider.sharedMesh = null;
        chunk.collider.sharedMesh = m;
    }

    /// <summary>Egy él csúcsát adja vissza az adott vetítési tengelyhez (welding: azonos él + vetítés = azonos csúcs).</summary>
    private Vector3 SampleOutwardNormal(int e)
    {
        int px = edgeGrid[e * 3], py = edgeGrid[e * 3 + 1], pz = edgeGrid[e * 3 + 2];
        int axis = EdgeAxis[e];
        Vector3 g0 = Gradient(px, py, pz);
        Vector3 g1 = Gradient(px + (axis == 0 ? 1 : 0), py + (axis == 1 ? 1 : 0), pz + (axis == 2 ? 1 : 0));
        Vector3 n = -Vector3.Lerp(g0, g1, edgeT[e]);
        return n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up;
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
            case 0:
                uv = new Vector2(pos.z * worldScale.z, pos.y * worldScale.y);
                tAxis = Vector3.forward; bAxis = Vector3.up;
                break;
            case 1:
                uv = new Vector2(pos.x * worldScale.x, pos.z * worldScale.z);
                tAxis = Vector3.right; bAxis = Vector3.forward;
                break;
            default:
                uv = new Vector2(pos.x * worldScale.x, pos.y * worldScale.y);
                tAxis = Vector3.right; bAxis = Vector3.up;
                break;
        }
        uv *= uvTilesPerMeter;

        Vector3 tan = tAxis - n * Vector3.Dot(n, tAxis);
        tan = tan.sqrMagnitude > 1e-8f ? tan.normalized : Vector3.Cross(n, bAxis).normalized;
        float w = Vector3.Dot(Vector3.Cross(n, tan), bAxis) < 0f ? -1f : 1f;

        vertices.Add(pos);
        normals.Add(n);
        tangents.Add(new Vector4(tan.x, tan.y, tan.z, w));
        uvs.Add(uv);

        float dX = (boundsExtents.x - Mathf.Abs(pos.x - boundsCenter.x)) * worldScale.x;
        float dY = (boundsExtents.y - Mathf.Abs(pos.y - boundsCenter.y)) * worldScale.y;
        float dZ = (boundsExtents.z - Mathf.Abs(pos.z - boundsCenter.z)) * worldScale.z;
        float dMin = Mathf.Min(dX, Mathf.Min(dY, dZ));

        float edgeBand = Mathf.Max(cell.x * worldScale.x, Mathf.Max(cell.y * worldScale.y, cell.z * worldScale.z)) * 1.15f;
        int facesNear = (dX <= edgeBand ? 1 : 0) + (dY <= edgeBand ? 1 : 0) + (dZ <= edgeBand ? 1 : 0);

        float damage = facesNear >= 2 ? 0f : Mathf.InverseLerp(surfaceEpsilon * 0.1f, surfaceEpsilon * 1.5f, dMin);
        
        float core = 0f;
        if (damage > 0.05f)
        {
            for (int i = 0; i < impactCores.Count; i++)
            {
                Vector4 ic = impactCores[i];
                float r = ic.w;
                float dx = (pos.x - ic.x) * worldScale.x;
                float dy = (pos.y - ic.y) * worldScale.y;
                float dz = (pos.z - ic.z) * worldScale.z;
                float d2 = dx * dx + dy * dy + dz * dz;
                float r2 = r * r;
                if (d2 >= r2) continue;

                float c = 1f - d2 / Mathf.Max(0.00001f, r2);
                if (c > core) core = c;
            }
        }
        
        colors.Add(new Color(damage, core, 0f, 1f));
    }

    // ------------------------------------------------------------------ Törmelék (a sugárhoz skálázva)

    private void SpawnLayer(DebrisLayer layer, Vector3 point, Vector3 normal, float force, float radius)
    {
        float rel = Mathf.Clamp(radius / Mathf.Max(0.0001f, referenceRadius), 0.02f, 4f);
        float sizeScale = Mathf.Pow(rel, sizeScaleExponent);
        float countScale = Mathf.Pow(rel, countScaleExponent);

        int floor = layer.minCount > 0 ? 1 : 0;
        int min = Mathf.Max(floor, Mathf.RoundToInt(layer.minCount * countScale));
        int max = Mathf.Max(min, Mathf.RoundToInt(layer.maxCount * countScale));

        int count = Random.Range(min, max + 1);
        for (int i = 0; i < count; i++) SpawnPiece(layer, point, normal, force, radius, sizeScale);
    }

    private void SpawnPiece(DebrisLayer layer, Vector3 point, Vector3 normal, float force, float radius, float sizeScale)
    {
        Mesh chunk = chunkVariants[Random.Range(0, chunkVariants.Length)];
        GameObject piece = new GameObject("ConcreteDebris");
        if (maxDebrisCount > 0)
            {
                while (debrisQueue.Count >= maxDebrisCount)
                {
                    GameObject oldest = debrisQueue.Dequeue();
                    if (oldest != null) Destroy(oldest);
                }
                debrisQueue.Enqueue(piece);
            }
        int debrisLayer = LayerMask.NameToLayer("Debris");
        if (debrisLayer != -1) piece.layer = debrisLayer;
        piece.AddComponent<MeshFilter>().sharedMesh = chunk;
        MeshRenderer pieceRenderer = piece.AddComponent<MeshRenderer>();
            pieceRenderer.sharedMaterial = innerMaterial != null ? innerMaterial : sourceMaterial;
            pieceRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        float size = Mathf.Max(minPieceSize, Random.Range(layer.sizeMin, layer.sizeMax) * sizeScale);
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

        // A tömeg a térfogattal (méret^3) skálázódik, de nem megy egy minimum alá.
        float mass = Mathf.Max(minPieceMass, layer.mass * sizeScale * sizeScale * sizeScale);

        Rigidbody body = piece.AddComponent<Rigidbody>();
        body.mass = mass;
        body.maxAngularVelocity = 50f;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.linearDamping = 0.5f;   // lassítja a csúszást
        body.angularDamping = 2.5f;  // gyorsan lefékezi a tengely körüli pörgést

        float speed = force * layer.speedMultiplier * Random.Range(0.7f, 1.2f);
        Vector3 direction = (RandomConeDirection(normal, layer.spreadAngle) + Vector3.down * layer.downwardBias).normalized;
        body.AddForce(direction * speed * mass, ForceMode.Impulse);

        Vector3 tumbleAxis = Vector3.Cross(Vector3.up, normal).normalized;
        Vector3 torqueAxis = Vector3.Lerp(Random.onUnitSphere, tumbleAxis, layer.tumbleBias);
        body.AddTorque(torqueAxis * layer.torqueStrength, ForceMode.VelocityChange);

        piece.AddComponent<DebrisFreezer>();

        if (debrisLifetime > 0f) Destroy(piece, debrisLifetime);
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

        foreach (int[] quad in CubeQuads)
        {
            AddTriangle(corners[quad[0]], corners[quad[1]], corners[quad[2]]);
            AddTriangle(corners[quad[0]], corners[quad[2]], corners[quad[3]]);
        }

        Mesh m = new Mesh { name = "ConcreteChunk" };
        m.SetVertices(verts);
        m.SetUVs(0, uv);
        Color[] chunkColors = new Color[verts.Count];
        for (int i = 0; i < chunkColors.Length; i++) chunkColors[i] = new Color(1f, 0f, 0f, 1f);
        m.SetColors(chunkColors);
        m.SetTriangles(tris, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }
    
    public void SpawnDebrisAt(Vector3 point, Vector3 normal, float force, float radius)
    {
        if (chunkVariants == null || chunkVariants.Length == 0)
            return;

        SpawnLayer(slabs, point, normal, force, radius);
        SpawnLayer(crumbs, point, normal, force, radius);
        SpawnLayer(fastChips, point, normal, force, radius);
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
