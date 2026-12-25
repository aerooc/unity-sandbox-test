using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Becsapódási beton/kő por, 3 rétegben: kitörés, alacsony fátyol, lassan emelkedő porfátyol.
/// Tedd egy ÜRES GameObjectre. A ParticleSystemeket futásidőben, gyerekként hozza létre,
/// ezért Edit módban nincs mit (lilán) kirajzolni.
/// </summary>
[DisallowMultipleComponent]
public class ImpactDust_Concrete : MonoBehaviour
{
    public static ImpactDust_Concrete Instance { get; private set; }

    [Header("Anyag és textúra")]
    [SerializeField] Material dustMaterial;              // M_ConcreteDust
    [SerializeField] TextAsset flipbookFile;             // DustFlipbook.bytes (8x8)
    [SerializeField] bool softenFlipbook = true;
    [SerializeField, Range(1, 8)] int softenRadius = 2;  // elmosás sugara pixelben

    [Header("Megjelenés")]
    [SerializeField] Color dustColor = new Color(0.86f, 0.85f, 0.82f, 1f);
    [SerializeField, Range(0f, 1f)] float burstAlpha = 0.26f;
    [SerializeField, Range(0f, 1f)] float billowAlpha = 0.13f;
    [SerializeField, Range(0f, 1f)] float veilAlpha = 0.11f;
    [SerializeField] float softFadeDistance = 0.35f;     // Soft Particles átmenet (m)

    [Header("Kaliber-skálázás (a KÖZEPES kaliber értékei)")]
    [SerializeField] float referenceRadius = 0.15f;
    [SerializeField] float referenceForce = 10f;
    [SerializeField] float sizeMultiplier = 1f;
    [SerializeField] float countMultiplier = 1f;

    [SerializeField, Range(0.3f, 1.2f), Tooltip("A közepes és nagy kaliber porának méretszorzója. A kicsit nem érinti.")]
    float mediumLargeScale = 0.8f;

    [Header("Törmelék porcsíkja")]
    [SerializeField, Range(0f, 1f)] float trailAlpha = 0.16f;
    [SerializeField] float trailWidth = 1f;              // vastagság-szorzó
    [SerializeField] float trailMinPieceSize = 0.015f;   // ennél kisebb darab nem porol (m)
    [SerializeField] int maxTrails = 60;                 // teljesítmény-plafon

    [Header("Földet érő törmelék")]
    [SerializeField, Range(0f, 1f)] float landingAlpha = 0.14f;
    [SerializeField] float landingSize = 1f;             // méret-szorzó

    [Header("Nagy kaliber: füstcsóva")]
    [SerializeField] float jetThreshold = 1.3f;          // ekkora relatív sugártól (közepes = 1)
    [SerializeField] float jetVelocity = 11f;            // kilövési sebesség (m/s)
    [SerializeField, Range(0f, 0.4f)] float jetBloomDelay = 0.07f;   // ennyi idő után tágul szét
    [SerializeField, Range(0f, 1f)] float jetOpacity = 0.26f;
    [SerializeField] float jetBloom = 1f;                // a második fázis szétterülése

    [SerializeField, Range(0.2f, 1.2f), Tooltip("Nagy kaliber, sűrű (3-as) változat: átlátszóság és darabszám szorzója.")]
    float largeDenseScale = 0.65f;

    [Header("Árnyék a felszálló por alatt")]
    [SerializeField, Range(0f, 1f)] float shadowAlpha = 0.2f;     // 0 = nincs árnyék
    [SerializeField] float shadowSize = 1f;              // méret-szorzó
    [SerializeField] float shadowMaxHeight = 4f;         // ennél magasabbról nem vet árnyékot
    [SerializeField] LayerMask shadowGroundLayers = ~0;

    [Header("Lehulló por")]
    [SerializeField, Range(0f, 1f), Tooltip("A porfelhők ekkora hányada süllyed a föld felé.")]
    float fallShare = 0.5f;
    [SerializeField, Range(0f, 0.5f)] float fallGravity = 0.09f;   // 1 = teljes gravitáció
    [SerializeField] float fallMaxSpeed = 0.8f;                    // legnagyobb esési sebesség (m/s)

