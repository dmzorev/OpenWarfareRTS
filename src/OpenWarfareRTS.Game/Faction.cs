using System.Security.Cryptography;
using System.Text.Json;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Game;

public sealed record FactionRecipe(string Id, string Fingerprint);

internal sealed class Faction
{
    internal FactionRecipe Recipe { get; }
    internal IReadOnlyDictionary<int, int> Buildings { get; }

    internal Faction(FactionSettings settings, UnitCatalog catalog)
    {
        var ids = catalog.Units.Select((type, i) => (type.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var buildings = new SortedDictionary<int, int>();
        foreach (var (source, target) in settings.Buildings)
        {
            if (!ids.TryGetValue(source, out int from) || !ids.TryGetValue(target, out int to) ||
                settings.Buildings.ContainsKey(target) || buildings.ContainsValue(to) ||
                catalog.Units[from].Build?.Kind != ProductionKind.PlaceBuilding ||
                catalog.Units[from].Build != catalog.Units[to].Build || catalog.Units[to].Footprint == null ||
                catalog.Units[to].Destruction == DestructionPolicy.Invulnerable)
                throw new InvalidDataException($"Invalid Lobby.Factions.{settings.Id}.Buildings mapping '{source}' to '{target}'.");
            buildings.Add(from, to);
        }
        Buildings = buildings;
        Recipe = new(settings.Id, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(buildings))));
    }

    internal static BuildingVariants Resolve(IReadOnlyList<ResolvedSeat> seats, MatchInputs inputs) =>
        new(seats.Where(s => s.Faction != null).SelectMany(s =>
            inputs.Factions[s.Faction!.Id].Buildings.Select(b => (s.PlayerId, b.Key, b.Value))));
}
