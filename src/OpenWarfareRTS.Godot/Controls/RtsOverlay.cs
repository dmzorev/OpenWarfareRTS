using Godot;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Rendering;

namespace OpenWarfareRTS.Godot.Controls;

public enum RtsCursor { Default, Select, Inspect, Move, AdjustedMove, Attack, Unavailable, Repair, Enter, Unload, Defend, ForceFire, Rally }

/// <summary>Animated vector cursors and marquee; UI time intentionally continues while the match is paused.</summary>
public partial class RtsOverlay : Control
{
    internal Control WorldAnnotations { get; } = new() { Name = "WorldAnnotations", MouseFilter = MouseFilterEnum.Ignore };
    public Vector2 Pointer { get; set; }
    public RtsCursor Cursor { get; set; }
    public Rect2? Marquee { get; set; }
    public string? CustomCursor { get; set; }
    public bool ShowCursor { get; set; } = true;
    public Vector2? Rally { get; set; }
    public Vector2? RallyExit { get; set; }
    public List<(Rect2 Bounds, float Fraction)> HealthBars { get; } = [];
    public List<(Rect2 Bounds, float Fraction)> UpgradeBars { get; } = [];
    public List<(Rect2 Bounds, float Fraction, Color Color)> CaptureBars { get; } = [];
    public Texture2D? RadarAtlas { get; set; }
    public ContactDisplayStyle RadarStyle { get; set; } = ContactDisplayStyle.BuildingModels;
    public List<(ContactKnowledge Contact, Vector2 Position)> RadarContacts { get; } = [];
    private sealed record CursorStyle(Color Color, float Radius, SpriteFrames? Frames, string Sequence, Vector2 Hotspot);
    private readonly System.Collections.Generic.Dictionary<string, CursorStyle> _custom = new(StringComparer.Ordinal);
    public void RegisterCursor(string id, Color color, float radius = 12, SpriteFrames? frames = null, string sequence = "stand", Vector2 hotspot = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (radius < 1 || radius > 128 || frames is not null && (!frames.HasAnimation(sequence) || frames.GetFrameCount(sequence) == 0)) throw new ArgumentException("Invalid custom cursor.");
        _custom[id] = new(color, radius, frames, sequence, hotspot);
    }
    public List<(Vector2[] Points, Color Color)> FieldRings { get; } = [];
    public int FieldRingCount { get; set; }
    public Rect2 FieldBounds { get; set; }
    private float _time;
    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        WorldAnnotations.Draw += DrawWorldAnnotations;
    }

    public override void _Process(double delta)
    {
        _time += (float)delta;
        WorldAnnotations.QueueRedraw();
        QueueRedraw();
    }

    private void DrawProgressBar(Rect2 bounds, float fraction, Color color)
    {
        WorldAnnotations.DrawRect(bounds, new Color("#101710"));
        var fill = bounds.Grow(-1);
        fill.Size *= new Vector2(fraction, 1);
        if (fill.HasArea()) WorldAnnotations.DrawRect(fill, color);
    }

    private void DrawWorldAnnotations()
    {
        var world = WorldAnnotations;
        for (int i = 0; i < FieldRingCount; i++)
            for (int segment = 1; segment < FieldRings[i].Points.Length; segment++)
                if (FieldBounds.HasPoint(FieldRings[i].Points[segment - 1]) && FieldBounds.HasPoint(FieldRings[i].Points[segment]))
                    world.DrawLine(FieldRings[i].Points[segment - 1], FieldRings[i].Points[segment], FieldRings[i].Color, 1.5f, true);
        if (RadarAtlas is { } atlas)
        {
            float tile = atlas.GetWidth() / 5f;
            foreach (var (contact, position) in RadarContacts)
            {
                if (contact.Class == ContactClass.Munition)
                {
                    var tint = new Color("#9de2ff");
                    world.DrawArc(position, 11, 0, Mathf.Tau, 24, tint, 1, true);
                    world.DrawColoredPolygon([position + new Vector2(-3, -6), position + new Vector2(3, -6),
                        position + new Vector2(6, -4), position + new Vector2(3, 0), position + new Vector2(2, 4),
                        position + new Vector2(0, 7), position + new Vector2(-2, 4), position + new Vector2(-3, 0),
                        position + new Vector2(-6, -4)], tint);
                    foreach (var axis in new Vector2[] { Vector2.Up, Vector2.Down, Vector2.Left, Vector2.Right })
                        world.DrawLine(position + axis * 8, position + axis * 13, tint, 1, true);
                    continue;
                }
                if (ContactDisplay.ShowsModel(contact, RadarStyle)) continue;
                const float size = 44;
                var center = position;
                var region = new Rect2((int)contact.Class * tile, (atlas.GetHeight() - tile) / 2, tile, tile);
                world.DrawTextureRectRegion(atlas, new Rect2(center - Vector2.One * size / 2, Vector2.One * size), region);
            }
        }
        foreach (var (bounds, fraction) in HealthBars)
        {
            DrawProgressBar(bounds, fraction, fraction > 0.5f ? new Color("#91cf56") : fraction > 0.25f ? new Color("#e6bb53") : new Color("#e36548"));
        }
        foreach (var (bounds, fraction) in UpgradeBars)
            DrawProgressBar(bounds, fraction, new Color("#75c8ff"));
        foreach (var (bounds, fraction, team) in CaptureBars)
            DrawProgressBar(bounds, fraction, team);
        if (Marquee is { } box)
        {
            world.DrawRect(box, new Color(0.2f, 0.8f, 1, 0.12f));
            world.DrawRect(box, new Color(0.4f, 0.9f, 1), false, 1.5f);
        }
        if (Rally is { } rally)
        {
            if (RallyExit is { } exit) world.DrawLine(exit, rally, new Color(0.3f, 1, 0.3f, 0.7f), 1.5f, true);
            world.DrawLine(rally, rally + new Vector2(0, -24), Colors.LimeGreen, 2);
            world.DrawColoredPolygon([rally + new Vector2(0, -24), rally + new Vector2(15, -18), rally + new Vector2(0, -12)], Colors.LimeGreen);
        }
    }

    public override void _Draw()
    {
        if (!ShowCursor) return;
        if (CustomCursor is { } id && _custom.TryGetValue(id, out var custom))
        {
            if (custom.Frames is { } frames)
            {
                float total = 0; for (int f = 0; f < frames.GetFrameCount(custom.Sequence); f++) total += frames.GetFrameDuration(custom.Sequence, f);
                float phase = (_time * (float)frames.GetAnimationSpeed(custom.Sequence)) % total; int frame = 0;
                while (frame < frames.GetFrameCount(custom.Sequence) - 1 && phase >= frames.GetFrameDuration(custom.Sequence, frame)) { phase -= frames.GetFrameDuration(custom.Sequence, frame); frame++; }
                DrawTexture(frames.GetFrameTexture(custom.Sequence, frame), Pointer - custom.Hotspot);
            }
            else
            { DrawArc(Pointer, custom.Radius + MathF.Sin(_time * 6), _time, _time + MathF.Tau * 0.85f, 40, custom.Color, 2, true);
                DrawLine(Pointer - new Vector2(5, 0), Pointer + new Vector2(5, 0), custom.Color, 2); DrawLine(Pointer - new Vector2(0, 5), Pointer + new Vector2(0, 5), custom.Color, 2); }
            return;
        }
        Vector2 p = Pointer; float pulse = 0.5f + MathF.Sin(_time * 6) * 0.5f;
        var color = Cursor switch
        { RtsCursor.Repair => new Color(0.2f, 1, 0.6f), RtsCursor.Attack => new Color(1, 0.25f, 0.18f), RtsCursor.Unavailable => new Color(1, 0.35f, 0.3f),
            RtsCursor.AdjustedMove or RtsCursor.ForceFire => new Color(1, 0.77f, 0.25f), RtsCursor.Move => new Color(0.35f, 1, 0.55f),
            RtsCursor.Select => new Color(0.3f, 0.85f, 1), _ => Colors.White };
        if (Cursor == RtsCursor.Rally)
        {
            DrawLine(p + new Vector2(0, 10), p + new Vector2(0, -10), Colors.LimeGreen, 2, true);
            DrawColoredPolygon([p + new Vector2(0, -10), p + new Vector2(12, -6), p + new Vector2(0, -2)], Colors.LimeGreen);
        }
        else if (Cursor == RtsCursor.Defend)
        {
            DrawPolyline([p + new Vector2(0, -10), p + new Vector2(8, -7), p + new Vector2(8, 1),
                p + new Vector2(5, 6), p + new Vector2(0, 10), p + new Vector2(-5, 6),
                p + new Vector2(-8, 1), p + new Vector2(-8, -7), p + new Vector2(0, -10)],
                new Color(0.35f, 0.9f, 1), 2, true);
        }
        else if (Cursor is RtsCursor.Enter or RtsCursor.Unload)
        {
            color = Cursor == RtsCursor.Enter ? new(0.3f, 0.95f, 0.75f) : new(1, 0.78f, 0.28f);
            DrawRect(new Rect2(p - new Vector2(8, 9), new Vector2(16, 18)), color, false, 2);
            float direction = Cursor == RtsCursor.Enter ? 1 : -1;
            Vector2 tip = p + new Vector2(direction * (5 + pulse * 7) - 7, 0);
            DrawPolyline([tip + new Vector2(-direction * 5, -4), tip, tip + new Vector2(-direction * 5, 4)], color, 2, true);
            DrawLine(tip, tip - new Vector2(direction * 10, 0), color, 2, true);
        }
        else if (Cursor is RtsCursor.Default or RtsCursor.Select or RtsCursor.Inspect)
        {
            Vector2[] arrow = [p, p + new Vector2(0, 23), p + new Vector2(6, 17), p + new Vector2(11, 28), p + new Vector2(15, 26), p + new Vector2(10, 15), p + new Vector2(20, 15)];
            DrawColoredPolygon(arrow, new Color(0.02f, 0.04f, 0.06f, 0.95f)); DrawPolyline([.. arrow, arrow[0]], color, 1.5f, true);
            if (Cursor != RtsCursor.Default) DrawArc(p + new Vector2(21, 6), 5 + pulse, _time, _time + MathF.PI * 1.5f, 16, color, 1.5f, true);
        }
        else if (Cursor == RtsCursor.Unavailable)
        { DrawArc(p, 10 + pulse, 0, MathF.Tau, 32, color, 2, true); DrawLine(p + new Vector2(-7, 7), p + new Vector2(7, -7), color, 2, true); }
        else
        {
            DrawArc(p, 8 + pulse * 2, _time, _time + MathF.PI * 1.5f, 24, color, 1.5f, true);
            for (int d = 0; d < 4; d++)
            {
                var direction = Vector2.FromAngle(d * MathF.PI / 2);
                DrawLine(p + direction * 12, p + direction * (18 + pulse * 2), color, 2, true);
            }
            if (Cursor == RtsCursor.Repair) { DrawLine(p + new Vector2(-5, 0), p + new Vector2(5, 0), color, 3); DrawLine(p + new Vector2(0, -5), p + new Vector2(0, 5), color, 3); }
            else if (Cursor is RtsCursor.Attack or RtsCursor.ForceFire) { DrawLine(p - Vector2.One * 4, p + Vector2.One * 4, color, 1.5f); DrawLine(p + new Vector2(-4, 4), p + new Vector2(4, -4), color, 1.5f); }
            else { DrawLine(p + new Vector2(-4, -2), p + new Vector2(0, 3), color, 2); DrawLine(p + new Vector2(0, 3), p + new Vector2(6, -6), color, 2); }
            if (Cursor == RtsCursor.AdjustedMove) DrawString(ThemeDB.FallbackFont, p + new Vector2(15, 28), "↪", HorizontalAlignment.Left, -1, 20, color);
        }
    }
}