    [Header("Lökés")]
    [SerializeField, Range(0f, 3f), Tooltip("Mekkora lendülettel tolja ki a lövés a port a faltól. 0 = nincs extra lökés.")]
    float shotPush = 1f;

    [Header("Emelkedő porfátyol")]
    [SerializeField] float veilLift = 0.06f;             // felhajtóerő
    [SerializeField] float veilSwirl = 0.12f;            // noise erősség
    [SerializeField] float veilHeight = 1f;              // magasság-szorzó

    [Header("Változatok")]
    [SerializeField, Range(0, 4), Tooltip("0 = véletlen; 1-4 = mindig az adott változat (hangoláshoz).")]
    int fixedVariant = 0;

    // Egy változat: szorzók az alapeffekthez képest (1 = alap).
    struct Variant
    {
        public float count, size, speed, life, alpha;    // mindhárom réteg
        public float spread;                             // kitörés kúpja és a porpad szélessége
        public float sweep;                              // alsó fátyol mennyisége
        public float veil, rise;                         // felszálló fátyol mennyisége és magassága
    }

    static readonly Variant[] variants =
    {
        // 1: alap
        new Variant { count = 1f,    size = 1f,    speed = 1f,    life = 1f,    alpha = 1f,    spread = 1f,    sweep = 1f,   veil = 1f,   rise = 1f },
        // 2: karcsú - szűk, hegyes csóva, magasra szálló vékony por
        new Variant { count = 0.8f,  size = 0.7f,  speed = 1.35f, life = 1.1f,  alpha = 0.95f, spread = 0.4f,  sweep = 0.4f, veil = 0.8f, rise = 1.8f },
        // 3: sűrű - tömött, lassabb, tovább megmaradó felhő
        new Variant { count = 1.6f,  size = 1.1f,  speed = 0.75f, life = 1.25f, alpha = 1.35f, spread = 0.9f,  sweep = 1.2f, veil = 1.4f, rise = 0.7f },
        // 4: szétterülő - széles, lapos, gyorsan oszló
        new Variant { count = 1f,    size = 1.15f, speed = 1.2f,  life = 0.8f,  alpha = 0.85f, spread = 1.8f,  sweep = 1.8f, veil = 0.5f, rise = 0.5f }
    };

    int lastVariant = -1;
    // A nagy kaliber második fázisa, ami egy pillanattal a csóva után indul.
    struct Bloom
    {
        public bool active;
        public float time, radius, size, speed, s, power;
        public Vector3 point, normal, tangent, bitangent;
        public int burstCount, billowCount, veilCount;
        public Variant variant;
    }

    const float JetReach = 0.055f;   // a csóva hossza = sebesség * ennyi

    readonly Bloom[] blooms = new Bloom[16];
    int nextBloom;

    ParticleSystem burst, billow, veil, trail, jet;
    ParticleSystem burstFall, billowFall, veilFall, jetFall;   // ugyanazok, de lehullanak
    int activeTrails;
    Material material;
    Texture2D flipbook;
    ParticleSystem shadow;
    Material shadowMaterial;
    Texture2D shadowTexture;

