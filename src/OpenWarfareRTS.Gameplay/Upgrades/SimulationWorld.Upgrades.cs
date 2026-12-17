using Frent;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private struct UpgradeState()
    {
        public int Completed = -1, Project = -1, Work;
        public EntityId Support;
        public uint Payer;
    }

    private readonly SortedSet<uint> _upgradeProjects = [];
    private readonly List<uint> _upgradePass = [];

    private static int CompletedUpgrade(Entity actor) => actor.Has<UpgradeState>() ? actor.Get<UpgradeState>().Completed : -1;
    internal bool HasEquipment(EntityId id, string equipment) =>
        TryGetEntity(id, out var actor) && HasEquipment(actor, equipment);

    private bool HasEquipment(Entity actor, string? equipment)
    {
        if (equipment is null) return true;
        int installed = UnitDefinition.EquipmentOf(CompletedUpgrade(actor));
        return installed != 0 && TypeOf(actor).UpgradeIndex(equipment) is >= 0 and var index &&
            (installed & (1 << index)) != 0;
    }

    /// <summary>Scenario setup for a surface base, using the same slots as paid installations.</summary>
    public void AddInitialSurfaceEquipment(EntityId site, string equipment)
    {
        ThrowIfDisposed();
        if (Tick != 0 || !TryGetEntity(site, out var actor) || TypeOf(actor).Id != _mechanics.Orbits?.Surface?.Unit)
            throw new InvalidOperationException("Expected a surface base during scenario setup.");
        var type = TypeOf(actor);
        int slot = type.UpgradeIndex(equipment);
        uint states = 0;
        if (slot < 0 || type.Upgrades[slot].Group == null || !type.CanInstall(type.Upgrades[slot], ReadUpgrade(actor, type, ref states)))
            throw new ArgumentException("Invalid or occupied equipment slot.", nameof(equipment));
        ref var state = ref actor.Get<UpgradeState>();
        state.Completed = UnitDefinition.EncodeEquipment(UnitDefinition.EquipmentOf(state.Completed) | (1 << slot));
    }

    internal bool ResolveSurfaceAction(EntityId ship, EntityId site, string? equipment)
    {
        if (_mechanics.Orbits is not { Surface: { } surface } field ||
            !TryGetEntity(ship, out var attacker) || !IsOnMap(attacker) || !TypeOf(attacker).Movable ||
            !field.CanDock(attacker.Get<SpatialState>().Position) ||
            !TryGetEntity(site, out var actor) || !IsOnMap(actor) || TypeOf(actor).Id != surface.Unit) return false;
        uint owner = attacker.Get<OwnershipState>().Owner;
        if (owner == 0 || AreAllied(owner, actor.Get<OwnershipState>().Owner)) return false;
        if (equipment == null)
        {
            ChangeOwner(_indices[site], owner);
            return true;
        }

        return RemoveInstallation(site, equipment, owner);
    }

    internal bool RemoveInstallation(EntityId site, string equipment, uint attacker)
    {
        if (attacker == 0 || !TryGetEntity(site, out var actor) || TypeOf(actor).Id != _mechanics.Orbits?.Surface?.Unit ||
            AreAllied(attacker, actor.Get<OwnershipState>().Owner) || !HasEquipment(actor, equipment)) return false;
        var type = TypeOf(actor);
        int slot = type.UpgradeIndex(equipment);
        ref var state = ref actor.Get<UpgradeState>();
        int remaining = UnitDefinition.EquipmentOf(state.Completed) & ~(1 << slot);
        state.Completed = remaining == 0 ? -1 : UnitDefinition.EncodeEquipment(remaining);
        if (type.Upgrades[slot].Mounts.Count > 0) CancelWindups(_indices[site]);
        if (type.Upgrades[slot].Products.Count > 0) _production.CancelUnavailableProducts(actor);
        return true;
    }

    private int ActiveMounts(Entity actor)
    {
        var type = TypeOf(actor);
        if (type.OrbitalCruise)
        {
            var flight = actor.Get<FlightState>();
            if (!type.FlightWeaponsEnabled(flight.Descent, flight.LowerFlight)) return 0;
        }
        int enabled = type.EnabledMounts(CompletedUpgrade(actor));
        if (IsSubmerged(actor))
            for (int i = 0; i < type.Weapons.Count; i++)
                if (type.Weapons[i].SurfaceOnly) enabled &= ~(1 << i);
        return enabled;
    }

    private int WeaponCooldown(Entity actor, Combat.WeaponDefinition weapon)
    {
        int equipment = UnitDefinition.EquipmentOf(CompletedUpgrade(actor));
        if (equipment == 0) return weapon.CooldownTicks;
        var upgrades = TypeOf(actor).Upgrades;
        int rate = 100;
        for (int i = 0; i < upgrades.Count; i++)
            if ((equipment & (1 << i)) != 0) rate = Math.Max(rate, upgrades[i].ReloadRate);
        if (rate == 100) return weapon.CooldownTicks;
        // Preserve the firing animation and burst spacing, shortening the idle
        // reload by enough to achieve the configured rate for the full cycle.
        long firing = weapon.WindupTicks + (long)(weapon.Burst - 1) * weapon.BurstIntervalTicks;
        long cycle = ((weapon.CooldownTicks + firing) * 100 + rate - 1) / rate;
        return (int)Math.Max(1L, cycle - firing);
    }

    private static bool IsUpgrading(Entity actor) => actor.Has<UpgradeState>() && actor.Get<UpgradeState>().Work > 0;
    private static bool OwnsUpgradeProject(Entity actor, uint owner) => actor.Has<UpgradeState>() &&
        actor.Get<UpgradeState>() is { Project: >= 0 } project && project.Payer == owner;
    private bool UpgradeImmobilizes(Entity actor) => IsUpgrading(actor) && TypeOf(actor).Movable;

    private void ApplyUpgrade(WorldCommand command)
    {
        if (command.Kind == CommandKind.CancelUpgrade)
        {
            if (TryGetEntity(command.TargetEntity, out var pending) && pending.Has<UpgradeState>() &&
                pending.Get<UpgradeState>() is { Project: >= 0 } state && state.Payer == command.Owner)
            {
                CancelUpgrade(pending, restoreNeutral: true);
                return;
            }
            RejectAction(command.TargetEntity);
            return;
        }

        if (command.Recipients is not null || !_indices.TryGetValue(command.Entity, out int actorIndex) ||
            !_indices.TryGetValue(command.TargetEntity, out int targetIndex))
        { RejectAction(command.Entity); return; }

        var actor = _entityHandles[actorIndex];
        var target = _entityHandles[targetIndex];
        var type = TypeOf(target);
        int variant = type.UpgradeIndex(command.Action ?? type.DefaultUpgrade?.Id);
        bool selectedTarget = actorIndex == targetIndex;
        uint owner = selectedTarget && command.Owner != 0 ? command.Owner : actor.Get<OwnershipState>().Owner;
        uint previousOwner = target.Get<OwnershipState>().Owner;
        if (variant < 0 || owner == 0 || !IsOnMap(actor) || !IsOnMap(target) || IsConstructing(actor) ||
            IsConstructing(target))
        { RejectAction(command.TargetEntity); return; }

        var upgrade = type.Upgrades[variant];
        var progress = target.Get<UpgradeState>();
        if (!type.CanInstall(upgrade, new(progress.Completed < 0 ? null : type.Upgrades[progress.Completed].Id,
            null, 0, 0, 0, UnitDefinition.EquipmentOf(progress.Completed))))
        { RejectAction(command.TargetEntity); return; }
        if (target.Get<UpgradeState>() is { Project: >= 0 } existing)
        {
            if (existing.Payer != owner || existing.Project != variant || !upgrade.Support ||
                !selectedTarget && !CanSupportUpgrade(actor, target)) { RejectAction(command.TargetEntity); return; }
            if (!selectedTarget) _orders.IssueOrder(actorIndex, new(UnitActionKind.UpgradeSupport, default, command.TargetEntity), command.Queued);
            return;
        }
        if ((upgrade.ClaimNeutral ? previousOwner != 0 || _transport?.HasPassengers(target) == true ||
            target.Has<MineState>() && target.Get<MineState>().Remaining == 0 : owner != previousOwner) ||
            (upgrade.Support ? !selectedTarget && !CanSupportUpgrade(actor, target) : !selectedTarget) ||
            !_economy.Spend(owner, upgrade.Cost))
        { RejectAction(command.TargetEntity); return; }

        CancelTransformation(target.Get<EntityIdentity>().Id);
        if (upgrade.DroneEscort is { } escort)
        {
            RemoveEscortLinks(command.TargetEntity, wreck: true);
            _escorts.Add(command.TargetEntity.Value, new(escort.Count) { NextSlot = escort.Count });
        }
        ref var project = ref target.Get<UpgradeState>();
        project.Project = variant;
        project.Payer = owner;
        project.Support = upgrade.Support && !selectedTarget ? command.Entity : default;
        _upgradeProjects.Add(command.TargetEntity.Value);
        if (upgrade.Support && !selectedTarget)
            _orders.IssueOrder(actorIndex, new(UnitActionKind.UpgradeSupport, default, command.TargetEntity), command.Queued);
    }

    private bool CanSupportUpgradeProject(Entity actor, EntityId id) =>
        TryGetEntity(id, out var target) && target.Has<UpgradeState>() &&
        target.Get<UpgradeState>() is { Project: >= 0 } project && project.Payer == actor.Get<OwnershipState>().Owner &&
        TypeOf(target).Upgrades[project.Project].Support && CanSupportUpgrade(actor, target);

    private bool CanSupportUpgrade(Entity actor, Entity target)
    {
        var type = TypeOf(actor);
        return type.ConstructionRange > 0 && !UpgradeImmobilizes(actor) &&
            !GroundMovement.IsStranded(actor) && (type.Movable || InUpgradeRange(actor, target));
    }

    private bool InUpgradeRange(Entity actor, Entity target)
    {
        long range = TypeOf(actor).ConstructionRange;
        return ActorDistanceSquared(actor, target) <= range * range;
    }

    private IEnumerable<WorldPosition> UpgradeApproaches(Entity actor, Entity target)
    {
        var type = TypeOf(actor);
        int actorType = actor.Get<EntityIdentity>().Type;
        var from = actor.Get<SpatialState>().Position;
        var at = target.Get<SpatialState>().Position;
        if (type.Flight is { Mode: FlightMode.Hover }) { yield return at; yield break; }
        var targetType = TypeOf(target);
        if (targetType.Footprint is not { } footprint) yield break;
        foreach (var point in Construction.ConstructionGeometry.Approaches(footprint, at, from, type.Body,
            type.ConstructionRange, Width, Depth))
            if (ObjectGeometry.DistanceSquared(type, point, targetType, at, out _, out _) <= (long)type.ConstructionRange * type.ConstructionRange &&
                StopAllowed(actorType, point) && (_motion ?? _combatIndex)?.ClearPlacement(point, out _, type.Body) != false &&
                (_navigation is null || CanReach(actorType, from, point, StepCancellation))) yield return point;
    }

    private void PrepareUpgrades()
    {
        if (_upgradeProjects.Count == 0) return;
        _upgradePass.Clear();
        _upgradePass.AddRange(_upgradeProjects);
        foreach (uint id in _upgradePass)
        {
            if (!TryGetEntity(new(id), out var target)) continue;
            var state = target.Get<UpgradeState>();
            if (!TypeOf(target).Upgrades[state.Project].Support)
            {
                AdvanceUpgrade(target);
                continue;
            }
            if (TryGetEntity(state.Support, out var support) && IsOnMap(support) &&
                support.Get<OwnershipState>().Owner == state.Payer && CanSupportUpgrade(support, target) &&
                support.Get<OrderState>() is { HasOrder: true, ActiveOrder.Kind: UnitActionKind.UpgradeSupport } active &&
                active.ActiveOrder.Target.Value == id) continue;
            target.Get<UpgradeState>().Support = default;
            if ((Tick + id) % 8 != 0) continue;
            Entity best = default;
            long distance = 8192L * 8192;
            for (int index = 0; index < Count; index++)
            {
                var candidate = _entityHandles[index];
                var orders = candidate.Get<OrderState>();
                if (!orders.AutoBuild || !_stances[orders.Stance].Automatic || orders.HasOrder || orders.PendingOrders is { Count: > 0 } ||
                    orders.SuspendedOrder.HasValue || orders.CombatTarget != default || candidate.Get<MotionState>().Moving ||
                    candidate.Get<OwnershipState>().Owner != state.Payer || !IsOnMap(candidate) || !CanSupportUpgrade(candidate, target)) continue;
                long d = ActorDistanceSquared(candidate, target);
                if (d > distance || d == distance && best != default && candidate.Get<EntityIdentity>().Id.Value > best.Get<EntityIdentity>().Id.Value) continue;
                if (TypeOf(candidate).DroneEscort is { Role: DroneEscortRole.Engineering } escort)
                {
                    if (!TryDroneWorkPosition(candidate, target.Get<SpatialState>().Position, escort.Radius, out _)) continue;
                }
                else if (!InUpgradeRange(candidate, target) && TypeOf(target).Footprint is not null && !UpgradeApproaches(candidate, target).Any()) continue;
                best = candidate; distance = d;
            }
            if (best != default)
            {
                target.Get<UpgradeState>().Support = best.Get<EntityIdentity>().Id;
                _orders.IssueOrder(_indices[best.Get<EntityIdentity>().Id], new(UnitActionKind.UpgradeSupport, default, new(id)), false);
            }
        }
    }

    private void AdvanceUpgrade(Entity target)
    {
        ref var state = ref target.Get<UpgradeState>();
        var identity = target.Get<EntityIdentity>();
        var type = _types[identity.Type];
        var upgrade = type.Upgrades[state.Project];
        if (state.Work++ == 0)
        {
            int index = _indices[identity.Id];
            if (type.Movable)
            {
                ref var orders = ref target.Get<OrderState>();
                if (!orders.HasOrder || orders.ActiveOrder.Kind != UnitActionKind.UnloadAt)
                {
                    orders.HasOrder = false;
                    orders.OrderPhase = OrderPhase.Idle;
                }
                orders.CombatTarget = default;
                Halt(index);
                CancelWindups(index);
            }
            if (upgrade.ClaimNeutral) ChangeOwner(index, state.Payer, upgradeTransition: true);
            EmitUpgradeEvent(target, WorldEventKind.ConstructionStarted, state.Payer);
        }
        if (state.Work < upgrade.Ticks) return;
        uint payer = state.Payer;
        state.Completed = upgrade.Group is null ? state.Project :
            UnitDefinition.EncodeEquipment(UnitDefinition.EquipmentOf(state.Completed) | (1 << state.Project));
        ClearUpgradeProject(identity.Id, ref state);
        if (upgrade.DroneEscort is not null)
        {
            _escorts[identity.Id.Value].NextSlot = 0;
            _escortsNeedDeployment = true;
        }
        if (upgrade.ClaimNeutral) target.Get<HealthState>().Current = type.MaxHealth;
        EmitUpgradeEvent(target, WorldEventKind.ConstructionCompleted, payer);
    }

    private void CancelUpgrade(Entity target, bool restoreNeutral)
    {
        if (!target.Has<UpgradeState>()) return;
        ref var state = ref target.Get<UpgradeState>();
        if (state.Project < 0) return;
        var identity = target.Get<EntityIdentity>();
        var upgrade = _types[identity.Type].Upgrades[state.Project];
        uint payer = state.Payer;
        bool rollback = restoreNeutral && upgrade.ClaimNeutral && state.Work > 0;
        ClearUpgradeProject(identity.Id, ref state);
        _economy.Credit(payer, upgrade.Cost);
        if (upgrade.DroneEscort is not null && _escorts.TryGetValue(identity.Id.Value, out var escorts) && EscortProfile(target) is { } escort)
            ScheduleEscortReplacement(identity.Id.Value, escorts, 0, Tick + escort.RespawnTicks);
        if (rollback) ChangeOwner(_indices[identity.Id], 0, upgradeTransition: true);
        EmitUpgradeEvent(target, WorldEventKind.ConstructionCancelled, payer);
    }

    private void ClearUpgradeProject(EntityId id, ref UpgradeState state)
    {
        _upgradeProjects.Remove(id.Value);
        state.Project = -1;
        state.Work = 0;
        state.Support = default;
        state.Payer = 0;
    }

    private void EmitUpgradeEvent(Entity actor, WorldEventKind kind, uint payer)
    {
        var identity = actor.Get<EntityIdentity>();
        EmitEvent(new(Tick, kind, identity.Id, actor.Get<SpatialState>().Position, identity.Type, Owner: payer));
    }

    private static UpgradePose ReadUpgrade(Entity actor, UnitDefinition type, ref uint visualStates)
    {
        if (type.Upgrades.Count == 0) return default;
        var state = actor.Get<UpgradeState>();
        var completed = state.Completed < 0 || type.CanSwitchDrones && state.Project >= 0 ? null : type.Upgrades[state.Completed];
        var project = state.Project < 0 ? null : type.Upgrades[state.Project];
        var visual = completed;
        if (visual is not null && (visual.DroneEscort is null || type.States.Contains(visual.Id))) visualStates |= type.StateMask(visual.Id);
        int equipment = UnitDefinition.EquipmentOf(state.Completed);
        for (int i = 0; i < type.Upgrades.Count; i++)
            if ((equipment & (1 << i)) != 0) visualStates |= type.StateMask(type.Upgrades[i].Id);
        return new(completed?.Id, project?.Id, state.Payer, state.Work, project?.Ticks ?? 0, equipment);
    }

    private static void WriteUpgrade(BinaryWriter writer, Entity actor)
    {
        if (!actor.Has<UpgradeState>()) return;
        var state = actor.Get<UpgradeState>();
        writer.Write(state.Completed); writer.Write(state.Project); writer.Write(state.Work);
        writer.Write(state.Support.Value); writer.Write(state.Payer);
    }
}
