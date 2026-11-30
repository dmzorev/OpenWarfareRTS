namespace OpenWarfareRTS.Core.Navigation;

/// <summary>A refined ground route. Only Navigation can access the points and crossing boundaries.</summary>
public sealed class GlobalWalkingRoute
{
    internal GlobalWalkingRoute(NavigationGrid grid, WorldPosition[] points, int[] crossings)
    {
        Grid = grid;
        Points = points;
        Crossings = crossings;
    }

    internal NavigationGrid Grid { get; }
    internal WorldPosition[] Points { get; }
    internal int[] Crossings { get; }
}
