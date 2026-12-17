using System.ComponentModel.DataAnnotations;
using DeclarativeContent;

namespace OpenWarfareRTS.Content;

/// <summary>Mission order is the victory path. Text may be literal or a localization key.</summary>
public sealed class Campaign
{
    [Required] public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public Dictionary<string, CampaignVariable> Variables { get; init; } = [];
    [Required, MinLength(1)] public CampaignMission[] Missions { get; init; } = [];

    public static Campaign Load(ContentSource source)
    {
        var entries = DefinitionSet.Load([source]).All;
        if (entries.Count != 1 || !entries.TryGetValue("Campaign", out var node))
            throw new ContentException(new(source.Name, 1, 1), "Campaign", "Expected one Campaign block.");
        var campaign = Options.Bind<Campaign>(node, "Campaign");
        foreach (var (name, variable) in campaign.Variables)
        {
            if (string.IsNullOrWhiteSpace(name) || !variable.Choices.ContainsKey(variable.Default) ||
                variable.Choices.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)))
                throw node.Error("Campaign.Variables", $"Expected named choices and a valid default for '{name}'.");
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mission in campaign.Missions)
        {
            if (!ids.Add(mission.Id)) throw node.Error("Campaign.Missions", $"Duplicate mission '{mission.Id}'.");
            foreach (string path in mission.Scripts.Select(script => script.Path).Prepend(mission.Map))
            {
                try { ContentFiles.Normalize(path); }
                catch (ArgumentException error) { throw node.Error(mission.Id, error.Message); }
            }
            foreach (var script in mission.Scripts)
                foreach (var (name, value) in script.When)
                    if (!campaign.Variables.TryGetValue(name, out var variable) || !variable.Choices.ContainsKey(value))
                        throw node.Error(mission.Id, $"Unknown campaign choice '{name}={value}'.");
        }
        return campaign;
    }
}

public sealed class CampaignVariable
{
    [Required] public string Title { get; init; } = "";
    [Required] public string Default { get; init; } = "";
    [Required] public Dictionary<string, string> Choices { get; init; } = [];
}

public sealed class CampaignMission
{
    [Required] public string Id { get; init; } = "";
    [Required] public string Title { get; init; } = "";
    [Required] public string Briefing { get; init; } = "";
    [Required] public string Map { get; init; } = "";
    public string? Headquarters { get; init; }
    public MissionScript[] Scripts { get; init; } = [];
}

public sealed class MissionScript
{
    [Required] public string Path { get; init; } = "";
    public Dictionary<string, string> When { get; init; } = [];
}
