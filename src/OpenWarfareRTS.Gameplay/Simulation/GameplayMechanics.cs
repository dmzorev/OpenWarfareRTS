using OpenWarfareRTS.Core.Capture;
using OpenWarfareRTS.Core.Construction;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Production;
using OpenWarfareRTS.Core.Transport;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

/// <summary>A versioned factory for one implementation per simulation world.</summary>
public sealed class GameplayRegistration<T> where T : class
{
    private readonly Func<T> _factory;
    public string Id { get; }
    public int Version { get; }

    public GameplayRegistration(string id, int version, Func<T> factory)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128) throw new ArgumentException("A gameplay registration needs a valid ID.", nameof(id));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        ArgumentNullException.ThrowIfNull(factory);
        Id = id;
        Version = version;
        _factory = factory;
    }

    internal T Create() => _factory() ?? throw new InvalidOperationException($"Gameplay factory '{Id}' returned null.");

    internal void WriteIdentity(BinaryWriter writer)
    {
        writer.Write(Id);
        writer.Write(Version);
    }
}

public sealed class GameplayMechanics
{
    /// <summary>Use signed elevation for direct movement, spatial weapon range, docking and production exits in worlds without a navigation grid.</summary>
    public bool SpatialMovement { get; init; }
    public OrbitalField? Orbits { get; init; }
    public string? OrbitalSystemsKey { get; init; }
    /// <summary>Use experimental addressed clearance and coarse corridors for long, individual ground routes.</summary>
    public bool UseCoarseCorridors { get; init; }
    /// <summary>Use the two-level follower for player ground Move and MoveGroup commands.</summary>
    public bool UseGlobalRoutes { get; init; }
    public IReadOnlyDictionary<UnitActionKind, GameplayRegistration<OrderHandler>> Orders { get; init; } =
        new Dictionary<UnitActionKind, GameplayRegistration<OrderHandler>>();
    public CombatStances Stances { get; init; } = CombatStances.Standard;
    public ConstructionPaymentPolicy ConstructionPayment { get; init; } = ConstructionPaymentPolicy.Blueprint;
    /// <summary>Null disables fog; positive size defines the independent vision grid.</summary>
    public int? FogCellSize { get; init; }
    /// <summary>Experimental gameplay visibility retention; zero keeps instantaneous visibility.</summary>
    public int FogVisibilityHoldTicks { get; init; }
    public bool ColoredRadar { get; init; }
    public ContactDisplayStyle RadarStyle { get; init; } = ContactDisplayStyle.BuildingModels;
    public FogMode FogMode { get; init; }
    /// <summary>Check terrain occlusion for live models inside the fog coverage.</summary>
    public bool TerrainOccludesVision { get; init; }
    /// <summary>Clip unit vision to the static map terrain when revealing fog cells.</summary>
    public bool TerrainOccludesFog { get; init; }
    /// <summary>Skip terrain occlusion for strictly lower sight points within optical range.</summary>
    public bool DownhillVision { get; init; }
    /// <summary>Derived coverage implementation; does not change gameplay or fingerprints.</summary>
    public bool OptimizeFogGroups { get; init; } = true;
    public static GameplayRegistration<ICaptureMechanic> BuiltInCapture { get; } = new("openrts.capture", 2, static () => new TimedCapture());
    public static GameplayRegistration<ITransportMechanic> BuiltInTransport { get; } = new("openrts.transport", 1, static () => new StandardTransport());
    public static GameplayRegistration<IConstructionMechanic> BuiltInConstruction { get; } = new("openrts.construction", 1, static () => new StandardConstruction());
    public GameplayRegistration<ICaptureMechanic>? Capture { get; init; } = BuiltInCapture;
    public GameplayRegistration<ITransportMechanic>? Transport { get; init; } = BuiltInTransport;
    public IReadOnlyList<GameplayRegistration<ICargoTransferMode>> CargoTransfers { get; init; } = [];
    public GameplayRegistration<IConstructionMechanic>? Construction { get; init; } = BuiltInConstruction;
    public GameplayRegistration<IEndOfTickRule>? EndOfTick { get; init; }
    public VictorySetup? Victory { get; init; }
    public IReadOnlyList<UnitTraitFactory> UnitTraits { get; init; } = [];
    public IReadOnlyDictionary<string, EventDefinition> Events { get; init; } = new Dictionary<string, EventDefinition>();
    public UnitCommandSet? UnitCommands { get; init; }
    public BuildingVariants Buildings { get; init; } = BuildingVariants.Empty;
    public ProductionRateRule? ProductionRate { get; init; }
    public IReadOnlyList<ActorTransformation> Transformations { get; init; } = [];
    /// <summary>Optional distance fields for unweighted individual routes that need a detour.</summary>
    /// <remarks>The factory must create a pathfinder with the same initial grid instance as the world.</remarks>
    public GameplayRegistration<IGridPathfinder>? GridPathfinder { get; init; }
    /// <summary>Optional ranking rule for legal targets during automatic acquisition.</summary>
    public GameplayRegistration<ICombatTargetRule>? CombatTargeting { get; init; }
}