    void Awake()
    {
        Instance = this;
        if (!CreateMaterial()) { enabled = false; return; }

        burst = CreateSystem("Dust_Burst", 800);
        ConfigureLimit(burst, 0.45f, 0.065f);
        ConfigureNoise(burst, 0.5f, 0.6f, 0.3f);
        ConfigureLift(burst, 0.03f);

        billow = CreateSystem("Dust_Billow", 400);
        ConfigureLimit(billow, 0.18f, 0.04f);
        ConfigureNoise(billow, 0.25f, 0.35f, 0.15f);
        ConfigureLift(billow, 0.015f);

        veil = CreateSystem("Dust_Veil", 450);
        ConfigureNoise(veil, veilSwirl, 0.5f, 0.2f);
        ConfigureLift(veil, veilLift);

        trail = CreateSystem("Dust_Trail", 1500);
        ConfigureNoise(trail, 0.05f, 0.8f, 0.2f);
        ConfigureLift(trail, 0.02f);

        trail.Play();

        jet = CreateSystem("Dust_Jet", 600);
        ConfigureLimit(jet, 0.45f, 0.17f);
        ConfigureNoise(jet, 0.55f, 1.4f, 0.8f);
        ConfigureLift(jet, 0.05f);
        // sokáig vékony marad, csak a fékeződés után hízik meg
        var jetGrowth = jet.sizeOverLifetime;
        jetGrowth.size = new ParticleSystem.MinMaxCurve(3f, new AnimationCurve(
            new Keyframe(0f, 0.25f), new Keyframe(0.15f, 0.35f), new Keyframe(0.45f, 0.8f), new Keyframe(1f, 1f)));
        jet.Play();

        shadow = CreateShadowSystem();

        burstFall = CreateFallingSystem("Dust_Burst_Fall", 800, 0.45f, 0.065f);
        billowFall = CreateFallingSystem("Dust_Billow_Fall", 400, 0.18f, 0.04f);
        veilFall = CreateFallingSystem("Dust_Veil_Fall", 450, 0.3f, 0.04f);
        jetFall = CreateFallingSystem("Dust_Jet_Fall", 600, 0.45f, 0.17f);
        var fallingJetGrowth = jetFall.sizeOverLifetime;
        fallingJetGrowth.size = jetGrowth.size;
        burst.Play();
        billow.Play();
        veil.Play();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (material != null) Destroy(material);
        if (flipbook != null) Destroy(flipbook);
        if (shadowMaterial != null) Destroy(shadowMaterial);
        if (shadowTexture != null) Destroy(shadowTexture);
    }

    /// <summary>Por kibocsátása egy becsapódásnál. A méretet az ImpactData sugara és ereje adja.</summary>
    public void Play(ImpactData data)
    {
        if (!isActiveAndEnabled || burst == null) return;

        float s = Mathf.Clamp(data.radius / Mathf.Max(0.001f, referenceRadius), 0.35f, 3f);
        float power = Mathf.Clamp(Mathf.Sqrt(data.force / Mathf.Max(0.001f, referenceForce)), 0.6f, 2.2f);
        int variantIndex = PickVariant();
        Variant v = variants[variantIndex];   // másolat, az eredeti tábla nem változik
        if (variantIndex == 2 && s >= jetThreshold)
        {
            v.alpha *= largeDenseScale;
            v.count *= largeDenseScale;
        }
        float speed = Mathf.Sqrt(s) * power * v.speed;
        float size = s * sizeMultiplier * v.size;
        float amount = Mathf.Pow(s, 1.5f) * countMultiplier * v.count;

        // kis kalibernél 1, a közepestől felfelé mediumLargeScale
        float shrink = Mathf.Lerp(1f, mediumLargeScale, Mathf.InverseLerp(0.55f, 0.9f, s));
        size *= shrink;
        speed *= shrink;

        Vector3 n = data.normal.normalized;
        Vector3 tangent = Vector3.Cross(n, Mathf.Abs(n.y) < 0.99f ? Vector3.up : Vector3.right).normalized;
        Vector3 bitangent = Vector3.Cross(n, tangent);

        int burstCount = Mathf.Max(4, Mathf.RoundToInt(16f * amount));
        int billowCount = Mathf.Max(2, Mathf.RoundToInt(6f * amount * v.sweep));
        int veilCount = Mathf.Clamp(Mathf.RoundToInt(4.5f * Mathf.Pow(s, 1.2f) * countMultiplier * v.veil), 1, 20);

        if (s < jetThreshold)
        {
            EmitBurst(data.point, n, tangent, bitangent, data.radius, size, speed, s, burstCount, v);
            EmitBillow(data.point, n, tangent, bitangent, data.radius, size, speed, s, billowCount, v);
            EmitVeil(data.point, n, tangent, bitangent, data.radius, size, s, power, veilCount, v);
            return;
        }

        // 1. fázis: keskeny, határozott csóva kifelé
        float reach = EmitJet(data.point, n, tangent, bitangent, size, v);

        // 2. fázis: a csóva mentén szétnyílik (Update indítja el)
        blooms[nextBloom] = new Bloom
        {
            active = true, time = Time.time + jetBloomDelay,
            point = data.point + n * reach, normal = n, tangent = tangent, bitangent = bitangent,
            radius = data.radius, size = size, speed = speed, s = s, power = power,
            burstCount = burstCount, billowCount = billowCount, veilCount = veilCount, variant = v
        };
        nextBloom = (nextBloom + 1) % blooms.Length;
    }

