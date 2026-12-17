using System.Runtime.InteropServices;
using Frent;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int GroundSightHeight = 128;
    private readonly FogOfWar? _fog;
    private List<VisionSource> _visionSources = [], _nextVisionSources = [];
    private readonly Dictionary<uint, HashSet<EntityId>> _commandVision = [];
    public FogOfWar? Fog => _fog;
    private OrbitalField? _orbitalFrame, _fogFrame;
    private bool _applyingOrbitalCommands;
    private OrbitalField? CurrentOrbits
    {
        get
        {
            var rules = _mechanics.Orbits;
            if (rules is not { Dynamic: true }) return rules;
            if (!_applyingOrbitalCommands && _orbitalFrame?.Tick != Tick) _orbitalFrame = rules.AtTick(Tick);
            return _orbitalFrame;
        }
    }
    internal OrbitalField? Horizons => CurrentOrbits is { Spherical: true } orbits ? orbits : null;
    private bool PointVisible(uint viewer, WorldPosition point) => _fog is null ||
        (Horizons?.Observed(viewer,point,VisionSources) ?? (_fog.At(viewer,point) == CellVisibility.Visible));
    public ReadOnlySpan<VisionSource> VisionSources => CollectionsMarshal.AsSpan(_visionSources);

    /// <summary>Refresh on the simulation owner thread, including after initial placement.</summary>
    public void SynchronizeVisibility(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("Incomplete world.");
        if (_sensors is not null) RefreshSensorFields();
        if (_fog is not null) SynchronizeFog(cancellationToken);
        RefreshSensors(cancellationToken);
    }

    private void SynchronizeFog(CancellationToken cancellationToken)
    {
        _fog!.AdvanceTo(Tick);
        _nextVisionSources.Clear();
        for (int i = 0; i < Count; i++)
        {
            var e = _entityHandles[i]; var type = TypeOf(e);
            if (type.VisionRadius == 0 || Offline(e.Get<EntityIdentity>().Id) || !IsOnMap(e) || IsConstructing(e)) continue;
            if (type.Transport is not null && !type.Movable && type.Weapons.Count == 0 && _transport?.HasPassengers(e) != true) continue;
            var p = e.Get<SpatialState>().Position;
            _nextVisionSources.Add(new(e.Get<EntityIdentity>().Id, e.Get<OwnershipState>().Owner, p.X, p.Y, type.VisionRadius)
            {
                SightElevation = Horizons != null ? p.Elevation : _mechanics.TerrainOccludesFog ? SightPoint(e, p).Elevation : null
            });
        }
        foreach (var field in _reconFields)
            _nextVisionSources.Add(new(field.Id, field.Owner, field.Position.X, field.Position.Y, field.Radius));
        var moved = Horizons is { Dynamic: true } current && current != _fogFrame ? current : null;
        if (moved == null && CollectionsMarshal.AsSpan(_visionSources).SequenceEqual(CollectionsMarshal.AsSpan(_nextVisionSources))) return;
        _fogFrame = Horizons;
        (_visionSources, _nextVisionSources) = (_nextVisionSources, _visionSources);
        _fog.Update(CollectionsMarshal.AsSpan(_visionSources), cancellationToken, moved);
    }

    private static Func<VisionSource, int, int, bool> TerrainSight(NavigationGrid grid, bool downhill) => (source, x, y) =>
    {
        if (source.SightElevation is not { } elevation) return true;
        var target = new WorldPosition(x, y);
        target = target with { Elevation = grid.SurfaceElevationAt(target) + GroundSightHeight };
        // Equal-height observers in separate valleys still need a clear line across the ridge.
        if (downhill && target.Elevation < elevation) return true;
        var from = new WorldPosition(Math.Min(source.X, grid.Width * grid.CellSize - 1),
            Math.Min(source.Y, grid.Height * grid.CellSize - 1), elevation);
        return TraceTerrain(grid, from, target, relief: true, anyHit: true) == 65537;
    };

    private WorldPosition SightPoint(Entity actor, WorldPosition point) =>
        Airborne(actor) ? point : point with { Elevation = point.Elevation + GroundSightHeight };

    /// <summary>Whether the player can observe the live entity or owns the reserved construction project.</summary>
    public bool IsVisible(uint viewer, EntityId id)
    {
        ThrowIfDisposed();
        if (ModelObservation(viewer, id).HasValue) return true;
        return ObservationPlayers.Contains(viewer) && _construction?.OwnsProject(viewer, id) == true;
    }

    private bool InOpticalCoverage(uint viewer, Frent.Entity e)
    {
        if (_fog is null) return true;
        var p = e.Get<SpatialState>().Position;
        if (Horizons != null) return PointVisible(viewer,p);
        if (_bridgeDecks.TryGetValue(e.Get<EntityIdentity>().Id.Value, out var bridge))
        {
            if (_fog.At(viewer, p) == CellVisibility.Visible) return true;
            foreach (int cell in bridge.Cells)
                if (VisibleBounds(BridgeCellBounds(cell))) return true;
            return false;
        }
        var footprint = TypeOf(e).Footprint;
        if (footprint is not null && footprint.TargetBounds.Count > 0)
        {
            foreach (var bounds in footprint.TargetBounds)
                if (VisibleBounds(bounds.Translate(p))) return HasClearSight();
            return false;
        }
        return _fog.At(viewer, p) == CellVisibility.Visible && HasClearSight();

        bool HasClearSight() => _underpassNavigation is null && !_mechanics.TerrainOccludesVision ||
            HasOpticalLine(viewer, e, p);

        bool VisibleBounds(WorldBox b)
        {
            int left = Math.Max(0, b.MinX) / _fog.CellSize, top = Math.Max(0, b.MinY) / _fog.CellSize;
            int right = (Math.Min(Width, b.MaxX) - 1) / _fog.CellSize, bottom = (Math.Min(Depth, b.MaxY) - 1) / _fog.CellSize;
            for (int y = top; y <= bottom; y++) for (int x = left; x <= right; x++)
                if (_fog.At(viewer, y * _fog.Columns + x) == CellVisibility.Visible) return true;
            return false;
        }
    }

    private bool HasOpticalLine(uint viewer, Entity entity, WorldPosition target)
    {
        foreach (var source in _visionSources)
            if (source.Owner == viewer && TryGetEntity(source.Id, out var actor))
            {
                var from = actor.Get<SpatialState>().Position;
                if (DistanceSquared(from, target) > (long)source.Radius * source.Radius || BridgeOccludes(from, target)) continue;
                if (!_mechanics.TerrainOccludesVision) return true;
                var eye = SightPoint(actor, from);
                var point = SightPoint(entity, target);
                if (_mechanics.DownhillVision && point.Elevation < eye.Elevation) return true;
                if (SpatialTerrainHit(eye, point, profile: true) == 65537) return true;
            }
        return false;
    }
    internal bool WasVisible(uint viewer, EntityId id) => _commandVision.TryGetValue(viewer, out var ids) && ids.Contains(id);

    private void CaptureCommandVision()
    {
        if (ObservationPlayers.Count == 0) return;
        SynchronizeVisibility();
        foreach (uint p in ObservationPlayers)
        {
            if (!_commandVision.TryGetValue(p, out var ids)) _commandVision.Add(p, ids = []);
            ids.Clear();
            if (_construction is not null)
            {
                var projects = new ConstructionProjectPose[_construction.ProjectCount]; _construction.CopyProjects(projects);
                foreach (var project in projects) if (project.Owner == p) ids.Add(project.Id);
            }
            for (int i = 0; i < Count; i++)
            {
                var id = _entityHandles[i].Get<EntityIdentity>().Id;
                if (IsVisible(p, id)) ids.Add(id);
            }
        }
    }
    private bool CommandTargetVisible(WorldCommand command)
    {
        if (ObservationPlayers.Count == 0 || command.TargetEntity.Value == 0) return true;
        if (command.Issuer != 0) return _commandVision.TryGetValue(command.Issuer, out var ids) && ids.Contains(command.TargetEntity);
        // Unstamped direct actions still use the recipients' knowledge.
        if (command.Recipients is { } recipients)
        {
            foreach (var id in recipients.Ids)
                if (TryGetGameplayOwner(id, out uint owner) && (!_commandVision.TryGetValue(owner, out var seen) || !seen.Contains(command.TargetEntity))) return false;
            return true;
        }
        if (command.Kind == CommandKind.CancelConstruction && command.Owner != 0)
            return _commandVision.TryGetValue(command.Owner, out var projects) && projects.Contains(command.TargetEntity);
        return TryGetGameplayOwner(command.Entity, out uint player) && _commandVision.TryGetValue(player, out var known) && known.Contains(command.TargetEntity);
    }
    private void ForgetHiddenTargets()
    {
        if (ObservationPlayers.Count == 0) return;
        for (int i = 0; i < Count; i++)
        {
            var e = _entityHandles[i]; uint owner = e.Get<OwnershipState>().Owner;
            ref var orders = ref e.Get<OrderState>(); ref var visual = ref e.Get<PresentationState>();
            if (orders.HasOrder && (orders.ActiveOrder.ContactId != 0 || orders.ActiveOrder.Target != default &&
                orders.ActiveOrder.Kind is not (UnitActionKind.Defend or UnitActionKind.Follow or UnitActionKind.ForceFire) &&
                !IsVisible(owner, orders.ActiveOrder.Target)))
                _orders.Observations.Refresh(i, ref orders);
            if (orders.CombatTarget.Value != 0 && TypeOf(e).TerrainSeeker is null && !IsVisible(owner, orders.CombatTarget))
            {
                if (orders.HasOrder && orders.ActiveOrder.Kind is UnitActionKind.AttackMove or UnitActionKind.Patrol)
                    _orders.Observations.FollowLostRouteTarget(i, ref orders);
                CancelWindups(i);
            }
            if (visual.AimEntity.Value != 0 && !IsVisible(owner, visual.AimEntity)) { visual.HasAim = false; visual.AimEntity = default; }
        }
    }
    private void ValidateVisionOwner(uint owner)
    {
        if (ObservationPlayers.Count != 0 && owner != 0 && !ObservationPlayers.Contains(owner)) throw new ArgumentException("Visibility requires an explicitly configured player.", nameof(owner));
    }
}
