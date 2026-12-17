namespace OpenWarfareRTS.Core.Visibility;

public enum ContactDisplayStyle : byte { Icons, BuildingModels, IdentifiedModels }
public enum SensorDisplay : byte
{
    Contact, Classified, Affiliated, Identified, Visible,
    Model = Visible // Legacy detector definitions use Display: Model.
}
public enum ContactClass : byte { Unknown, Infantry, Vehicle, Aircraft, Building, Munition, Ship, AirDrone, Helicopter, Plane, UnknownAir, Orbital, UnknownOrbital }

[Flags]
public enum LiveObservationFields : byte
{
    None = 0,
    Health = 1,
    States = 2,
    All = Health | States
}

/// <summary>A counter required on a channel when the configured activation checks pass.</summary>
public sealed record ConcealmentDefinition
{
    public string Channel { get; }
    public string Counter { get; }
    public byte? Terrain { get; }
    public ConditionRequirement? Condition { get; }

    public ConcealmentDefinition(string channel, string counter, byte? terrain = null, ConditionRequirement? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(counter);
        Channel = channel;
        Counter = counter;
        Terrain = terrain;
        Condition = condition;
    }
}

public sealed class DetectorDefinition
{
    public string Channel { get; }
    public string Signature { get; }
    public int Range { get; }
    public string? RequiredEquipment { get; }
    public ConditionRequirement? Condition { get; }
    public SensorDisplay Display { get; }
    public LiveObservationFields Fields { get; }
    public IReadOnlyList<string> Counters { get; }

    public DetectorDefinition(string channel, string signature, int range, SensorDisplay display = SensorDisplay.Contact,
        IEnumerable<string>? counters = null, LiveObservationFields fields = LiveObservationFields.None, string? requiredEquipment = null,
        ConditionRequirement? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(signature);
        if (range is <= 0 or > WorldPosition.MaximumExtent) throw new ArgumentOutOfRangeException(nameof(range));
        if (!Enum.IsDefined(display) || display == SensorDisplay.Affiliated) throw new ArgumentOutOfRangeException(nameof(display));
        if (display == SensorDisplay.Visible && channel is not (SensorDefinition.Optical or SensorDefinition.Sonar))
            throw new ArgumentException("Live models require the optical or sonar channel.", nameof(display));
        if ((fields & ~LiveObservationFields.All) != 0) throw new ArgumentOutOfRangeException(nameof(fields));
        Channel = channel;
        Signature = signature;
        Range = range;
        Display = display;
        Fields = fields; RequiredEquipment = requiredEquipment; Condition = condition;
        Counters = SensorDefinition.Names(counters ?? []);
    }
}

/// <summary>Optional signatures and detectors for a spatial entity recipe.</summary>
public sealed class SensorDefinition
{
    public int JamRange { get; }
    public string? JamEquipment { get; }
    public int StealthRange { get; }
    public int DeployTicks { get; }
    public const string Visual = "visual";
    public const string Optical = "optical";
    public const string Sonar = "sonar";
    public IReadOnlyList<string> Signatures { get; }
    public IReadOnlyList<ConcealmentDefinition> Concealments { get; }
    public IReadOnlyList<DetectorDefinition> Detectors { get; }

    public SensorDefinition(IEnumerable<string>? signatures = null, IEnumerable<ConcealmentDefinition>? concealments = null,
        IEnumerable<DetectorDefinition>? detectors = null, int jamRange = 0, int stealthRange = 0, int deployTicks = 0,
        string? jamEquipment = null)
    {
        if (jamRange < 0 || jamRange > WorldPosition.MaximumExtent || stealthRange < 0 || stealthRange > WorldPosition.MaximumExtent || deployTicks < 0 || deployTicks > 1000000)
            throw new ArgumentOutOfRangeException(nameof(jamRange));
        JamRange = jamRange; StealthRange = stealthRange; DeployTicks = deployTicks; JamEquipment = jamEquipment;
        Signatures = Names(signatures ?? [Visual]);
        Concealments = Array.AsReadOnly((concealments ?? []).ToArray());
        Detectors = Array.AsReadOnly((detectors ?? []).ToArray());
        if (Concealments.Any(c => c is null) || Detectors.Any(d => d is null))
            throw new ArgumentException("Sensor recipes cannot contain null entries.");
    }

    internal static IReadOnlyList<string> Names(IEnumerable<string> names)
    {
        var result = names.Order(StringComparer.Ordinal).ToArray();
        if (result.Any(string.IsNullOrWhiteSpace) || result.Distinct(StringComparer.Ordinal).Count() != result.Length)
            throw new ArgumentException("Sensor names must be nonempty and unique.");
        return Array.AsReadOnly(result);
    }

