using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Strukturális integritás a ConcreteMarchingCubesDestructible közös sűrűségmezőjén.
///
/// 1) A talajhoz kötött (alsó rétegbeli) tömör mintapontokból 3D BFS-sel (6-szomszédság, opcionálisan coarse grid-en)
///    megjelöli az összes elérhető tömör pontot; ami kimarad, az a levegőben lógó sziget.
/// 2) A kellően nagy szigetet 2–4 (minFragments–maxFragments) szabálytalan darabra tördeli 3D Voronoi-val:
///    minden darab sűrűségmezeje = min(eredeti sűrűség, előjeles távolság a Voronoi-síkoktól), így a vágási lapok
///    tiszták, a darabokra pedig ugyanaz a Marching Cubes (flat shading, 2 submesh) fut, mint a főépítményen.
/// 3) A darabokból konvex MeshCollider + Rigidbody + DebrisFreezer objektum lesz, a sziget pontjai pedig kikerülnek
///    az eredeti mezőből (és a chunkok dirty-re jelölődnek).
///
/// A hívást a ConcreteMarchingCubesDestructible.LateUpdate() végzi, csak ha a mező tényleg módosult.
/// Az újrahasznosított bufferek miatt egy ellenőrzés nem allokál (kivéve a ténylegesen születő darabok Mesh-ét).
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(ConcreteMarchingCubesDestructible))]
public class StructuralIntegritySplitter : MonoBehaviour
{
    private const int MaxFragmentsHard = 8;

    private struct FragmentRecord
    {
        public GameObject go;
        public Mesh mesh;
    }

    // ------------------------------------------------------------------ Inspector

    [Header("Rögzítés / szigetkeresés")]
    //[Tooltip("Ezen mintapont-rétegek (y indexig, 1 = a legalsó tömör réteg) tömör pontjai a talajhoz kötöttek.")]
    //[SerializeField, Range(1, 8)] private int groundedLayers = 1;
    [Tooltip("Coarse grid lépés a BFS-hez: 1 = teljes felbontás, 2–4 = gyorsabb, de a 1-2 mintapontos réseket nem látja.")]
    [SerializeField, Range(1, 4)] private int coarseStep = 2;

    [Header("Szigetek kezelése (mintapont ~ cella)")]
    [Tooltip("Ennél kisebb szigetet egyben ejt le (nem tördeli Voronoi-val). Ennél nagyobbat széttör.")]
    [SerializeField] private int minCellsForIsland = 1200;
    [Tooltip("Ennél kisebb sziget (vagy darab) 'por': nyom nélkül eltűnik.")]
    [SerializeField] private int dustCells = 20;

    [Header("Voronoi-széttörés")]
    [SerializeField, Range(1, MaxFragmentsHard)] private int minFragments = 2;
    [SerializeField, Range(1, MaxFragmentsHard)] private int maxFragments = 4;
    [Tooltip("Darabszám = sziget mérete / ez az érték, minFragments–maxFragments közé vágva.")]
    [SerializeField] private int cellsPerFragment = 2500;
    [Tooltip("A törési lapok szabálytalansága méterben (0 = sík vágás).")]
    [SerializeField] private float fractureRoughness = 0.02f;
    [Tooltip("A törési zaj jellemző mérete méterben.")]
    [SerializeField] private float fractureNoiseScale = 0.3f;

    [Header("Fizika")]
    [SerializeField] private string debrisLayerName = "Debris";
    [Tooltip("Beton ~2400 kg/m3. A tömeg = darab térfogata * ez.")]
    [SerializeField] private float massPerCubicMeter = 2400f;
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

    // ------------------------------------------------------------------ Állapot

    private ConcreteMarchingCubesDestructible target;
    private float[,,] density;

    // szigetkereső bufferek (a felbontás/lépés változásáig újrahasznosítva)
    private int builtN, builtStep, coarseM, coarseLen;
    private byte[] coarseSolid;
    private int[] coarseLabel;       // 0 = üres/nem látogatott, 1 = talajhoz kötött, >= 2 = sziget azonosító
    private int[] queue;
    private int[] solidList;         // az összes tömör mintapont lapos indexe
    private int[] islandSamples;     // szigetenként csoportosított mintapontok
    private byte[] islandFrag;       // islandSamples párja: melyik Voronoi-darabhoz tartozik
    private float[] sub;             // egy darab al-rácsának sűrűsége (lapos)

