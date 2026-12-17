using System.Numerics;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Short-lived bursts from actual wheel travel. No simulation RNG or unit nodes.</summary>
internal sealed class GroundSpray(Func<Vector3, GroundSpray.Surface> sample)
{
    internal enum Kind { Dust, Sand, Mud }
    internal readonly record struct Surface(float Height, Kind Material, float Strength);
    internal readonly record struct Burst(Vector3 Origin, Vector2 Direction, Vector2 Side,
        Kind Material, float Power, float Seed, double Start);

    internal const int Capacity = 2048;
    private readonly Burst[] _live = new Burst[Capacity];
    private int _count;
    private float _dt;
    private uint _viewer;
    internal double Time { get; private set; }
    internal ReadOnlySpan<Burst> Active => _live.AsSpan(0, _count);

    // Moisture is local to the root. The signed shore distance is positive in water.
    internal static Surface Soil(float height, float moisture, float sand, float loose,
        float shore = -4, float beachWidth = 0)
    {
        if (loose <= 0 || shore >= 0) return default;
        float beach = beachWidth > 0 ? Math.Clamp((beachWidth + shore) * 2 + .5f, 0, 1) : 0;
        float soak = Math.Clamp(1 + shore / .83f, 0, 1);
        float wet = Math.Max(moisture, soak);
        if (soak > .16f || (moisture > .62f && beach < .35f))
            return new(height, Kind.Mud, loose * (.55f + .45f * wet));
        if (Math.Max(sand, beach) > .35f)
            return new(height, Kind.Sand, loose * (.64f + .36f * Math.Max(sand, beach)));
        return new(height, Kind.Dust, loose * Math.Clamp(1.34f - moisture * 1.5f, .22f, 1));
    }

    internal void Begin(uint viewer, double seconds)
    {
        _dt = (float)(seconds - Time);
        if (_viewer != viewer || _dt < 0 || _dt > 1)
        {
            _count = 0;
            _dt = 0;
        }
        _viewer = viewer;
        Time = seconds;
        if (_dt == 0) return;
        int keep = 0;
        for (int i = 0; i < _count; i++)
        {
            ref readonly var b = ref _live[i];
            float life = b.Material == Kind.Dust ? 1f : .65f;
            if (Time - b.Start < life) _live[keep++] = b;
        }
        _count = keep;
    }

    internal void Observe(ref float travel, float height, Vector2 contact, Vector2 step,
        Vector2 side, float width, bool wheels)
    {
        if (_dt <= 0 || step == default || _count == Capacity) return;
        float distance = step.Length();
        float speed = distance / _dt;
        if (speed < .18f) return;
        float spacing = Math.Clamp(width * (wheels ? 1.56f : 1.23f), .14f, .32f);
        travel += distance;
        if (travel < spacing) return;
        var heading = step / distance;
        // Eject at the trailing edge, also in reverse. Backdate intermediate
        // samples within a frame so fast movement leaves a continuous trail.
        float rear = Math.Min(.45f, width * 2.45f);
        float force = Math.Clamp((speed - .15f) / 2.85f, .05f, 1.12f);
        while (travel >= spacing)
        {
            travel -= spacing;
            if (_count == Capacity || travel / speed > .55f) continue;
            var point = contact - heading * (rear + travel);
            var ground = sample(new(point.X, height, point.Y));
            float power = force * ground.Strength;
            if (power < .06f) continue;
            // Small position-dependent variations keep the two tracks out of sync.
            float seed = point.X * 17.73f + point.Y * 11.31f;
            _live[_count++] = new(new(point.X, ground.Height + .025f, point.Y), heading, side,
                ground.Material, power, seed - MathF.Floor(seed), Time - travel / speed);
        }
    }
}
