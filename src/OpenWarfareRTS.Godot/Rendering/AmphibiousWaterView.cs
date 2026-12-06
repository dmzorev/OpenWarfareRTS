using Godot;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class AmphibiousWaterView
{
    private readonly record struct Splash(Vector2 Bow, Vector2 Direction, float Strength, double Time);
    private readonly record struct Contact(int Frame, bool Wet, Vector2 Direction, float Speed, Splash? Spray);

    private const float EntryImmersion = 0.18f;
    private const float SplashLifetime = 0.42f;
    private const float WakeSpeed = 0.18f;
    private readonly ColoredMeshBatch _ripples, _wakes, _spray;
    private readonly Dictionary<EntityId, Contact> _contacts = [];
    private readonly List<EntityId> _missing = [];
    private double _time;
    private int _frame;
    private float _speedBlend;

    internal Node3D Node { get; } = new() { Name = "AmphibiousWater" };
    internal ShaderMaterial[] Materials { get; }

    internal AmphibiousWaterView(Texture2D coast, Vector2 mapSize)
    {
        var shader = GD.Load<Shader>("res://shaders/amphibious_water.gdshader");
        Materials = [Material(0), Material(1), Material(2)];
        _ripples = new(new PlaneMesh { Size = Vector2.One }, "HullRipples", Materials[0]);
        _wakes = new(new PlaneMesh { Size = Vector2.One }, "Wakes", Materials[1]);
        _spray = new(new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 6, Rings = 3 }, "EntrySpray", Materials[2]);
        foreach (var batch in new[] { _ripples, _wakes, _spray })
        {
            batch.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            Node.AddChild(batch.Node);
        }

        ShaderMaterial Material(int pattern)
        {
            var material = new ShaderMaterial { Shader = shader, RenderPriority = pattern == 2 ? 0 : -2 };
            material.SetShaderParameter("coast", coast);
            material.SetShaderParameter("map_size", mapSize);
            material.SetShaderParameter("pattern", pattern);
            return material;
        }
    }

    internal void Reset() => _contacts.Clear();

    internal void BeginFrame(double time)
    {
        double delta = time - _time;
        if (delta < 0) Reset();
        _speedBlend = 1 - MathF.Exp(-14 * (float)Math.Max(0, delta));
        _time = time;
        _frame++;
        _ripples.Clear();
        _wakes.Clear();
        _spray.Clear();
    }

    internal void Add(EntityId id, Vector2 center, Vector2 forward, Vector2 velocity, float immersion, float halfLength, float halfWidth)
    {
        bool seen = _contacts.TryGetValue(id, out var previous);
        bool wet = immersion >= (previous.Wet ? 0.065f : EntryImmersion);
        float speed = velocity.Length();
        Vector2 direction = speed > WakeSpeed ? velocity / speed : seen ? previous.Direction : forward;
        float wakeSpeed = seen ? Mathf.Lerp(previous.Speed, speed, _speedBlend) : speed;
        Splash? spray = previous.Spray is { } active && _time - active.Time < SplashLifetime ? active : null;
        if (seen && !previous.Wet && wet && immersion < 0.85f && speed > 0.32f)
            spray = new Splash(center + direction * (halfLength * 1.15f), direction, Math.Clamp(speed / 2.8f, 0.4f, 1f), _time);
        _contacts[id] = new(_frame, wet, direction, wakeSpeed, spray);

        float water = Mathf.SmoothStep(0.06f, 0.76f, immersion);
        if (water > 0)
        {
            float strength = Mathf.SmoothStep(WakeSpeed, 3.2f, wakeSpeed);
            _ripples.Add(new Vector3(center.X, 0.026f, center.Y), new(halfWidth * 3.3f, 1, halfLength * 3.1f),
                Angle(forward), new Color(1, 1, 1, water * (0.25f + 0.13f * strength)));
            if (strength > 0)
            {
                float length = Math.Clamp(wakeSpeed * 0.95f, 0.25f, 3.4f);
                var middle = center - direction * (halfLength * 0.7f + length * 0.5f);
                _wakes.Add(new Vector3(middle.X, 0.029f, middle.Y), new(halfWidth * 1.7f + length * 0.68f, 1, length),
                    Angle(direction), new Color(1, 1, 1, water * strength * 0.74f));
            }
        }

        if (spray is { } splash) AddSpray(splash);

        // The local -Z axis of each mesh faces forward along the hull or velocity.
        static float Angle(Vector2 facing) => MathF.Atan2(-facing.X, -facing.Y);
    }

    private void AddSpray(Splash splash)
    {
        float age = (float)((_time - splash.Time) / SplashLifetime);
        float alpha = (1 - age) * Mathf.SmoothStep(0, 0.12f, age) * (0.60f + 0.23f * splash.Strength);
        if (alpha <= 0) return;
        Vector2 right = new(-splash.Direction.Y, splash.Direction.X);
        for (int i = 0; i < 6; i++)
        {
            int row = i / 2;
            int side = i % 2 == 0 ? -1 : 1;
            var point = splash.Bow + splash.Direction * (0.08f + age * (0.38f - row * 0.12f)) +
                right * side * (0.16f + row * 0.10f + age * 0.36f);
            float lift = age * (1 - age) * (0.82f + row * 0.22f) * splash.Strength;
            float size = (0.084f - row * 0.015f) * (1 - age * 0.56f);
            _spray.Add(new Vector3(point.X, 0.032f + lift, point.Y), new(size, size * 1.65f, size), 0,
                new Color(1, 1, 1, alpha));
        }
    }

    internal void Publish()
    {
        _missing.Clear();
        foreach (var (id, contact) in _contacts)
            if (contact.Frame != _frame) _missing.Add(id);
        foreach (var id in _missing) _contacts.Remove(id);
        _ripples.Publish();
        _wakes.Publish();
        _spray.Publish();
    }
}
