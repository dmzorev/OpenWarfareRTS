using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Godot.Rendering;

public sealed partial class CombatEffectsView
{
    private const float BubbleDepthOffset = 0.89f;
    private const int BubbleLifetime = 14, MaxBubbles = 4096;
    private readonly record struct Bubble(Vector3 Position, float Size, double Start);
    private readonly List<Bubble> _bubbleTrail = [];

    private static ColoredMeshBatch CreateBubbles()
    {
        var texture = new GradientTexture2D
        {
            Width = 24, Height = 24, Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new(0.5f, 0.5f), FillTo = new(1, 0.5f),
            Gradient = new Gradient
            {
                Offsets = [0, 0.52f, 0.75f, 1],
                Colors = [new(1, 1, 1, 0.20f), new(1, 1, 1, 0.25f), Colors.White, new(1, 1, 1, 0)]
            }
        };
        var material = new StandardMaterial3D
        {
            AlbedoTexture = texture, BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, BillboardKeepScale = true,
            VertexColorUseAsAlbedo = true, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
        return new(new QuadMesh { Size = Vector2.One }, "TorpedoBubbles", material);
    }

    private void EmitBubbles(Vector3 previous, Vector3 current, Vector3 forward, float halfLength, long projectile, long tick)
    {
        if (_bubbleTrail.Count > MaxBubbles - 3 || previous.DistanceSquaredTo(current) < 0.0025f) return;
        var lateral = forward.Cross(Vector3.Up).Normalized();
        for (int i = 0; i < 3; i++)
        {
            float phase = (i + 1) / 4f;
            int variation = (int)((projectile * 13 + tick * 7 + i * 19) & 31);
            var point = previous.Lerp(current, phase) - forward * (halfLength + 0.04f) +
                lateral * ((variation - 15.5f) * 0.008f);
            _bubbleTrail.Add(new(point, 0.087f + variation * 0.0022f, tick + phase));
        }
    }

    private void PublishBubbles(double time, FrameExchange.FrameLease? observation)
    {
        if (_bubbles is not { } batch) return;
        batch.Clear();
        int write = 0;
        for (int read = 0; read < _bubbleTrail.Count; read++)
        {
            var bubble = _bubbleTrail[read];
            float age = (float)((time - bubble.Start) / BubbleLifetime);
            if (age >= 1) continue;
            _bubbleTrail[write++] = bubble;
            if (age < 0 || !Visible(bubble.Position)) continue;
            float size = bubble.Size * (1 + age);
            batch.Add(bubble.Position + Vector3.Up * (age * 0.23f), Vector3.One * size,
                0, new Color(0.71f, 0.93f, 1, 0.83f * (1 - age)));
        }
        if (write < _bubbleTrail.Count) _bubbleTrail.RemoveRange(write, _bubbleTrail.Count - write);
        batch.Publish();

        bool Visible(Vector3 position)
        {
            if (observation is not { FogCellSize: > 0 } fog) return true;
            position -= _overlayOffset * (1 - BubbleDepthOffset);
            int x = (int)(position.X * 1024), y = (int)(position.Z * 1024);
            return (uint)x < fog.FogWidth && (uint)y < fog.FogDepth &&
                fog.FogStates[y / fog.FogCellSize * fog.FogColumns + x / fog.FogCellSize] == CellVisibility.Visible;
        }
    }
}
