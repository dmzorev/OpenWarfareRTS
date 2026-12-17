using System.Collections.ObjectModel;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Game;

/// <summary>In-memory selection only. Each mission gets a new recipe and independent world.</summary>
public sealed class CampaignRun
{
    public Campaign Campaign { get; }
    public int Index { get; }
    public CampaignMission Mission => Campaign.Missions[Index];
    public IReadOnlyDictionary<string, string> Variables { get; }
    public CampaignRun? Next => Index + 1 == Campaign.Missions.Length ? null : new(Campaign, Index + 1, Variables);

    public CampaignRun(Campaign campaign, int index, IReadOnlyDictionary<string, string>? variables = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, campaign.Missions.Length);
        Campaign = campaign;
        Index = index;
        var values = campaign.Variables.ToDictionary(pair => pair.Key, pair => pair.Value.Default, StringComparer.Ordinal);
        if (variables != null)
            foreach (var (name, value) in variables)
            {
                if (!campaign.Variables.TryGetValue(name, out var variable) || !variable.Choices.ContainsKey(value))
                    throw new ArgumentException($"Unknown campaign choice '{name}={value}'.", nameof(variables));
                values[name] = value;
            }
        Variables = new ReadOnlyDictionary<string, string>(values);
    }

    /// <summary>Bind only the selected declarative mechanics. Their compiled rules participate in save compatibility.</summary>
    public PreparedMatch Prepare(GameBuilder builder, GameManifest manifest,
        CompiledMap? compiled = null, CancellationToken stop = default)
    {
        var scripts = Mission.Scripts.Where(script => script.When.All(pair => Variables[pair.Key] == pair.Value));
        var game = builder.BuildWithScripts(manifest, manifest.Files.Expand(scripts.Select(s => s.Path)), stop);
        var inputs = compiled == null ? game.LoadMatch(Mission.Map, stop: stop)
            : game.FromCompiled(compiled, mapPath: Mission.Map);
        if (inputs.Map.IsSkirmish || inputs.Map.Slots.Count < 2)
            throw new InvalidDataException($"Mission '{Mission.Id}' requires fixed placements for at least two players.");
        if (!game.Declarations.HasVictory && Mission.Headquarters == null)
            throw new InvalidDataException($"Mission '{Mission.Id}' requires a victory condition.");
        // The first slot belongs to the player. All remaining slots defend together.
        var request = MatchRequest.ForMap(inputs.Map, seed: 1, (player, start) =>
            Seat.Human(player, start, player == 1 || inputs.Map.Slots.Count == 2 ? 0u : 2u));
        return game.Prepare(inputs, request with { Headquarters = Mission.Headquarters }, stop).Require();
    }

    public static bool Won(MatchProgress progress) =>
        progress.Outcome is { IsDraw: false } outcome && outcome.Won(1, progress.Players.First(p => p.PlayerId == 1).Team);
}
