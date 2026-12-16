using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

// Keep the values of the styles saved by earlier builds.
internal enum OrderLineStyle { Off = 0, Dashed = 1, Transparent = 2, Flat = 3, Simple = 5 }

internal sealed class OrderLines
{
    internal static readonly OrderLineStyle[] Styles =
        [OrderLineStyle.Off, OrderLineStyle.Simple, OrderLineStyle.Dashed, OrderLineStyle.Flat, OrderLineStyle.Transparent];
    internal static string[] Labels =>
        [Loc.Text("settings.off"), Loc.Text("settings.simple-arrow"), Loc.Text("settings.dashed-arrow"), Loc.Text("settings.flat-arrow"), Loc.Text("settings.translucent-arrow")];

    public static OrderLineStyle ReadStyle(int value) => Enum.IsDefined((OrderLineStyle)value)
        ? (OrderLineStyle)value : OrderLineStyle.Dashed;
    internal const int LifetimeMs = 2200;
    private const int FadeMs = 420;
    private const int Limit = 72;
    internal readonly record struct Segment(Vector2? From, Vector2 To, Color? Color, bool Actor);
    private readonly record struct SharedStep(uint Owner, int Parent, UnitActionKind Kind, long Cohort,
        WorldPosition Position, EntityId Target, long Contact, int Ability, bool Enabled);
    private readonly record struct Waypoint(int Id, Vector2 Position);
    internal struct Route(uint owner, Vector2? position)
    {
        public readonly uint Owner = owner;
        public Vector2? Position = position;
        public int Parent = 0;
        public (Vector2 Position, Color? Tint)? Secondary = null;
    }

