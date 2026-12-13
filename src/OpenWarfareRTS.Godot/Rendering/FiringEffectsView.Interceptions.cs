using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed partial class FiringEffectsView
{
    private const float InterceptionSeconds = 1.05f;
    private const int InterceptionBudget = 64;

    private readonly record struct ImpactKey(long Tick, WorldPosition Position, EntityId Source, int Mount)
    {
        internal ImpactKey(in WorldEvent value) : this(value.Tick, value.Position, value.Entity, value.Mount) { }
    }

    private readonly List<WorldEvent> _interceptions = new(InterceptionBudget);
    private readonly HashSet<ImpactKey> _interceptingImpacts = new(InterceptionBudget);

    internal void AcceptInterception(in WorldEvent value)
    {
        // An owner can receive the radar notification without seeing the explosion.
        if (value.Kind != WorldEventKind.ProjectileIntercepted || value.Impact is not { Airborne: true } ||
            _interceptions.Count == InterceptionBudget || !_interceptingImpacts.Add(new(value))) return;
        _interceptions.Add(value);
    }

    internal bool IsInterception(in WorldEvent impact) => _interceptingImpacts.Contains(new(impact));

    internal void ClearInterceptions()
    {
        _interceptions.Clear();
        _interceptingImpacts.Clear();
    }

    internal void DrawInterceptions(double time, int tickRate, Vector3 cameraBack, FrameExchange.FrameLease? observation,
        Vector3 overlay = default)
    {
        var screen = Billboard(cameraBack, Vector3.Right);
        int write = 0;
        for (int read = 0; read < _interceptions.Count; read++)
        {
            var value = _interceptions[read];
            float age = (float)((time - value.Tick) / tickRate);
            if (age >= InterceptionSeconds)
            {
                _interceptingImpacts.Remove(new(value));
                continue;
            }
            _interceptions[write++] = value;
            if (age < 0 || !Visible(observation, value.Position)) continue;

            var origin = new Vector3(value.Position.X, value.Position.Elevation, value.Position.Y) / WorldPosition.UnitsPerCell + overlay;
            if (age < 0.18f)
            {
                float phase = age / 0.18f;
                Cloud(origin, screen, 0.6f + phase * 1.55f, new(1, 0.61f, 0.26f, (1 - phase) * 0.91f));
                Cloud(origin, screen, 0.72f + phase * 0.44f, new(1, 0.97f, 0.82f, (1 - phase) * (1 - phase)));
            }
            float fade = 1 - age / InterceptionSeconds;
            Cloud(origin + Vector3.Up * (age * 0.20f), screen, 0.65f + age * 1.3f,
                new(0.25f, 0.23f, 0.22f, 0.62f * fade));

            float angle = value.ProjectileId % 43 * (Mathf.Tau / 43);
            for (int i = 0; i < 3 && _fragmentCount < FragmentBudget; i++, _fragmentCount++, angle += Mathf.Tau / 3)
            {
                var velocity = new Vector3(MathF.Cos(angle) * (1.3f + i * 0.7f), 0.53f - i * 0.29f,
                    MathF.Sin(angle) * (1.3f + i * 0.7f));
                var offset = FragmentOffset(velocity, age);
                if (!Visible(observation, OffsetGround(value.Position, offset))) continue;
                var heading = (velocity + Vector3.Down * (age * 4.8f)).Normalized();
                var orientation = Basis.LookingAt(heading, MathF.Abs(heading.Y) < 0.99f ? Vector3.Up : Vector3.Right) *
                    new Basis(Vector3.Back, angle + age * (6 + i * 3));
                var color = new Color(0.90f, 0.41f, 0.12f).Lerp(new Color(0.13f, 0.14f, 0.15f), Mathf.SmoothStep(0.05f, 0.48f, age));
                _impactFragments.Add(origin + offset, new(0.13f - i * 0.026f, 0.095f, 0.33f - i * 0.072f),
                    orientation, color with { A = Mathf.SmoothStep(0, 0.32f, fade) });
                for (int j = 1; j <= 3; j++)
                {
                    float earlier = age - j * 0.085f;
                    if (earlier <= 0) break;
                    var trail = FragmentOffset(velocity, earlier);
                    if (Visible(observation, OffsetGround(value.Position, trail)))
                        Cloud(origin + trail + Vector3.Up * (j * 0.09f), screen, 0.20f + j * 0.15f,
                            new(0.17f, 0.18f, 0.19f, 0.66f * fade * (1 - j * 0.16f)));
                }
            }
        }
        if (write < _interceptions.Count) _interceptions.RemoveRange(write, _interceptions.Count - write);
    }

    private static Vector3 FragmentOffset(Vector3 velocity, float age) => velocity * age + Vector3.Down * (2.4f * age * age);

    private static WorldPosition OffsetGround(WorldPosition point, Vector3 offset) => point with
    {
        X = point.X + (int)(offset.X * WorldPosition.UnitsPerCell),
        Y = point.Y + (int)(offset.Z * WorldPosition.UnitsPerCell)
    };
}
