using UnityEngine;

/// <summary>Fejlesztői célkereszt a képernyő közepén, Canvas nélkül (OnGUI).</summary>
public class DebugCrosshair : MonoBehaviour
{
    [SerializeField] private float size = 6f;       // egy kar hossza a középponttól (px)
    [SerializeField] private float thickness = 2f;  // vonalvastagság (px)
    [SerializeField] private Color color = Color.white;

    private void OnGUI()
    {
        // Csak rajzoláskor és zárt kurzornál látszik.
        if (Event.current.type != EventType.Repaint) return;
        if (Cursor.lockState != CursorLockMode.Locked) return;

        float cx = Screen.width / 2f;
        float cy = Screen.height / 2f;
        Color previous = GUI.color;
        GUI.color = color;

        // Vízszintes és függőleges vonal, a középpontra igazítva.
        GUI.DrawTexture(new Rect(cx - size, cy - thickness / 2f, size * 2f, thickness), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(cx - thickness / 2f, cy - size, thickness, size * 2f), Texture2D.whiteTexture);

        GUI.color = previous;
    }
}