/// <summary>Runs after the built-in phases and owns its deterministic state.</summary>
public interface IEndOfTickRule
{
    void Advance(GameplayTick tick);
    void WriteState(BinaryWriter writer);
}

/// <summary>Combine flags at registration. During Advance exactly one phase is active.</summary>
[Flags]
public enum GameplayPhase
{
    AfterCommands = 1,
    AfterMovement = 2,
    AfterCombat = 4,
    BeforeSupply = 8,
    AfterProduction = 16,
    EndOfTick = 32
}

/// <summary>Opt in to additional boundaries using the existing state and snapshot slot.</summary>
public interface IPhasedGameplayRule : IEndOfTickRule
{
    GameplayPhase Phases { get; }

    public static void Validate(GameplayPhase phases)
    {
        const GameplayPhase all = GameplayPhase.AfterCommands | GameplayPhase.AfterMovement | GameplayPhase.AfterCombat |
            GameplayPhase.BeforeSupply | GameplayPhase.AfterProduction | GameplayPhase.EndOfTick;
        if (phases == 0 || (phases & ~all) != 0) throw new ArgumentOutOfRangeException(nameof(phases));
    }
}

/// <summary>Access valid during the rule's Advance call.</summary>
public readonly ref partial struct GameplayTick
{
    private readonly SimulationWorld _world;
    internal GameplayTick(SimulationWorld world, GameplayPhase phase) => (_world, Phase) = (world, phase);
    public GameplayPhase Phase { get; }
    public bool CanSpawnOrTransform => Phase is GameplayPhase.AfterProduction or GameplayPhase.EndOfTick;
    private SimulationWorld StructuralWorld => CanSpawnOrTransform ? _world :
        throw new InvalidOperationException($"Spawning and transformation are unavailable during {Phase}.");
    public long Tick => _world.Tick;
    /// <summary>Finish reading before calling operations that may append events.</summary>
    public ReadOnlySpan<WorldEvent> Events => _world.Events;
    public void Emit<T>(SimulationEvent<T> channel, EntityId source, T payload) where T : unmanaged =>
        _world.EmitCustom(channel, source, payload);
    public void Emit<T>(SimulationEvent<T> channel, T payload) where T : unmanaged =>
        _world.EmitCustom(channel, default, payload);
    public bool TryGetUnitType(EntityId entity, out int unitType) => _world.TryGetGameplayType(entity, out unitType);
    public bool TryGetOwner(EntityId entity, out uint owner) => _world.TryGetGameplayOwner(entity, out owner);
    /// <summary>Use the instance only during this callback. The key includes any @suffix.</summary>
    public bool TryGetTrait<T>(EntityId entity, string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? trait)
        where T : class, IUnitTrait => _world.TryGetTrait(entity, key, out trait);
    public bool HasEquipment(EntityId entity, string equipment) => _world.HasEquipment(entity, equipment);

    /// <summary>Resolve surface combat before supply and production. Only surviving attackers can act.</summary>
    public bool TryCaptureSurfaceBase(EntityId ship, EntityId site) =>
        Phase == GameplayPhase.AfterCombat && _world.ResolveSurfaceAction(ship, site, null);
    public bool TryDestroySurfaceEquipment(EntityId ship, EntityId site, string equipment) =>
        Phase == GameplayPhase.AfterCombat && !string.IsNullOrEmpty(equipment) &&
        _world.ResolveSurfaceAction(ship, site, equipment);

    public bool TryGetSupplySource(EntityId entity, out SupplySourcePose pose) => _world.TryGetSupplySource(entity, out pose);
    public void CopySupplySources(List<SupplySourcePose> destination) => _world.CopySupplySources(destination);
    public int ReplenishSupply(EntityId source, int amount) => _world.ReplenishSupply(source, amount);
    public bool TrySpawnSupplySource(int unitType, WorldPosition position, out EntityId created) =>
        StructuralWorld.TrySpawnSupplySource(unitType, position, out created);
    /// <summary>Schedules the same named transition used by player commands.</summary>
    public bool TryTransform(EntityId source, string action, WorldPosition? position = null, int quarterTurns = 0) =>
        StructuralWorld.TryStartTransformation(source, action, position, quarterTurns);
    public bool TrySpawnAtExit(EntityId source, int unitType, int radius, out EntityId created) =>
        StructuralWorld.TrySpawnAtExit(source, unitType, radius, out created);
}

public sealed partial class SimulationWorld
{
    internal bool TryGetTrait<T>(EntityId entity, string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? trait)
        where T : class, IUnitTrait
    {
        trait = null;
        return _unitTraits != null && _unitTraits.TryGet(entity, key, out trait);
    }

