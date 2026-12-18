using UnityEngine;

/// <summary>Bármi, amire becsapódás hathat (talaj, beton, fa stb.).</summary>
public interface IDestructible
{
    /// <param name="point">Becsapódási pont (világkoordináta).</param>
    /// <param name="normal">A felület normálvektora a pontnál.</param>
    /// <param name="force">A becsapódás ereje.</param>
    /// <param name="radius">A hatás sugara méterben.</param>
    void ApplyImpact(Vector3 point, Vector3 normal, float force, float radius);
}
