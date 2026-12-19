using UnityEngine;

public class DebrisFreezer : MonoBehaviour
{
    private Rigidbody body;
    private Collider col;
    private float stillTimer;
    private float age;
    private int groundMask;

    private const float SpeedThresholdSq = 0.04f; // ~0.2 m/s (tényleg álljon meg)
    private const float AngThresholdSq = 0.16f;   // ~0.4 rad/s (ne billegjen)
    private const float FreezeDelay = 0.6f;       // ennyi ideig maradjon mozdulatlan
    private const float MaxActiveTime = 6f;       // biztonsági alvás-limit, ha örökké rezegne

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        col = GetComponent<Collider>();
        if (body == null)
        {
            Destroy(this);
            return;
        }

        groundMask = LayerMask.GetMask("Ground");
    }

    private void FixedUpdate()
    {
        if (body.IsSleeping()) return;

        age += Time.fixedDeltaTime;

        bool slow = body.linearVelocity.sqrMagnitude < SpeedThresholdSq
                 && body.angularVelocity.sqrMagnitude < AngThresholdSq;

        if (slow) stillTimer += Time.fixedDeltaTime;
        else stillTimer = 0f;

        if (stillTimer >= FreezeDelay)
        {
            if (IsRestingOnGround())
            {
                FreezePermanently();
            }
            else
            {
                SleepBody();
            }
        }
        else if (age >= MaxActiveTime)
        {
            // Ha 6 mp után is pörög/rezeg, ne fagyasszuk be a csúcsán, csak altassuk el.
            SleepBody();
        }
    }

    private bool IsRestingOnGround()
    {
        if (groundMask == 0) return false;

        Vector3 origin = col != null ? col.bounds.center : transform.position;
        float dist = (col != null ? col.bounds.extents.y : 0.02f) + 0.015f;

        return Physics.Raycast(origin, Vector3.down, dist, groundMask, QueryTriggerInteraction.Ignore);
    }

    private void SleepBody()
    {
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.Sleep();
        stillTimer = 0f;
        age = 0f;
    }

    private void FreezePermanently()
    {
        bool stillBreakable = TryGetComponent<DestructibleFragment>(out var frag) && frag.CanBreak;
        if (stillBreakable)
        {
            if (body != null) body.isKinematic = true;
            if (col is MeshCollider mc) mc.convex = false;
        }
        else if (col != null)
        {
            Destroy(col);
        }

        Destroy(body);
        Destroy(this);
    }
    
    }