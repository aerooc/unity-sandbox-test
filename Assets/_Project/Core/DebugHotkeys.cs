using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Fejlesztői gyorsgombok: jelenet-újraindítás és időlassítás kapcsoló.</summary>
public class DebugHotkeys : MonoBehaviour
{
    [Header("Gombok")]
    [SerializeField] private KeyCode restartKey = KeyCode.R;
    [SerializeField] private KeyCode slowMotionKey = KeyCode.T;

    [Header("Időlassítás")]
    [SerializeField, Range(0.01f, 1f)] private float slowTimeScale = 0.2f;

    private float baseFixedDeltaTime;
    private bool isSlowed;

    private void Awake()
    {
        // Az eredeti fizikai lépésköz, amihez a skálázást viszonyítjuk.
        baseFixedDeltaTime = Time.fixedDeltaTime;
    }

    private void Update()
    {
        if (Input.GetKeyDown(restartKey)) Restart();
        else if (Input.GetKeyDown(slowMotionKey)) ApplyTimeScale(!isSlowed);
    }

    private void Restart()
    {
        // Időt visszaállítjuk, hogy az új jelenet ne induljon lassítva.
        ApplyTimeScale(false);
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    private void ApplyTimeScale(bool slowed)
    {
        isSlowed = slowed;
        Time.timeScale = slowed ? slowTimeScale : 1f;
        // A fizika lépésköze arányosan követi az időt, így marad sima.
        Time.fixedDeltaTime = baseFixedDeltaTime * Time.timeScale;
    }
}
