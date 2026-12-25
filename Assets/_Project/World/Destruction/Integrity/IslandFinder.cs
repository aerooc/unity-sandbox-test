using System.Collections.Generic;

public readonly struct Island
{
    public readonly int label;
    public readonly int start;
    public readonly int count;

    public Island(int label, int start, int count)
    {
        this.label = label;
        this.start = start;
        this.count = count;
    }
}

public sealed class IslandFinder
{
    private int builtN, builtStep, coarseM, coarseLen;
    private byte[] coarseSolid;
    private int[] coarseLabel;
    private int[] queue;
    private int[] solidList;
    private int[] islandSamples;

    private readonly List<int> islandCount = new List<int>(64);
    private readonly List<int> islandCursor = new List<int>(64);
    private readonly List<Island> islands = new List<Island>(64);

    public IReadOnlyList<Island> Islands => islands;

    public int Sample(in Island island, int i) => islandSamples[island.start + i];

    public bool Belongs(in Island island, int x, int y, int z) => coarseLabel[CoarseIndex(x, y, z)] == island.label;

    public void Find(float[,,] density, int n, float iso, int coarseStep)
    {
        islands.Clear();
        EnsureBuffers(n, coarseStep);
        System.Array.Clear(coarseSolid, 0, coarseLen);
        System.Array.Clear(coarseLabel, 0, coarseLen);

        int solidCount = CollectSolid(density, n, iso);
        if (solidCount == 0) return;

        int lastLabel = LabelComponents();
        if (lastLabel <= 2) return;

        GroupDetached(n, solidCount, lastLabel);
    }

    private int CollectSolid(float[,,] density, int n, float iso)
    {
        int s = builtStep, m = coarseM;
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
        return solidCount;
    }

    private int LabelComponents()
    {
        int lastLabel = 1;
        for (int ci = 0; ci < coarseLen; ci++)
        {
            if (coarseSolid[ci] == 0 || coarseLabel[ci] != 0) continue;
            lastLabel++;
            coarseLabel[ci] = lastLabel;
            queue[0] = ci;
            Flood(lastLabel);
        }
        return lastLabel;
    }

    private void GroupDetached(int n, int solidCount, int lastLabel)
    {
        islandCount.Clear();
        for (int l = 0; l <= lastLabel; l++) islandCount.Add(0);

        for (int i = 0; i < solidCount; i++)
        {
            int lbl = coarseLabel[CoarseIndexOf(solidList[i], n)];
            if (lbl >= 2) islandCount[lbl]++;
        }

        int mainLabel = -1;
        int maxSize = -1;
        for (int l = 2; l <= lastLabel; l++)
        {
            if (islandCount[l] > maxSize)
            {
                maxSize = islandCount[l];
                mainLabel = l;
            }
        }

        islandCursor.Clear();
        int acc = 0;
        for (int l = 0; l <= lastLabel; l++)
        {
            islandCursor.Add(acc);
            if (l < 2 || l == mainLabel || islandCount[l] == 0) continue;
            islands.Add(new Island(l, acc, islandCount[l]));
            acc += islandCount[l];
        }

        for (int i = 0; i < solidCount; i++)
        {
            int idx = solidList[i];
            int lbl = coarseLabel[CoarseIndexOf(idx, n)];
            if (lbl < 2 || lbl == mainLabel) continue;
            islandSamples[islandCursor[lbl]++] = idx;
        }
    }

    private void Flood(int label)
    {
        int m = coarseM, mm = m * m;
        int head = 0, tail = 1;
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
        int s = builtStep;
        return x / s + coarseM * (y / s + coarseM * (z / s));
    }

    private void EnsureBuffers(int n, int coarseStep)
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
    }
}
