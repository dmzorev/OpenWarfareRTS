namespace OpenWarfareRTS.Core.Orders;

public enum Pursuit { None, ReturnToOrigin, Free }
public enum AutomaticFire { Disabled, Retaliate, Engage }

/// <summary>Independent choices for automatic orders. Explicit orders bypass target acquisition.</summary>
public sealed record StancePolicy(Pursuit Pursuit, AutomaticFire Fire, bool SkipUnarmedBuildings = false,
    GameplayRegistration<ICombatTargetRule>? Targeting = null)
{
    public bool CanPursue => Pursuit != Pursuit.None;
    public bool Anchored => Pursuit == Pursuit.ReturnToOrigin;
    public bool FreePursuit => Pursuit == Pursuit.Free;
    public bool Automatic => Fire != AutomaticFire.Disabled;

    internal int PatrolPursuitRange(int guard, int vision) => FreePursuit ? Math.Max(guard, vision) : guard;
}

/// <summary>Immutable per-game stance slots. Built-in IDs retain their wire representation.</summary>
public sealed class CombatStances
{
    private readonly StancePolicy?[] _slots;
    private CombatStances(StancePolicy?[] slots) => _slots = slots;
    public static CombatStances Standard { get; } = new(
    [
        new(Pursuit.ReturnToOrigin, AutomaticFire.Engage, SkipUnarmedBuildings: true),
        new(Pursuit.Free, AutomaticFire.Engage),
        new(Pursuit.None, AutomaticFire.Engage, SkipUnarmedBuildings: true),
        new(Pursuit.None, AutomaticFire.Retaliate),
        new(Pursuit.None, AutomaticFire.Disabled)
    ]);

    public static bool Supports(UnitDefinition type) => type.Movable || type.Weapons.Count != 0;

    public bool Contains(UnitStance stance) => (uint)stance < _slots.Length && _slots[(int)stance] is not null;
    public StancePolicy this[UnitStance stance] => Contains(stance) ? _slots[(int)stance]! : throw new ArgumentOutOfRangeException(nameof(stance));

    /// <summary>Replace a slot or add a game-local slot. The stock network protocol accepts built-in IDs only.</summary>
    public CombatStances With(UnitStance stance, StancePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if ((uint)stance > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(stance));
        if (!Enum.IsDefined(policy.Pursuit) || !Enum.IsDefined(policy.Fire))
            throw new ArgumentException("Unknown stance policy.", nameof(policy));
        var slots = new StancePolicy?[Math.Max(_slots.Length, (int)stance + 1)];
        _slots.CopyTo(slots, 0);
        slots[(int)stance] = policy;
        return new(slots);
    }

    internal ICombatTargetRule?[]? CreateTargeting()
    {
        ICombatTargetRule?[]? rules = null;
        for (int i = 0; i < _slots.Length; i++)
            if (_slots[i]?.Targeting is { } registration)
            {
                rules ??= new ICombatTargetRule?[_slots.Length];
                rules[i] = registration.Create();
            }
        return rules;
    }

    internal void WriteConfiguration(BinaryWriter writer, ICombatTargetRule?[]? rules)
    {
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] is not { } policy || i < Standard._slots.Length && policy == Standard._slots[i]) continue;
            writer.Write(44);
            writer.Write(i);
            writer.Write((int)policy.Pursuit);
            writer.Write((int)policy.Fire);
            writer.Write(policy.SkipUnarmedBuildings);
            writer.Write(policy.Targeting is not null);
            if (policy.Targeting is { } registration)
            {
                registration.WriteIdentity(writer);
                rules![i]!.WriteConfiguration(writer);
            }
        }
    }
}
