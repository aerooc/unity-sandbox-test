using UnityEngine;

/// Egyetlen közös porrendszer az összes chunkhoz. Tedd a ScrapeDustFX objektumra.
[RequireComponent(typeof(ParticleSystem))]
public class ScrapeDustFX : MonoBehaviour
{
    public static ScrapeDustFX Instance { get; private set; }

    [SerializeField] Material dustMaterial;              // M_ConcreteDust
    [SerializeField] int dustLimit = 900;            // teljesítmény-plafon
    [SerializeField] Color greyA = new Color(1f, 1f, 1f, 0.34f);
    [SerializeField] Color greyB = new Color(0.9f, 0.9f, 0.9f, 0.22f);

    [SerializeField] float swirl = 1.1f;           // örvénylés erőssége
    [SerializeField] float liftForce = 0.2f;           // felemelkedés

    [SerializeField] TextAsset flipbookFile;             // DustFlipbook.bytes

    [SerializeField] float hazeAlpha = 0.11f;            // összemosó fátyol erőssége

    ParticleSystem ps;
    int emitCount;

    void Awake()
    {
        Instance = this;
        ps = GetComponent<ParticleSystem>();
        Configure();
    }

    void Configure()
    {
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.loop = true;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = dustLimit;
        main.startLifetime = new ParticleSystem.MinMaxCurve(3f, 6.5f);
        main.startRotation = new ParticleSystem.MinMaxCurve(-0.4f, 0.4f);  // a fény felül marad
        main.startColor = new ParticleSystem.MinMaxGradient(greyA, greyB);
        main.gravityModifier = 0f;

        var emission = ps.emission; emission.enabled = false;   // csak kódból
        var shape = ps.shape;       shape.enabled = false;

        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(3f, new AnimationCurve(
            new Keyframe(0f, 0.35f, 2.5f, 2.5f), new Keyframe(1f, 1f, 0f, 0f)));

        var fade = new Gradient();
        fade.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.08f),
                    new GradientAlphaKey(0.6f, 0.55f), new GradientAlphaKey(0f, 1f) });
        var col = ps.colorOverLifetime;
        col.enabled = true;
        col.color = fade;

        // 1. fázis: lamináris kisöprés, ami gyorsan lefékeződik
        var brake = ps.limitVelocityOverLifetime;
        brake.enabled = true;
        brake.limit = 0.3f;
        brake.dampen = 0.08f;                            // nagyobb = rövidebb söprés

        var rot = ps.rotationOverLifetime;
        rot.enabled = true;
        rot.z = new ParticleSystem.MinMaxCurve(-0.12f, 0.12f);

        // 2. fázis: a turbulencia csak később "kapcsol be"
        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = new ParticleSystem.MinMaxCurve(swirl, new AnimationCurve(
            new Keyframe(0f, 0f), new Keyframe(0.15f, 0.05f),
            new Keyframe(0.45f, 1f), new Keyframe(1f, 0.7f)));
        noise.frequency = 0.45f;
        noise.scrollSpeed = 0.4f;
        noise.octaveCount = 2;
        noise.damping = false;
        noise.quality = ParticleSystemNoiseQuality.Medium;

        // 3. fázis: lassan felemelkedik és elszáll
        var lift = ps.forceOverLifetime;
        lift.enabled = true;
        lift.space = ParticleSystemSimulationSpace.World;
        var zero = AnimationCurve.Constant(0f, 1f, 0f);
        lift.x = new ParticleSystem.MinMaxCurve(1f, zero);
        lift.y = new ParticleSystem.MinMaxCurve(liftForce, new AnimationCurve(
            new Keyframe(0f, 0f), new Keyframe(0.25f, 0f), new Keyframe(0.6f, 1f), new Keyframe(1f, 0.6f)));
        lift.z = new ParticleSystem.MinMaxCurve(1f, zero);

        var sheet = ps.textureSheetAnimation;            // 8x8-as gomolygás-animáció
        sheet.enabled = true;
        sheet.numTilesX = 8;
        sheet.numTilesY = 8;
        sheet.startFrame = new ParticleSystem.MinMaxCurve(0f, 0.08f);
        sheet.frameOverTime = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0f, 1f, 0.92f));

        var r = GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Billboard;
        r.sortMode = ParticleSystemSortMode.OldestInFront;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.maxParticleSize = 2f;
        r.flip = new Vector3(0.5f, 0f, 0f);             // fele tükrözve: kevésbé ismétlődik

        var mat = new Material(dustMaterial ? dustMaterial : r.sharedMaterial);
        var unlit = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (unlit) mat.shader = unlit;                   // a fény már bele van sütve a textúrába
        mat.SetColor("_BaseColor", Color.white);

        if (flipbookFile)
        {
            // közvetlenül a fájlból töltjük, így az import-beállítás nem ronthatja el az alfát
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
            tex.LoadImage(flipbookFile.bytes, true);
            mat.SetTexture("_BaseMap", tex);
        }
        else Debug.LogError("ScrapeDustFX: a Flipbook File mező üres (DustFlipbook.bytes).");

        // sima átmenet a képkockák között
        mat.EnableKeyword("_FLIPBOOKBLENDING_ON");
        mat.SetFloat("_FlipbookBlending", 1f);
        r.SetActiveVertexStreams(new System.Collections.Generic.List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position,
            ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV,
            ParticleSystemVertexStream.UV2,
            ParticleSystemVertexStream.AnimBlend
        });
        r.sharedMaterial = mat;

        ps.Play();
    }

    [SerializeField] float scrapeAlpha = 0.12f;          // a súrlódási por átlátszósága

    // súrlódási por: nagy és nagyon halvány, így nem látszanak külön pamacsok
    public void EmitSoft(Vector3 position, Vector3 velocity, float size)
    {
        var p = new ParticleSystem.EmitParams
        {
            position = position,
            velocity = velocity,
            startSize = size,
            startColor = new Color(0.96f, 0.96f, 0.95f, scrapeAlpha)
        };
        ps.Emit(p, 1);
    }

    public void Emit(Vector3 position, Vector3 velocity, float size)
    {
        var p = new ParticleSystem.EmitParams
        {
            position = position,
            velocity = velocity,
            startSize = size
        };
        ps.Emit(p, 1);

        // minden harmadik mellé egy nagy, halvány fátyol, ami összemossa a gomolyagokat
        if (++emitCount % 3 != 0) return;
        p.startSize = size * 2.2f;
        p.velocity = velocity * 0.6f;
        p.startColor = new Color(0.96f, 0.96f, 0.95f, hazeAlpha);
        ps.Emit(p, 1);
    }
}
