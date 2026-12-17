using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

/// <summary>Game-owned flight and equipment policy. The world still owns movement, combat and inventories.</summary>
public interface IOrbitalSystems : IUnitTrait
{
    bool Autonomous { get; }
    // A deployed craft may take ordinary orders until recovery starts.
    bool CarrierCraft => Autonomous;
    bool RequiresAttackOrder => false;
    bool Offline(long tick);
    bool RadarDisabled(long tick);
    bool HasCondition(string name, long tick);
    bool CanFire(string weapon, EntityId target, int radarLevel, long tick);
    bool RequiresLowOrbit(string weapon);
}

public readonly ref partial struct GameplayTick
{
    public bool TryPosition(EntityId id, out WorldPosition position) => _world.OrbitalPosition(id, out position);
    public bool Visible(uint owner, EntityId target) => _world.IsVisible(owner, target);
    public int RadarLevel(uint owner, EntityId target) => _world.RadarLevel(owner, target);
    public EntityId NearestHostile(EntityId source, int radius, string category) => _world.NearestHostile(source, radius, category);
    public WorldPosition? Incoming(EntityId id, int radius) => _world.Incoming(id, radius);
    public EntityId AttackTarget(EntityId id) => _world.AttackTarget(id);
    public int Ammo(EntityId id, string pool) => _world.TryGetAmmo(id, out var ammo) ? ammo.Remaining(pool) : 0;
    public EntityId LaunchCraft(EntityId source, int type, int offsetX = 0, int offsetY = 0) =>
        StructuralWorld.LaunchCraft(source, type, offsetX, offsetY);
    public void RecoverCraft(EntityId craft) => StructuralWorld.RecoverCraft(craft);
    public void FlyCraft(EntityId craft, WorldPosition destination, int speed)
    {
        if (Phase == GameplayPhase.AfterMovement) _world.FlyCraft(craft, destination, speed);
    }
    public bool Board(EntityId craft, EntityId target) => Phase == GameplayPhase.AfterCombat && _world.Board(craft, target);
    public long LaunchAtSite(EntityId ship, EntityId site, int mount) =>
        Phase == GameplayPhase.AfterCombat ? _world.LaunchAtSite(ship, site, mount) : 0;
    public bool RemoveInstallation(EntityId site, string equipment, uint attacker) =>
        Phase == GameplayPhase.AfterCombat && _world.RemoveInstallation(site, equipment, attacker);
}

public sealed partial class SimulationWorld
{
    private IOrbitalSystems? Systems(EntityId id) => _mechanics.OrbitalSystemsKey is string key &&
        TryGetTrait<IOrbitalSystems>(id, key, out var state) ? state : null;
    private bool Offline(EntityId id) => Systems(id)?.Offline(Tick) == true;
    // Derived anew with each sensor refresh. Never share marks between hostile observers.
    private readonly Dictionary<(uint Owner, EntityId Target), int> _radarLevels = [];
    internal int RadarLevel(uint owner, EntityId target) => _radarLevels.GetValueOrDefault((owner, target));
    internal bool OrbitalPosition(EntityId id, out WorldPosition position)
    {
        position = default;
        if (!TryGetEntity(id, out var entity) || !IsOnMap(entity)) return false;
        position = entity.Get<SpatialState>().Position;
        return true;
    }

    private readonly List<EntityId> _orbitalCandidates = [];
    internal EntityId NearestHostile(EntityId source, int radius, string category)
    {
        if (!OrbitalPosition(source, out var p) || !TryGetGameplayOwner(source, out uint owner)) return default;
        (_combatIndex ?? _motion)!.Query(p, p, radius, _orbitalCandidates);
        EntityId result = default;
        long best = (long)radius * radius;
        foreach (var id in _orbitalCandidates)
        {
            if (!TryGetEntity(id, out var actor) || !IsOnMap(actor) || !CategoriesOf(actor).Names.Contains(category)) continue;
            uint team = actor.Get<OwnershipState>().Owner;
            if (team == 0 || AreAllied(owner, team) || !IsVisible(owner, id)) continue;
            long d = ProjectileDistanceSquared(p, actor.Get<SpatialState>().Position, true);
            if (d > best || d == best && result != default && id.Value > result.Value) continue;
            result = id;
            best = d;
        }
        return result;
    }

