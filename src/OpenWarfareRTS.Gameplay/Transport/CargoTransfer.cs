namespace OpenWarfareRTS.Core.Transport;

public enum CargoMotion { Immediate, LowHover, Landing, Parachute }

public sealed record CargoTransferSettings
{
    public string Mode { get; }
    public int? Ticks { get; }
    public int? VerticalSpeed { get; }

    public CargoTransferSettings(string mode, int? ticks = null, int? verticalSpeed = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        if (mode.Length > 128) throw new ArgumentOutOfRangeException(nameof(mode));
        if (ticks is < 0 or > 2500) throw new ArgumentOutOfRangeException(nameof(ticks));
        if (verticalSpeed is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(verticalSpeed));
        Mode = mode;
        Ticks = ticks;
        VerticalSpeed = verticalSpeed;
    }

    internal void Write(BinaryWriter writer)
    {
        writer.Write(Mode);
        writer.Write(Ticks ?? -1);
        writer.Write(VerticalSpeed ?? -1);
    }
}

public readonly record struct CargoTransferContext(UnitDefinition Carrier, bool Loading, CargoTransferSettings Settings);

public readonly record struct CargoTransferPlan(CargoMotion Motion, int Ticks, int VerticalSpeed,
    int Clearance = TransportDefinition.ExternalTransferClearance);

/// <summary>Compiles a deterministic transfer plan. The host owns approach, placement, timing and cargo membership.</summary>
public interface ICargoTransferMode
{
    CargoTransferPlan Plan(CargoTransferContext context);
}
