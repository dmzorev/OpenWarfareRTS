using System.Diagnostics.CodeAnalysis;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

public enum UnitActionTarget { None, Point, Entity }

/// <summary>Instant action input. For an entity target Destination is its current visible position.</summary>
public readonly ref struct UnitActionContext
{
    private readonly IOrderActors _actors;
    public long Tick => _actors.Tick;
    public UnitActor Self { get; }
    public WorldPosition Position { get; }
    public WorldPosition Destination { get; }
    public UnitActor? Target { get; }
    internal UnitActionContext(IOrderActors actors, UnitActor self, WorldPosition position, WorldPosition destination, UnitActor? target)
        => (_actors, Self, Position, Destination, Target) = (actors, self, position, destination, target);

    public bool Purchase(int price, string? pool = null) => _actors.Purchase(Self.Id, price, pool);
    public void Emit<T>(SimulationEvent<T> channel, T payload) where T : unmanaged =>
        _actors.EmitCustom(channel, Self.Id, payload);
}

/// <summary>Stateless callbacks shared by all worlds. The supplied trait owns the state.</summary>
public sealed record UnitCommand(string Module, int Version, string Id, string TraitKey, UnitActionTarget Target,
    Func<IUnitTrait, long, bool> Ready, Func<IUnitTrait, UnitActionContext, bool>? Execute,
    Func<IUnitTrait, OrderExecution, bool>? Start, Action<IUnitTrait, OrderExecution>? Advance)
{
    public Type TraitType { get; init; } = typeof(IUnitTrait);
    public bool IsOrder => Start != null;
    /// <summary>Check target shape only. Ownership, visibility and readiness are separate checks.</summary>
    public bool Accepts(WorldPosition position, EntityId target) => Target switch
    {
        UnitActionTarget.None => position == default && target == default,
        UnitActionTarget.Point => target == default,
        UnitActionTarget.Entity => position == default && target != default,
        _ => false
    };
}

/// <summary>Stable per-type indices for the order queue, snapshots and owner-visible readiness bits.</summary>
public sealed class UnitCommandSet
{
    private readonly UnitCommand[][] _types;
    public ReadOnlySpan<UnitCommand> ForType(int type) => _types[type];

    public UnitCommandSet(int typeCount, IEnumerable<(int UnitType, string Key)> traits, IEnumerable<UnitCommand> commands)
    {
        var all = commands.OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in all)
            if (!WorldCommand.ValidActionId(c.Id) || !ids.Add(c.Id) || string.IsNullOrWhiteSpace(c.Module) || c.Version <= 0 ||
                string.IsNullOrWhiteSpace(c.TraitKey) || !Enum.IsDefined(c.Target) || c.Ready == null ||
                c.IsOrder != (c.Advance != null) || c.IsOrder == (c.Execute != null))
                throw new ArgumentException($"Invalid or duplicate unit command '{c.Id}'.");
        _types = new UnitCommand[typeCount][];
        Array.Fill(_types, Array.Empty<UnitCommand>());
        foreach (var group in traits.GroupBy(t => t.UnitType))
        {
            var keys = group.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
            var entries = all.Where(c => keys.Contains(c.TraitKey)).ToArray();
            if (entries.Length > 64) throw new ArgumentException($"Unit type {group.Key} exceeds 64 custom actions.");
            _types[group.Key] = entries;
        }
    }

    internal void Validate(int typeCount, UnitTraitFactory[][] layouts)
    {
        if (_types.Length != typeCount) throw new ArgumentException("Actions do not match the unit catalog.");
        for (int type = 0; type < typeCount; type++)
            foreach (var command in _types[type])
                if (!layouts[type].Any(f => f.Key == command.TraitKey))
                    throw new ArgumentException($"Missing trait '{command.TraitKey}' for action '{command.Id}'.");
    }

    internal void ValidateState(int type, string key, IUnitTrait state)
    {
        foreach (var command in _types[type])
            if (command.TraitKey == key && !command.TraitType.IsInstanceOfType(state))
                throw new InvalidOperationException($"Action '{command.Id}' expects {command.TraitType.Name} for '{key}' on type {type}.");
    }

    internal void WriteIdentity(BinaryWriter writer)
    {
        writer.Write(-85);
        writer.Write(_types.Length);
        foreach (var entries in _types)
        {
            writer.Write(entries.Length);
            foreach (var c in entries)
            {
                writer.Write(c.Module);
                writer.Write(c.Version);
                writer.Write(c.Id);
                writer.Write(c.TraitKey);
                writer.Write((int)c.Target);
                writer.Write(c.IsOrder);
            }
        }
    }
}

/// <summary>Dispatch through the standard order queue. Recheck readiness and target when a waypoint becomes active.</summary>
internal sealed class CustomOrderHandler(UnitCommandSet commands, UnitTraitRuntime traits) : OrderHandler
{
    private bool Resolve(in OrderExecution actor, [NotNullWhen(true)] out UnitCommand? command,
        [NotNullWhen(true)] out IUnitTrait? state)
    {
        var entries = commands.ForType(actor.Entity.Get<EntityIdentity>().Type);
        int slot = actor.Order.Ability;
        command = (uint)slot < entries.Length ? entries[slot] : null;
        state = null;
        return command is { IsOrder: true } && command.Accepts(actor.Order.Position, actor.Order.Target) &&
            (actor.Order.Target == default || actor.TryGetTarget(out _, out _, out _)) &&
            traits.TryGet(actor.Id, command.TraitKey, out state);
    }

    public override bool StartAt(in OrderExecution actor, WorldPosition point) => Activate(actor);
    public override bool StartOn(in OrderExecution actor, EntityId target) => Activate(actor);

    private bool Activate(in OrderExecution actor)
    {
        if (!Resolve(actor, out var command, out var trait) || !command.Ready(trait, actor.Tick)) return actor.Reject();
        return command.Start!(trait, actor) || actor.Reject();
    }

    public override void Advance(in OrderExecution actor)
    {
        if (Resolve(actor, out var command, out var trait)) command.Advance!(trait, actor);
        else { actor.Halt(); actor.Complete(); }
    }
}