    private void WriteMechanics(BinaryWriter writer)
    {
        _mechanics.Buildings.Write(writer);
        _unitTraits?.WriteIdentity(writer);
        _mechanics.UnitCommands?.WriteIdentity(writer);
        if (_mechanics.ColoredRadar) writer.Write(-79);
        if (_mechanics.RadarStyle != ContactDisplayStyle.BuildingModels)
        {
            writer.Write(-81);
            writer.Write((byte)_mechanics.RadarStyle);
        }
        _stances.WriteConfiguration(writer);
        _orders.Handlers.WriteConfiguration(writer);
        if (_fog is not null && _mechanics.DownhillVision && (_mechanics.TerrainOccludesFog || _mechanics.TerrainOccludesVision))
            writer.Write(-82);
        if (_mechanics.TerrainOccludesFog && _fog is not null) writer.Write(43);
        if (_mechanics.TerrainOccludesVision && _fog is not null) writer.Write(42);
        if (UsesGlobalMoveRoutes) writer.Write(41);
        if (_mechanics.UseCoarseCorridors && _navigation is not null)
        {
            writer.Write(38);
            writer.Write(2); // Corridors and fields use the same request scheduler.
        }
        if (_mechanics.CargoTransfers.Count > 0)
        {
            writer.Write(37);
            writer.Write(_mechanics.CargoTransfers.Count);
            foreach (var registration in _mechanics.CargoTransfers.OrderBy(item => item.Id, StringComparer.Ordinal))
                registration.WriteIdentity(writer);
        }
        writer.Write(35); // Includes canonical roof work flights.
        writer.Write((int)_mechanics.ConstructionPayment);
        WriteTransformations(writer);
        writer.Write(28); // Includes named target categories, spatial weapons and flight state.
        if (_mechanics.SpatialMovement) writer.Write(36);
        if (_mechanics.OrbitalSystemsKey is string key) { writer.Write(-87); writer.Write(key); }
        if (_mechanics.Orbits is { } field)
        {
            writer.Write(-86);
            field.WriteConfiguration(writer);
        }
        if (_capture is not null && ReferenceEquals(_mechanics.Capture, GameplayMechanics.BuiltInCapture))
        {
            writer.Write(24);
            GameplayMechanics.BuiltInCapture.WriteIdentity(writer);
        }
        if (_conditionGrants is { } grants)
        {
            writer.Write(23);
            grants.WriteState(writer);
        }
        if (_mechanics.CombatTargeting is { } targeting)
        {
            // The targeting header wraps the existing mechanics format.
            writer.Write(22);
            targeting.WriteIdentity(writer);
            _combatTargetRule!.WriteConfiguration(writer);
        }
        bool customTransportOrConstruction = !ReferenceEquals(_mechanics.Transport, GameplayMechanics.BuiltInTransport) ||
            !ReferenceEquals(_mechanics.Construction, GameplayMechanics.BuiltInConstruction);
        bool customNavigation = _mechanics.GridPathfinder is not null;
        bool custom = customNavigation || customTransportOrConstruction ||
            !ReferenceEquals(_mechanics.Capture, GameplayMechanics.BuiltInCapture) || _endOfTick is not null;
        int format = _navigation is null ? 10 : 14;
        if (customNavigation) format = 21;
        else if (customTransportOrConstruction) format = _navigation is null ? 19 : 20;
        else if (custom) format = _navigation is null ? 17 : 18;
        else if (_mechanics.ProductionRate is not null) format = _navigation is null ? 15 : 16;
        writer.Write(format);
        if (custom) writer.Write(_mechanics.ProductionRate is not null);
        _mechanics.ProductionRate?.WriteState(writer);
        if (!custom) return;

        writer.Write(_mechanics.Capture is not null);
        _mechanics.Capture?.WriteIdentity(writer);
        _capture?.WriteState(writer);
        writer.Write(_endOfTick is not null);
        _mechanics.EndOfTick?.WriteIdentity(writer);
        if (_phaseMask != 0 && _phaseMask != GameplayPhase.EndOfTick)
        {
            writer.Write("phases.v1");
            writer.Write((int)_phaseMask);
        }
        _endOfTick?.WriteState(writer);
        if (!customTransportOrConstruction && !customNavigation) return;

        writer.Write(_mechanics.Transport is not null);
        _mechanics.Transport?.WriteIdentity(writer);
        _transport?.WriteState(writer);
        writer.Write(_mechanics.Construction is not null);
        _mechanics.Construction?.WriteIdentity(writer);
        _construction?.WriteState(writer);
        if (_mechanics.GridPathfinder is { } pathfinder)
        {
            pathfinder.WriteIdentity(writer);
            _navigation!.Grid.WriteState(writer);
        }
    }
}