    internal EntityId AttackTarget(EntityId id)
    {
        if (!TryGetEntity(id, out var actor)) return default;
        var order = actor.Get<OrderState>();
        return order.HasOrder && order.ActiveOrder.Kind == Orders.UnitActionKind.Attack ? order.ActiveOrder.Target : default;
    }

    internal WorldPosition? Incoming(EntityId id, int radius)
    {
        if (!OrbitalPosition(id, out var p) || !TryGetGameplayOwner(id, out uint owner)) return null;
        RefreshInterceptionIndex();
        if (_interceptableShots.Count == 0) return null;
        _interceptionIndex.Query(p, p, radius, _orbitalCandidates);
        long best = (long)radius * radius, key = long.MaxValue;
        WorldPosition? point = null;
        foreach (var token in _orbitalCandidates)
        {
            var shot = _projectiles[(int)token.Value - 1];
            if (shot.Health == 0 || AreAllied(owner, shot.Owner) || !ObservesMunition(owner, shot)) continue;
            long d = ProjectileDistanceSquared(p, shot.Position, true);
            if (d > best || d == best && shot.Id >= key) continue;
            best = d;
            key = shot.Id;
            point = shot.Position;
        }
        return point;
    }

    internal EntityId LaunchCraft(EntityId source, int type, int offsetX, int offsetY)
    {
        if (_mechanics.Orbits == null || !OrbitalPosition(source, out var point) || Offline(source) ||
            !TryGetGameplayOwner(source, out uint owner) || owner == 0 || !_types[type].Movable) return default;
        return SpawnFromRule(type, point with
        {
            X = (int)Math.Clamp((long)point.X + offsetX, 0, Width - 1),
            Y = (int)Math.Clamp((long)point.Y + offsetY, 0, Depth - 1)
        }, owner);
    }

    internal void RecoverCraft(EntityId craft)
    {
        if (Systems(craft)?.CarrierCraft == true) DestroyIndex(_indices[craft], wreck: false);
    }

    internal void FlyCraft(EntityId craft, WorldPosition destination, int speed)
    {
        if (Systems(craft)?.Autonomous != true || speed is <= 0 or > 1024) return;
        ref var state = ref _entityHandles[_indices[craft]].Get<SpatialState>();
        state.Position = MovementMath.SpatialStep(state.Position, destination with
            { X = Math.Clamp(destination.X,0,Width-1), Y = Math.Clamp(destination.Y,0,Depth-1) }, speed);
    }

    internal bool Board(EntityId craft, EntityId target)
    {
        if (Systems(craft)?.Autonomous != true || Systems(target) is not { CarrierCraft: false } ||
            !TryGetGameplayOwner(craft, out uint owner) || !TryGetGameplayOwner(target, out uint other) ||
            owner == 0 || other == 0 || AreAllied(owner, other) || !TypeOf(_entityHandles[_indices[target]]).Movable) return false;
        ChangeOwner(_indices[target], owner);
        return true;
    }

    internal long LaunchAtSite(EntityId ship, EntityId site, int mount)
    {
        if (!OrbitalPosition(ship, out var origin) || !OrbitalPosition(site, out var point) ||
            !TryGetGameplayOwner(ship, out uint owner) || !TryGetGameplayOwner(site, out uint defender) ||
            AreAllied(owner, defender) || Offline(ship) || TypeOf(_entityHandles[_indices[site]]).Id != _mechanics.Orbits?.Surface?.Unit)
            return 0;
        var actor = _entityHandles[_indices[ship]];
        var hardpoint = TypeOf(actor).Weapons[mount];
        var weapon = hardpoint.Weapon;
        ref var state = ref actor.Get<CombatState>().Weapons[mount];
        if (weapon.Interceptable == null || Tick < state.ReadyTick ||
            ProjectileDistanceSquared(origin, point, true) > (long)weapon.Range * weapon.Range ||
            hardpoint.AmmoPool is not { } pool || !actor.Get<AmmoState>().TrySpend(pool, hardpoint.AmmoCost)) return 0;
        state.ReadyTick = Tick + weapon.CooldownTicks;
        int index = _indices[ship];
        long id = _nextProjectileId;
        Launch(index, -1, mount, weapon, origin, point, actor.Get<EntityIdentity>().Type, default,
            CaptureDeparture(index, default), default, 0);
        _refreshInterceptableShots = true;
        return id;
    }
}
