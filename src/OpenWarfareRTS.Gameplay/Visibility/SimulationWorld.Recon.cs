namespace OpenWarfareRTS.Core;

public readonly record struct AbilityCooldownPose(EntityId Actor, int Ability, long ReadyTick);

public sealed partial class SimulationWorld
{
    private readonly record struct ReconField(EntityId Id, uint Owner, WorldPosition Position, int Radius, long Expires);
    private readonly List<ReconField> _reconFields = [];
    private readonly Dictionary<EntityId, Dictionary<int, long>> _reconCooldowns = [];

    private bool TryRecon(EntityId actor, uint owner, int ability, AbilityDefinition action, WorldPosition point)
    {
        if ((uint)point.X >= (uint)Width || (uint)point.Y >= (uint)Depth) return false;
        if (_reconCooldowns.TryGetValue(actor, out var cooldowns) && cooldowns.GetValueOrDefault(ability) > Tick) return false;
        var id = AllocateEntityId();
        _reconFields.Add(new(id, owner, point, action.Range, Tick + action.DurationTicks));
        if (cooldowns is null) _reconCooldowns.Add(actor, cooldowns = []);
        cooldowns[ability] = Tick + action.CooldownTicks;
        return true;
    }

    private bool ReconDetects(uint viewer, Frent.Entity entity)
    {
        if (_reconFields.Count == 0) return false;
        var position = entity.Get<Simulation.SpatialState>().Position;
        foreach (var field in _reconFields)
            if (field.Owner == viewer && field.Expires > Tick && DistanceSquared(field.Position, position) <= (long)field.Radius * field.Radius)
                return true;
        return false;
    }

    private void AdvanceRecon()
    {
        for (int i = _reconFields.Count - 1; i >= 0; i--)
            if (_reconFields[i].Expires <= Tick) _reconFields.RemoveAt(i);
        foreach (var (actor, cooldowns) in _reconCooldowns)
        {
            foreach (var (ability, ready) in cooldowns)
                if (ready <= Tick) cooldowns.Remove(ability);
            if (cooldowns.Count == 0) _reconCooldowns.Remove(actor);
        }
    }

    internal void CopyAbilityCooldowns(List<AbilityCooldownPose> result)
    {
        result.Clear();
        foreach (var (actor, cooldowns) in _reconCooldowns.OrderBy(pair => pair.Key.Value))
            foreach (var (ability, tick) in cooldowns.OrderBy(pair => pair.Key))
                result.Add(new(actor, ability, tick));
    }

    private void WriteRecon(BinaryWriter writer)
    {
        if (_reconFields.Count == 0 && _reconCooldowns.Count == 0) return;
        writer.Write(-46);
        writer.Write(_reconFields.Count);
        foreach (var field in _reconFields)
        {
            writer.Write(field.Id.Value); writer.Write(field.Owner); writer.Write(field.Position.X);
            writer.Write(field.Position.Y); writer.Write(field.Position.Elevation); writer.Write(field.Radius); writer.Write(field.Expires);
        }
        writer.Write(_reconCooldowns.Count);
        foreach (var (actor, cooldowns) in _reconCooldowns.OrderBy(pair => pair.Key.Value))
        {
            writer.Write(actor.Value); writer.Write(cooldowns.Count);
            foreach (var (ability, tick) in cooldowns.OrderBy(pair => pair.Key)) { writer.Write(ability); writer.Write(tick); }
        }
    }
}
