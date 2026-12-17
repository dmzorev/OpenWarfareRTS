namespace OpenWarfareRTS.Core;

/// <summary>Fixed gravity footprint on the flight plane. Peak drag uses 1024ths of cruise speed.</summary>
public readonly record struct GravityWell(int X, int Y, int Radius, int PeakDrag);

/// <summary>Immutable scenario rules. Overlapping wells use the strongest drag, never a sum.</summary>
public sealed class OrbitalField
{
    private readonly GravityWell[] _wells;
    /// <summary>Optional surface installations. Their weapons only engage low targets.</summary>
    public sealed record SurfaceBase(string Unit, string MineEquipment);
    public SurfaceBase? Surface { get; init; }
    public int LowCeiling { get; }
    public ReadOnlySpan<GravityWell> Wells => _wells;

    public OrbitalField(int lowCeiling, params GravityWell[] wells)
    {
        LowCeiling = lowCeiling;
        _wells = wells.ToArray();
        foreach (var well in _wells)
            if (well.Radius is <= 0 or > WorldPosition.MaximumExtent || well.PeakDrag is < 0 or >= 1024 ||
                well.X is < 0 or > WorldPosition.MaximumExtent || well.Y is < 0 or > WorldPosition.MaximumExtent)
                throw new ArgumentOutOfRangeException(nameof(wells));
    }

    public bool CanDock(WorldPosition position) => position.Elevation <= LowCeiling;

    public int SpeedFactor(WorldPosition position)
    {
        if (!CanDock(position)) return 1024;
        int drag = 0;
        foreach (var well in _wells)
        {
            long x = (long)position.X - well.X, y = (long)position.Y - well.Y;
            long r2 = (long)well.Radius * well.Radius;
            long distance = x * x + y * y;
            if (distance < r2)
                drag = Math.Max(drag, (int)((Int128)(r2 - distance) * well.PeakDrag / r2));
        }
        return 1024 - drag;
    }

    internal void WriteConfiguration(BinaryWriter writer)
    {
        if (Surface is { } surface)
        {
            writer.Write(-59);
            writer.Write(surface.Unit);
            writer.Write(surface.MineEquipment);
        }
        writer.Write(LowCeiling);
        writer.Write(_wells.Length);
        foreach (var well in _wells)
        {
            writer.Write(well.X);
            writer.Write(well.Y);
            writer.Write(well.Radius);
            writer.Write(well.PeakDrag);
        }
    }
}
