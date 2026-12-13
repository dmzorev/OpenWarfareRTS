using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

/// <summary>Per-match policies and memory of attacks. Mutable per-unit state lives in OrderState.</summary>
internal sealed class StanceSystem(IOrderActors actors, IOrderWeapons weapons, CombatStances catalog)
{
    private const int ReturnFireMemorySeconds = 10;
    private readonly List<EntityId> _expiredAttackers = [];
    private readonly ICombatTargetRule?[]? _targeting = catalog.CreateTargeting();

    internal StancePolicy this[UnitStance stance] => catalog[stance];
    internal bool Contains(UnitStance stance) => catalog.Contains(stance);
    internal ICombatTargetRule? Targeting(Entity actor) => _targeting?[(int)actor.Get<OrderState>().Stance];
    internal void WriteConfiguration(BinaryWriter writer) => catalog.WriteConfiguration(writer, _targeting);

    internal static void ChangeIdle(ref OrderState orders, in OrderExecution actor)
    {
        if (orders.DefenseOrigin is { } anchor && !actor.Policy.FreePursuit)
            actor.TryMove(anchor);
        else if (orders.CombatTarget != default || orders.DefenseOrigin.HasValue)
            actor.Halt();
        orders.DefenseOrigin = null;
        orders.CombatTarget = default;
        actor.ClearAim();
    }

    internal int CombatRange(int index)
    {
        var actor = actors[index];
        var type = actors.TypeOf(actor);
        int enabled = weapons.ActiveMounts(actor), range = 0;
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var weapon = type.Weapons[i].Weapon;
            if ((enabled & (1 << i)) != 0 && weapon.Effect == WeaponEffect.Damage && weapons.CanAutoFireMount(actor, i))
                range = Math.Max(range, weapon.Range);
        }
        return range;
    }

    internal void RememberAttack(Entity victim, EntityId attacker)
    {
        if (attacker == default || !actors.TryGetEntity(attacker, out _)) return;
        ref var memory = ref victim.Get<OrderState>().Attackers;
        (memory ??= new())[attacker] = new(actors.Tick, actors.Tick);
    }

    internal void UpdateMemory(int index, ref OrderState orders)
    {
        if (orders.Attackers is not null) AgeAttackers(index, ref orders.Attackers);
        if (orders.ProtectedAttackers is not null) AgeAttackers(index, ref orders.ProtectedAttackers);
    }

    private void AgeAttackers(int index, ref Dictionary<EntityId, AttackerMemory>? memory)
    {
        if (memory is null) return;
        var actor = actors[index];
        uint owner = actor.Get<OwnershipState>().Owner;
        int range = CombatRange(index);
        _expiredAttackers.Clear();
        foreach (var (attacker, entry) in memory)
        {
            if (!actors.TryGetEntity(attacker, out var enemy) || actors.AreAllied(owner, enemy.Get<OwnershipState>().Owner) ||
                enemy.Get<OwnershipState>().Owner == 0)
                _expiredAttackers.Add(attacker);
            else if (range > 0 && actors.IsOnMap(enemy) && actors.IsVisible(owner, attacker) &&
                actors.ActorDistanceSquared(actor, enemy) <= (long)range * range)
                memory[attacker] = entry with { LastContact = actors.Tick };
            else if (actors.Tick - entry.LastContact >= (long)ReturnFireMemorySeconds * actors.TickRate)
                _expiredAttackers.Add(attacker);
        }
        foreach (var attacker in _expiredAttackers) memory.Remove(attacker);
        if (memory.Count == 0) memory = null;
    }

    internal bool AllowsAutomaticTarget(int index, int candidate, WeaponDefinition weapon)
    {
        ref var orders = ref actors[index].Get<OrderState>();
        var policy = this[orders.Stance];
        if (!policy.Automatic || weapon.Effect != WeaponEffect.Damage) return policy.Automatic;
        var enemy = actors[candidate];
        var id = enemy.Get<EntityIdentity>().Id;
        if (weapon.BowLaunch && !weapons.WithinLaunchArc(index, candidate)) return false;
        if (policy.Fire == AutomaticFire.Retaliate)
            return orders.Attackers?.ContainsKey(id) == true || orders.ProtectedAttackers?.ContainsKey(id) == true;
        if (orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.AttackMove &&
            policy.SkipUnarmedBuildings)
            return actors.TypeOf(enemy).Footprint is null || actors.TypeOf(enemy).Weapons.Any(m => m.Weapon.Effect == WeaponEffect.Damage);
        return true;
    }

    internal void Protect(ref OrderState orders, int anchor, bool protectsAlly)
    {
        if (!protectsAlly) orders.ProtectedAttackers = null;
        else if (actors[anchor].Get<OrderState>().Attackers is { } recent)
            foreach (var (id, entry) in recent)
            {
                if (actors.Tick - entry.LastHit >= (long)ReturnFireMemorySeconds * actors.TickRate) continue;
                orders.ProtectedAttackers ??= new();
                if (!orders.ProtectedAttackers.TryGetValue(id, out var previous) || previous.LastHit < entry.LastHit)
                    orders.ProtectedAttackers[id] = new(entry.LastHit, entry.LastHit);
            }
    }
}
