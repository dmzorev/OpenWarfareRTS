using System.Buffers.Binary;
using Godot;

namespace OpenWarfareRTS.Godot.Audio;

internal enum CombatCue
{
    Rifle, MachineGun, Cannon, Artillery, Rocket, HeavyRocket, Throw, Beam,
    ShellPass, RocketPass, Dirt, Metal, Water, Impact, Blast, RotaryCannon, GunnerSpin, GunnerShot, GunnerTail, PlasmaImpact, Flame
}

internal static class CombatSoundSamples
{
    private const int SampleRate = 24000;
    internal readonly record struct Sample(AudioStreamWav[] Clips, float Gain, float Range, int Priority);

    internal static Sample Build(CombatCue cue)
    {
        var (clip, gain, range, priority) = cue switch
        {
            CombatCue.Rifle => (Percussion(0.18f, 150, 0.39f, 1.1f, 0.04f), 0.15f, 21, 0),
            CombatCue.MachineGun => (Percussion(0.23f, 106, 0.70f, 1.0f, 0.055f), 0.18f, 24, 0),
            CombatCue.Flame => (Air(0.21f, 90, 53, 0.024f, 0.97f, 0.42f, tone: 0.05f), 0.22f, 23, 1),
            CombatCue.GunnerSpin => (Recording("gunner-spin"), 0.35f, 27, 1),
            CombatCue.GunnerShot => (Recording("gunner-shot-1"), 0.32f, 32, 1),
            CombatCue.GunnerTail => (Recording("gunner-tail"), 0.32f, 32, 0),
            CombatCue.RotaryCannon => (RotaryCannon(), 0.235f, 35, 1),
            CombatCue.Cannon => (Percussion(0.43f, 85, 1.30f, 0.82f, 0.085f), 0.32f, 37, 1),
            CombatCue.Artillery => (Percussion(0.69f, 61, 1.5f, 0.68f, 0.17f), 0.34f, 42, 1),
            CombatCue.Rocket => (Air(0.38f, 118, 91, 0.052f, 0.72f, 0.78f), 0.22f, 29, 1),
            CombatCue.HeavyRocket => (Air(0.65f, 74, 59, 0.11f, 1.4f, 0.78f), 0.28f, 38, 1),
            CombatCue.Throw => (Air(0.12f, 90, 60, 0.042f, 0.09f, 0.25f), 0.065f, 11, 0),
            CombatCue.Beam => (Air(0.19f, 620, 220, 0.025f, 0.05f, 0.08f, tone: 0.35f), 0.11f, 19, 0),
            CombatCue.ShellPass => (ShellWhistle(), 0.19f, 12, 1),
            CombatCue.RocketPass => (Air(0.40f, 180, 90, 0.092f, 0.37f, 0.55f), 0.17f, 13, 1),
            CombatCue.Dirt => (Percussion(0.13f, 180, 0.25f, 0.4f, 0.035f), 0.095f, 16, 0),
            CombatCue.Metal => (Percussion(0.19f, 260, 0.22f, 0.66f, 0.04f, ring: 1420), 0.12f, 18, 0),
            CombatCue.Water => (Air(0.48f, 85, 47, 0.05f, 0.36f, 0.73f), 0.25f, 26, 2),
            CombatCue.Impact => (Percussion(0.33f, 116, 0.79f, 0.73f, 0.079f, ring: 720), 0.24f, 27, 2),
            CombatCue.PlasmaImpact => (PlasmaImpact(), 0.32f, 39, 2),
            CombatCue.Blast => (Percussion(0.74f, 51, 1.6f, 0.65f, 0.19f), 0.38f, 43, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(cue))
        };
        AudioStreamWav[] clips = cue == CombatCue.GunnerShot
            ? [clip, Recording("gunner-shot-2"), Recording("gunner-shot-3"), Recording("gunner-shot-4"), Recording("gunner-shot-5")]
            : [clip];
        foreach (var sample in clips) sample.ResourceName = cue.ToString();
        return new(clips, gain, range, priority);
    }

    private static AudioStreamWav Recording(string name)
    {
        using var stream = typeof(CombatSoundSamples).Assembly.GetManifestResourceStream($"audio/{name}.wav")
            ?? throw new InvalidOperationException($"Missing combat sample {name}");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return AudioStreamWav.LoadFromBuffer(data);
    }

    // A short cluster blends consecutive shot events without a loop or a separate stop event.
    private static AudioStreamWav RotaryCannon() => Render(0.19f, (t, low, air) =>
    {
        float phase = t * 62.5f;
        float pulse = phase - MathF.Floor(phase);
        float decay = MathF.Exp(-Math.Max(0, t - 0.065f) / 0.033f);
        float crack = (1.45f * air + 0.55f * MathF.Sin(phase * Mathf.Tau * 3)) * MathF.Exp(-pulse * 6);
        float rumble = 2.4f * low + 0.56f * MathF.Sin(phase * Mathf.Tau) + 0.22f * MathF.Sin(phase * Mathf.Tau * 2);
        return (rumble + crack) * decay;
    });

