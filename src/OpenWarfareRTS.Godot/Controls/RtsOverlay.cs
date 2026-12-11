using Godot;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Rendering;

namespace OpenWarfareRTS.Godot.Controls;

public enum RtsCursor
{
    Default, Select, Inspect, Move, AdjustedMove, Attack, AttackMove, Unavailable,
    Repair, Enter, Unload, Defend, ForceFire, Rally, Patrol, Follow, Build, Harvest,
    Upgrade, Capture, Grenade, Ability
}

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
    private sealed record CursorStyle(Color Color, float Radius, SpriteFrames? Frames, string Sequence, Vector2 Hotspot, RtsCursor Symbol);
    private readonly System.Collections.Generic.Dictionary<string, CursorStyle> _custom = new(StringComparer.Ordinal);
    public void RegisterCursor(string id, Color color, float radius = 12, SpriteFrames? frames = null, string sequence = "stand",
        Vector2 hotspot = default, RtsCursor symbol = RtsCursor.Ability)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (radius < 1 || radius > 128 || frames is not null && (!frames.HasAnimation(sequence) || frames.GetFrameCount(sequence) == 0)) throw new ArgumentException("Invalid custom cursor.");
        _custom[id] = new(color, radius, frames, sequence, hotspot, symbol);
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

    private static readonly Color CursorOutline = new("#111a1e");
    private static readonly Vector2[] PointerArrow = [new(0, 0), new(1, 21), new(7, 15), new(12, 23), new(16, 21), new(11, 13), new(19, 12)];

    public static Color CursorColor(RtsCursor cursor) => cursor switch
    {
        RtsCursor.Move => new("#aaf489"),
        RtsCursor.AdjustedMove or RtsCursor.AttackMove or RtsCursor.ForceFire or RtsCursor.Unload or RtsCursor.Grenade => new("#ffd483"),
        RtsCursor.Attack or RtsCursor.Unavailable => new("#ff8b79"),
        RtsCursor.Select or RtsCursor.Build or RtsCursor.Defend or RtsCursor.Follow or RtsCursor.Patrol => new("#99ecff"),
        RtsCursor.Repair or RtsCursor.Enter or RtsCursor.Rally => new("#87f2cf"),
        RtsCursor.Harvest or RtsCursor.Capture => new("#f9e58b"),
        RtsCursor.Upgrade => new("#d6beff"),
        _ => new("#f3f5ef")
    };

    public override void _Draw()
    {
        if (!ShowCursor) return;
        var symbol = Cursor;
        var color = CursorColor(symbol);
        float scale = 1;
        if (CustomCursor is { } id && _custom.TryGetValue(id, out var custom))
        {
            if (custom.Frames is { } frames)
            {
                int count = frames.GetFrameCount(custom.Sequence);
                float total = 0;
                for (int f = 0; f < count; f++) total += frames.GetFrameDuration(custom.Sequence, f);
                float phase = (_time * (float)frames.GetAnimationSpeed(custom.Sequence)) % total;
                int frame = 0;
                while (frame < count - 1 && phase >= frames.GetFrameDuration(custom.Sequence, frame))
                {
                    phase -= frames.GetFrameDuration(custom.Sequence, frame);
                    frame++;
                }
                DrawTexture(frames.GetFrameTexture(custom.Sequence, frame), Pointer - custom.Hotspot);
                return;
            }
            symbol = custom.Symbol;
            color = custom.Color;
            scale = custom.Radius / 12;
        }

        DrawSetTransform(Pointer, 0, Vector2.One * scale);
        var pulse = (MathF.Sin(_time * 6) + 1) * 0.5f;
        DrawCursorGlyph(symbol, color, pulse);
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawCursorGlyph(RtsCursor symbol, Color color, float pulse)
    {
        switch (symbol)
        {
            case RtsCursor.Default:
            case RtsCursor.Select:
            case RtsCursor.Inspect:
                DrawColoredPolygon(PointerArrow, color);
                DrawPolyline([.. PointerArrow, PointerArrow[0]], CursorOutline, 2, true);
                if (symbol == RtsCursor.Select)
                    Stroke(color, new(13, 1), new(13, -3), new(17, -3), new(17, 1));
                else if (symbol == RtsCursor.Inspect)
                {
                    Arc(new(18, 1), 4, Mathf.Pi, Mathf.Tau, color);
                    Arc(new(18, 1), 4, 0, Mathf.Pi, color);
                    Stroke(color, new(21, 4), new(24, 7));
                }
                break;
            case RtsCursor.Move:
                Stroke(color, new(-7, -4 - pulse * 2), new(0, 1 - pulse * 2), new(7, -4 - pulse * 2));
                Stroke(color, new(-7, 3), new(0, 8), new(7, 3));
                break;
            case RtsCursor.AdjustedMove:
                Stroke(color, new(-9, 6), new(-4, 1), new(8, 1));
                Stroke(color, new(3, -4), new(8, 1), new(3, 6));
                break;
            case RtsCursor.Attack:
                Arc(Vector2.Zero, 7, 0, Mathf.Tau, color);
                for (int i = 0; i < 4; i++)
                {
                    var axis = Vector2.FromAngle(i * Mathf.Pi / 2);
                    Stroke(color, axis * 5, axis * (12 - pulse * 2));
                }
                break;
            case RtsCursor.AttackMove:
                Stroke(color, new(-10, -5 - pulse), new(0, 4 - pulse), new(10, -5 - pulse));
                Stroke(color, new(-5, 6), new(0, 10), new(5, 6));
                Stroke(color, new(-3, -5), new(3, -5));
                Stroke(color, new(0, -8), new(0, -2));
                break;
            case RtsCursor.ForceFire:
                Stroke(color, new(-9, 0), new(0, -9), new(9, 0), new(0, 9), new(-9, 0));
                Stroke(color, new(0, -13 + pulse * 2), new(0, -8));
                Stroke(color, new(-4, 0), new(4, 0));
                Stroke(color, new(0, -4), new(0, 4));
                break;
            case RtsCursor.Unavailable:
                Arc(Vector2.Zero, 9, 0, Mathf.Tau, color);
                Stroke(color, new(-6, 6), new(6, -6));
                break;
            case RtsCursor.Repair:
                Stroke(color, new(-8, -5), new(-8, -1), new(-4, 3), new(-1, 3), new(5, 9), new(9, 5),
                    new(3, -1), new(3, -4), new(-1, -8), new(-5, -8), new(-2, -4), new(-4, -2), new(-8, -5));
                break;
            case RtsCursor.Enter:
            case RtsCursor.Unload:
                Stroke(color, new(-2, -8), new(7, -8), new(7, 8), new(-2, 8));
                float direction = symbol == RtsCursor.Enter ? 1 : -1;
                float tip = direction * (4 + pulse * 2) - 2;
                Stroke(color, new(tip - direction * 11, 0), new(tip, 0));
                Stroke(color, new(tip - direction * 4, -4), new(tip, 0), new(tip - direction * 4, 4));
                break;
            case RtsCursor.Defend:
                Stroke(color, new(0, -9), new(8, -6), new(7, 3), new(0, 10), new(-7, 3), new(-8, -6), new(0, -9));
                Stroke(color, new(0, -4), new(0, 4));
                break;
            case RtsCursor.Rally:
                Stroke(color, Vector2.Zero, new(0, -14), new(10, -10 - pulse * 2), new(0, -7));
                Stroke(color, new(-4, 0), new(4, 0));
                break;
            case RtsCursor.Patrol:
                Stroke(color, new(-8, -1), new(-8, -5), new(7, -5), new(3, -9));
                Stroke(color, new(7, -5), new(3, -1));
                Stroke(color, new(8, 1), new(8, 5), new(-7, 5), new(-3, 9));
                Stroke(color, new(-7, 5), new(-3, 1));
                break;
            case RtsCursor.Follow:
                Stroke(color, new(-2, -8), new(6, 0), new(-2, 8));
                Stroke(color, new(-9, -5), new(-4, 0), new(-9, 5));
                break;
            case RtsCursor.Build:
                Stroke(color, new(-9, 8), new(-9, -1), new(0, -8), new(9, -1), new(9, 8), new(-9, 8));
                Stroke(color, new(-4, 8), new(-4, 2), new(4, 2), new(4, 8));
                break;
            case RtsCursor.Harvest:
                Stroke(color, new(-9, 0), new(-6, 8), new(6, 8), new(9, 0));
                Stroke(color, new(-4, -2), new(0, 2), new(4, -2));
                Stroke(color, new(0, -8 + pulse * 2), new(0, 2));
                break;
            case RtsCursor.Upgrade:
                Stroke(color, new(-8, 4), new(0, -5), new(8, 4));
                Stroke(color, new(-5, 8), new(0, 2), new(5, 8));
                break;
            case RtsCursor.Capture:
                Stroke(color, new(-9, -4), new(-9, -8), new(-5, -8));
                Stroke(color, new(5, -8), new(9, -8), new(9, -4));
                Stroke(color, new(9, 4), new(9, 8), new(5, 8));
                Stroke(color, new(-5, 8), new(-9, 8), new(-9, 4));
                Stroke(color, new(-3, 4), new(-3, -5), new(4, -3), new(-3, -1));
                break;
            case RtsCursor.Grenade:
                Arc(new(-1, 2), 6, 0, Mathf.Tau, color);
                Stroke(color, new(1, -4), new(2, -8), new(6, -8), new(8, -4));
                break;
            case RtsCursor.Ability:
                Stroke(color, new(2, -10), new(-5, 1), new(0, 1), new(-2, 10), new(6, -2), new(1, -2), new(2, -10));
                break;
        }
    }

    private void Stroke(Color color, params Vector2[] points)
    {
        DrawPolyline(points, CursorOutline, 5, true);
        DrawPolyline(points, color, 2.2f, true);
    }

    private void Arc(Vector2 center, float radius, float start, float end, Color color)
    {
        DrawArc(center, radius, start, end, 24, CursorOutline, 5, true);
        DrawArc(center, radius, start, end, 24, color, 2.2f, true);
    }
}