    // Visszaadja, nagyjából milyen messze nyílik szét a csóva.
    float EmitJet(Vector3 point, Vector3 n, Vector3 t, Vector3 b, float size, in Variant v)
    {
        float launch = jetVelocity * shotPush * Mathf.Sqrt(v.speed);
        int count = Mathf.Max(12, Mathf.RoundToInt(22f * v.count * countMultiplier));

        for (int i = 0; i < count; i++)
        {
            // eltérő sebességek: összefüggő oszlop a faltól a csóva fejéig
            float along = Mathf.Clamp01((i + Random.Range(-1.5f, 2.5f)) / count);
            Vector3 dir = (n + RadialDirection(t, b) * (Random.Range(0f, 0.16f) * v.spread)).normalized;

            Emit(jet,
                point + n * 0.03f,
                dir * (launch * Mathf.Lerp(0.2f, 1f, along) * Random.Range(0.85f, 1.15f)),
                Random.Range(0.14f, 0.36f) * size * Mathf.Lerp(0.8f, 1.2f, along),
                Random.Range(0.5f, 1.1f) * v.life,
                jetOpacity * v.alpha);
        }
        return launch * JetReach;
    }

    void Update()
    {
        for (int i = 0; i < blooms.Length; i++)
        {
            if (!blooms[i].active || Time.time < blooms[i].time) continue;

            Bloom w = blooms[i];
            blooms[i].active = false;
            Vector3 wall = w.point - w.normal * (jetVelocity * shotPush * Mathf.Sqrt(w.variant.speed) * JetReach);

            // sugárirányú szétterülés a csóva fejénél
            for (int k = 0; k < w.burstCount; k++)
            {
                Vector3 radial = RadialDirection(w.tangent, w.bitangent);
                Emit(burst,
                    w.point - w.normal * ((w.point - wall).magnitude * Random.Range(0f, 0.6f)),
                    (radial * (Random.Range(0.8f, 2f) * w.variant.spread * jetBloom) + w.normal * Random.Range(0.2f, 0.9f)) * w.speed,
                    Random.Range(0.16f, 0.28f) * w.size,
                    Random.Range(0.9f, 1.7f) * Mathf.Sqrt(w.s) * w.variant.life,
                    burstAlpha * 0.8f * w.variant.alpha);
            }

            EmitBillow(wall, w.normal, w.tangent, w.bitangent, w.radius, w.size, w.speed, w.s, w.billowCount, w.variant);
            EmitVeil(w.point, w.normal, w.tangent, w.bitangent, w.radius, w.size, w.s, w.power, w.veilCount, w.variant);
        }
    }

    // Véletlen változat, de ugyanaz nem jön kétszer egymás után.
    int PickVariant()
    {
        if (fixedVariant > 0) return fixedVariant - 1;

        int pick = Random.Range(0, lastVariant < 0 ? variants.Length : variants.Length - 1);
        if (lastVariant >= 0 && pick >= lastVariant) pick++;
        lastVariant = pick;
        return pick;
    }

