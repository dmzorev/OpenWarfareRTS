using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class RangeOverlays(Func<EntityPose, Vector3> position) : RangePreferences
{
    private readonly HashSet<EntityId> _selectedEscortControllers = [];
    private readonly List<Vector3[]> _circles = [];
    private RtsOverlay _overlay = null!;
    private Camera3D _camera = null!;
    private NavigationGrid? _terrain;
    private Projection _viewProjection;

    internal void Begin(RtsOverlay overlay, Camera3D camera, Rect2 field, NavigationGrid? terrain = null)
    {
        _overlay = overlay;
        _camera = camera;
        _terrain = terrain;
        if (terrain is not null)
            _viewProjection = camera.GetCameraProjection() * new Projection(camera.GetCameraTransform().AffineInverse());
        overlay.FieldRingCount = 0;
        overlay.FieldBounds = field;
        _selectedEscortControllers.Clear();
    }

    internal void SelectController(EntityId id) => _selectedEscortControllers.Add(id);

    internal void AddActor(UnitCatalog catalog, EntityPose pose, long tick, SensorRangeOwner audience,
        bool selected, string? targeting = null)
    {
        if (pose.Construction.Active) return;
        var unit = catalog.Units[pose.UnitType];
        var escort = unit.EscortFor(pose.Upgrade.Completed);
        if (pose.Carrier != default && (escort is null || !pose.EscortArmed)) return;
        var authored = catalog.Presentations[pose.UnitType].Ranges;

        if (pose.Carrier == default && unit.Sensors is { } sensors)
        {
            DefaultRing("jam", sensors.JamRange);
            DefaultRing("stealth", sensors.StealthRange, preparing: !StealthDeployed(pose, tick));
            DefaultRing("radar", DetectorRange(unit, radar: true));
        }
        if (escort is not null) DefaultRing("drone-escort", escort.Radius);
        if (authored is not null)
            for (int i = 0; i < authored.Count; i++)
            {
                var ring = authored[i];
                Draw(ring.Type, ring.Radius ?? (ring.Source == RangeOverlaySource.DroneEscort ? escort?.Radius ?? 0 : ResolveRange(unit, ring.Source)), ring,
                    ring.Source == RangeOverlaySource.Stealth && !StealthDeployed(pose, tick));
            }

        void DefaultRing(string id, int radius, bool preparing = false)
        {
            if (radius <= 0) return;
            if (authored is not null)
                for (int i = 0; i < authored.Count; i++) if (authored[i].Type == id) return;
            Draw(id, radius, null, preparing);
        }

        void Draw(string? id, int radius, RangeOverlaySettings? ring, bool preparing)
        {
            if (radius <= 0) return;
            bool show = selected || id == "drone-escort" && _selectedEscortControllers.Contains(pose.Id);
            if (TryColor(id, show || targeting is not null && id == targeting, audience, ring, out var color))
            {
                if (preparing) color.A *= 0.33f;
                AddCircle(position(pose), radius, color);
            }
        }
    }

    internal void Add(Vector3 center, int radius, string id, bool selected)
    {
        if (radius > 0 && TryColor(id, selected, SensorRangeOwner.Own, null, out var color))
            AddCircle(center, radius, color);
    }

    private bool TryColor(string? id, bool selected, SensorRangeOwner audience, RangeOverlaySettings? ring, out Color color)
    {
        color = default;
        RangeStyle? style = null;
        if (id is not null)
            foreach (var entry in Styles)
                if (entry.Id == id) { style = entry; break; }
        var mode = style?.ModeOverride ?? ring?.Mode ?? style?.DefaultMode ?? SensorRangeMode.Selected;
        if (mode == SensorRangeMode.Hidden || mode == SensorRangeMode.Selected && !selected) return false;
        var owners = style?.Owners ?? (SensorRangeOwner.Own | SensorRangeOwner.Allies);
        if (ring?.Owners is { } local ? !local.Contains(audience) : (owners & audience) == 0) return false;
        color = style?.ColorOverride ?? (ring?.Color is { } tint ? new Color(tint) : style?.DefaultColor ?? Colors.White);
        return true;
    }

    private void AddCircle(Vector3 center, int radius, Color color)
    {
        float distance = radius / (float)WorldPosition.UnitsPerCell;
        int detail = _terrain is null || distance <= 8 ? 0 : distance <= 16 ? 1 : 2;
        while (_circles.Count <= detail)
        {
            int steps = 96 << _circles.Count;
            _circles.Add(Enumerable.Range(0, steps + 1).Select(i =>
                new Vector3((float)Math.Cos(i * Math.Tau / steps), 0, (float)Math.Sin(i * Math.Tau / steps))).ToArray());
        }
        var circle = _circles[detail];
        int at = _overlay.FieldRingCount++;
        if (at == _overlay.FieldRings.Count) _overlay.FieldRings.Add((new Vector2[circle.Length], color));
        var points = _overlay.FieldRings[at].Points;
        if (points.Length != circle.Length) points = new Vector2[circle.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var point = center + circle[i] * distance;
            if (_terrain is { } grid)
            {
                var world = new WorldPosition(Mathf.RoundToInt(point.X * grid.CellSize), Mathf.RoundToInt(point.Z * grid.CellSize));
                if ((uint)world.X >= grid.Width * grid.CellSize || (uint)world.Y >= grid.Height * grid.CellSize)
                {
                    points[i] = Vector2.Inf;
                    continue;
                }
                point.Y = grid.SurfaceElevationAt(world) / (float)grid.CellSize;
                // Project the whole terrain contour with one camera snapshot. Break it at the near plane.
                var clip = _viewProjection * new Vector4(point.X, point.Y, point.Z, 1);
                points[i] = clip.W <= 0 || clip.Z < -clip.W ? Vector2.Inf :
                    _overlay.FieldBounds.GetCenter() + new Vector2(clip.X, -clip.Y) * _overlay.FieldBounds.Size / (2 * clip.W);
            }
            else points[i] = _camera.UnprojectPosition(point);
        }
        _overlay.FieldRings[at] = (points, color);
    }

    private static bool StealthDeployed(EntityPose pose, long tick) =>
        !pose.Emitter.Moving && tick - pose.Emitter.DeployStartTick >= pose.Emitter.DeployTicks;

    private static int DetectorRange(UnitDefinition unit, bool radar)
    {
        int range = 0;
        if (unit.Sensors is { } sensors)
            foreach (var detector in sensors.Detectors)
                if ((detector.Channel == "radar") == radar) range = Math.Max(range, detector.Range);
        return range;
    }

    private static int WeaponRange(UnitDefinition unit, WeaponEffect effect)
    {
        int range = 0;
        for (int i = 0; i < unit.Weapons.Count; i++)
        {
            var weapon = unit.Weapons[i].Weapon;
            if (weapon.Effect == effect) range = Math.Max(range, weapon.Range);
        }
        return range;
    }

    private static int ResolveRange(UnitDefinition unit, RangeOverlaySource source) => source switch
    {
        RangeOverlaySource.Vision => unit.VisionRadius,
        RangeOverlaySource.Construction => unit.ConstructionRange,
        RangeOverlaySource.Repair => WeaponRange(unit, WeaponEffect.Repair),
        RangeOverlaySource.Radar => DetectorRange(unit, radar: true),
        RangeOverlaySource.Detector => DetectorRange(unit, radar: false),
        RangeOverlaySource.Jam => unit.Sensors?.JamRange ?? 0,
        RangeOverlaySource.Stealth => unit.Sensors?.StealthRange ?? 0,
        RangeOverlaySource.Attack => WeaponRange(unit, WeaponEffect.Damage),
        RangeOverlaySource.Guard => unit.GuardRadius ?? unit.Weapons.Where(m => m.Weapon.Effect == WeaponEffect.Damage).Select(m => m.Weapon.AcquireRange).DefaultIfEmpty().Max(),
        _ => 0
    };
}
