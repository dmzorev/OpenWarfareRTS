namespace OpenWarfareRTS.Core;

public enum TransitKind { Tunnel, Portal }
public enum TransitSpeedMode { Normal, Multiplier, Fixed, FixedTicks }

public sealed record TransitDefinition
{
    public string Network { get; }
    public TransitKind Kind { get; }
    public TransitSpeedMode SpeedMode { get; }
    public int Speed { get; }

    public TransitDefinition(string network, TransitKind kind, TransitSpeedMode speedMode = TransitSpeedMode.Normal, int speed = 0)
    {
        if (!ValidNetwork(network)) throw new ArgumentException("Use an identifier of 1 to 64 ASCII letters, digits, hyphens or underscores.", nameof(network));
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(speedMode) ||
            (speedMode == TransitSpeedMode.Normal ? speed != 0 : speed is < 1 or > 65536) ||
            kind == TransitKind.Portal && speedMode is not (TransitSpeedMode.Fixed or TransitSpeedMode.FixedTicks))
            throw new ArgumentException("Invalid transit speed. Portals require a fixed speed or tick count.", nameof(speed));
        Network = network; Kind = kind; SpeedMode = speedMode; Speed = speed;
    }

    public static bool ValidNetwork(string? network) => network is { Length: > 0 and <= 64 } &&
        network.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal void Write(BinaryWriter writer)
    { writer.Write(Network); writer.Write((int)Kind); writer.Write((int)SpeedMode); writer.Write(Speed); }
}
