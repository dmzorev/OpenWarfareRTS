using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Core.Simulation;
namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private int AbilityIndex(int type, string? id) { for (int a = 0; a < _types[type].Abilities.Count; a++) if (_types[type].Abilities[a].Id == id) return a; return -1; }
    private int AbilityMount(int type, int ability) { for (int m = 0; m < _types[type].Weapons.Count; m++) if (_types[type].Weapons[m].Id == _types[type].Abilities[ability].Mount) return m; throw new InvalidOperationException("Missing ability mount."); }
    private int MountAbility(int type, int mount)
    { for (int a = 0; a < _types[type].Abilities.Count; a++) if (_types[type].Abilities[a].Kind == AbilityKind.Weapon && _types[type].Abilities[a].Mount == _types[type].Weapons[mount].Id) return a; return -1; }
    private void ApplyAbility(WorldCommand command)
    {
        bool issuedOrder = false;
        bool toggling = command.Kind == CommandKind.SetAutoCast;
        foreach (int i in _orders.Recipients(command))
        {
            ref var e = ref _entityHandles[i];
            var eIdentity = e.Get<EntityIdentity>();
            ref var eOwnership = ref e.Get<OwnershipState>();
            ref var eCombat = ref e.Get<CombatState>();
            ref var eOrders = ref e.Get<OrderState>();
            int ability = AbilityIndex(eIdentity.Type, command.Action);
            if (ability < 0 || eOwnership.Owner == 0 || UpgradeImmobilizes(e) || (ReadLocalConditions(e) & GameplayConditions.Constructing) != 0) continue;
            var action = _types[eIdentity.Type].Abilities[ability];
            if (action.Kind == AbilityKind.Weapon && !toggling)
            {
                var channel = TypeOf(e).Weapons[AbilityMount(eIdentity.Type, ability)];
                if (channel.AmmoPool is { } pool && e.Get<AmmoState>().Remaining(pool) < channel.AmmoCost) continue;
            }
            if (command.ContactId != 0)
            {
                if (command.Issuer != 0 && command.Issuer != eOwnership.Owner) continue;
                if (action.Kind == AbilityKind.Capture)
                {
                    _orders.IssueOrder(i, new(UnitActionKind.Capture, default) { ContactId = command.ContactId }, command.Queued);
                    issuedOrder = true;
                    continue;
                }
                if (action.Kind == AbilityKind.Harvest)
                {
                    _orders.IssueOrder(i, new(UnitActionKind.Ability, default, Ability: ability) { ContactId = command.ContactId }, command.Queued);
                    issuedOrder = true;
                    continue;
                }
                if (action.Kind != AbilityKind.Weapon || action.GroundTarget) continue;
            }
            var ammo = action.AmmoPool is null ? null : e.Get<AmmoState>();
            if (ammo is not null && ammo.Remaining(action.AmmoPool!) < action.AmmoCost) continue;
            if (action.Kind == AbilityKind.ChangeAltitude)
            {
                var flight = e.Get<FlightState>();
                if (!toggling && !command.Queued && command.TargetEntity == default && command.Position == default &&
                    flight.Phase is FlightPhase.Flying or FlightPhase.Hovering &&
                    !flight.ReturnRequested && !flight.LandRequested && flight.Delivery == null)
                {
                    flight.LowerFlight = !flight.LowerFlight;
                    if (action.OrbitalCruise && !flight.LowerFlight)
                    {
                        // Release combat orders, but keep a regular move and queued waypoints.
                        eOrders.CombatTarget = default;
                        _orders.Combat.ClearAutomaticAim(i);
                        if (!eOrders.HasOrder || eOrders.ActiveOrder.Kind is UnitActionKind.Attack or
                            UnitActionKind.AttackContact or UnitActionKind.ForceFire or UnitActionKind.Repair)
                            _orders.Targets.EndContactOrder(i);
                        else if (eOrders.ActiveOrder.Kind == UnitActionKind.AttackMove)
                            _orders.Combat.ResumeAttackMove(i);
                    }
                    AbilityExperience(e, action.Id);
                    issuedOrder = true;
                }
                continue;
            }
            if (action.Kind == AbilityKind.Submerge)
            {
                if (!toggling && command.TargetEntity == default && TryToggleSubmergence(e, action.SubmergeTerrain!.Value))
                {
                    ammo?.TrySpend(action.AmmoPool!, action.AmmoCost);
                    AbilityExperience(e, action.Id);
                    issuedOrder = true;
                }
                continue;
            }
            if (action.Kind == AbilityKind.ActiveSonar)
            {
                if (!toggling && command.TargetEntity == default)
                {
                    ref var dive = ref e.Get<SubmergenceState>();
                    ammo?.TrySpend(action.AmmoPool!, action.AmmoCost);
                    dive.ActiveSonar = !dive.ActiveSonar;
                    AbilityExperience(e, action.Id);
                    issuedOrder = true;
                }
                continue;
            }
            if (action.Kind == AbilityKind.Deploy)
            {
                if (!toggling && command.TargetEntity == default && TryIssueDeployment(i, command, ability, action)) return;
                continue;
            }
            if (action.Kind == AbilityKind.Recon)
            {
                if (!toggling && command.TargetEntity == default && TryRecon(eIdentity.Id, eOwnership.Owner, ability, action, command.Position))
                {
                    ammo?.TrySpend(action.AmmoPool!, action.AmmoCost);
                    AbilityExperience(e, action.Id);
                    return;
                }
                continue;
            }
            if (action.Kind == AbilityKind.Harvest)
            {
                issuedOrder |= ApplyHarvest(i, command);
                continue;
            }
            if (action.Kind == AbilityKind.Build)
            {
                if (toggling) { eOrders.AutoBuild = command.Enabled; continue; }
                if (_construction?.CanBuild(e, command.TargetEntity) != true) continue;
                _orders.IssueOrder(i, new(UnitActionKind.Build, default, command.TargetEntity), command.Queued);
                issuedOrder = true;
                continue;
            }
            if (action.Kind == AbilityKind.Capture)
            {
                issuedOrder |= _capture?.TryApplyAbility(e, action, command) == true;
                continue;
            }
            int mount = AbilityMount(eIdentity.Type, ability);
            if ((ActiveMounts(e) & (1 << mount)) == 0) continue;
            ref var state = ref eCombat.Weapons[mount];
            if (toggling) { state.AutoCast = command.Enabled; continue; }
            var definition = _types[eIdentity.Type].Abilities[ability]; var weapon = _types[eIdentity.Type].Weapons[mount].Weapon;
            bool delegatedRepair = TypeOf(e).DroneEscort?.Role == DroneEscortRole.Engineering && weapon.Effect == WeaponEffect.Repair;
            if (state.ReadyTick > Tick || state.FireAtTick > 0 || !delegatedRepair && eOrders.HasOrder &&
                eOrders.ActiveOrder.Kind == UnitActionKind.Ability || GroundMovement.IsStranded(e)) continue;
            if (command.ContactId != 0)
            {
                _orders.IssueOrder(i, new(UnitActionKind.Ability, default, Ability: ability) { ContactId = command.ContactId }, command.Queued);
                return;
            }
            bool target = ValidTarget(i, command.TargetEntity, weapon, out _);
            if (!target && (!definition.GroundTarget || command.TargetEntity.Value != 0)) continue;
            _orders.IssueOrder(i, new(UnitActionKind.Ability, command.Position, command.TargetEntity, Ability: ability), command.Queued);
            return;
        }
        if (!toggling && !issuedOrder) RejectAction(issuer: command.Issuer);
    }
    private bool AbilityInRange(int index, UnitOrder order, WeaponDefinition weapon, out bool tooClose,
        out ContactKnowledge? shotContact)
    {
        shotContact = null;
        tooClose = false;
        if (order.Target.Value != 0)
        {
            if (!_indices.TryGetValue(order.Target, out int target) || !IsOnMap(_entityHandles[target])) return false;
            tooClose = TargetBelowMinimum(index, target, weapon);
            return !tooClose && InWeaponRange(index, target, weapon.Range, weapon);
        }
        var e = _entityHandles[index];
        if (order.ContactId != 0 && weapon.Bonuses.Count != 0)
        {
            if (!TryGetContact(e.Get<OwnershipState>().Owner, order.ContactId, out var mark) ||
                !CanEngageContact(index, weapon, mark)) return false;
            shotContact = mark;
            return ContactInRange(index, mark.Position, weapon, out tooClose, contact: mark);
        }
        var closest = ObjectGeometry.ClosestPoint(TypeOf(e), e.Get<SpatialState>().Position, order.Position);
        var muzzle = WeaponMuzzle(closest, weapon, Airborne(e));
        bool relief = TracesCliffRelief(weapon) || _underpassNavigation is not null;
        long distance = ProjectileDistanceSquared(muzzle, order.Position, relief && !weapon.HasFlightProfile);
        tooClose = weapon.BelowMinimum(distance);
        int range = weapon.ModifiesRange ? ModifiersFor(index, weapon, rangeOnly: true).Range(weapon.Range) : weapon.Range;
        return !tooClose && distance <= (long)range * range && !BridgeOccludes(closest, order.Position) &&
            (weapon.HasFlightProfile || CombatTerrain() is not { } grid || (relief ? SpatialTerrainClear(muzzle, order.Position)
                : TerrainGeometry.Clear(grid, closest, order.Position, 0)));
    }
}
