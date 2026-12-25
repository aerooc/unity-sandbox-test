using UnityEngine;

public struct FracturePiece
{
    public float[] density;
    public int sizeX;
    public int sizeY;
    public int sizeZ;
    public Vector3Int gridMin;
    public Vector3 gridCentroid;
    public int solidCells;
}

public sealed class VoronoiFracture
{
    public const int MaxFragments = 8;

    private readonly Vector3[] seeds = new Vector3[MaxFragments];
    private readonly int[] fragCount = new int[MaxFragments];
    private readonly Vector3Int[] fragMin = new Vector3Int[MaxFragments];
    private readonly Vector3Int[] fragMax = new Vector3Int[MaxFragments];
    private readonly Vector3[] planeN = new Vector3[MaxFragments];
    private readonly float[] planeC = new float[MaxFragments];
    private readonly float[] planeSign = new float[MaxFragments];

    private float[] sub;
    private IslandFinder finder;
    private DestructibleMaterialProfile profile;
    private Island island;
    private int n;
    private Vector3 mCell;
    private Vector3 noiseOffset;

    public int PieceCount { get; private set; }

    public Vector3 Center { get; private set; }

    public void Prepare(IslandFinder islandFinder, in Island target, int gridSize, Vector3 cellMeters, DestructibleMaterialProfile materialProfile)
    {
        finder = islandFinder;
        island = target;
        n = gridSize;
        mCell = cellMeters;
        profile = materialProfile;
        PieceCount = ChoosePieceCount();

        PlaceSeeds();
        AssignSamples();
        noiseOffset = new Vector3(Random.Range(100f, 900f), Random.Range(100f, 900f), Random.Range(100f, 900f));
    }

    public bool TryBuildPiece(int frag, float[,,] density, float iso, out FracturePiece piece)
    {
        piece = default;
        if (fragCount[frag] < profile.dustCells) return false;

        int planeCount = BuildPlanes(frag);

        Vector3Int mn = fragMin[frag], mx = fragMax[frag];
        int ex0 = Mathf.Max(0, mn.x - 2), ey0 = Mathf.Max(0, mn.y - 2), ez0 = Mathf.Max(0, mn.z - 2);
        int ex1 = Mathf.Min(n - 1, mx.x + 2), ey1 = Mathf.Min(n - 1, mx.y + 2), ez1 = Mathf.Min(n - 1, mx.z + 2);
        int sx = ex1 - ex0 + 1, sy = ey1 - ey0 + 1, sz = ez1 - ez0 + 1;

        int need = sx * sy * sz;
        if (sub == null || sub.Length < need) sub = new float[need];

        float airValue = iso - Mathf.Min(mCell.x, Mathf.Min(mCell.y, mCell.z));
        float rough = Mathf.Max(0f, profile.fractureRoughness);
        float gate = rough * 2f;
        float noiseInv = 1f / Mathf.Max(0.02f, profile.fractureNoiseScale);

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
                if (!finder.Belongs(island, gx, gy, gz))
                {
                    f = airValue;
                }
                else
                {
                    Vector3 p = new Vector3(gx * mCell.x, gy * mCell.y, gz * mCell.z);
                    for (int q = 0; q < planeCount; q++)
                    {
                        float dist = planeC[q] - Vector3.Dot(p, planeN[q]);
                        if (rough > 0f && Mathf.Abs(dist) < gate)
                            dist += planeSign[q] * rough * 2f * (MarchingCubesMesher.Noise3(p * noiseInv + noiseOffset) - 0.5f);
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

        if (solid == 0) return false;

        piece = new FracturePiece
        {
            density = sub,
            sizeX = sx,
            sizeY = sy,
            sizeZ = sz,
            gridMin = new Vector3Int(ex0, ey0, ez0),
            gridCentroid = new Vector3((float)sumX / solid, (float)sumY / solid, (float)sumZ / solid),
            solidCells = solid
        };
        return true;
    }

    private int ChoosePieceCount()
    {
        if (island.count < profile.minCellsForIsland) return 1;

        int max = Mathf.Clamp(profile.maxFragments, 1, MaxFragments);
        int min = Mathf.Clamp(profile.minFragments, 1, max);
        return Mathf.Clamp(Mathf.RoundToInt(island.count / (float)Mathf.Max(1, profile.cellsPerFragment)), min, max);
    }

    private Vector3 RandomSample()
    {
        int idx = finder.Sample(island, Random.Range(0, island.count));
        int x = idx % n, t = idx / n, y = t % n, z = t / n;
        return new Vector3(x * mCell.x, y * mCell.y, z * mCell.z);
    }

    private void PlaceSeeds()
    {
        seeds[0] = RandomSample();
        for (int i = 1; i < PieceCount; i++)
        {
            float bestDist = -1f;
            Vector3 best = seeds[0];
            for (int c = 0; c < 8; c++)
            {
                Vector3 cand = RandomSample();
                float dmin = float.MaxValue;
                for (int j = 0; j < i; j++) dmin = Mathf.Min(dmin, (cand - seeds[j]).sqrMagnitude);
                if (dmin > bestDist) { bestDist = dmin; best = cand; }
            }
            seeds[i] = best;
        }

        Vector3 sum = Vector3.zero;
        for (int i = 0; i < PieceCount; i++) sum += seeds[i];
        Center = sum / PieceCount;
    }

    private void AssignSamples()
    {
        for (int i = 0; i < PieceCount; i++)
        {
            fragCount[i] = 0;
            fragMin[i] = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
            fragMax[i] = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
        }

        for (int j = 0; j < island.count; j++)
        {
            int idx = finder.Sample(island, j);
            int x = idx % n, t = idx / n, y = t % n, z = t / n;
            Vector3 p = new Vector3(x * mCell.x, y * mCell.y, z * mCell.z);

            int bestF = 0;
            float bd = float.MaxValue;
            for (int f = 0; f < PieceCount; f++)
            {
                float dd = (p - seeds[f]).sqrMagnitude;
                if (dd < bd) { bd = dd; bestF = f; }
            }

            fragCount[bestF]++;

            Vector3Int mn = fragMin[bestF], mx = fragMax[bestF];
            fragMin[bestF] = new Vector3Int(Mathf.Min(mn.x, x), Mathf.Min(mn.y, y), Mathf.Min(mn.z, z));
            fragMax[bestF] = new Vector3Int(Mathf.Max(mx.x, x), Mathf.Max(mx.y, y), Mathf.Max(mx.z, z));
        }
    }

    private int BuildPlanes(int frag)
    {
        int count = 0;
        Vector3 sf = seeds[frag];
        for (int j = 0; j < PieceCount; j++)
        {
            if (j == frag) continue;
            Vector3 diff = seeds[j] - sf;
            float len = diff.magnitude;
            if (len < 1e-5f) continue;
            planeN[count] = diff / len;
            planeC[count] = (seeds[j].sqrMagnitude - sf.sqrMagnitude) / (2f * len);
            planeSign[count] = j > frag ? 1f : -1f;
            count++;
        }
        return count;
    }
}
