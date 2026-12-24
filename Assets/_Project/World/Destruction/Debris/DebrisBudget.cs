using UnityEngine;

[CreateAssetMenu(menuName = "Destruction/Debris Budget")]
public class DebrisBudget : ScriptableObject
{
    public int maxDebrisCount = 350;

    private readonly DebrisQueue queue = new DebrisQueue();

    private void OnEnable()
    {
        queue.Clear();
    }

    public void Track(GameObject piece)
    {
        queue.Track(piece, maxDebrisCount);
    }
}