    internal void WriteState(BinaryWriter writer)
    {
        if (Concealments.Any(concealment => concealment.Condition is not null))
        {
            writer.Write(-1);
            writer.Write(Concealments.Count);
            foreach (var concealment in Concealments)
            {
                writer.Write(concealment.Condition is not null);
                concealment.Condition?.Write(writer);
            }
        }
        if (Detectors.Any(detector => detector.Condition is not null))
        {
            writer.Write(-52); writer.Write(Detectors.Count);
            foreach (var detector in Detectors)
            {
                writer.Write(detector.Condition is not null);
                detector.Condition?.Write(writer);
            }
        }
        if (JamEquipment is not null || Detectors.Any(d => d.RequiredEquipment is not null))
        {
            writer.Write(-49); writer.Write(JamEquipment ?? "");
            foreach (var detector in Detectors) writer.Write(detector.RequiredEquipment ?? "");
        }
        if (JamRange != 0 || StealthRange != 0) { writer.Write(-33); writer.Write(JamRange); writer.Write(StealthRange); writer.Write(DeployTicks); }
        writer.Write(Signatures.Count);
        foreach (string name in Signatures) writer.Write(name);
        writer.Write(Concealments.Count);
        foreach (var c in Concealments)
        {
            writer.Write(c.Channel);
            writer.Write(c.Counter);
            writer.Write(c.Terrain.HasValue);
            if (c.Terrain is byte terrain) writer.Write(terrain);
        }
        writer.Write(Detectors.Count);
        foreach (var d in Detectors)
        {
            writer.Write(d.Channel);
            writer.Write(d.Signature);
            writer.Write(d.Range);
            writer.Write((byte)d.Display);
            writer.Write((byte)d.Fields);
            writer.Write(d.Counters.Count);
            foreach (string counter in d.Counters) writer.Write(counter);
        }
    }
}

/// <summary>Compact facts of a current contact, with a player-local ID and an optional type.</summary>
public readonly record struct ContactKnowledge(long Id, WorldPosition Position, int? UnitType, long ObservedTick, long IdentifiedTick,
    ContactClass Class = ContactClass.Unknown)
{
    // Memory references are scoped to this observer and validated against its own building records.
    internal const long MemoryBase = 1L << 61;
    public long MemoryId { get; init; }
    public long OrderId => MemoryId != 0 ? MemoryId : Id;
    public uint? Team { get; init; }
    public bool AcceptsPassenger(UnitDefinition source, UnitDefinition target) =>
        UnitType.HasValue && Team is null or 0 && !target.Movable &&
        target.Transport is { UsesPickupOrder: false } carrier && source.Passenger is { } passenger &&
        passenger.Slots <= carrier.Slots && carrier.Accepts.Contains(passenger.Type);

    public bool AcceptsAbility(UnitDefinition source, AbilityDefinition ability, UnitDefinition target, uint owner, bool allied)
    {
        if (UnitType is null || OrderId <= 0) return false;
        if (ability.Kind == AbilityKind.Harvest) return target.Supply?.Role == SupplyRole.Mine && Team is null or 0;
        if (ability.Kind == AbilityKind.Capture) return !allied && target.Capturable is not null;
        if (ability.Kind != AbilityKind.Weapon || ability.GroundTarget) return false;
        foreach (var mount in source.Weapons)
        {
            if (mount.Id != ability.Mount) continue;
            var weapon = mount.Weapon;
            return (weapon.Effect == Combat.WeaponEffect.Repair ? Team == owner : !allied) &&
                weapon.CanTarget(Orbital ? TargetCategories.Orbital : target.Flight?.Categories ?? target.TargetCategories) && weapon.Modifier(target.Armor) > 0;
        }
        return false;
    }

    // Projected for each observer from the match rules and the current sensor reading.
    public ContactDisplayStyle RadarStyle { get; init; } = ContactDisplayStyle.BuildingModels;
    public bool ShowsModel => UnitType.HasValue && (RadarStyle == ContactDisplayStyle.IdentifiedModels ||
        RadarStyle == ContactDisplayStyle.BuildingModels && Class == ContactClass.Building);
    public bool IdentifiedBySensor { get; init; }
    public bool Orbital => Class is ContactClass.Orbital or ContactClass.UnknownOrbital;
    public bool Airborne => Orbital || Class is ContactClass.UnknownAir or ContactClass.Aircraft or ContactClass.AirDrone
        or ContactClass.Helicopter or ContactClass.Plane;
    public bool Anonymous => Class is ContactClass.Unknown or ContactClass.UnknownAir or ContactClass.UnknownOrbital;
    public SensorDisplay Level => Anonymous ? SensorDisplay.Contact :
        ShowsModel || UnitType.HasValue && (Class == ContactClass.Building || IdentifiedBySensor) ? SensorDisplay.Identified :
        Team.HasValue ? SensorDisplay.Affiliated : SensorDisplay.Classified;
}

/// <summary>Frame projection. Optional measurements are sampled from the live entity at publication.</summary>
public readonly record struct ContactPose(ContactKnowledge Knowledge, int? Health, uint? States)
{
    public int QuarterTurns { get; init; }
}