    // 1. réteg: a normál mentén és sugárirányban szétnyíló, gyorsan lefékeződő porcsóva
    void EmitBurst(Vector3 point, Vector3 n, Vector3 t, Vector3 b, float radius, float size, float speed, float s, int count, in Variant v)
    {
        for (int i = 0; i < count; i++)
        {
            Vector3 radial = RadialDirection(t, b);
            // minden harmadik a felület mentén söpör, a többi kúpban a normál irányába
            Vector3 dir = i % 3 == 0
                ? (radial + n * (0.2f / v.spread)).normalized
                : (n + radial * (Random.Range(0.1f, 0.7f) * v.spread)).normalized;

            Emit(burst,
                point + n * (0.03f * s) + radial * (radius * Random.Range(0f, 0.4f)),
                dir * (Random.Range(1f, 2.6f) * speed) + n * (Random.Range(0.4f, 1.2f) * speed * shotPush),
                Random.Range(0.14f, 0.26f) * size,
                Random.Range(0.8f, 1.6f) * Mathf.Sqrt(s) * v.life,
                burstAlpha * v.alpha);
        }
    }

    // 2. réteg: széles, alacsony, lassan terülő fátyol
    void EmitBillow(Vector3 point, Vector3 n, Vector3 t, Vector3 b, float radius, float size, float speed, float s, int count, in Variant v)
    {
        for (int i = 0; i < count; i++)
        {
            Vector3 radial = RadialDirection(t, b);
            radial.y *= 0.35f;   // alacsony, vízszintesen elnyúló porpad
            float startSize = Random.Range(0.4f, 0.65f) * size;

            Emit(billow,
                point + n * (startSize * 0.15f) + radial * (radius * Random.Range(0.3f, 1f)),
                (radial * (Random.Range(0.35f, 0.8f) * v.spread) + n * (Random.Range(0.05f, 0.25f) + 0.3f * shotPush)) * speed,
                startSize,
                Random.Range(2.2f, 3.4f) * Mathf.Sqrt(s) * v.life,
                billowAlpha * v.alpha);
        }
    }

    // 3. réteg: néhány nagy, halvány pamacs, ami lassan emelkedik, tágul és eloszlik
    void EmitVeil(Vector3 point, Vector3 n, Vector3 t, Vector3 b, float radius, float size, float s, float power, int count, in Variant v)
    {
        Vector3 drift = RadialDirection(t, b);
        drift.y = 0f;                                     // közös, enyhe oldalirányú sodródás
        float rise = 0.08f * Mathf.Pow(s, 1.2f) * Mathf.Sqrt(power) * veilHeight * v.rise * Mathf.Lerp(1f, mediumLargeScale, Mathf.InverseLerp(0.55f, 0.9f, s));

        EmitShadow(point, n, size, s, v);

        for (int i = 0; i < count; i++)
        {
            float startSize = Random.Range(0.3f, 0.5f) * size;

            Emit(veil,
                point + n * (startSize * 0.2f) + RadialDirection(t, b) * (radius * v.spread * Random.Range(0f, 0.8f)),
                Vector3.up * (rise * Random.Range(0.3f, 1.3f)) + (n * (0.05f + 0.07f * shotPush) + drift * 0.04f) * s,
                startSize,
                Mathf.Clamp(3f * s, 1.4f, 5.5f) * Random.Range(0.8f, 1.15f) * v.life,
                veilAlpha * v.alpha);
        }
    }

    // ---------- Törmelék porcsíkja (DebrisDustTrail hívja) ----------

    public bool TryReserveTrail(float pieceSize)
    {
        if (!isActiveAndEnabled || trail == null || pieceSize < trailMinPieceSize || activeTrails >= maxTrails) return false;
        activeTrails++;
        return true;
    }

    public void ReleaseTrail()
    {
        activeTrails = Mathf.Max(0, activeTrails - 1);
    }

    public float TrailSpacing(float pieceSize)
    {
        return Mathf.Clamp(pieceSize * 0.8f, 0.025f, 0.09f);
    }

    public void EmitTrail(Vector3 position, float pieceSize, float fade)
    {
        if (trail == null) return;

        Emit(trail,
            position,
            Random.insideUnitSphere * 0.04f,
            Mathf.Clamp(pieceSize * 1.4f, 0.035f, 0.16f) * trailWidth * Random.Range(0.8f, 1.2f),
            Random.Range(0.45f, 0.8f),
            trailAlpha * fade);
    }

