using UnityEngine;

/// <summary>Törmelék pora: vékony csík repülés közben, és apró porfelverődés földet éréskor.</summary>
public class DebrisDustTrail : MonoBehaviour
{
    private const float MinSpeed = 0.6f;         // ez alatt nem húz csíkot
    private const float Duration = 1.2f;         // csík legfeljebb ennyi ideig
    private const int MaxPerFrame = 6;
    private const float MinLandingSpeed = 1f;    // ennél lassabb koppanás nem porol
    private const float LandingCooldown = 0.25f;
    private const int MaxLandings = 2;           // darabonként (első érkezés + egy pattanás)

    private Rigidbody body;
    private Vector3 lastPosition;
    private float size, age, travelled, nextLandingTime;
    private int landings;
    private bool trailing;

    private void Start()
    {
        body = GetComponent<Rigidbody>();
        Renderer pieceRenderer = GetComponent<Renderer>();
        ImpactDust_Concrete dust = ImpactDust_Concrete.Instance;

        if (body == null || pieceRenderer == null || dust == null)
        {
            Destroy(this);
            return;
        }

        Vector3 extent = pieceRenderer.bounds.size;
        size = Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z));

        // csíkból egyszerre csak korlátozott számú lehet, a földet érés pora ettől független
        trailing = dust.TryReserveTrail(size);
        lastPosition = body.worldCenterOfMass;
    }

    private void Update()
    {
        if (!trailing) { enabled = false; return; }  // az ütközés-események így is megérkeznek

        ImpactDust_Concrete dust = ImpactDust_Concrete.Instance;
        age += Time.deltaTime;

        if (dust == null || age > Duration || (age > 0.15f && body.linearVelocity.sqrMagnitude < MinSpeed * MinSpeed))
        {
            StopTrail();
            return;
        }

        Vector3 position = body.worldCenterOfMass;
        float spacing = dust.TrailSpacing(size);
        float fade = 1f - age / Duration;

        // egyenletes távközönként, hogy gyors darabnál se szakadozzon a csík
        travelled += Vector3.Distance(lastPosition, position);
        int count = Mathf.Min(MaxPerFrame, Mathf.FloorToInt(travelled / spacing));
        for (int i = 0; i < count; i++)
            dust.EmitTrail(Vector3.Lerp(lastPosition, position, (i + 1f) / count), size, fade);

        if (count > 0) travelled %= spacing;
        lastPosition = position;
    }

    private void OnCollisionEnter(Collision collision)
    {
        ImpactDust_Concrete dust = ImpactDust_Concrete.Instance;
        if (dust == null || size <= 0f || landings >= MaxLandings || Time.time < nextLandingTime) return;

        // csak mozdulatlan felületen (nem másik törmeléken), és csak felülről érkezve
        if (collision.rigidbody != null || collision.contactCount == 0) return;
        ContactPoint contact = collision.GetContact(0);
        float speed = collision.relativeVelocity.magnitude;
        if (contact.normal.y < 0.6f || speed < MinLandingSpeed) return;

        landings++;
        nextLandingTime = Time.time + LandingCooldown;
        dust.EmitLanding(contact.point, contact.normal, size, speed);
    }

    private void StopTrail()
    {
        if (!trailing) return;
        trailing = false;
        if (ImpactDust_Concrete.Instance != null) ImpactDust_Concrete.Instance.ReleaseTrail();
    }

    private void OnDestroy()
    {
        StopTrail();
    }
}