    private readonly List<int> islandCount = new List<int>(64);
    private readonly List<int> islandStart = new List<int>(64);
    private readonly List<int> islandCursor = new List<int>(64);

    // Voronoi
    private readonly Vector3[] seeds = new Vector3[MaxFragmentsHard];
    private readonly int[] fragCount = new int[MaxFragmentsHard];
    private readonly Vector3Int[] fragMin = new Vector3Int[MaxFragmentsHard];
    private readonly Vector3Int[] fragMax = new Vector3Int[MaxFragmentsHard];
    private readonly Vector3[] planeN = new Vector3[MaxFragmentsHard];
    private readonly float[] planeC = new float[MaxFragmentsHard];
    private readonly float[] planeSign = new float[MaxFragmentsHard];

    // mini Marching Cubes (ugyanaz a logika, mint a ConcreteMarchingCubesDestructible-ben)
    private readonly List<Vector3> vertices = new List<Vector3>(1 << 13);
    private readonly List<Vector3> normals = new List<Vector3>(1 << 13);
    private readonly List<Vector4> tangents = new List<Vector4>(1 << 13);
    private readonly List<Vector2> uvs = new List<Vector2>(1 << 13);
    private readonly List<int> triangles = new List<int>(1 << 14);
    private readonly List<int> innerTriangles = new List<int>(1 << 13);
    private readonly Vector3[] edgePos = new Vector3[12];
    private readonly float[] edgeT = new float[12];
    private readonly int[] edgeGrid = new int[36];

    private int sx, sy, sz;              // az aktuális al-rács mérete
    private Vector3 subOrigin;           // az al-rács (0,0,0) pontjának lokális pozíciója
    private Vector3 cellLocal;
    private Vector3 worldScale;
    private Vector3 centroidLocal;
    private Vector3 boundsCenter, boundsExtents;
    private float surfaceEpsilon, uvTilesPerMeter;

    private readonly List<FragmentRecord> alive = new List<FragmentRecord>(32);
    private float sweepTimer;

    private void OnValidate()
    {
        if (maxFragments < minFragments) maxFragments = minFragments;
        cellsPerFragment = Mathf.Max(1, cellsPerFragment);
        dustCells = Mathf.Max(1, dustCells);
    }

    // A letört darabok Mesh-ei nem törlődnek maguktól a GameObject-tel: időnként összeszedjük a gazdátlanokat.
    private void Update()
    {
        if (alive.Count == 0) return;
        sweepTimer += Time.deltaTime;
        if (sweepTimer < 2f) return;
        sweepTimer = 0f;

        for (int i = alive.Count - 1; i >= 0; i--)
        {
            if (alive[i].go != null) continue;
            if (alive[i].mesh != null) Destroy(alive[i].mesh);
            alive.RemoveAt(i);
        }
    }

    // ------------------------------------------------------------------ Belépési pont

