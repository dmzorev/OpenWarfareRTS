namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Coarse global clearance classes; exact bodies remain in the local layer.</summary>
public enum NavigationSizeClass
{
    HalfCell = 0,
    Cell = 1,
    DoubleCell = 2
}

public static class NavigationSizes
{
    public static BodyShape Body(NavigationSizeClass size) => size switch
    {
        NavigationSizeClass.HalfCell => BodyShape.Circle(256),
        NavigationSizeClass.Cell => BodyShape.Circle(512),
        NavigationSizeClass.DoubleCell => BodyShape.Box(1024, 1024),
        _ => throw new ArgumentOutOfRangeException(nameof(size))
    };

    public static int SpanCells(NavigationSizeClass size) => size switch
    {
        NavigationSizeClass.HalfCell => 1,
        NavigationSizeClass.Cell => 1,
        NavigationSizeClass.DoubleCell => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(size))
    };
}
