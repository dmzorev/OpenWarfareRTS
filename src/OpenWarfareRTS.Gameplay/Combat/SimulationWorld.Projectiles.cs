using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Simulation;
namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int HomingLaunchTicks = 3;
    private readonly record struct ProjectileLaunch(WorldPosition Origin, int Distance, ulong Observers);

    private struct ProjectileState
    {
        public long Id, BornTick;
        public long InterceptTarget;
        public EntityId Source, Target;
        public uint Owner;
        public int UnitType, Mount, Remaining, InitialDistance;
        public int Health;
        public int? DamageOverride, PassengerOverride;
        // A transport is the physical source. Only its passenger receives experience.
        public EntityId Gunner;
        public WorldPosition Previous, Position, Destination;
        public WorldPosition GravityVelocity, GravityOffset;
        public WeaponDefinition Weapon;
        public HoverEndpoints Hover;
        public int LaunchElevation;
        public byte LaunchSubmergence;
        public ProjectileDeparture Departure;
        public ProjectileLaunch? LaunchAnchor;
        public FacingDirection FanDirection;
        public bool Forced;
    }
    private readonly List<ProjectileState> _projectiles = [];
    private long _nextProjectileId = 1;
    public int ProjectileCount => _projectiles.Count;
    private ProjectileDeparture CaptureDeparture(int source, FacingDirection facing)
    {
        var actor = _entityHandles[source];
        var spatial = actor.Get<SpatialState>();
        var origin = spatial.Position;
        var motion = new FacingDirection(origin.X - spatial.Previous.X, origin.Y - spatial.Previous.Y);
        var type = TypeOf(actor).Definition;
        var body = actor.Get<PresentationState>().BodyFacing;
        if (type.Flight is null && motion != default) body = TurnBody(body, motion, type.Spatial!.TurnRate);
        return new(Tick, actor.Get<EntityIdentity>().Id, origin, body, facing);
    }

    // Sweep from the near edge to the far edge. Scatter and ground sampling follow this offset.
    private WorldPosition StrafePoint(WorldPosition center, FacingDirection facing, WeaponDefinition weapon, int remaining)
    {
        int intervals = weapon.Burst - 1;
        int offset = weapon.StrafeLength / 2 - weapon.StrafeLength * remaining / intervals;
        var forward = AirMovement.Direction(AirMovement.Heading(facing.X, facing.Y));
        return center with
        {
            X = Math.Clamp(center.X + (int)((long)forward.X * offset / 65536), 0, Width - 1),
            Y = Math.Clamp(center.Y + (int)((long)forward.Y * offset / 65536), 0, Depth - 1)
        };
    }

    private WorldPosition ScatterImpact(WorldPosition target, WeaponDefinition weapon, int radius, ulong shotKey, EntityId source, bool airborne)
    {
        var random = new DeterministicRandom(_random.State ^ shotKey ^ ((ulong)source.Value << 32));
        int minX = Math.Max(-radius, -target.X), maxX = Math.Min(radius, Width - 1 - target.X);
        int minY = Math.Max(-radius, -target.Y), maxY = Math.Min(radius, Depth - 1 - target.Y);
        if (minX > maxX || minY > maxY) return target;
        int closestX = Math.Clamp(0, minX, maxX), closestY = Math.Clamp(0, minY, maxY);
        if (closestX * closestX + closestY * closestY > radius * radius) return target;
        int x, y;
        do
        {
            x = minX + random.NextInt(maxX - minX + 1);
            y = minY + random.NextInt(maxY - minY + 1);
        } while (x * x + y * y > radius * radius);
        var point = target with { X = target.X + x, Y = target.Y + y };
        if (airborne || _navigation is null) return point;
        var grid = GroundGrid(target);
        return WeaponPoint(point with { Elevation = grid.SurfaceElevationAt(point) }, weapon);
    }

    private static FacingDirection FanDirection(WeaponDefinition weapon, int remaining, FacingDirection aim)
    {
        if (weapon.LaunchFan == 0) return default;
        int edge = weapon.Burst - 1;
        int lane = edge - 2 * remaining;
        int offset = weapon.LaunchFan * lane / edge;
        return new(aim.X + (int)((long)-aim.Y * offset / 1000),
            aim.Y + (int)((long)aim.X * offset / 1000));
    }

    private void Launch(int source, int target, int mount, WeaponDefinition weapon, WorldPosition muzzle, WorldPosition destination,
        int weaponUnitType, HoverEndpoints hover, ProjectileDeparture departure, FacingDirection fan, ulong observers,
        long interceptTarget = 0, bool forced = false, int? damageOverride = null, int? passengerOverride = null, EntityId gunner = default)
    {
        var actor = _entityHandles[source];
        byte launchSubmergence = 0;
        if (actor.Has<SubmergenceState>())
        {
            ref var dive = ref actor.Get<SubmergenceState>();
            launchSubmergence = (byte)(dive.DepthAt(Tick) * byte.MaxValue / dive.Duration);
        }
        _projectiles.Add(new() { Id = checked(_nextProjectileId++), BornTick = Tick, Source = actor.Get<EntityIdentity>().Id,
            Gunner = gunner, PassengerOverride = passengerOverride,
            DamageOverride = damageOverride, InterceptTarget = interceptTarget, Health = weapon.Interceptable?.Health ?? 0, Forced = forced,
            Target = target < 0 ? default : _entityHandles[target].Get<EntityIdentity>().Id,
            Owner = actor.Get<OwnershipState>().Owner, UnitType = weaponUnitType, Mount = mount, Previous = muzzle, Position = muzzle,
            Destination = destination, Weapon = weapon, Remaining = weapon.TravelLimit, Hover = hover, LaunchElevation = muzzle.Elevation,
            Departure = departure, FanDirection = fan, LaunchSubmergence = launchSubmergence,
            LaunchAnchor = departure == default ? null :
                new(muzzle, Math.Max(1, ProjectileTravel(muzzle, destination, weapon.SpatialTrajectory)), observers),
            InitialDistance = Math.Max(1, (int)SquareRoot((ulong)DistanceSquared(muzzle, destination))) });
        if (interceptTarget != 0) _guidedInterceptors++;
    }

    private static int ProjectileTravel(WorldPosition from, WorldPosition to, bool spatial)
    {
        long squared = ProjectileDistanceSquared(from, to, spatial);
        int distance = (int)SquareRoot((ulong)squared);
        return (long)distance * distance < squared ? distance + 1 : distance;
    }

    private void UpdateProjectiles()
    {
        StepInterceptors();
        bool reindex = _interceptableShots.Count != 0;
        int write = 0;
        for (int read = 0; read < _projectiles.Count; read++)
        {
            StepCancellation.ThrowIfCancellationRequested();
            var shot = _projectiles[read]; var weapon = shot.Weapon;
            if (shot.InterceptTarget != 0)
            {
                if (shot.Remaining > 0) _projectiles[write++] = shot; else _guidedInterceptors--;
                continue;
            }
            if (weapon.Interceptable is not null)
            {
                reindex = true;
                if (shot.Health == 0) continue;
            }
            if (CurrentOrbits is not { Dynamic: true } || shot.BornTick == Tick) shot.Previous = shot.Position;
            if (shot.BornTick == Tick) { _projectiles[write++] = shot; continue; }
            if (!UpdateProjectileAim(ref shot,out bool guided)) { Expire(shot); continue; }
            bool spatial = weapon.SpatialTrajectory || _underpassNavigation is not null;
            var next = ProjectileStep(ref shot,guided);
            // Round distance upwards so rounding cannot extend a missile's fuel budget.
            shot.Remaining -= Math.Max(1, ProjectileTravel(shot.Position, next, spatial));
            // shortcut: wall effects use the segment start; calculate exact entry when impact placement matters.
            bool traceTerrain = Horizons != null || weapon.HasFlightProfile || TracesCliffRelief(weapon) || _underpassNavigation is not null || weapon.RequiredTerrain.HasValue;
            if (!traceTerrain && CombatTerrain() is { } grid &&
                !(spatial ? SpatialTerrainClear(shot.Position, next) : TerrainGeometry.Clear(grid, shot.Position, next, 0)))
            { Hit(shot, default, shot.Position, terrainHit: true); continue; }
            int fraction = 65537;
            var hit = weapon.Projectile == ProjectileKind.Grenade ? default :
                TraceProjectileHit(weapon, shot.Source, shot.Owner, shot.Position, next, swept: true, out fraction,
                    forcedTarget: shot.Forced ? shot.Target : default);
            int wall = traceTerrain ? SpatialTerrainHit(shot.Position, next, profile: weapon.HasFlightProfile,
                requiredTerrain: weapon.RequiredTerrain) : 65537;
            if (wall <= 65536 && wall <= fraction)
            { Hit(shot, default, SpatialInterpolate(shot.Position, next, wall), terrainHit: true); continue; }
            if (hit.Value != 0 && fraction <= 65536)
            { Hit(shot, hit, spatial ? SpatialInterpolate(shot.Position, next, fraction) : Interpolate(shot.Position, next, fraction)); continue; }
            shot.Position = next;
            if (shot.Position == Shift(shot.Destination,shot.GravityOffset))
            {
                EntityId bridge = IsBridge(shot.Target) && (weapon.ScatterRadius == 0 ||
                    DistanceSquared(shot.Position, TargetContact(_indices[shot.Target], shot.Position)) <= (long)weapon.SplashRadius * weapon.SplashRadius)
                    ? shot.Target : default;
                if (bridge == default && shot.Forced && weapon.Projectile == ProjectileKind.Grenade &&
                    TryGetEntity(shot.Target, out var victim) && IsOnMap(victim) &&
                    ObjectGeometry.WithinRadius(TypeOf(victim), victim.Get<SpatialState>().Position, shot.Position, 0))
                    bridge = shot.Target;
                Hit(shot, bridge, shot.Position);
                continue;
            }
            if (shot.Remaining <= 0) { Expire(shot); continue; }
            _projectiles[write++] = shot;
        }
        if (write < _projectiles.Count) _projectiles.RemoveRange(write, _projectiles.Count - write);
        _refreshInterceptableShots |= reindex;
        void Hit(ProjectileState shot, EntityId target, WorldPosition point, bool terrainHit = false)
        {
            var hover = target != default && _indices.TryGetValue(target, out int index) && TypeOf(_entityHandles[index]).Flight?.Mode == FlightMode.Hover
                ? HoverEndpoints.Target : HoverEndpoints.None;
            EmitEvent(new(Tick, WorldEventKind.ProjectileImpact, shot.Source, point, shot.UnitType, TargetEntity: target,
                Mount: shot.Mount, SourcePosition: shot.Previous, ProjectileId: shot.Id)
                { Hover = hover, Impact = CaptureImpact(point, target, terrainHit) });
            Impact(shot.Weapon, shot.Owner, target, point, shot.Source, shot.Previous, forcedTarget: shot.Forced ? shot.Target : default, damageOverride: shot.DamageOverride,
                passengerOverride: shot.PassengerOverride, gunner: shot.Gunner);
        }
        void Expire(ProjectileState shot) => EmitEvent(new(Tick, WorldEventKind.ProjectileExpired, shot.Source, shot.Position, shot.UnitType, Mount: shot.Mount, ProjectileId: shot.Id));
    }

    private ImpactContact CaptureImpact(WorldPosition point, EntityId target, bool terrainHit = false)
    {
        if (TryGetEntity(target, out var entity))
            return new(point, target, entity.Get<EntityIdentity>().Type, Airborne: Airborne(entity));
        if (_navigation is null || (uint)point.X >= (uint)Width || (uint)point.Y >= (uint)Depth)
            return new(point);
        var grid = GroundGrid(point);
        // Ground-target and scatter points can be raised slightly above the playable surface.
        if (!terrainHit && point.Elevation - (long)grid.SurfaceElevationAt(point) > WorldPosition.UnitsPerCell / 4)
            return new(point, Airborne: true);
        return new(point, Terrain: grid.TerrainAt(point));
    }

    private bool UpdateProjectileAim(ref ProjectileState shot,out bool guided)
    {
        guided = false;
        if (!shot.Weapon.Homing || shot.Target == default) return true;
        // Losing the spotter leaves the missile with its last fix. Do not query
        // a hidden ship's live pose or infer its destruction from the guidance.
        if (Horizons != null && !IsVisible(shot.Owner,shot.Target) && RadarLevel(shot.Owner,shot.Target) == 0)
            return true;
        if (!_indices.TryGetValue(shot.Target, out int target) || !IsOnMap(_entityHandles[target])) return false;
        if (shot.Forced && !IsVisible(shot.Owner, shot.Target)) return true;
        if (shot.Weapon.TrackRadar && !IsVisible(shot.Owner, shot.Target) &&
            !RadarTracksAircraft(shot.Owner, shot.Target, shot.Weapon.MinimumContact)) return false;
        guided = true;
        int launchTicks = shot.Weapon is { HasFlightProfile: true, ScatterRadius: 0, LaunchFan: 0 }
            ? Math.Max(HomingLaunchTicks, shot.Weapon.VerticalLaunchTicks) : shot.Weapon.VerticalLaunchTicks + HomingLaunchTicks;
        if (Tick - shot.BornTick <= launchTicks) return true;
        var entity = _entityHandles[target];
        // Aim through the centre of a tracked ship. Rounding the nearest point to
        // its moving rim can leave the terminal step just outside the hit volume.
        if (Horizons?.IndirectWeapon == shot.Weapon.Id || shot.Weapon.SpatialTrajectory && TypeOf(entity).Body.IsCylinder)
        {
            shot.Destination = entity.Get<SpatialState>().Position;
            return true;
        }
        var aim = TargetContact(target, shot.Position);
        if (!IsBridge(shot.Target)) aim = aim with { Elevation = entity.Get<SpatialState>().Position.Elevation };
        shot.Destination = WeaponPoint(aim, shot.Weapon, Airborne(entity));
        return true;
    }

    private static bool WithinBowArc(FacingDirection bow, FacingDirection target) =>
        target != default && Math.Abs(HeadingDifference(AirMovement.Heading(bow.X, bow.Y),
            AirMovement.Heading(target.X, target.Y))) <= 128;

    private static int HeadingDifference(int from, int to) => ((to - from + 512) & 1023) - 512;

    private static WorldPosition Shift(WorldPosition point, WorldPosition delta) =>
        new(point.X+delta.X,point.Y+delta.Y,point.Elevation+delta.Elevation);

    private WorldPosition ProjectileStep(ref ProjectileState shot, bool guided)
    {
        if (Horizons is not { ProjectileGravity: true } field || !shot.Weapon.SpatialTrajectory)
            return FlightStep(shot);

        // A free round follows the original firing solution plus accumulated drift.
        // Feeding the displaced position back into FlightStep would give even a
        // railgun round automatic course correction on every tick.
        var nominal = shot;
        if (guided) shot.GravityOffset = default;
        else
        {
            var offset = shot.GravityOffset;
            nominal.Position = new(shot.Position.X-offset.X,shot.Position.Y-offset.Y,shot.Position.Elevation-offset.Elevation);
        }
        var planned = FlightStep(nominal);
        var pull = field.ProjectileAcceleration(shot.Position);
        var velocity = Shift(shot.GravityVelocity,pull);
        const int scale = OrbitalField.GravityScale;
        int speed = FlightSpeed(shot);
        // Guidance trims accumulated drift over the cruise leg and counters the
        // full pull in the last few ticks. Loss of contact removes this thrust.
        int trim = guided ? Math.Min(15,ProjectileTravel(shot.Position,shot.Destination,true)/speed) : 16;
        int limit = Math.Min(speed,4096)*scale/3;
        int Steer(int v) => Math.Clamp(v*trim/16,-limit,limit);
        velocity = shot.GravityVelocity = new(Steer(velocity.X),Steer(velocity.Y),Steer(velocity.Elevation));
        int Round(int v) => (v + Math.Sign(v)*scale/2)/scale;
        var displacement = new WorldPosition(Round(velocity.X),Round(velocity.Y),Round(velocity.Elevation));
        var next = Shift(Shift(planned,shot.GravityOffset),displacement);
        if (!guided) shot.GravityOffset = Shift(shot.GravityOffset,displacement);
        // Gravity costs real travel distance. Never trace past the remaining range.
        return SpatialStep(shot.Position,next,shot.Remaining);
    }

    private OrbitalThrust? MissileDrive(in ProjectileState shot) =>
        shot.Weapon is { Projectile: ProjectileKind.Missile, SpatialTrajectory: true }
            ? CurrentOrbits?.Propulsion?.Missile : null;

    // Age is part of the projectile snapshot. No second velocity state is
    // needed for a guided round that accelerates all the way to impact.
    private int FlightSpeed(in ProjectileState shot)
    {
        if (MissileDrive(shot) is not { } drive) return shot.Weapon.ProjectileSpeed;
        long age = Math.Max(1,Tick-shot.BornTick-shot.Weapon.VerticalLaunchTicks);
        return (int)Math.Max(1,Math.Min(drive.Speed,age*drive.Acceleration)/OrbitalThrust.Scale);
    }

    private WorldPosition FlightStep(ProjectileState shot)
    {
        var weapon = shot.Weapon;
        long age = Tick - shot.BornTick - weapon.VerticalLaunchTicks;
        if (weapon.VerticalLaunchTicks > 0 && age <= 0)
        {
            int rise = VerticalLaunchHeight(weapon);
            return shot.Position with { Elevation = shot.LaunchElevation + (int)(rise * (Tick - shot.BornTick) / weapon.VerticalLaunchTicks) };
        }
        int budget = Math.Min(shot.Remaining, FlightSpeed(shot));
        // Retain the normal ballistic profile in open space. Near either globe the
        // upward lift could drive a shot from the lower hemisphere into the surface.
        if (Horizons is { } field && weapon.Id == field.IndirectWeapon &&
            (!field.ClearsProfile(shot.LaunchAnchor?.Origin ?? shot.Position,shot.Destination,weapon.TrajectoryHeight)
                || field.Blocks(shot.Position,shot.Destination)))
        {
            // Fly the curved leg at the same speed and fuel cost as the terminal leg.
            // Aim at the actual hull, even if its near edge lies inside ship clearance.
            var aim = field.Blocks(shot.Position,shot.Destination)
                ? field.Course(shot.Position,field.Accessible(shot.Destination)) : shot.Destination;
            return SpatialStep(shot.Position,aim,budget);
        }
        var facing = shot.FanDirection != default ? shot.FanDirection : shot.Departure.MountFacing;
        if (weapon.BowLaunch && Tick - shot.BornTick <= 2 && facing != default)
        {
            int heading = AirMovement.Heading(facing.X, facing.Y);
            if (Tick - shot.BornTick == 2)
            {
                int targetHeading = AirMovement.Heading(shot.Destination.X - shot.Position.X, shot.Destination.Y - shot.Position.Y);
                heading += HeadingDifference(heading, targetHeading) / 2;
            }
            var direction = AirMovement.Direction(heading);
            int distance = (int)SquareRoot((ulong)DistanceSquared(shot.Position, shot.Destination));
            int step = Math.Min(budget, Math.Max(1, distance / 3));
            return new(Math.Clamp(shot.Position.X + direction.X * step / 65536, 0, Width - 1),
                Math.Clamp(shot.Position.Y + direction.Y * step / 65536, 0, Depth - 1), shot.Position.Elevation);
        }
        if (weapon.Homing && age <= HomingLaunchTicks && facing != default &&
            (weapon.VerticalLaunchTicks == 0 || !weapon.HasFlightProfile))
        {
            int heading = AirMovement.Heading(facing.X, facing.Y);
            if (shot.InterceptTarget != 0 && age > 1 && (shot.Destination.X != shot.Position.X || shot.Destination.Y != shot.Position.Y))
            {
                int targetHeading = AirMovement.Heading(shot.Destination.X - shot.Position.X, shot.Destination.Y - shot.Position.Y);
                heading += HeadingDifference(heading, targetHeading) * (int)(age - 1) / HomingLaunchTicks;
            }
            var direction = AirMovement.Direction(heading);
            bool nearGround = shot.Position.Elevation < GroundHeight(shot.Position) + 384;
            return new(Math.Clamp(shot.Position.X + direction.X * budget / 65536, 0, Width - 1),
                Math.Clamp(shot.Position.Y + direction.Y * budget / 65536, 0, Depth - 1),
                shot.Position.Elevation + (weapon.SpatialTrajectory && nearGround ? Math.Min(96, budget / 3) : 0));
        }
        if (weapon.HasFlightProfile) return ProfileStep(shot, MissileDrive(shot) == null ? shot.Remaining : budget);
        bool spatial = weapon.SpatialTrajectory || _underpassNavigation is not null;
        var next = spatial ? SpatialStep(shot.Position, shot.Destination, budget) : StepTowards(shot.Position, shot.Destination, budget);
        if (weapon.LaunchFan == 0 || age > 6 || next == shot.Destination) return next;
        int horizontal = ProjectileTravel(shot.Position, next, spatial: false);
        next = FanStep(shot, next, horizontal, (int)age);
        return spatial ? SpatialStep(shot.Position, next, budget) : next;
    }
    private EntityId TraceProjectileHit(WeaponDefinition weapon, EntityId source, uint owner,
        WorldPosition from, WorldPosition to, bool swept, out int fraction, EntityId forcedTarget = default)
    {
        EntityId hit = default;
        fraction = 65537;
        (_combatIndex ?? _motion)!.Query(from, to, 0, _combatCandidates);
        foreach (var id in _combatCandidates)
        {
            if (!_indices.TryGetValue(id, out int i)) continue;
            var actor = _entityHandles[i];
            if (!WeaponAccepts(weapon, actor) || id == source || IsBridge(id) ||
                id != forcedTarget && !weapon.FriendlyFire && AreAllied(actor.Get<OwnershipState>().Owner, owner))
                continue;
            var spatial = actor.Get<SpatialState>();
            var previous = swept ? spatial.Previous : spatial.Position;
            var type = TypeOf(actor);
            int t;
            if (weapon.SpatialTrajectory || _underpassNavigation is not null)
                t = SpatialHitFraction(from, to, previous, spatial.Position, type);
            else if (type.Footprint is { } footprint)
            {
                t = 65537;
                foreach (var bounds in footprint.TargetBounds)
                    t = Math.Min(t, BodyGeometry.HitBoxFraction(from, to, bounds.Translate(spatial.Position)));
            }
            else if (type.Body.Kind == BodyKind.Box)
                t = BodyGeometry.HitBoxFraction(new(from.X - previous.X, from.Y - previous.Y),
                    new(to.X - spatial.Position.X, to.Y - spatial.Position.Y), ObjectGeometry.Box(type.Body, default));
            else
                t = HitFraction(from, to, previous, spatial.Position, type.Body.HalfWidth);
            if (t > 65536 || t > fraction || t == fraction && hit != default && id.Value > hit.Value) continue;
            fraction = t;
            hit = id;
        }
        return hit;
    }

    private static WorldPosition Interpolate(WorldPosition a, WorldPosition b, int fraction) =>
        new(a.X + (int)(((long)b.X - a.X) * fraction / 65536), a.Y + (int)(((long)b.Y - a.Y) * fraction / 65536), a.Elevation);
    private static int HitFraction(WorldPosition a0, WorldPosition a1, WorldPosition b0, WorldPosition b1, int radius)
    {
        long x = (long)a0.X - b0.X, y = (long)a0.Y - b0.Y;
        long dx = (long)a1.X - a0.X - ((long)b1.X - b0.X), dy = (long)a1.Y - a0.Y - ((long)b1.Y - b0.Y);
        Int128 length = (Int128)dx * dx + (Int128)dy * dy;
        int closest = length == 0 ? 0 : (int)Int128.Clamp(-((Int128)x * dx + (Int128)y * dy) * 65536 / length, 0, 65536);
        bool Inside(int t)
        {
            Int128 px = (Int128)x * 65536 + (Int128)dx * t, py = (Int128)y * 65536 + (Int128)dy * t;
            return px * px + py * py <= (Int128)radius * radius * 65536 * 65536;
        }
        if (!Inside(closest)) return 65537;
        int low = 0, high = closest;
        while (low < high) { int mid = (low + high) / 2; if (Inside(mid)) high = mid; else low = mid + 1; }
        return low;
    }
    public void CopyProjectilePoses(Span<ProjectilePose> destination)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("An interrupted world cannot publish a frame.");
        if (destination.Length < _projectiles.Count) throw new ArgumentException("Destination is too small.", nameof(destination));
        for (int i = 0; i < _projectiles.Count; i++)
        {
            var shot = _projectiles[i]; var current = shot.Position; var previous = shot.Previous;
            ProjectileLaunchProjection? launchProjection = null;
            if (shot.LaunchAnchor is { } launch)
            {
                int travelled = shot.Weapon.TravelLimit - shot.Remaining;
                int previousTravel = shot.BornTick == Tick ? 0 :
                    travelled - Math.Max(1, ProjectileTravel(previous, current, shot.Weapon.SpatialTrajectory));
                launchProjection = new(launch.Origin, launch.Origin.Elevation - shot.Departure.Origin.Elevation,
                    Weight(previousTravel), Weight(travelled))
                {
                    ProfileProgress = shot.Weapon.HasFlightProfile
                        ? MissileDrive(shot) is { } drive ? PoweredProgress(shot,drive)/65536f
                            : Math.Clamp((Tick - shot.BornTick - shot.Weapon.VerticalLaunchTicks) / (float)ProfileFlightTicks(shot), 0, 1)
                        : 0,
                    LaunchTangent = shot.Weapon.Trajectory == ProjectileTrajectory.Arc ||
                                    shot.Weapon is { Projectile: ProjectileKind.Cannon, Trajectory: ProjectileTrajectory.Direct }
                        ? shot.Weapon.LaunchTangent(launch.Origin, shot.Destination) : null
                };
                float Weight(int distance)
                {
                    float fraction = Math.Clamp((float)distance / launch.Distance, 0, 1);
                    return 1 - (shot.Weapon.HasFlightProfile ? fraction * fraction * (3 - 2 * fraction) : fraction);
                }
            }
            // Only ground throws get the extra display arc. Airborne releases start at the carrier.
            if (!shot.Weapon.HasFlightProfile && shot.Weapon.Projectile == ProjectileKind.Grenade && _types[shot.UnitType].Flight is null)
            {
                long distance = shot.InitialDistance;
                current = Arc(current); previous = Arc(previous);
                WorldPosition Arc(WorldPosition point)
                {
                    long remaining = Math.Min(distance, (long)SquareRoot((ulong)DistanceSquared(point, shot.Destination)));
                    return point with { Elevation = point.Elevation + (int)(4 * 1024 * remaining * (distance - remaining) / (distance * distance)) };
                }
            }
            destination[i] = new(shot.Id, shot.UnitType, shot.Mount, previous, current,
                (shot.Weapon.HasFlightProfile || shot.Weapon.Homing) && (current.X != previous.X || current.Y != previous.Y)
                    ? new(current.X - previous.X, current.Y - previous.Y)
                    : shot.BornTick == Tick && shot.Weapon.Homing && shot.Departure.MountFacing != default ? shot.Departure.MountFacing
                    : shot.BornTick == Tick && shot.FanDirection != default ? shot.FanDirection :
                        new(shot.Destination.X - shot.Position.X, shot.Destination.Y - shot.Position.Y))
            {
                Projection = shot.Hover == HoverEndpoints.None ? default :
                    new(shot.Hover, shot.LaunchElevation, shot.Destination, shot.Weapon.TravelLimit - shot.Remaining),
                Departure = shot.Departure,
                LaunchSubmergence = shot.LaunchSubmergence,
                LaunchProjection = launchProjection,
                LaunchObservers = shot.LaunchAnchor?.Observers ?? 0
            };
        }
    }
    private void WriteProjectiles(BinaryWriter writer)
    {
        writer.Write(_nextProjectileId); writer.Write(_projectiles.Count);
        foreach (var shot in _projectiles)
        {
            writer.Write(shot.Id); writer.Write(shot.BornTick); writer.Write(shot.Source.Value); writer.Write(shot.Target.Value); writer.Write(shot.Owner);
            writer.Write(shot.UnitType); writer.Write(shot.Mount); writer.Write(shot.Remaining); writer.Write(shot.InitialDistance);
            writer.Write(shot.Position.X); writer.Write(shot.Position.Y); writer.Write(shot.Position.Elevation);
            writer.Write(shot.Destination.X); writer.Write(shot.Destination.Y); writer.Write(shot.Destination.Elevation);
            if (_mechanics.Orbits is { ProjectileGravity: true })
            {
                writer.Write(shot.GravityVelocity.X); writer.Write(shot.GravityVelocity.Y); writer.Write(shot.GravityVelocity.Elevation);
                writer.Write(shot.GravityOffset.X); writer.Write(shot.GravityOffset.Y); writer.Write(shot.GravityOffset.Elevation);
            }
            if (shot.Weapon.HasFlightProfile || shot.Weapon.VerticalLaunchTicks != 0) writer.Write(shot.LaunchElevation);
            if (shot.Weapon.LaunchFan > 0 || shot.Weapon.BowLaunch) { writer.Write(shot.FanDirection.X); writer.Write(shot.FanDirection.Y); }
            if (shot.Weapon.Interceptable is not null) writer.Write(shot.Health);
            if (shot.Weapon.TrackRadar) writer.Write(shot.InterceptTarget);
            if (shot.DamageOverride is int damage) { writer.Write(-63); writer.Write(damage); }
            if (shot.Gunner != default) { writer.Write(-92); writer.Write(shot.Gunner.Value); }
            if (shot.PassengerOverride is int passenger) { writer.Write(-93); writer.Write(passenger); }
            if (shot.Forced) writer.Write(-44);
            if (shot.Weapon.Homing && Tick - shot.BornTick <=
                HomingLaunchTicks + (shot.Weapon.HasFlightProfile ? 0 : shot.Weapon.VerticalLaunchTicks))
            {
                var heading = shot.FanDirection != default ? shot.FanDirection : shot.Departure.MountFacing;
                writer.Write(heading.X); writer.Write(heading.Y);
            }
        }
    }
}
