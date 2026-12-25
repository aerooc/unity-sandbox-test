using UnityEngine;

/// <summary>Fejlesztői eszköz: bal klikkre sugarat lő, és becsapódást küld az IDestructible célpontnak.</summary>
public class DebugImpactor : MonoBehaviour
{
    [SerializeField] private float rayDistance = 50f;
    [SerializeField] private float impactForce = 10f;
    [SerializeField] private float impactRadius = 1f;
    [SerializeField] private LayerMask hitLayers = ~0;

    [Header("Kaliberek (1 / 2 / 3 ...)")]
    [SerializeField] private CaliberProfile[] calibers;
    [SerializeField] private int startCaliber = 1;

    private float nextFireTime;
    private int currentCaliber;
    private bool ownsCalibers;
    private Camera cam;

    private void Awake()
    {
        // Ha nem a kamerán van, a gyerekei közül keresi meg.
        cam = GetComponent<Camera>();
        if (cam == null) cam = GetComponentInChildren<Camera>();

        if (calibers == null || calibers.Length == 0) CreateDefaultCalibers();
        currentCaliber = Mathf.Clamp(startCaliber, 0, calibers.Length - 1);
    }

    private void OnDestroy()
    {
        if (!ownsCalibers) return;
        foreach (CaliberProfile c in calibers) Destroy(c);
    }

    // Csak akkor fut, ha az Inspectorban nincs kaliber megadva.
    private void CreateDefaultCalibers()
    {
        calibers = new[]
        {
            CreateDefaultCaliber("Kicsi / pisztoly", 0.5f),
            CreateDefaultCaliber("Közepes", 1f),
            CreateDefaultCaliber("Nagy", 2f)
        };
        ownsCalibers = true;
    }

    private static CaliberProfile CreateDefaultCaliber(string label, float radiusScale)
    {
        CaliberProfile c = ScriptableObject.CreateInstance<CaliberProfile>();
        c.label = label;
        c.radiusScale = radiusScale;
        return c;
    }

    private void Update()
    {
        HandleCaliberSwitch();

        if (!Input.GetMouseButton(0) || Cursor.lockState != CursorLockMode.Locked) return;
        if (Time.time < nextFireTime) return;

        CaliberProfile caliber = calibers[currentCaliber];
        if (caliber == null) return;
        nextFireTime = Time.time + (1f / Mathf.Max(0.1f, caliber.fireRate));

        // Sugár a kamera (képernyő) közepéből.
        Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        if (!Physics.Raycast(ray, out RaycastHit hit, rayDistance, hitLayers, QueryTriggerInteraction.Ignore)) return;

        ImpactData data = caliber.CreateImpact(hit.point, hit.normal, impactForce, impactRadius);

        Debug.DrawRay(hit.point, hit.normal, Color.red, 1f);
        Debug.Log($"Találat: {hit.collider.name} @ {hit.point} (r={data.radius:0.00})");

        IDestructible target = hit.collider.GetComponentInParent<IDestructible>();
        target?.ApplyImpact(data);

        // Por csak destruálható felületen (beton/szikla).
        if (target != null && ImpactDust_Concrete.Instance != null) ImpactDust_Concrete.Instance.Play(data);
    }

    private void HandleCaliberSwitch()
    {
        int count = Mathf.Min(calibers.Length, 9);
        for (int i = 0; i < count; i++)
        {
            if (!Input.GetKeyDown(KeyCode.Alpha1 + i) || calibers[i] == null) continue;

            currentCaliber = i;
            Debug.Log($"Kaliber: {calibers[i].label} (r={impactRadius * calibers[i].radiusScale:0.00})");
            return;
        }
    }
}