    /// <summary>Megkeresi a levegőben lógó szigeteket, szétveri és leejti őket. Csak módosult mező után hívd.</summary>
    public void CheckIntegrity()
    {
        if (target == null) target = GetComponent<ConcreteMarchingCubesDestructible>();
        density = target.Density;
        if (density == null) return;

        int n = target.GridSize;
        float iso = target.IsoLevel;
        EnsureBuffers(n);

        int s = coarseStep, m = coarseM;
        System.Array.Clear(coarseSolid, 0, coarseLen);
        System.Array.Clear(coarseLabel, 0, coarseLen);

    // 1) Tömör pontok gyűjtése (még nem jelölünk semmit fixen talajhoz kötöttnek).
        int solidCount = 0;
        for (int z = 1; z < n - 1; z++)
        {
            int cz = z / s;
            for (int y = 1; y < n - 1; y++)
            {
                int rowBase = (y / s + m * cz) * m;
                for (int x = 1; x < n - 1; x++)
                {
                    if (density[x, y, z] <= iso) continue;

                    solidList[solidCount++] = x + n * (y + n * z);
                    coarseSolid[rowBase + x / s] = 1;
                }
            }
        }
        if (solidCount == 0) return;

        // 2) Összes összefüggő komponens megkeresése (label >= 2).
        int nextLabel = 1;
        for (int ci = 0; ci < coarseLen; ci++)
        {
            if (coarseSolid[ci] == 0 || coarseLabel[ci] != 0) continue;
            nextLabel++;
            coarseLabel[ci] = nextLabel;
            queue[0] = ci;
            Flood(0, 1, nextLabel);
        }
        if (nextLabel <= 2) return; // csak egyetlen összefüggő tömb van

        // 3) Komponensenkénti méretszámolás és a főtömb (legnagyobb) kiválasztása.
        islandCount.Clear();
        for (int l = 0; l <= nextLabel; l++) islandCount.Add(0);

        for (int i = 0; i < solidCount; i++)
        {
            int lbl = coarseLabel[CoarseIndexOf(solidList[i], n)];
            if (lbl >= 2) islandCount[lbl]++;
        }

        int mainLabel = -1;
        int maxSize = -1;
        for (int l = 2; l <= nextLabel; l++)
        {
            if (islandCount[l] > maxSize)
            {
                maxSize = islandCount[l];
                mainLabel = l;
            }
        }

        islandStart.Clear();
        islandCursor.Clear();
        int acc = 0;
        for (int l = 0; l <= nextLabel; l++)
        {
            islandStart.Add(acc);
            islandCursor.Add(acc);
            if (l >= 2 && l != mainLabel) acc += islandCount[l];
        }

        for (int i = 0; i < solidCount; i++)
        {
            int idx = solidList[i];
            int lbl = coarseLabel[CoarseIndexOf(idx, n)];
            if (lbl < 2 || lbl == mainLabel) continue;
            islandSamples[islandCursor[lbl]++] = idx;
        }

        // 4) Szigetek feldolgozása (a főtömb kivételével minden leválik).
        CacheTargetData();
        for (int label = 2; label <= nextLabel; label++)
        {
            if (label == mainLabel) continue;
            int count = islandCount[label];
            if (count == 0) continue;
            int start = islandStart[label];

            if (count >= dustCells) SplitIsland(label, start, count, n, iso);
            RemoveIsland(start, count, n, iso);
        }
    }

    // ------------------------------------------------------------------ BFS

    private void Flood(int head, int tail, int label)
    {
        int m = coarseM, mm = m * m;
        while (head < tail)
        {
            int ci = queue[head++];
            int cx = ci % m, t = ci / m, cy = t % m, cz = t / m;

            if (cx > 0) tail = Visit(ci - 1, label, tail);
            if (cx < m - 1) tail = Visit(ci + 1, label, tail);
            if (cy > 0) tail = Visit(ci - m, label, tail);
            if (cy < m - 1) tail = Visit(ci + m, label, tail);
            if (cz > 0) tail = Visit(ci - mm, label, tail);
            if (cz < m - 1) tail = Visit(ci + mm, label, tail);
        }
    }

    private int Visit(int ni, int label, int tail)
    {
        if (coarseSolid[ni] == 0 || coarseLabel[ni] != 0) return tail;
        coarseLabel[ni] = label;
        queue[tail++] = ni;
        return tail;
    }

    private int CoarseIndexOf(int idx, int n)
    {
        int x = idx % n, t = idx / n, y = t % n, z = t / n;
        return CoarseIndex(x, y, z);
    }

    private int CoarseIndex(int x, int y, int z)
    {
        int s = coarseStep;
        return x / s + coarseM * (y / s + coarseM * (z / s));
    }

    private void EnsureBuffers(int n)
    {
        if (n == builtN && coarseStep == builtStep && coarseSolid != null) return;

        builtN = n;
        builtStep = coarseStep;
        coarseM = (n + coarseStep - 1) / coarseStep;
        coarseLen = coarseM * coarseM * coarseM;
        int full = n * n * n;

        coarseSolid = new byte[coarseLen];
        coarseLabel = new int[coarseLen];
        queue = new int[coarseLen];
        solidList = new int[full];
        islandSamples = new int[full];
        islandFrag = new byte[full];
    }

