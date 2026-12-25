using UnityEngine;

public class FragmentScrapeFX : MonoBehaviour
{
    [SerializeField] private ParticleSystem dustParticles;
    [SerializeField] private float minSpeed = 0.35f;
    [SerializeField] private float emitInterval = 0.05f;

    private float nextEmitTime;
    private float minSpeedSq;

    private void Awake()
    {
        minSpeedSq = minSpeed * minSpeed;
    }

    public void Init(ParticleSystem particles)
    {
        dustParticles = particles;
    }

    private void OnCollisionStay(Collision collision)
    {
        if (dustParticles == null || Time.time < nextEmitTime) return;
        if (collision.relativeVelocity.sqrMagnitude < minSpeedSq) return;

        ContactPoint contact = collision.GetContact(0);
        nextEmitTime = Time.time + emitInterval;

        var emitParams = new ParticleSystem.EmitParams
        {
            position = contact.point,
            velocity = contact.normal * 0.4f + Vector3.down * 0.5f,
            applyShapeToPosition = true
        };

        dustParticles.Emit(emitParams, 4);
    }
}