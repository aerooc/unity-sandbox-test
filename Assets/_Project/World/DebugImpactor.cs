using UnityEngine;

/// <summary>Fejlesztői eszköz: bal klikkre sugarat lő, és becsapódást küld az IDestructible célpontnak.</summary>
public class DebugImpactor : MonoBehaviour
{
    [SerializeField] private float rayDistance = 50f;
    [SerializeField] private float impactForce = 10f;
    [SerializeField] private float impactRadius = 1f;
    [SerializeField] private LayerMask hitLayers = ~0;

    [Header("Folyamatos lövés")]
    [SerializeField, Tooltip("Hány lövés másodpercenként nyomva tartva.")]
    private float fireRate = 8f;
    private float nextFireTime;

    private Camera cam;

    private void Awake()
    {
        // Ha nem a kamerán van, a gyerekei közül keresi meg.
        cam = GetComponent<Camera>();
        if (cam == null) cam = GetComponentInChildren<Camera>();
    }

    private void Update()
    {
        if (!Input.GetMouseButton(0) || Cursor.lockState != CursorLockMode.Locked) return;
        if (Time.time < nextFireTime) return;
        nextFireTime = Time.time + (1f / Mathf.Max(0.1f, fireRate));

        // Sugár a kamera (képernyő) közepéből.
        Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        if (!Physics.Raycast(ray, out RaycastHit hit, rayDistance, hitLayers, QueryTriggerInteraction.Ignore)) return;

        Debug.DrawRay(hit.point, hit.normal, Color.red, 1f);
        Debug.Log($"Találat: {hit.collider.name} @ {hit.point}");

        IDestructible target = hit.collider.GetComponentInParent<IDestructible>();
        target?.ApplyImpact(hit.point, hit.normal, impactForce, impactRadius);
    }
}
