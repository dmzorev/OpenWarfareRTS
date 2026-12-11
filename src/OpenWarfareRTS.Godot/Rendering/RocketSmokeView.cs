using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class RocketSmokeView
{
    private const int MaxSmokePuffs = 4096;
    private readonly record struct SmokePuff(Vector3 Position, WorldPosition GroundPoint, float Size, double Start, int Duration);
    private readonly List<SmokePuff> _puffs = [];
    private readonly ColoredMeshBatch _smoke = SmokeBatch();

    internal MultiMeshInstance3D Node => _smoke.Node;
    internal void Clear() => _puffs.Clear();

    private static ColoredMeshBatch SmokeBatch()
    {
        var texture = new GradientTexture2D
        {
            Width = 32, Height = 32, Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new(0.5f, 0.5f), FillTo = new(1, 0.5f),
            Gradient = new Gradient
            {
                Offsets = [0, 0.45f, 1],
                Colors = [Colors.White, new(1, 1, 1, 0.6f), new(1, 1, 1, 0)]
            }
        };
        var material = new StandardMaterial3D
        {
            AlbedoTexture = texture, BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, BillboardKeepScale = true,
            VertexColorUseAsAlbedo = true, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
        return new(new QuadMesh { Size = Vector2.One }, "RocketSmoke", material);
    }

    internal void Emit(Vector3 tail, WorldPosition groundPoint, EffectStyle style, double time)
    {
        if (_puffs.Count < MaxSmokePuffs) _puffs.Add(new(tail, groundPoint, (float)style.SmokeSize, time, style.SmokeTicks));
    }

    internal void Publish(double time, FrameExchange.FrameLease? observation)
    {
        _smoke.Clear();
        int write = 0;
        for (int read = 0; read < _puffs.Count; read++)
        {
            var puff = _puffs[read];
            float age = (float)((time - puff.Start) / puff.Duration);
            if (age >= 1) continue;
            _puffs[write++] = puff;
            if (!FiringEffectsView.Visible(observation, puff.GroundPoint)) continue;
            age = Math.Max(0, age);
            float size = puff.Size * (1 + age * 1.9f);
            var color = new Color(0.66f + 0.16f * (1 - age), 0.64f + 0.11f * (1 - age), 0.61f, 0.78f * (1 - age) * (1 - age));
            _smoke.Add(puff.Position + Vector3.Up * (age * puff.Size), Vector3.One * size, 0, color);
        }
        if (write < _puffs.Count) _puffs.RemoveRange(write, _puffs.Count - write);
        _smoke.Publish();
    }
}
