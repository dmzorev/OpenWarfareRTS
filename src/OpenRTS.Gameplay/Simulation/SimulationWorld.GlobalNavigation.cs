namespace OpenRTS.Core;

public sealed partial class SimulationWorld
{
    private GlobalNavigationCache? _globalNavigation;

    /// <summary>Stable global graph cache. The loader can call PrewarmGlobalNavigation after map creation.</summary>
    public GlobalNavigationCache GlobalNavigation => _globalNavigation ??= new();

    /// <summary>Builds current profile/class graphs once; LRU handles later revisions and potential states.</summary>
    public int PrewarmGlobalNavigation()
    {
        ThrowIfDisposed();
        if (_navigation is null) return 0;
        int built = 0;
        foreach (var profile in _navigation.Profiles.Profiles)
            foreach (var size in Enum.GetValues<NavigationSizeClass>())
            {
                GlobalNavigation.Get(_navigation.Grid, profile, size, GlobalGraphOptions.None);
                built++;
            }
        return built;
    }
}
