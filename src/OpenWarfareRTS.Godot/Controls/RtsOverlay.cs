using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Rendering;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Sprites for the cursor and world annotations. UI time continues while the match is paused.</summary>
public partial class RtsOverlay : Control
{
    internal Control WorldAnnotations { get; } = new() { Name = "WorldAnnotations", MouseFilter = MouseFilterEnum.Ignore };
    public Vector2 Pointer { get; set; }
    public RtsCursor Cursor { get; set; }
    public Vector2I ScrollDirection { get; set; }
    public Rect2? Marquee { get; set; }
    public string? CustomCursor { get; set; }
    public bool ShowCursor { get; set; } = true;
    public Vector2? Rally { get; set; }
    public Vector2? RallyExit { get; set; }
    internal OrderLines Orders { get; } = new();
    public List<(Rect2 Bounds, float Fraction)> HealthBars { get; } = [];
    public List<(Rect2 Bounds, float Fraction)> UpgradeBars { get; } = [];
    public List<(Rect2 Bounds, float Fraction, Color Color)> CaptureBars { get; } = [];
    public Func<uint, Color> TeamColor { get; init; } = TerminalStyle.TeamColor;
    public Texture2D? RadarAtlas { get; set; }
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
    // Lockframe atlas rows follow RtsCursor. Columns are frames at the Blender export rate.
    private const int CursorCell = 96;
    private const int CursorFrames = 12;
    private const int CursorFps = 15;
    private const float CursorSize = 48;
    private Texture2D _cursorAtlas = null!;
    private RtsCursor? _drawnCursor;
    private string? _drawnCustomCursor;
    private double _cursorAge;
    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        TextureFilter = TextureFilterEnum.Linear;
        const string atlasPath = "res://resources/ui/cursors/lockframe.png";
        _cursorAtlas = GD.Load<Texture2D>(atlasPath);
        if (_cursorAtlas is null || _cursorAtlas.GetWidth() != CursorCell * CursorFrames ||
            _cursorAtlas.GetHeight() != CursorCell * Enum.GetValues<RtsCursor>().Length)
            throw new InvalidOperationException($"Invalid Lockframe cursor atlas at {atlasPath}.");
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        WorldAnnotations.Draw += DrawWorldAnnotations;
    }

    public override void _Process(double delta)
    {
        if (ShowCursor) _cursorAge += delta;
        else _drawnCursor = null;
        WorldAnnotations.QueueRedraw();
        QueueRedraw();
    }

    internal bool HideOrbitalModels { get; set; }
    private bool ShowModel(ContactKnowledge contact) => contact.ShowsModel && !(HideOrbitalModels && contact.Orbital);

    internal void UpdateRadarContacts(ReadOnlySpan<ContactPose> contacts, Camera3D camera, Rect2 field,
        List<ContactPose>? identifiedInView = null, Func<ContactKnowledge, Vector3>? project = null)
    {
        RadarContacts.Clear();
        identifiedInView?.Clear();
        foreach (var pose in contacts)
        {
            var contact = pose.Knowledge;
            var p = contact.Position;
            var center = project?.Invoke(contact) ?? new Vector3(p.X, p.Elevation, p.Y) / WorldPosition.UnitsPerCell;
            if (camera.IsPositionBehind(center)) continue;
            var point = camera.UnprojectPosition(center);
            if (!field.HasPoint(point)) continue;
            RadarContacts.Add((contact, point));
            if (ShowModel(contact)) identifiedInView?.Add(pose);
        }
    }

    // The original atlas has five slots. These silhouettes also work at minimap scale.
    internal static bool DrawRadarSymbol(CanvasItem canvas, Vector2 center, ContactClass kind, Color color, float r)
    {
        if (kind < ContactClass.Ship) return false;
        Vector2 At(float x, float y) => center + new Vector2(x, y) * r;
        float width = Mathf.Max(1.3f, r * 0.18f);
        canvas.DrawCircle(center, r + 1, new Color("#0a121ada"));
        switch (kind)
        {
            case ContactClass.UnknownOrbital:
            case ContactClass.Orbital:
                canvas.DrawArc(center, r * .8f, -.3f, 4.65f, 24, color, width, true);
                canvas.DrawCircle(At(.64f, -.55f), r * .23f, color);
                if (kind == ContactClass.Orbital) canvas.DrawCircle(center, r * .32f, color);
                break;
            case ContactClass.UnknownAir:
                canvas.DrawPolyline([At(-0.75f, 0.4f), At(0, -0.5f), At(0.75f, 0.4f)], color, width, true);
                break;
            case ContactClass.Ship:
                canvas.DrawColoredPolygon([At(-1, 0), At(1, 0), At(0.55f, 0.55f), At(-0.55f, 0.55f)], color);
                canvas.DrawLine(At(-0.4f, -0.24f), At(0.4f, -0.24f), color, width, true);
                canvas.DrawLine(center, At(0, -0.75f), color, width, true);
                break;
            case ContactClass.AirDrone:
                for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                {
                    var rotor = At(x * 0.52f, y * 0.52f);
                    canvas.DrawLine(center, rotor, color, width, true);
                    canvas.DrawCircle(rotor, r * 0.24f, color);
                }
                break;
            case ContactClass.Helicopter:
                canvas.DrawLine(At(-0.84f, -0.45f), At(0.84f, -0.45f), color, width, true);
                canvas.DrawLine(At(0, -0.45f), At(0, 0.85f), color, width, true);
                canvas.DrawLine(At(-0.32f, 0.75f), At(0.32f, 0.75f), color, width, true);
                canvas.DrawCircle(center, r * 0.31f, color);
                break;
            case ContactClass.Plane:
                canvas.DrawColoredPolygon([At(0, -1), At(0.95f, 0.6f), At(0, 0.22f), At(-0.95f, 0.6f)], color);
                canvas.DrawLine(center, At(0, 0.88f), color, width, true);
                break;
        }
        return true;
    }

    internal ContactKnowledge? PickRadarContact(Vector2 pixel)
    {
        ContactKnowledge? picked = null;
        float best = 22 * 22;
        foreach (var (contact, position) in RadarContacts)
        {
            if (contact.OrderId <= 0) continue;
            float distance = pixel.DistanceSquaredTo(position);
            if (distance >= best || contact.Class == ContactClass.Munition && distance > 12 * 12) continue;
            best = distance;
            picked = contact;
        }
        return picked;
    }

    internal void ClearBars()
    {
        HealthBars.Clear();
        UpgradeBars.Clear();
        CaptureBars.Clear();
    }

    internal static bool ShowHealth(in EntityPose pose, UnitDefinition type, bool selected, bool showAll) =>
        pose.Health > 0 && (selected || showAll || pose.Health < type.MaxHealth);

    internal static bool HasProgress(in EntityPose pose) =>
        pose.Upgrade.Active || pose.Capture is { Progress: > 0, Duration: > 0 };

    internal void AddBars(in EntityPose pose, UnitDefinition type, Vector2 point, Rect2 field, bool health, Color captureColor)
    {
        float width = type.Footprint is null ? 26 : 44;
        var rect = new Rect2(point.X - width / 2, point.Y - 10, width, 5);
        if (health)
        {
            if (field.Encloses(rect)) HealthBars.Add((rect, Mathf.Clamp(pose.Health / (float)type.MaxHealth, 0, 1)));
            rect.Position += new Vector2(0, -6);
        }
        if (pose.Upgrade.Active)
        {
            if (field.Encloses(rect)) UpgradeBars.Add((rect, pose.Upgrade.Work / (float)pose.Upgrade.Required));
            rect.Position += new Vector2(0, -6);
        }
        if (pose.Capture is { Progress: > 0, Duration: > 0 } && field.Encloses(rect))
            CaptureBars.Add((rect, Mathf.Clamp(pose.Capture.Progress / (float)pose.Capture.Duration, 0, 1), captureColor));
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
        Orders.Draw(world);
        for (int i = 0; i < FieldRingCount; i++)
        {
            var (points, color) = FieldRings[i];
            int start = 0;
            for (int end = 0; end <= points.Length; end++)
            {
                if (end < points.Length && FieldBounds.HasPoint(points[end])) continue;
                if (end - start >= 2) world.DrawPolyline(points.AsSpan(start, end - start), color, 1.5f, true);
                start = end + 1;
            }
        }
        if (RadarAtlas is { } atlas)
        {
            float tile = atlas.GetWidth() / 5f;
            foreach (var (contact, position) in RadarContacts)
            {
                if (contact.Class == ContactClass.Munition)
                {
                    var tint = contact.Team is uint owner ? TeamColor(owner) : new Color("#9de2ff");
                    world.DrawArc(position, 11, 0, Mathf.Tau, 24, tint, 1, true);
                    world.DrawColoredPolygon([position + new Vector2(-3, -6), position + new Vector2(3, -6),
                        position + new Vector2(6, -4), position + new Vector2(3, 0), position + new Vector2(2, 4),
                        position + new Vector2(0, 7), position + new Vector2(-2, 4), position + new Vector2(-3, 0),
                        position + new Vector2(-6, -4)], tint);
                    foreach (var axis in new Vector2[] { Vector2.Up, Vector2.Down, Vector2.Left, Vector2.Right })
                        world.DrawLine(position + axis * 8, position + axis * 13, tint, 1, true);
                    continue;
                }
                bool model = ShowModel(contact);
                var color = contact.Team is uint team ? TeamColor(team) : new Color("#ffcc6e");
                if (model || contact.Class < ContactClass.Ship)
                {
                    if (contact.Team.HasValue)
                        world.DrawArc(position, 19, 0, Mathf.Tau, 32, color, 3, true);
                    if (model) continue;
                }
                else
                {
                    DrawRadarSymbol(world, position, contact.Class, color, 16);
                    continue;
                }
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
            world.DrawLine(rally, rally + new Vector2(0, -24), Colors.LimeGreen, 2);
            world.DrawColoredPolygon([rally + new Vector2(0, -24), rally + new Vector2(15, -18), rally + new Vector2(0, -12)], Colors.LimeGreen);
        }
    }

    public static Color CursorColor(RtsCursor cursor) => cursor switch
    {
        RtsCursor.Move or RtsCursor.AdjustedMove => new("#a6efa2"),
        RtsCursor.AttackMove or RtsCursor.AdjustedAttackMove => new("#ffb268"),
        RtsCursor.Unload or RtsCursor.Grenade => new("#ffd07a"),
        RtsCursor.Attack or RtsCursor.ForceFire or RtsCursor.Unavailable or RtsCursor.BlockedMove => new("#ff8678"),
        RtsCursor.Select or RtsCursor.Build or RtsCursor.Place or RtsCursor.Defend or RtsCursor.Follow or
            RtsCursor.Patrol or RtsCursor.Land or RtsCursor.AirService or RtsCursor.UnloadAt => new("#a5dfe6"),
        RtsCursor.Repair => new("#ece8d9"),
        RtsCursor.Enter or RtsCursor.Rally => new("#93e8c8"),
        RtsCursor.Harvest or RtsCursor.Capture => new("#f9e58b"),
        RtsCursor.Upgrade => new("#d6beff"),
        _ => new("#f3f5ef")
    };

    public override void _Draw()
    {
        if (!ShowCursor) return;
        var symbol = Cursor;
        CursorStyle? style = null;
        if (CustomCursor is { } id && _custom.TryGetValue(id, out style))
            symbol = style.Symbol;

        if (_drawnCursor != symbol || _drawnCustomCursor != CustomCursor)
        {
            _drawnCursor = symbol;
            _drawnCustomCursor = CustomCursor;
            _cursorAge = 0;
        }

        if (style?.Frames is { } customFrames)
        {
            string sequence = style.Sequence;
            int count = customFrames.GetFrameCount(sequence);
            double duration = 0;
            for (int i = 0; i < count; i++) duration += customFrames.GetFrameDuration(sequence, i);
            double phase = _cursorAge * customFrames.GetAnimationSpeed(sequence) % duration;
            int frame = 0;
            while (frame < count - 1 && phase >= customFrames.GetFrameDuration(sequence, frame))
            {
                phase -= customFrames.GetFrameDuration(sequence, frame);
                frame++;
            }
            DrawTexture(customFrames.GetFrameTexture(sequence, frame), Pointer - style.Hotspot);
            return;
        }

        int column = (int)(_cursorAge * CursorFps % CursorFrames);
        var source = new Rect2(column * CursorCell, (int)symbol * CursorCell, CursorCell, CursorCell);
        float size = style is null ? CursorSize : CursorSize * style.Radius / 12;
        var destination = new Rect2((Pointer - Vector2.One * (size * 0.5f)).Round(), Vector2.One * size);
        var tint = Colors.White;
        if (style is not null)
        {
            var baked = CursorColor(symbol);
            tint = new Color(style.Color.R / baked.R, style.Color.G / baked.G, style.Color.B / baked.B, style.Color.A);
        }
        if (symbol is not (RtsCursor.EdgeScroll or RtsCursor.EdgeBlocked))
        {
            DrawTextureRectRegion(_cursorAtlas, destination, source, tint, false, true);
            return;
        }
        var margin = (Size * 0.5f).Min(Vector2.One * 17);
        var anchor = Pointer.Clamp(margin, Size.Max(margin * 2) - margin).Round();
        DrawSetTransform(anchor, ((Vector2)ScrollDirection).Angle());
        DrawTextureRectRegion(_cursorAtlas, new Rect2(-Vector2.One * (size * 0.5f), Vector2.One * size), source, tint, false, true);
        DrawSetTransform(Vector2.Zero);
    }
}