    private readonly List<Segment> _lines = [];
    private readonly Dictionary<SharedStep, Waypoint> _sharedSteps = [];
    private readonly List<(Vector2 Position, Color? Tint)> _secondary = [];
    private int _nextWaypoint;
    internal ReadOnlySpan<Segment> Segments => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_lines);
    internal ReadOnlySpan<(Vector2 Position, Color? Tint)> SecondaryMarkers =>
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_secondary);
    private readonly HashSet<Segment> _uniqueLines = [];
    private readonly HashSet<Vector2> _destinations = [];
    private long _selectionRevision = -1, _lastTick = long.MinValue, _observeFrom = long.MaxValue, _until;

    private bool _shiftHeld;
    public OrderLineStyle Style { get; set; } = OrderLineStyle.Dashed;
    private static long Now => (long)Time.GetTicksMsec();
    public bool Showing => _shiftHeld || Now < _until;

    public void Begin(long selectionRevision, long frameTick, bool shiftHeld)
    {
        _lines.Clear();
        _uniqueLines.Clear();
        _sharedSteps.Clear();
        _secondary.Clear();
        _nextWaypoint = 0;
        if (_shiftHeld && !shiftHeld) Reveal();
        _shiftHeld = shiftHeld;
        if (_selectionRevision != selectionRevision)
        {
            _selectionRevision = selectionRevision;
            Reveal();
        }
        _observeFrom = frameTick > _lastTick ? _lastTick : long.MaxValue;
        _lastTick = frameTick;
    }

    public void Reveal() => _until = Now + LifetimeMs;

    public bool Observing => _observeFrom != long.MaxValue;

    public void Observe(OrderGuide? guide)
    {
        if (guide is { StartedTick: > 0 } order && order.StartedTick >= _observeFrom) Reveal();
    }

    public void Add(Vector2? from, Vector2 to, Color? color, bool actor = false)
    {
        if (_lines.Count >= Limit || from is { } start && !start.IsFinite() || !to.IsFinite()) return;
        var segment = new Segment(from, to, color, actor);
        if (_uniqueLines.Add(segment)) _lines.Add(segment);
    }

    public void AddStep(ref Route route, OrderGuide? step, Vector2? destination, Color? color)
    {
        if (step is not { } guide || destination is not { } target || !target.IsFinite())
        {
            route.Parent = ++_nextWaypoint;
            route.Position = null;
            return;
        }

        bool movement = guide.Kind is UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol;
        bool actor = guide.Target != default || guide.ContactId != 0;
        long cohort = guide.Kind is UnitActionKind.Move or UnitActionKind.AttackMove ? guide.Cohort : 0;
        // A formation has one order even when its members have different stopping positions.
        // Include the prefix so distinct routes that happen to end at the same target remain separate.
        var key = new SharedStep(route.Owner, route.Parent, guide.Kind, cohort,
            actor || cohort != 0 ? default : guide.Position, guide.Target, guide.ContactId, guide.Ability, color.HasValue);
        bool follower = _sharedSteps.TryGetValue(key, out var waypoint);
        if (!follower)
        {
            waypoint = new(++_nextWaypoint, target);
            _sharedSteps.Add(key, waypoint);
            Add(route.Position, target, color, actor);
        }
        route.Parent = waypoint.Id;
        route.Position = waypoint.Position;
        if (movement) route.Secondary = follower && target != waypoint.Position ? (target, color) : null;
    }

    public void FinishRoute(in Route route)
    {
        if (route.Secondary is { } marker && _secondary.Count < Limit) _secondary.Add(marker);
    }

    public static Color? Tint(UnitCatalog catalog, int type, OrderGuide guide)
    {
        var overrides = catalog.Presentations[type].OrderLines;
        var abilities = catalog.Units[type].Abilities;
        AbilityKind? abilityKind = guide.Kind switch
        {
            UnitActionKind.Ability when guide.Target != default => AbilityKind.Harvest,
            UnitActionKind.Build or UnitActionKind.UpgradeSupport => AbilityKind.Build,
            UnitActionKind.Capture => AbilityKind.Capture,
            _ => null
        };
        var abilityDefinition = (uint)guide.Ability < (uint)abilities.Count ? abilities[guide.Ability] :
            abilityKind.HasValue ? abilities.FirstOrDefault(candidate => candidate.Kind == abilityKind.Value) : null;
        string? ability = abilityDefinition?.Id;
        if (ability is not null && overrides.TryGetValue(ability, out var fromAbility))
            return fromAbility.HasValue ? new Color(fromAbility.Value) : null;
        if (overrides.Count != 0 && overrides.TryGetValue(guide.Kind.ToString(), out var fromOrder))
            return fromOrder.HasValue ? new Color(fromOrder.Value) : null;

        if (abilityDefinition is { Kind: AbilityKind.Weapon } && catalog.Units[type].Weapons.Any(m =>
            m.Id == abilityDefinition.Mount && m.Weapon.Effect == WeaponEffect.Damage))
            return new Color("#ff8678");
        return guide.Kind switch
        {
            UnitActionKind.Move => new("#a6efa2"),
            UnitActionKind.Attack or UnitActionKind.AttackContact or UnitActionKind.ForceFire => new("#ff8678"),
            UnitActionKind.AttackMove => new("#ffb268"),
            UnitActionKind.Defend or UnitActionKind.Patrol or UnitActionKind.Follow or UnitActionKind.Build or
                UnitActionKind.Repair or UnitActionKind.Enter or UnitActionKind.Pickup or UnitActionKind.ReturnToBase or
                UnitActionKind.Land or UnitActionKind.UnloadAt or UnitActionKind.UpgradeSupport => new("#a5dfe6"),
            _ => new("#e5d7ff")
        };
    }

    public static Color? RallyTint(UnitCatalog catalog, int type) =>
        catalog.Presentations[type].OrderLines.TryGetValue("Rally", out var value)
            ? value.HasValue ? new Color(value.Value) : null
            : new Color("#93e8c8");

    public void Draw(Control canvas)
    {
        if (!Showing) return;
        float alpha = _shiftHeld ? 1 : Math.Clamp((_until - Now) / (float)FadeMs, 0, 1);
        _destinations.Clear();
        var bounds = canvas.GetViewportRect().Grow(26);
        var border = new Color(0.055f, 0.085f, 0.10f, alpha * 0.9f);
        foreach (var (from, target, tint, actor) in _lines)
        {
            var color = new Color(tint ?? new Color("#e8eee8"), alpha * 0.85f);
            if (Style != OrderLineStyle.Off && tint.HasValue && from is { } start && start.DistanceSquaredTo(target) > 8 * 8)
                DrawLink(canvas, bounds, start, target, actor, color, border);
            if (!bounds.HasPoint(target) || !_destinations.Add(target)) continue;
            if (actor)
            {
                const float radius = 13, leg = 5;
                for (int x = -1; x <= 1; x += 2)
                    for (int y = -1; y <= 1; y += 2)
                    {
                        var corner = target + new Vector2(x * radius, y * radius);
                        Vector2[] bracket = [corner - new Vector2(0, y * leg), corner, corner - new Vector2(x * leg, 0)];
                        canvas.DrawPolyline(bracket, border, 3.5f, true);
                        canvas.DrawPolyline(bracket, color, 1.4f, true);
                    }
            }
            else DrawPin(canvas, target, 4, color, border);
        }

        foreach (var (position, tint) in _secondary)
        {
            if (!bounds.HasPoint(position) || !_destinations.Add(position)) continue;
            var color = new Color(tint ?? new Color("#e8eee8"), alpha * 0.38f);
            DrawPin(canvas, position, 3, color, new Color(border, alpha * 0.36f));
        }
    }

    private static void DrawPin(Control canvas, Vector2 target, float radius, Color color, Color border)
    {
        Vector2[] pin = [target + new Vector2(0, -radius), target + new Vector2(radius, 0),
            target + new Vector2(0, radius), target + new Vector2(-radius, 0), target + new Vector2(0, -radius)];
        canvas.DrawPolyline(pin, border, 3.5f, true);
        canvas.DrawPolyline(pin, color, 1.4f, true);
    }

    private void DrawLink(Control canvas, Rect2 bounds, Vector2 from, Vector2 target, bool actor, Color color, Color border)
    {
        var offset = target - from;
        float length = offset.Length();
        var direction = offset / length;
        var start = from + direction * Math.Min(10, length * 0.2f);
        var end = target - direction * Math.Min(actor ? 18 : 9, length * 0.25f);
        if (!Clip(bounds, ref start, ref end)) return;
        var normal = direction.Orthogonal();
        bool goalOnScreen = bounds.HasPoint(target);
        if (Style is OrderLineStyle.Transparent or OrderLineStyle.Flat)
        {
            float width = Math.Min(Style == OrderLineStyle.Transparent ? 4 : 3, length * 0.15f);
            var mid = goalOnScreen ? end - direction * Math.Min(14, start.DistanceTo(end) * 0.35f) : end;
            var left = normal * width;
            var head = normal * (width + Math.Min(4, length * 0.17f));
            Vector2[] arrow = goalOnScreen ?
                [start + left, mid + left, mid + head, end, mid - head, mid - left, start - left] :
                [start + left, end + left, end - left, start - left];
            canvas.DrawColoredPolygon(arrow, new Color(color, color.A * (Style == OrderLineStyle.Transparent ? 0.38f : 0.65f)));
            canvas.DrawPolyline([.. arrow, arrow[0]], border, 3, true);
            canvas.DrawPolyline([.. arrow, arrow[0]], color, 1.15f, true);
        }
        else
        {
            if (Style == OrderLineStyle.Dashed) Dashes(canvas, start, end, direction, color, border);
            else DrawStroke(canvas, start, end, color, border);
            if (goalOnScreen)
            {
                float head = Math.Min(6, start.DistanceTo(end) * 0.45f);
                var back = end - direction * head;
                Vector2[] tip = [back + normal * (head * 0.67f), end, back - normal * (head * 0.67f)];
                canvas.DrawPolyline(tip, border, 4, true);
                canvas.DrawPolyline(tip, color, 1.6f, true);
            }
        }
    }

    private static void Dashes(Control canvas, Vector2 start, Vector2 end, Vector2 direction, Color color, Color border)
    {
        float length = start.DistanceTo(end);
        for (float offset = 0; offset < length; offset += 23)
            DrawStroke(canvas, start + direction * offset, start + direction * Math.Min(offset + 11, length), color, border);
    }

    private static void DrawStroke(Control canvas, Vector2 start, Vector2 end, Color color, Color border)
    {
        canvas.DrawLine(start, end, border, 3.5f, true);
        canvas.DrawLine(start, end, color, 1.55f, true);
    }

    private static bool Clip(Rect2 bounds, ref Vector2 a, ref Vector2 b)
    {
        var start = a;
        var delta = b - a;
        float min = 0, max = 1;
        if (!Axis(start.X, delta.X, bounds.Position.X, bounds.End.X, ref min, ref max) ||
            !Axis(start.Y, delta.Y, bounds.Position.Y, bounds.End.Y, ref min, ref max)) return false;
        a = start + delta * min;
        b = start + delta * max;
        return max > min;

        static bool Axis(float start, float delta, float low, float high, ref float min, ref float max)
        {
            if (MathF.Abs(delta) < 0.0001f) return start >= low && start <= high;
            float enter = (low - start) / delta, exit = (high - start) / delta;
            min = Math.Max(min, Math.Min(enter, exit));
            max = Math.Min(max, Math.Max(enter, exit));
            return min <= max;
        }
    }
}
