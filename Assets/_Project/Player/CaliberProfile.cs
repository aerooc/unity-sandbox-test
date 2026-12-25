using UnityEngine;

[CreateAssetMenu(menuName = "Destruction/Caliber Profile")]
public class CaliberProfile : ScriptableObject
{
    public string label = "Közepes";

    [Tooltip("A DebugImpactor alapsugarának szorzója.")]
    public float radiusScale = 1f;
    [Tooltip("A DebugImpactor alaperejének szorzója.")]
    public float forceScale = 1f;
    [Tooltip("Lövés másodpercenként, nyomva tartva.")]
    public float fireRate = 8f;
    [Tooltip("A kirepülő törmelék méretének szorzója. A kráter méretét nem változtatja.")]
    public float debrisScale = 1f;
    [Tooltip("A kirepülő törmelék darabszámának szorzója.")]
    public float debrisAmount = 1f;

    [Header("Kráter-felülírás")]
    [Tooltip("Bekapcsolva ezek az értékek érvényesek a DestructibleMaterialProfile helyett.")]
    public bool overrideCrater;
    public float depthSquash = 2.2f;
    [Range(0f, 1.5f)] public float craterInset = 0.45f;
    [Range(0f, 0.8f)] public float edgeNoise = 0.35f;
    [Range(0.15f, 2f)] public float noiseFeatureScale = 0.6f;

    public ImpactData CreateImpact(Vector3 point, Vector3 normal, float baseForce, float baseRadius)
    {
        return new ImpactData
        {
            point = point,
            normal = normal,
            force = baseForce * forceScale,
            radius = baseRadius * radiusScale,
            debrisScale = debrisScale,
            debrisAmount = debrisAmount,
            overrideCrater = overrideCrater,
            depthSquash = depthSquash,
            craterInset = craterInset,
            edgeNoise = edgeNoise,
            noiseFeatureScale = noiseFeatureScale
        };
    }

    private void OnValidate()
    {
        radiusScale = Mathf.Max(0.01f, radiusScale);
        forceScale = Mathf.Max(0f, forceScale);
        fireRate = Mathf.Max(0.1f, fireRate);
        debrisScale = Mathf.Max(0.1f, debrisScale);
        debrisAmount = Mathf.Max(0.1f, debrisAmount);
        depthSquash = Mathf.Max(0.01f, depthSquash);
    }
}
