using Godot;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>One transient marker per sender, shared by the world view and minimap.</summary>
internal sealed class MapPingOverlay
{
    private const float Lifetime = 5;
    private readonly record struct Marker(uint Player, Vector3 Point, Color Color, ulong Started);
    private readonly List<Marker> _markers = [];
    private readonly Control _world, _radar;
    private readonly TerminalMinimap _minimap;
    private readonly Camera3D _camera;
    private ulong _now;
    internal event Action<uint, WorldPosition>? Shown;

    internal void Clear()
    {
        _markers.Clear();
        _world.Hide();
        _radar.Hide();
    }

    internal MapPingOverlay(RtsOverlay overlay, TerminalMinimap minimap, Camera3D camera)
    {
        _minimap = minimap;
        _camera = camera;
        _world = Layer(overlay.WorldAnnotations, "WorldPings");
        _radar = Layer(minimap, "MinimapPings");
        _radar.ClipContents = true;
        _world.Draw += () => Draw(_world, false);
        _radar.Draw += () => Draw(_radar, true);
    }

    private static Control Layer(Control parent, string name)
    {
        var layer = new Control { Name = name, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        parent.AddChild(layer);
        layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        return layer;
    }

    internal static bool IsGesture(InputEventMouseButton click) =>
        click is { ButtonIndex: MouseButton.Left, AltPressed: true };

    internal void Show(uint player, WorldPosition point)
    {
        ulong now = Time.GetTicksMsec();
        int previous = _markers.FindIndex(m => m.Player == player);
        if (previous >= 0)
        {
            if (now - _markers[previous].Started < 700) return;
            _markers.RemoveAt(previous);
        }
        var position = new Vector3(point.X, point.Elevation, point.Y) / WorldPosition.UnitsPerCell;
        _markers.Add(new(player, position, _minimap.TeamColor(player).Lightened(0.18f), now));
        Update();
        Shown?.Invoke(player, point);
    }

    internal void Update()
    {
        if (_markers.Count == 0) return;
        _now = Time.GetTicksMsec();
        for (int i = _markers.Count - 1; i >= 0; i--)
            if (Age(_markers[i]) >= Lifetime) _markers.RemoveAt(i);
        _world.Visible = _radar.Visible = _markers.Count != 0;
        _world.QueueRedraw();
        _radar.QueueRedraw();
    }

    private float Age(Marker marker) => (_now - marker.Started) / 1000f;

    private void Draw(Control layer, bool miniature)
    {
        foreach (var marker in _markers)
        {
            var p = marker.Point;
            if (!miniature && _camera.IsPositionBehind(p)) continue;
            Vector2? center = miniature ? _minimap.ProjectPoint(new(p.X, p.Z)) : _camera.UnprojectPosition(p);
            if (center is not { } at) continue;
            float age = Age(marker), phase = age % 1, opacity = Math.Min(1, (Lifetime - age) * 2);
            var ink = new Color(new Color("#07161e"), opacity);
            var color = new Color(marker.Color, opacity);
            float radius = (miniature ? 5 : 11) * (1 + phase * 1.8f);
            layer.DrawArc(at, radius, 0, Mathf.Tau, 48, new Color(ink, opacity * (1 - phase)), 4, true);
            layer.DrawArc(at, radius, 0, Mathf.Tau, 48, new Color(color, opacity * (1 - phase)), 2, true);
            layer.DrawCircle(at, 5, ink);
            layer.DrawCircle(at, 3, color);
            if (miniature) continue;

            var badge = at + Vector2.Up * (33 + 3 * Mathf.Sin(age * Mathf.Tau * 2));
            layer.DrawLine(at, badge, ink, 5, true);
            layer.DrawLine(at, badge, color, 2, true);
            layer.DrawCircle(badge, 15, ink);
            layer.DrawArc(badge, 12, 0, Mathf.Tau, 32, color, 3, true);
            layer.DrawLine(badge + Vector2.Up * 7, badge + Vector2.Down, Colors.White with { A = opacity }, 3, true);
            layer.DrawCircle(badge + Vector2.Down * 6, 2, Colors.White with { A = opacity });
        }
    }
}
