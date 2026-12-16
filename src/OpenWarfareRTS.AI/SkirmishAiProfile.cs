using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.AI;

public sealed record AiStartIssue(int MissingType, int? OpeningStep = null, bool RequiresEngineer = false)
{
    public string Describe(IReadOnlyList<UnitDefinition> types) => OpeningStep is int step
        ? $"Opening step '{types[step].Id}' needs an earlier producer '{types[MissingType].Id}'."
        : $"AI requires {(RequiresEngineer ? "a starting unit" : "a reachable producer")} '{types[MissingType].Id}'.";
}

public sealed record AiRecipe(int ProducerType, int ProductType, int Queue, string Action, int Cost, bool OnSite = false);
public sealed record AiBuilding(AiRecipe Recipe, int Target, int Priority = 0);
public sealed record AiMember(AiRecipe Recipe, int Minimum, int Target);
public sealed record AiSupply(AiRecipe Truck, int Target, bool ImproveMines)
{
    /// <summary>Optional targeted harvest ability for trucks that need a command to start.</summary>
    public string? HarvestAction { get; init; }
}
public enum SergeantStrategy { Assault, Guard, Patrol }

public sealed class AiSergeant(string id, SergeantStrategy strategy, IEnumerable<AiMember> members, bool naval = false)
{
    public string Id { get; } = id;
    public SergeantStrategy Strategy { get; } = strategy;
    public IReadOnlyList<AiMember> Members { get; } = Array.AsReadOnly(members.ToArray());
    public bool Naval { get; } = naval;
}

public sealed record AiSergeantRule(AiSergeant Definition, int Min, int Max, int Priority, int EarliestTick,
    int StartCredits, int RetainCredits, SergeantStrategy? UnderThreatStrategy);

public sealed class SkirmishAiProfile(string id, IEnumerable<int> opening, IEnumerable<AiBuilding> buildings,
    IEnumerable<AiSergeantRule> sergeants, int engineerType, string? captureAction, int creditReserve,
    int macroIntervalTicks, int tacticsIntervalTicks, int blockedGoalTicks, AiSupply? supply = null, AiRecipe? replacementEngineer = null)
{
    public string Id { get; } = id;
    public IReadOnlyList<int> Opening { get; } = Array.AsReadOnly(opening.ToArray());
    public IReadOnlyList<AiBuilding> Buildings { get; } = Array.AsReadOnly(buildings.ToArray());
    public IReadOnlyList<AiSergeantRule> Sergeants { get; } = Array.AsReadOnly(sergeants.ToArray());
    /// <summary>Capture and mine-upgrade engineer, or -1 for a profile without that role.</summary>
    public int EngineerType { get; } = engineerType;
    public string? CaptureAction { get; } = captureAction;
    public int CreditReserve { get; } = creditReserve;
    public int MacroIntervalTicks { get; } = macroIntervalTicks;
    public int TacticsIntervalTicks { get; } = tacticsIntervalTicks;
    public int BlockedGoalTicks { get; } = blockedGoalTicks;
    public AiSupply? Supply { get; } = supply;
    public AiRecipe? ReplacementEngineer { get; } = replacementEngineer;

    /// <summary>Check the producer chain without creating a world or advancing a planner.</summary>
    public AiStartIssue? CheckStart(IEnumerable<int> initialTypes)
    {
        var reachable = initialTypes.ToHashSet();
        if (EngineerType >= 0 && !reachable.Contains(EngineerType))
            return new(EngineerType, RequiresEngineer: true);
        foreach (int type in Opening)
        {
            if (reachable.Contains(type)) continue;
            var recipe = Buildings.First(b => b.Recipe.ProductType == type).Recipe;
            if (!reachable.Contains(recipe.ProducerType)) return new(recipe.ProducerType, type);
            reachable.Add(type);
        }
        int previousCount;
        do
        {
            previousCount = reachable.Count;
            foreach (var building in Buildings)
                if (reachable.Contains(building.Recipe.ProducerType)) reachable.Add(building.Recipe.ProductType);
        } while (reachable.Count != previousCount);

        foreach (var building in Buildings)
            if (!reachable.Contains(building.Recipe.ProducerType)) return new(building.Recipe.ProducerType);
        foreach (var member in Sergeants.SelectMany(rule => rule.Definition.Members))
            if (!reachable.Contains(member.Recipe.ProducerType)) return new(member.Recipe.ProducerType);
        if (Supply is { } supply && !reachable.Contains(supply.Truck.ProducerType)) return new(supply.Truck.ProducerType);
        if (ReplacementEngineer is { } replacement && !reachable.Contains(replacement.ProducerType)) return new(replacement.ProducerType);
        return null;
    }
}
