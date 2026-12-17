using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

internal struct ExperienceState(VeterancyDefinition definition)
{
    internal int Points;
    // Remainders belong to individual rules, including two rules with the same source.
    internal readonly int[]? Progress = definition.NeedsProgress ? new int[definition.Rules.Length] : null;

    internal void Add(long amount) => Points = (int)Math.Min(int.MaxValue, Points + amount);

    internal void Earn(VeterancyDefinition definition, ExperienceSource source, int amount, string? ability = null)
    {
        for (int i = 0; i < definition.Rules.Length; i++)
        {
            var rule = definition.Rules[i];
            if (rule.On != source || rule.Ability != null && ability != rule.Ability) continue;
            long total = amount;
            if (rule.Every > 1)
            {
                total += Progress![i];
                Progress[i] = (int)(total % rule.Every);
            }
            Add(total / rule.Every * rule.Amount);
        }
    }

    // Long-running work orders count on successful completion, never while walking to the target.
    internal static void CompleteWork(Entity actor, AbilityKind kind)
    {
        if (!actor.Has<ExperienceState>()) return;
        var definition = actor.Get<EntityDefinition>();
        if (definition.Armament == null) return;
        foreach (var ability in definition.Armament.Abilities)
            if (ability.Kind == kind)
            {
                actor.Get<ExperienceState>().Earn(definition.Veterancy!, ExperienceSource.Ability, 1, ability.Id);
                return;
            }
    }

    internal readonly void Write(BinaryWriter writer)
    {
        writer.Write(Points);
        if (Progress != null) foreach (int value in Progress) writer.Write(value);
    }

    internal void Read(BinaryReader reader, VeterancyDefinition definition)
    {
        Points = reader.ReadInt32();
        if (Points < 0) throw new InvalidDataException("Negative experience.");
        if (Progress == null) return;
        for (int i = 0; i < Progress.Length; i++)
        {
            Progress[i] = reader.ReadInt32();
            if ((uint)Progress[i] >= definition.Rules[i].Every) throw new InvalidDataException("Invalid experience progress.");
        }
    }
}

public readonly ref partial struct GameplayTick
{
    /// <summary>Award points from a custom deterministic mechanic. Returns false for a missing or ineligible actor.</summary>
    public bool GrantExperience(EntityId actor, int points) => _world.GrantExperience(actor, points);
    public bool MeetsCondition(EntityId actor, ConditionRequirement requirement) => _world.MeetsCondition(actor, requirement);
}

public sealed partial class SimulationWorld
{
    private readonly bool _passiveExperience;
    private readonly List<ExperienceCredit>? _combatExperience;
    private readonly record struct ExperienceCredit(EntityId Source, ExperienceSource Kind, int Amount,
        EntityId Patient = default, long PriorHealing = 0, string? Ability = null);

    internal bool GrantExperience(EntityId actor, int points)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(points);
        if (!TryGetEntity(actor, out var entity) || !entity.Has<ExperienceState>()) return false;
        entity.Get<ExperienceState>().Add(points);
        return true;
    }

    private void AdvanceExperience()
    {
        if (!_passiveExperience || ExistingStorage is not { } storage) return;
        lock (StorageGate)
        {
            // Each iteration writes only the actor's own component, independent of archetype order.
            foreach (var (entity, xp, spatial, type) in storage.Query<ExperienceState, SpatialState, EntityDefinition>().WithEntities())
            {
                if (type.Value.Veterancy is not { Passive: true } definition || IsConstructing(entity) || !IsOnMap(entity)) continue;
                xp.Value.Earn(definition, ExperienceSource.Tick, 1);
                if (spatial.Value.Position != spatial.Value.Previous && !InTransit(entity.Get<EntityIdentity>().Id))
                {
                    int distance = (int)SquareRoot((ulong)DistanceSquared(spatial.Value.Position, spatial.Value.Previous));
                    xp.Value.Earn(definition, ExperienceSource.Distance, distance);
                }
            }
        }
    }

    private static void AbilityExperience(Entity entity, string ability)
    {
        if (entity.Has<ExperienceState>())
            entity.Get<ExperienceState>().Earn(entity.Get<EntityDefinition>().Veterancy!, ExperienceSource.Ability, 1, ability);
    }

    private int DamagePercent(Entity entity, bool received)
    {
        int percent = 100;
        foreach (var modifier in TypeOf(entity).Definition.DamageModifiers)
        {
            int value = received ? modifier.Received : modifier.Dealt;
            if (value != 100 && AllowsCondition(entity, modifier.Condition)) percent += value - 100;
        }
        return Math.Clamp(percent, 0, 1000);
    }

    private void CreditDamage(EntityId source, Entity victim, uint owner, long prior, long damage)
    {
        if (_combatExperience == null || owner == 0 || !TryGetEntity(source, out var actor) || !actor.Has<ExperienceState>()) return;
        uint target = victim.Get<OwnershipState>().Owner;
        if (target == 0 || AreAllied(owner, target)) return;
        long remaining = victim.Get<HealthState>().Current - prior;
        if (remaining <= 0) return;
        _combatExperience.Add(new(source, ExperienceSource.Damage, (int)Math.Min(damage, remaining)));
        if (damage >= remaining && TypeOf(victim).Destruction == DestructionPolicy.Destroy)
            _combatExperience.Add(new(source, ExperienceSource.Kill, 1));
    }

    // Freeze ranks throughout fire and impact resolution. First impact crossing zero gets the kill.
    private void SettleCombatExperience()
    {
        if (_combatExperience is not { Count: > 0 } credits) return;
        foreach (var credit in credits)
        {
            if (!TryGetEntity(credit.Source, out var actor) || TypeOf(actor).Veterancy is not { } definition) continue;
            int amount = credit.Amount;
            if (credit.Kind == ExperienceSource.Healing)
            {
                if (!TryGetEntity(credit.Patient, out var patient)) continue;
                long after = patient.Get<HealthState>().Current - _damage.GetValueOrDefault(credit.Patient).Total;
                if (after <= 0) continue;
                long missing = TypeOf(patient).MaxHealth - after - credit.PriorHealing;
                if (missing <= 0) continue;
                amount = (int)Math.Min(missing, amount);
            }
            actor.Get<ExperienceState>().Earn(definition, credit.Kind, amount, credit.Ability);
        }
        credits.Clear();
    }
}