    // A fast electrical discharge over a low pressure pulse, then two drifting resonances.
    private static AudioStreamWav PlasmaImpact()
    {
        float pressure = 0, sweep = 0, shimmer = 0;
        var echo = new float[SampleRate * 73 / 1000];
        int cursor = 0;
        return Render(0.74f, (t, low, air) =>
        {
            const float step = Mathf.Tau / SampleRate;
            pressure += step * (50 + 124 * MathF.Exp(-t / 0.042f));
            sweep += step * (163 + 1250 * MathF.Exp(-t / 0.038f));
            shimmer += step * (467 + 410 * MathF.Exp(-t / 0.11f));
            float arc = MathF.Sin(sweep + 1.65f * MathF.Sin(2.1f * sweep) * MathF.Exp(-t / 0.052f));
            float crack = (1.15f * air + 0.49f * arc) * MathF.Exp(-t / 0.059f);
            float thump = (0.86f * MathF.Sin(pressure) + 2.35f * low) * MathF.Exp(-t / 0.14f);
            float ring = MathF.Sin(shimmer) + 0.66f * MathF.Sin(shimmer * 1.013f);
            float tail = (0.24f * ring + 0.21f * air) * (1 - MathF.Exp(-t / 0.035f)) * MathF.Exp(-t / 0.22f);
            float reflection = echo[cursor];
            echo[cursor] = crack + tail + reflection * 0.34f;
            cursor = (cursor + 1) % echo.Length;
            return crack + thump + tail + reflection * 0.25f;
        });
    }

    private static AudioStreamWav Percussion(float duration, float frequency, float body, float crack, float decay, float ring = 0)
    {
        float phase = 0;
        return Render(duration, (t, low, air) =>
        {
            phase += Mathf.Tau * frequency * (0.50f + 0.50f * MathF.Exp(-t / 0.045f)) / SampleRate;
            float front = air * crack * MathF.Exp(-t / 0.009f);
            float pressure = (1.85f * low + 0.44f * MathF.Sin(phase)) * body * MathF.Exp(-t / decay);
            float dust = 0.25f * air * MathF.Exp(-t / (decay * 0.83f));
            float resonance = ring > 0
                ? 0.28f * MathF.Sin(Mathf.Tau * ring * t) * MathF.Exp(-t / 0.044f)
                : 0;
            return front + pressure + dust + resonance;
        });
    }

    private static AudioStreamWav Air(float duration, float startHz, float endHz, float swell, float body, float hiss, float tone = 0.15f)
    {
        float phase = 0;
        return Render(duration, (t, low, air) =>
        {
            float progress = t / duration;
            phase += Mathf.Tau * Mathf.Lerp(startHz, endHz, progress) / SampleRate;
            float envelope = (1 - MathF.Exp(-t / swell)) * MathF.Pow(1 - progress, 1.4f);
            float turbulence = 0.82f + 0.18f * MathF.Sin(t * 67 + low);
            return (low * body * 3 * turbulence + air * hiss + MathF.Sin(phase) * tone) * envelope;
        });
    }

    private static AudioStreamWav ShellWhistle()
    {
        const float duration = 0.40f;
        float resonator = 0, band = 0, phase = 0, drift = 0;
        return Render(duration, (t, low, air) =>
        {
            float progress = t / duration;
            drift += (air - drift) * 0.006f;
            float pitch = Mathf.Lerp(2400, 2150, Mathf.SmoothStep(0, 0.74f, progress)) + 160 * drift;
            phase += Mathf.Tau * pitch / SampleRate;
            float coefficient = 2 * MathF.Sin(Mathf.Pi * pitch / SampleRate);
            resonator += coefficient * band;
            band += coefficient * (air - resonator - 0.68f * band);

            float swell = Mathf.SmoothStep(0, 0.56f, progress);
            float release = 1 - Mathf.SmoothStep(0.69f, 1, progress);
            float whistle = MathF.Sin(phase) * (0.20f + 0.40f * drift);
            return (whistle + 0.59f * band + 0.21f * (air - low)) * swell * release;
        });
    }

    private static AudioStreamWav Render(float duration, Func<float, float, float, float> sample)
    {
        var random = new Random(unchecked((int)(SampleRate * duration)));
        int frames = (int)(SampleRate * duration);
        var pcm = new byte[frames * sizeof(short)];
        float low = 0, mid = 0;
        for (int i = 0; i < frames; i++)
        {
            float t = (float)i / SampleRate;
            float noise = random.NextSingle() * 2 - 1;
            low += (noise - low) * 0.049f;
            mid += (noise - mid) * 0.42f;
            float fade = Math.Min(1, t / 0.001f) * Math.Min(1, (duration - t) / 0.018f);
            float output = fade * MathF.Tanh(sample(t, low, 0.76f * mid + 0.24f * noise));
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * sizeof(short)), (short)(output * short.MaxValue));
        }
        return new() { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = SampleRate, Data = pcm };
    }
}