    private void CacheTargetData()
    {
        cellLocal = target.CellSize;
        worldScale = target.WorldScale;
        boundsCenter = target.BoundsCenter;
        boundsExtents = target.BoundsExtents;
        surfaceEpsilon = target.SurfaceEpsilon;
        uvTilesPerMeter = target.UvTilesPerMeter;
    }

    // ------------------------------------------------------------------ Eltávolítás az eredeti mezőből

    private void RemoveIsland(int start, int count, int n, float iso)
    {
        float v = iso - 1f;
        for (int i = 0; i < count; i++)
        {
            int idx = islandSamples[start + i];
            int x = idx % n, t = idx / n, y = t % n, z = t / n;
            density[x, y, z] = v;
            target.InvalidateSample(x, y, z);
        }
    }

    // ------------------------------------------------------------------ Voronoi-széttörés

    private static Vector3 GridMeters(int idx, int n, Vector3 mCell)
    {
        int x = idx % n, t = idx / n, y = t % n, z = t / n;
        return new Vector3(x * mCell.x, y * mCell.y, z * mCell.z);
    }

    private void SplitIsland(int label, int start, int count, int n, float iso)
    {
        Vector3 mCell = Vector3.Scale(cellLocal, worldScale); // egy cella mérete méterben

        // Darabszám a mérettől függően.
        int k = 1;
        if (count >= minCellsForIsland)
        {
            int kMin = Mathf.Min(minFragments, maxFragments);
            k = Mathf.Clamp(Mathf.RoundToInt(count / (float)cellsPerFragment), kMin, maxFragments);
        }

        // Seed pontok: az elsőt véletlenül, a többit "best-candidate" módszerrel (egyenletesebb darabméret).
        seeds[0] = GridMeters(islandSamples[start + Random.Range(0, count)], n, mCell);
        for (int i = 1; i < k; i++)
        {
            float bestDist = -1f;
            Vector3 best = seeds[0];
            for (int c = 0; c < 8; c++)
            {
                Vector3 cand = GridMeters(islandSamples[start + Random.Range(0, count)], n, mCell);
                float dmin = float.MaxValue;
                for (int j = 0; j < i; j++) dmin = Mathf.Min(dmin, (cand - seeds[j]).sqrMagnitude);
                if (dmin > bestDist) { bestDist = dmin; best = cand; }
            }
            seeds[i] = best;
        }

        Vector3 islandCenter = Vector3.zero;
        for (int i = 0; i < k; i++) islandCenter += seeds[i];
        islandCenter /= k;

        // Minden mintapont a legközelebbi seedhez (Euklideszi távolság).
        for (int i = 0; i < k; i++)
        {
            fragCount[i] = 0;
            fragMin[i] = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
            fragMax[i] = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
        }

        for (int j = 0; j < count; j++)
        {
            int idx = islandSamples[start + j];
            int x = idx % n, t = idx / n, y = t % n, z = t / n;
            Vector3 p = new Vector3(x * mCell.x, y * mCell.y, z * mCell.z);

            int bestF = 0;
            float bd = float.MaxValue;
            for (int f = 0; f < k; f++)
            {
                float dd = (p - seeds[f]).sqrMagnitude;
                if (dd < bd) { bd = dd; bestF = f; }
            }

            islandFrag[start + j] = (byte)bestF;
            fragCount[bestF]++;

            Vector3Int mn = fragMin[bestF], mx = fragMax[bestF];
            if (x < mn.x) mn.x = x; if (y < mn.y) mn.y = y; if (z < mn.z) mn.z = z;
            if (x > mx.x) mx.x = x; if (y > mx.y) mx.y = y; if (z > mx.z) mx.z = z;
            fragMin[bestF] = mn;
            fragMax[bestF] = mx;
        }

        Vector3 noiseOffset = new Vector3(Random.Range(100f, 900f), Random.Range(100f, 900f), Random.Range(100f, 900f));
        for (int f = 0; f < k; f++)
        {
            if (fragCount[f] < dustCells) continue; // apró darab: por
            BuildFragment(label, f, k, n, iso, mCell, islandCenter, noiseOffset);
        }
    }

