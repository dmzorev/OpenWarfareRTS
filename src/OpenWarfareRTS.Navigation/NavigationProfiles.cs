namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Movement profiles and per-unit-type indices supplied by the game; navigation does not know UnitDefinition.</summary>
public sealed class NavigationProfiles
{
    public Locomotor[] Profiles { get; }
    public int[] ProfileByType { get; }
    public bool UseClearance { get; }
    public bool UseWeighted { get; }

    public NavigationProfiles(Locomotor[] profiles, int[] profileByType, bool useClearance, bool useWeighted)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(profileByType);
        if (profiles.Length is < 0 or > 16) throw new ArgumentException("Navigation expects 0..16 profiles.", nameof(profiles));
        if (profileByType.Length == 0) throw new ArgumentException("At least one unit type is required.", nameof(profileByType));
        Profiles = profiles;
        ProfileByType = profileByType;
        UseClearance = useClearance;
        UseWeighted = useWeighted && profiles.Length > 0;
    }
}