    public void EmitLanding(Vector3 point, Vector3 normal, float pieceSize, float speed)
    {
        if (trail == null || !isActiveAndEnabled || pieceSize < trailMinPieceSize) return;

        float strength = Mathf.Clamp01(speed / 5f);
        float size = Mathf.Clamp(pieceSize * 2.5f, 0.06f, 0.35f) * landingSize;
        Vector3 tangent = Vector3.Cross(normal, Vector3.right).normalized;
        Vector3 bitangent = Vector3.Cross(normal, tangent);
        int count = pieceSize > 0.08f ? 4 : 2;

        for (int i = 0; i < count; i++)
        {
            Vector3 radial = RadialDirection(tangent, bitangent);
            Emit(trail,
                point + normal * (size * 0.2f),
                radial * (Random.Range(0.15f, 0.45f) * (0.5f + strength)) + normal * Random.Range(0.03f, 0.12f),
                size * Random.Range(0.8f, 1.2f),
                Random.Range(0.6f, 1.1f),
                landingAlpha * (0.5f + 0.5f * strength));
        }
    }

    // ---------- Árnyék ----------

    // Az átlátszó részecske nem vet valódi árnyékot, ezért egy puha sötét folt kerül a por alá.
    void EmitShadow(Vector3 point, Vector3 n, float size, float s, in Variant v)
    {
        if (shadow == null || shadowAlpha <= 0f) return;

        Vector3 origin = point + n * (0.25f * s);        // a falon kívülről indul a sugár
        int mask = shadowGroundLayers;
        int debrisLayer = LayerMask.NameToLayer("Debris");
        if (debrisLayer != -1) mask &= ~(1 << debrisLayer);

        if (!Physics.Raycast(origin, Vector3.down, out RaycastHit ground, shadowMaxHeight, mask, QueryTriggerInteraction.Ignore)) return;
        if (ground.normal.y < 0.7f) return;

        float closeness = 1f - ground.distance / Mathf.Max(0.01f, shadowMaxHeight);  // magasabbról halványabb
        Vector3 drift = new Vector3(n.x, 0f, n.z) * (0.08f * s * shotPush);

        var p = new ParticleSystem.EmitParams
        {
            position = ground.point + Vector3.up * 0.01f,
            velocity = drift,
            startSize = size * (1.1f + 0.15f * ground.distance) * shadowSize,
            startLifetime = Mathf.Clamp(3f * s, 1.4f, 5.5f) * v.life,
            startColor = new Color(0f, 0f, 0f, Mathf.Clamp01(shadowAlpha * closeness * v.alpha))
        };
        shadow.Emit(p, 1);
    }

