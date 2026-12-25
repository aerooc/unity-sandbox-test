using System.Collections.Generic;
using UnityEngine;

public sealed class DebrisQueue
{
    private readonly Queue<GameObject> pieces = new Queue<GameObject>();

    public void Track(GameObject piece, int limit)
    {
        if (limit <= 0) return;

        while (pieces.Count >= limit)
        {
            GameObject oldest = pieces.Dequeue();
            if (oldest != null) Object.Destroy(oldest);
        }
        pieces.Enqueue(piece);
    }

    public void Clear()
    {
        pieces.Clear();
    }
}