    private static float Noise3(Vector3 p)
    {
        return (Mathf.PerlinNoise(p.x, p.y) + Mathf.PerlinNoise(p.y, p.z) + Mathf.PerlinNoise(p.z, p.x)) / 3f;
    }

    /// <summary>Egy Voronoi-darab al-rácsának feltöltése (min(eredeti, síktávolságok)), majd Marching Cubes + objektum.</summary>
    private void BuildFragment(int label, int frag, int k, int n, float iso, Vector3 mCell, Vector3 islandCenter, Vector3 noiseOffset)
    {
        // A darab Voronoi-síkjai: dist(p) = c - dot(p, normal), pozitív a darab oldalán.
        int pc = 0;
        Vector3 sf = seeds[frag];
        for (int j = 0; j < k; j++)
        {
            if (j == frag) continue;
            Vector3 diff = seeds[j] - sf;
            float len = diff.magnitude;
            if (len < 1e-5f) continue;
            planeN[pc] = diff / len;
            planeC[pc] = (seeds[j].sqrMagnitude - sf.sqrMagnitude) / (2f * len);
            planeSign[pc] = j > frag ? 1f : -1f; // a két szomszédos darab ellentétes előjellel kapja ugyanazt a zajt
            pc++;
        }

        // Al-rács: a darab befoglalója + 2 mintapont (a szélső réteg biztosan levegő).
        Vector3Int mn = fragMin[frag], mx = fragMax[frag];
        int ex0 = Mathf.Max(0, mn.x - 2), ey0 = Mathf.Max(0, mn.y - 2), ez0 = Mathf.Max(0, mn.z - 2);
        int ex1 = Mathf.Min(n - 1, mx.x + 2), ey1 = Mathf.Min(n - 1, mx.y + 2), ez1 = Mathf.Min(n - 1, mx.z + 2);
        sx = ex1 - ex0 + 1; sy = ey1 - ey0 + 1; sz = ez1 - ez0 + 1;

        int need = sx * sy * sz;
        if (sub == null || sub.Length < need) sub = new float[need];

        float airValue = iso - Mathf.Min(mCell.x, Mathf.Min(mCell.y, mCell.z));
        float rough = Mathf.Max(0f, fractureRoughness);
        float gate = rough * 2f; // csak a síkok közelében zajosítunk; ott kívül az előjel úgysem változhat
        float noiseInv = 1f / Mathf.Max(0.02f, fractureNoiseScale);

        long sumX = 0, sumY = 0, sumZ = 0;
        int solid = 0, li = 0;

        for (int lz = 0; lz < sz; lz++)
        for (int ly = 0; ly < sy; ly++)
        for (int lx = 0; lx < sx; lx++)
        {
            int gx = ex0 + lx, gy = ey0 + ly, gz = ez0 + lz;
            float o = density[gx, gy, gz];
            float f = o;

            if (o > iso)
            {
                if (coarseLabel[CoarseIndex(gx, gy, gz)] != label)
                {
                    f = airValue; // másik sziget / talajhoz kötött tömör pont: ennek a darabnak levegő
                }
                else
                {
                    Vector3 p = new Vector3(gx * mCell.x, gy * mCell.y, gz * mCell.z);
                    for (int q = 0; q < pc; q++)
                    {
                        float dist = planeC[q] - Vector3.Dot(p, planeN[q]);
                        if (rough > 0f && Mathf.Abs(dist) < gate)
                            dist += planeSign[q] * rough * 2f * (Noise3(p * noiseInv + noiseOffset) - 0.5f);
                        if (dist < f) f = dist;
                    }

                    if (f > iso)
                    {
                        solid++;
                        sumX += gx; sumY += gy; sumZ += gz;
                    }
                }
            }

            sub[li++] = f;
        }

        if (solid == 0) return;

        // Középpont (a mesh és a GameObject pivotja).
        Vector3 origin0 = target.SamplePosition(0, 0, 0);
        Vector3 cmIdx = new Vector3((float)sumX / solid, (float)sumY / solid, (float)sumZ / solid);
        centroidLocal = origin0 + Vector3.Scale(cmIdx, cellLocal);
        Vector3 cmMeters = Vector3.Scale(cmIdx, mCell);
        subOrigin = origin0 + Vector3.Scale(new Vector3(ex0, ey0, ez0), cellLocal);

        // Marching Cubes az al-rácson.
        vertices.Clear();
        normals.Clear();
        tangents.Clear();
        uvs.Clear();
        triangles.Clear();
        innerTriangles.Clear();

        for (int z = 0; z < sz - 1; z++)
        for (int y = 0; y < sy - 1; y++)
        for (int x = 0; x < sx - 1; x++)
            PolygonizeSubCell(x, y, z, iso);

        if (vertices.Count == 0) return;

        float volume = solid * mCell.x * mCell.y * mCell.z;
        SpawnFragment(volume, cmMeters - islandCenter);
    }

