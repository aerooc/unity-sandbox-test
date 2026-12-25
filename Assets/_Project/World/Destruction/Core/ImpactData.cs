using UnityEngine;

/// <summary>Egy becsapódás összes adata. Értéktípus, így a profil ScriptableObjecteket nem kell futásidőben módosítani.</summary>
public struct ImpactData
{
    public Vector3 point;     // világkoordináta
    public Vector3 normal;    // felületnormál a pontnál
    public float force;
    public float radius;      // méter
    public float debrisScale; // a törmelék méretezése, a krátert nem érinti (0 = 1)

    public float debrisAmount; // a törmelék darabszámának szorzója (0 = 1)

    public float DebrisAmount => debrisAmount > 0f ? debrisAmount : 1f;
    public float DebrisRadius => radius * (debrisScale > 0f ? debrisScale : 1f);

    // Kráter-felülírás: csak akkor érvényes, ha overrideCrater igaz.
    public bool overrideCrater;
    public float depthSquash;
    public float craterInset;
    public float edgeNoise;
    public float noiseFeatureScale;
}

/// <summary>A ténylegesen használt kráterparaméterek: vagy a profilból, vagy az ImpactData-ból.</summary>
internal struct CraterShape
{
    public float depthSquash;
    public float craterInset;
    public float edgeNoise;
    public float noiseFeatureScale;

    public static CraterShape Resolve(in ImpactData data, DestructibleMaterialProfile profile)
    {
        return new CraterShape
        {
            depthSquash = Mathf.Max(0.01f, data.overrideCrater ? data.depthSquash : profile.depthSquash),
            craterInset = data.overrideCrater ? data.craterInset : profile.craterInset,
            edgeNoise = data.overrideCrater ? data.edgeNoise : profile.edgeNoise,
            noiseFeatureScale = data.overrideCrater ? data.noiseFeatureScale : profile.noiseFeatureScale
        };
    }

    /// <summary>
    /// Ha craterInset * depthSquash közel 1, a lapított gömb alig éri el a felületet, és a nyílás
    /// alakját már csak a zaj adja. Ez a korlát ezt akadályozza meg.
    /// </summary>
    public float ClampedInset(float maxInsetSquash)
    {
        return Mathf.Min(craterInset, maxInsetSquash / depthSquash);
    }

    /// <summary>A kivágás legnagyobb kiterjedése bármely irányban (1 alatti depthSquash mélyebbre nyúl).</summary>
    public float MaxReach(float radiusWorld)
    {
        return radiusWorld * (1f + edgeNoise) / Mathf.Min(1f, depthSquash);
    }

    /// <summary>Negatív a kráteren belül, pozitív kívül. d: a középponttól mért vektor, világléptékben.</summary>
    public float Distance(Vector3 d, Vector3 normal, float radiusWorld, Quaternion noiseRotation, Vector3 noiseOffset)
    {
        float alongNormal = Vector3.Dot(d, normal);
        float dist = (d + normal * (alongNormal * (depthSquash - 1f))).magnitude;

        float rn = radiusWorld;
        if (edgeNoise > 0f)
        {
            // Az elforgatás miatt a zaj rácsa nem esik egybe a fal tengelyeivel.
            float noiseInv = 1f / Mathf.Max(0.0001f, radiusWorld * noiseFeatureScale);
            Vector3 q = noiseRotation * d * noiseInv + noiseOffset;
            float n = (MarchingCubesMesher.Noise3(q) + 0.5f * MarchingCubesMesher.Noise3(q * 2.3f + new Vector3(17.3f, 5.1f, 9.7f))) / 1.5f;
            rn = radiusWorld * (1f + edgeNoise * Mathf.Clamp((n - 0.5f) * 3f, -1f, 1f));
        }

        return dist - rn;
    }

    public static Vector3 RandomNoiseOffset()
    {
        return new Vector3(Random.Range(100f, 900f), Random.Range(100f, 900f), Random.Range(100f, 900f));
    }
}
