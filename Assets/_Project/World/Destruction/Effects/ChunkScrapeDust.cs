using UnityEngine;

/// A levágott (dinamikus Rigidbody-s) chunkra kerül.
[RequireComponent(typeof(Rigidbody))]
public class ChunkScrapeDust : MonoBehaviour
{
    [Header("Becsapódás")]
    [SerializeField] float minImpactSpeed = 1.2f;
    [SerializeField] int impactParticles = 220;      // a legnagyobb ütésnél
    [SerializeField] float impactDuration = 0.9f;    // ennyi ideig ömlik a por
    [SerializeField] float burstSpeed = 4.5f;

    [Header("Csúszás")]
    [SerializeField] float minSlideSpeed = 0.15f;
    [SerializeField] float slidePerMeter = 40f;
    [SerializeField] float slideMaxPerSecond = 100f;

    const int Lobes = 6;

    Rigidbody rb;
    float slideBudget, nextImpact;

    // folyamatban lévő porfelhő
    readonly Vector3[] lobeDir = new Vector3[Lobes];
    readonly float[] lobeStrength = new float[Lobes];
    Vector3 center, normal;
    float radius, scale, age, emitted, total = 0f;

    void Awake() => rb = GetComponent<Rigidbody>();

    void OnCollisionEnter(Collision c)
    {
        if (c.contactCount == 0 || Time.time < nextImpact) return;

        Vector3 n = c.GetContact(0).normal;
        float speed = Mathf.Abs(Vector3.Dot(c.relativeVelocity, n));
        if (speed < minImpactSpeed) return;
        nextImpact = Time.time + 0.5f;

        center = Vector3.zero;
        for (int i = 0; i < c.contactCount; i++) center += c.GetContact(i).point;
        center /= c.contactCount;
        normal = n;

        Vector3 ext = c.GetContact(0).thisCollider.bounds.extents;
        radius = Mathf.Clamp(Mathf.Max(ext.x, ext.z), 0.15f, 2f);
        scale = Mathf.Clamp(radius / 0.6f, 0.5f, 1.8f);

        float power = Mathf.InverseLerp(minImpactSpeed, 7f, speed);
        total = Mathf.Lerp(50f, impactParticles, power) * Mathf.Clamp(scale, 0.6f, 1.2f);
        emitted = 0f;
        age = 0f;

        // véletlen irányú és erősségű "porlökések": ettől nem szabályos
        Vector3 tangent = Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        for (int i = 0; i < Lobes; i++)
        {
            lobeDir[i] = Quaternion.AngleAxis(Random.Range(0f, 360f), n) * tangent;
            float r = Random.value;
            lobeStrength[i] = (0.25f + r * r * 1.3f) * (0.5f + power);
        }
    }

    void FixedUpdate()
    {
        var fx = ScrapeDustFX.Instance;
        if (!fx || emitted >= total) return;

        // az elején sok, utána egyre kevesebb
        age += Time.fixedDeltaTime;
        float t = Mathf.Clamp01(age / impactDuration);
        float target = total * (1f - (1f - t) * (1f - t));

        while (emitted < target)
        {
            emitted += 1f;
            if (Random.value < 0.75f) EmitLobe(fx); else EmitCore(fx);
        }
        if (t >= 1f) total = 0f;
    }

    // kifelé törő, a talaj közelében induló porcsóva
    void EmitLobe(ScrapeDustFX fx)
    {
        int i = Random.Range(0, Lobes);
        Vector3 dir = Quaternion.AngleAxis(Random.Range(-28f, 28f), normal) * lobeDir[i];
        Vector3 position = center + dir * radius * Random.Range(0.3f, 1.1f)
                         + normal * Random.Range(0.05f, 0.35f) * scale;
        float up = Random.value;
        Vector3 velocity = dir * burstSpeed * lobeStrength[i] * Random.Range(0.15f, 1.1f)
                         + normal * up * up * 1.8f * lobeStrength[i];
        fx.Emit(position, velocity, Random.Range(0.45f, 1.1f) * scale);
    }

    // sűrű, gomolygó mag a darab körül
    void EmitCore(ScrapeDustFX fx)
    {
        Vector3 offset = Random.insideUnitSphere;
        offset -= normal * Mathf.Min(0f, Vector3.Dot(offset, normal)) * 2f;   // ne a talaj alá
        Vector3 velocity = offset * 0.8f + normal * Random.Range(0.3f, 1.6f);
        fx.Emit(center + offset * radius, velocity, Random.Range(0.7f, 1.3f) * scale);
    }

    void OnCollisionStay(Collision c)
    {
        var fx = ScrapeDustFX.Instance;
        if (!fx || c.contactCount == 0) return;

        ContactPoint first = c.GetContact(0);
        Vector3 v = rb.GetPointVelocity(first.point);
        if (c.rigidbody) v -= c.rigidbody.GetPointVelocity(first.point);

        Vector3 slide = Vector3.ProjectOnPlane(v, first.normal);
        float speed = slide.magnitude;
        if (speed < minSlideSpeed) return;

        // lüktető kibocsátás: hol sűrűbb, hol ritkább
        float pulse = Mathf.PerlinNoise(Time.time * 5f, transform.position.x * 3f) * 2f;
        slideBudget += Mathf.Min(speed * slidePerMeter, slideMaxPerSecond) * pulse * Time.fixedDeltaTime;
        slideBudget = Mathf.Min(slideBudget, 5f);

        while (slideBudget >= 1f)
        {
            slideBudget -= 1f;
            Vector3 a = c.GetContact(Random.Range(0, c.contactCount)).point;
            Vector3 b = c.GetContact(Random.Range(0, c.contactCount)).point;
            Vector3 point = Vector3.Lerp(a, b, Random.value) + Random.insideUnitSphere * 0.2f;
            Vector3 velocity = slide * Random.Range(0.2f, 0.8f)
                             + first.normal * Random.Range(0.1f, 0.7f)
                             + Random.insideUnitSphere * Mathf.Min(speed, 3f) * 0.5f;
            velocity.y = Mathf.Max(velocity.y * 0.3f, 0.05f);     // ne hulljon lefelé, lebegjen
            fx.EmitSoft(point + first.normal * 0.2f, velocity, Random.Range(0.8f, 1.4f));
        }
    }
}
