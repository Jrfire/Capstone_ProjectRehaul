using UnityEngine;

/// <summary>
/// Makes some street lamps behave like broken ones: steady periods broken by bursts of rapid on/off
/// flicker and occasional dark spells. Which lamps are broken is decided from the lamp's world position,
/// so every peer agrees without networking; the flicker timing itself is local.
/// </summary>
[DisallowMultipleComponent]
public sealed class BrokenLightFlicker : MonoBehaviour
{
    public enum BrokenMode { Random, Always, Never }

    [Tooltip("Lights controlled by this lamp (empty = every child Light).")]
    [SerializeField] private Light[] lights = new Light[0];
    [Tooltip("Glowing bulb renderers dimmed with the light (their material's _BaseColor is scaled).")]
    [SerializeField] private Renderer[] bulbs = new Renderer[0];
    [Tooltip("Random uses Broken Chance with a position-based roll that matches on every peer.")]
    [SerializeField] private BrokenMode mode = BrokenMode.Random;
    [SerializeField, Range(0f, 1f)] private float brokenChance = 0.3f;

    [Header("Broken behaviour")]
    [Tooltip("Seconds the lamp stays steadily lit between flicker bursts.")]
    [SerializeField] private Vector2 steadySeconds = new Vector2(1.5f, 7f);
    [Tooltip("Length of a flicker burst in seconds.")]
    [SerializeField] private Vector2 burstSeconds = new Vector2(0.3f, 1.6f);
    [Tooltip("Seconds each on/off step lasts during a burst.")]
    [SerializeField] private Vector2 burstStepSeconds = new Vector2(0.03f, 0.14f);
    [Tooltip("Brightness of the dim steps of a burst (0 = fully off).")]
    [SerializeField, Range(0f, 1f)] private float burstLowLevel = 0.05f;
    [Tooltip("Chance that a burst ends in a dark spell instead of relighting.")]
    [SerializeField, Range(0f, 1f)] private float darkChance = 0.3f;
    [SerializeField] private Vector2 darkSeconds = new Vector2(0.8f, 4f);
    [Tooltip("Slight buzzing variation while steadily lit (fraction of the intensity).")]
    [SerializeField, Range(0f, 0.5f)] private float steadyHum = 0.06f;

    private enum Phase { Steady, Burst, Dark }

    private float[] baseIntensities;
    private Color[] bulbColors;
    private MaterialPropertyBlock block;
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private System.Random random;
    private Phase phase;
    private float phaseEnd;
    private float nextStep;
    private bool stepOn = true;

    public bool IsBroken { get; private set; }
    /// <summary>Current brightness multiplier, 0..1 (1 = fully lit).</summary>
    public float Level { get; private set; } = 1f;

    /// <summary>Deterministic 0..1 roll from a world position rounded to 0.1 m, the same on every peer.</summary>
    public static float PositionRoll(Vector3 position)
    {
        unchecked
        {
            int x = Mathf.RoundToInt(position.x * 10f);
            int y = Mathf.RoundToInt(position.y * 10f);
            int z = Mathf.RoundToInt(position.z * 10f);
            uint h = 2166136261u;
            h = (h ^ (uint)x) * 16777619u;
            h = (h ^ (uint)y) * 16777619u;
            h = (h ^ (uint)z) * 16777619u;
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }

    private void Start()
    {
        if (lights == null || lights.Length == 0)
            lights = GetComponentsInChildren<Light>(true);
        baseIntensities = new float[lights.Length];
        for (int i = 0; i < lights.Length; i++)
            baseIntensities[i] = lights[i] != null ? lights[i].intensity : 0f;
        bulbs ??= new Renderer[0];
        bulbColors = new Color[bulbs.Length];
        for (int i = 0; i < bulbs.Length; i++)
            bulbColors[i] = bulbs[i] != null && bulbs[i].sharedMaterial != null && bulbs[i].sharedMaterial.HasProperty(BaseColorId)
                ? bulbs[i].sharedMaterial.GetColor(BaseColorId) : Color.white;
        block = new MaterialPropertyBlock();

        float roll = PositionRoll(transform.position);
        IsBroken = mode == BrokenMode.Always || (mode == BrokenMode.Random && roll < brokenChance);
        random = new System.Random(Mathf.RoundToInt(roll * 1000000f) + GetInstanceID());
        EnterSteady(Time.time);
    }

    private void OnDisable() => Apply(1f);

    private void Update()
    {
        if (!IsBroken || baseIntensities == null)
            return;
        float now = Time.time;
        switch (phase)
        {
            case Phase.Steady:
                if (now >= phaseEnd)
                {
                    phase = Phase.Burst;
                    phaseEnd = now + Range(burstSeconds);
                    stepOn = false;
                    nextStep = now + Range(burstStepSeconds);
                    Apply(burstLowLevel);
                    return;
                }
                Apply(1f - steadyHum * Mathf.PerlinNoise(now * 9f, transform.position.x));
                break;
            case Phase.Burst:
                if (now >= phaseEnd)
                {
                    if (random.NextDouble() < darkChance)
                    {
                        phase = Phase.Dark;
                        phaseEnd = now + Range(darkSeconds);
                        Apply(0f);
                    }
                    else
                        EnterSteady(now);
                    return;
                }
                if (now >= nextStep)
                {
                    stepOn = !stepOn;
                    nextStep = now + Range(burstStepSeconds);
                    Apply(stepOn ? 0.6f + 0.4f * (float)random.NextDouble() : burstLowLevel);
                }
                break;
            case Phase.Dark:
                if (now >= phaseEnd)
                    EnterSteady(now);
                break;
        }
    }

    private void EnterSteady(float now)
    {
        phase = Phase.Steady;
        phaseEnd = now + Range(steadySeconds);
        Apply(1f);
    }

    private float Range(Vector2 range) =>
        Mathf.Lerp(Mathf.Min(range.x, range.y), Mathf.Max(range.x, range.y), (float)random.NextDouble());

    private void Apply(float level)
    {
        Level = level;
        if (baseIntensities == null)
            return;
        for (int i = 0; i < lights.Length; i++)
        {
            if (lights[i] == null)
                continue;
            lights[i].intensity = baseIntensities[i] * level;
            lights[i].enabled = level > 0.001f;
        }
        for (int i = 0; i < bulbs.Length; i++)
        {
            if (bulbs[i] == null)
                continue;
            Color color = bulbColors[i] * Mathf.Max(level, 0.04f);
            color.a = bulbColors[i].a;
            bulbs[i].GetPropertyBlock(block);
            block.SetColor(BaseColorId, color);
            bulbs[i].SetPropertyBlock(block);
        }
    }
}