    // ------------------------------------------------------------------ Mini Marching Cubes (al-rács)

    private float S(int x, int y, int z) => sub[x + sx * (y + sy * z)];

    private Vector3 SubPos(int x, int y, int z)
    {
        return subOrigin + new Vector3(x * cellLocal.x, y * cellLocal.y, z * cellLocal.z);
    }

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

    private void PolygonizeSubCell(int x, int y, int z, float iso)
    {
        int idx = 0;
        if (S(x, y, z) > iso) idx |= 1;
        if (S(x + 1, y, z) > iso) idx |= 2;
        if (S(x + 1, y + 1, z) > iso) idx |= 4;
        if (S(x, y + 1, z) > iso) idx |= 8;
        if (S(x, y, z + 1) > iso) idx |= 16;
        if (S(x + 1, y, z + 1) > iso) idx |= 32;
        if (S(x + 1, y + 1, z + 1) > iso) idx |= 64;
        if (S(x, y + 1, z + 1) > iso) idx |= 128;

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
            float t = Mathf.Clamp01((iso - da) / (db - da));

            edgePos[e] = Vector3.Lerp(SubPos(px, py, pz), SubPos(qx, qy, qz), t);
            edgeT[e] = t;
            edgeGrid[e * 3] = px;
            edgeGrid[e * 3 + 1] = py;
            edgeGrid[e * 3 + 2] = pz;
        }

