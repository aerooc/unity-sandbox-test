using UnityEngine;

/// <summary>Bármi, amire becsapódás hathat (talaj, beton, fa stb.).</summary>
public interface IDestructible
{
    /// <param name="data">A becsapódás adatai (pont, normál, erő, sugár, opcionális kráter-felülírás).</param>
    void ApplyImpact(ImpactData data);
}