    ParticleSystem CreateShadowSystem()
    {
        const int res = 64;
        shadowTexture = new Texture2D(res, res, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color32[res * res];
        for (int y = 0; y < res; y++)
        for (int x = 0; x < res; x++)
        {
            float dx = (x + 0.5f) / res * 2f - 1f, dy = (y + 0.5f) / res * 2f - 1f;
            float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
            pixels[y * res + x] = new Color32(255, 255, 255, (byte)(a * a * (3f - 2f * a) * 255f));
        }
        shadowTexture.SetPixels32(pixels);
        shadowTexture.Apply(true, true);

        shadowMaterial = new Material(material);
        shadowMaterial.SetTexture("_BaseMap", shadowTexture);
        shadowMaterial.DisableKeyword("_FLIPBOOKBLENDING_ON");
        shadowMaterial.SetFloat("_FlipbookBlending", 0f);
        // a talajon fekvő foltot a Soft Particles teljesen eltüntetné
        shadowMaterial.DisableKeyword("_SOFTPARTICLES_ON");
        shadowMaterial.SetFloat("_SoftParticlesEnabled", 0f);
        shadowMaterial.renderQueue = material.renderQueue - 10;   // a por előtt rajzolódik, így az nem sötétül el

        ParticleSystem ps = CreateSystem("Dust_Shadow", 80);
        var sheet = ps.textureSheetAnimation;
        sheet.enabled = false;

        var r = ps.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.HorizontalBillboard;
        r.flip = Vector3.zero;
        r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position,
            ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV
        });
        r.sharedMaterial = shadowMaterial;
        ps.Play();
        return ps;
    }

    static Vector3 RadialDirection(Vector3 t, Vector3 b)
    {
        float a = Random.Range(0f, Mathf.PI * 2f);
        return t * Mathf.Cos(a) + b * Mathf.Sin(a);
    }

    void Emit(ParticleSystem system, Vector3 position, Vector3 velocity, float size, float lifetime, float alpha)
    {
        Color c = dustColor;
        c.a = alpha;
        var p = new ParticleSystem.EmitParams
        {
            position = position,
            velocity = velocity,
            startSize = size,
            startLifetime = lifetime,
            startColor = c
        };
        // a felhők egy része a lehulló változatba kerül
        ParticleSystem falling = system == burst ? burstFall
                               : system == billow ? billowFall
                               : system == veil ? veilFall
                               : system == jet ? jetFall : null;
        if (falling != null && Random.value < fallShare)
        {
            system = falling;
            p.startLifetime = lifetime * 1.2f;     // legyen ideje leérni
        }
        system.Emit(p, 1);
    }

    // ---------- Felépítés ----------

    bool CreateMaterial()
    {
        Shader unlit = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (unlit == null && dustMaterial == null)
        {
            Debug.LogError("ImpactDust_Concrete: nincs URP Particles/Unlit shader és Dust Material sem.", this);
            return false;
        }
        if (flipbookFile == null)
        {
            Debug.LogError("ImpactDust_Concrete: a Flipbook File mező üres (DustFlipbook.bytes).", this);
            return false;
        }

        flipbook = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
        flipbook.LoadImage(flipbookFile.bytes, false);
        if (softenFlipbook) SoftenFlipbook(flipbook, 8, softenRadius);

        material = dustMaterial != null ? new Material(dustMaterial) : new Material(unlit);
        if (unlit != null) material.shader = unlit;
        material.SetTexture("_BaseMap", flipbook);
        material.SetColor("_BaseColor", Color.white);

        // Transparent, alpha blend
        material.SetOverrideTag("RenderType", "Transparent");
        material.SetFloat("_Surface", 1f);
        material.SetFloat("_Blend", 0f);
        material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
        material.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_ZWrite", 0f);
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;

        material.EnableKeyword("_FLIPBOOKBLENDING_ON");
        material.SetFloat("_FlipbookBlending", 1f);

        material.EnableKeyword("_SOFTPARTICLES_ON");
        material.SetFloat("_SoftParticlesEnabled", 1f);
        material.SetFloat("_SoftParticlesNearFadeDistance", 0f);
        material.SetFloat("_SoftParticlesFarFadeDistance", softFadeDistance);
        material.SetVector("_SoftParticleFadeParams", new Vector4(0f, 1f / Mathf.Max(0.01f, softFadeDistance), 0f, 0f));
        return true;
    }

    // Csempénként (nem lóg át a szomszéd képkockára) kétirányú dobozszűrés.
    static void SoftenFlipbook(Texture2D tex, int tiles, int radius)
    {
        int width = tex.width, height = tex.height;
        int tileW = width / tiles, tileH = height / tiles;
        Color32[] source = tex.GetPixels32();
        Color32[] temp = (Color32[])source.Clone();

        for (int y = 0; y < tileH * tiles; y++)
        for (int x = 0; x < tileW * tiles; x++)
        {
            int min = x / tileW * tileW;
            temp[y * width + x] = Average(source, y * width, 1, x, min, min + tileW - 1, radius);
        }

        for (int y = 0; y < tileH * tiles; y++)
        for (int x = 0; x < tileW * tiles; x++)
        {
            int min = y / tileH * tileH;
            source[y * width + x] = Average(temp, x, width, y, min, min + tileH - 1, radius);
        }

        tex.SetPixels32(source);
        tex.Apply(true, true);
    }

    static Color32 Average(Color32[] pixels, int offset, int stride, int center, int min, int max, int radius)
    {
        int r = 0, g = 0, b = 0, a = 0;
        for (int k = -radius; k <= radius; k++)
        {
            Color32 c = pixels[offset + Mathf.Clamp(center + k, min, max) * stride];
            r += c.r; g += c.g; b += c.b; a += c.a;
        }
        int n = radius * 2 + 1;
        return new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
    }

    ParticleSystem CreateSystem(string systemName, int limit)
    {
        var go = new GameObject(systemName);
        go.transform.SetParent(transform, false);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.playOnAwake = false;
        main.loop = true;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = limit;
        main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
        main.gravityModifier = 0f;

        var emission = ps.emission; emission.enabled = false;   // csak kódból
        var shape = ps.shape;       shape.enabled = false;

        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(3f, new AnimationCurve(
            new Keyframe(0f, 0.35f, 2.5f, 2.5f), new Keyframe(1f, 1f, 0f, 0f)));

        var fade = new Gradient();
        fade.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.1f),
                    new GradientAlphaKey(0.6f, 0.55f), new GradientAlphaKey(0f, 1f) });
        var col = ps.colorOverLifetime;
        col.enabled = true;
        col.color = fade;

        var rot = ps.rotationOverLifetime;
        rot.enabled = true;
        rot.z = new ParticleSystem.MinMaxCurve(-0.15f, 0.15f);

        var sheet = ps.textureSheetAnimation;
        sheet.enabled = true;
        sheet.numTilesX = 8;
        sheet.numTilesY = 8;
        sheet.startFrame = new ParticleSystem.MinMaxCurve(0f, 0.08f);
        sheet.frameOverTime = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0f, 1f, 0.92f));

        var r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Billboard;
        r.sortMode = ParticleSystemSortMode.OldestInFront;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.maxParticleSize = 2f;
        r.flip = new Vector3(0.5f, 0f, 0f);
        r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position,
            ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV,
            ParticleSystemVertexStream.UV2,
            ParticleSystemVertexStream.AnimBlend
        });
        r.sharedMaterial = material;
        return ps;
    }

    ParticleSystem CreateFallingSystem(string systemName, int limit, float sideLimit, float dampen)
    {
        ParticleSystem ps = CreateSystem(systemName, limit);

        var main = ps.main;
        main.gravityModifier = fallGravity;

        // oldalra ugyanúgy fékez, lefelé viszont gyorsulhat
        var brake = ps.limitVelocityOverLifetime;
        brake.enabled = true;
        brake.separateAxes = true;
        brake.space = ParticleSystemSimulationSpace.World;
        brake.limitX = sideLimit;
        brake.limitY = Mathf.Max(sideLimit, fallMaxSpeed);
        brake.limitZ = sideLimit;
        brake.dampen = dampen;

        ConfigureNoise(ps, 0.12f, 0.7f, 0.3f);
        ps.Play();
        return ps;
    }

    static void ConfigureLimit(ParticleSystem ps, float limit, float dampen)
    {
        var brake = ps.limitVelocityOverLifetime;
        brake.enabled = true;
        brake.limit = limit;
        brake.dampen = dampen;
    }

    static void ConfigureNoise(ParticleSystem ps, float strength, float frequency, float scrollSpeed)
    {
        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = new ParticleSystem.MinMaxCurve(strength, new AnimationCurve(
            new Keyframe(0f, 0f), new Keyframe(0.15f, 0.2f),
            new Keyframe(0.45f, 1f), new Keyframe(1f, 0.7f)));
        noise.frequency = frequency;
        noise.scrollSpeed = scrollSpeed;
        noise.octaveCount = 2;
        noise.damping = false;
        noise.quality = ParticleSystemNoiseQuality.Medium;
    }

    static void ConfigureLift(ParticleSystem ps, float lift)
    {
        var force = ps.forceOverLifetime;
        force.enabled = true;
        force.space = ParticleSystemSimulationSpace.World;
        force.x = new ParticleSystem.MinMaxCurve(0f);
        force.y = new ParticleSystem.MinMaxCurve(lift);
        force.z = new ParticleSystem.MinMaxCurve(0f);
    }
}