        int[] tri = ConcreteMarchingCubesDestructible.TriTable[idx];
        for (int i = 0; i < tri.Length; i += 3)
        {
            int e0 = tri[i], e1 = tri[i + 1], e2 = tri[i + 2];
            Vector3 geo = Vector3.Cross(edgePos[e1] - edgePos[e0], edgePos[e2] - edgePos[e0]);
            if (geo.sqrMagnitude < 1e-14f) continue; // elfajult háromszög

            float ax_ = Mathf.Abs(geo.x), ay_ = Mathf.Abs(geo.y), az_ = Mathf.Abs(geo.z);
            int proj = (ax_ >= ay_ && ax_ >= az_) ? 0 : (ay_ >= az_ ? 1 : 2);

            // Winding ellenőrzés a sűrűség-gradiens alapján (a lap kifelé nézzen).
            Vector3 refN = SampleOutwardNormal(e0) + SampleOutwardNormal(e1) + SampleOutwardNormal(e2);
            if (Vector3.Dot(geo, refN) < 0f)
            {
                int tmp = e1; e1 = e2; e2 = tmp;
                geo = -geo;
            }

            Vector3 flatNormal = geo.normalized;
            AddFlatVertex(e0, proj, flatNormal);
            AddFlatVertex(e1, proj, flatNormal);
            AddFlatVertex(e2, proj, flatNormal);

            // Külső fal (submesh 0): az eredeti doboz lapjához közeli háromszögek; minden más belső törés (submesh 1).
            Vector3 triCenter = (edgePos[e0] + edgePos[e1] + edgePos[e2]) / 3f;
            float distToSurface = Mathf.Min(
                (boundsExtents.x - Mathf.Abs(triCenter.x - boundsCenter.x)) * worldScale.x,
                Mathf.Min(
                    (boundsExtents.y - Mathf.Abs(triCenter.y - boundsCenter.y)) * worldScale.y,
                    (boundsExtents.z - Mathf.Abs(triCenter.z - boundsCenter.z)) * worldScale.z));

            List<int> targetTris = distToSurface <= surfaceEpsilon ? triangles : innerTriangles;
            int baseIdx = vertices.Count - 3;
            targetTris.Add(baseIdx);
            targetTris.Add(baseIdx + 1);
            targetTris.Add(baseIdx + 2);
        }
    }

    private void AddFlatVertex(int e, int proj, Vector3 n)
    {
        Vector3 pos = edgePos[e];

        // Az UV a szülő lokális terében számolódik, így a textúra folytonos a főépítménnyel.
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

        vertices.Add(pos - centroidLocal); // a mesh a darab közepéhez képest él
        normals.Add(n);
        tangents.Add(new Vector4(tan.x, tan.y, tan.z, w));
        uvs.Add(uv);
    }

    // ------------------------------------------------------------------ Objektum + fizika

    private void SpawnFragment(float volume, Vector3 outwardMeters)
    {
        Mesh mesh = new Mesh { name = "ConcreteFragmentMesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetTangents(tangents);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(triangles, 0);
        mesh.SetTriangles(innerTriangles, 1);
        mesh.RecalculateBounds();

        Transform parent = target.transform;
        GameObject go = new GameObject("ConcreteFragment");
        int layer = LayerMask.NameToLayer(debrisLayerName);
        if (layer != -1) go.layer = layer;

        Transform t = go.transform;
        t.SetPositionAndRotation(parent.TransformPoint(centroidLocal), parent.rotation);
        t.localScale = parent.lossyScale;

        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterials = new[] { target.SourceMaterial, target.InnerMaterial };

        MeshCollider col = go.AddComponent<MeshCollider>();
        col.sharedMesh = mesh;
        col.convex = true; // a Unity a konvex burkot automatikusan egyszerűsíti (max. 255 lap)

        Rigidbody body = go.AddComponent<Rigidbody>();
        body.mass = Mathf.Clamp(volume * massPerCubicMeter, minMass, maxMass);
        body.linearDamping = 0.3f;
        body.angularDamping = 1.5f;
        body.collisionDetectionMode = CollisionDetectionMode.Continuous;

        // Kezdeti lökés: a sziget közepétől kifelé + lefelé.
        Vector3 outward = outwardMeters.sqrMagnitude > 1e-8f ? parent.rotation * outwardMeters.normalized : Vector3.zero;
        Vector3 dir = (outward * (1f - downwardBias) + Vector3.down * downwardBias + Random.insideUnitSphere * 0.15f).normalized;
        body.AddForce(dir * pushSpeed * Random.Range(0.7f, 1.3f), ForceMode.VelocityChange);
        body.AddTorque(Random.onUnitSphere * spinSpeed, ForceMode.VelocityChange);

        go.AddComponent<DebrisFreezer>();

        float approxSize = Mathf.Max(mesh.bounds.size.x * worldScale.x,
                             Mathf.Max(mesh.bounds.size.y * worldScale.y,
                                       mesh.bounds.size.z * worldScale.z));

        go.AddComponent<DestructibleFragment>().Init(
    sub, sx, sy, sz,
    subOrigin, cellLocal, worldScale, centroidLocal,
    boundsCenter, boundsExtents, target.IsoLevel, surfaceEpsilon, uvTilesPerMeter,
    target.SourceMaterial, target.InnerMaterial,
    Mathf.RoundToInt(volume / (cellLocal.x * worldScale.x * cellLocal.y * worldScale.y * cellLocal.z * worldScale.z)),target);

        if (fragmentLifetime > 0f) Destroy(go, fragmentLifetime);
        alive.Add(new FragmentRecord { go = go, mesh = mesh });
    }
}
