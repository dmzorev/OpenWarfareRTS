using System.Security.Cryptography;
using System.Text.Json;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Game;

public sealed record FactionRecipe(string Id, string Fingerprint, string? StartSetId = null, string? StartSetFingerprint = null);

internal sealed class Faction
{
    internal FactionRecipe Recipe { get; }
    internal StartingSet? StartSet { get; }
    internal IReadOnlyDictionary<int, int> Products { get; }
    private readonly SortedDictionary<int, int> _requires = new();
    private readonly Dictionary<string, string> _profiles;
    internal string ProfileFor(string id) => _profiles.GetValueOrDefault(id, id);

    internal Faction(FactionSettings settings, UnitCatalog catalog, StartingSet? startSet)
    {
        StartSet = startSet;
        _profiles = new(settings.AiProfiles, StringComparer.Ordinal);
        var ids = catalog.Units.Select((type, i) => (type.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var products = new SortedDictionary<int, int>();
        void Map(Dictionary<string, string> mappings, ProductionKind kind, string field)
        {
            foreach (var (source, target) in mappings)
            {
                if (!ids.TryGetValue(source, out int from) || !ids.TryGetValue(target, out int to) ||
                    mappings.ContainsKey(target) || products.ContainsValue(to) ||
                    catalog.Units[from].Build?.Kind != kind ||
                    !BuildingVariants.Compatible(catalog.Units[from], catalog.Units[to]))
                    throw new InvalidDataException($"Invalid Lobby.Factions.{settings.Id}.{field} mapping '{source}' to '{target}'.");
                products.Add(from, to);
            }
        }
        Map(settings.Buildings, ProductionKind.PlaceBuilding, nameof(settings.Buildings));
        Map(settings.Units, ProductionKind.Unit, nameof(settings.Units));
        Products = products;
        foreach (var (product, building) in settings.Requires)
        {
            if (!ids.TryGetValue(product, out int unit) || catalog.Units[unit].Build?.Kind != ProductionKind.Unit ||
                !ids.TryGetValue(building, out int type) || catalog.Units[type].Footprint == null ||
                !_requires.TryAdd(products.GetValueOrDefault(unit, unit), products.GetValueOrDefault(type, type)) ||
                _requires.Count > 64)
                throw new InvalidDataException($"Invalid Lobby.Factions.{settings.Id}.Requires mapping '{product}' to '{building}'.");
        }
        // Keep v3 fingerprints for declarations that only replace buildings.
        byte[] rules = _requires.Count == 0 ? JsonSerializer.SerializeToUtf8Bytes(products) :
            JsonSerializer.SerializeToUtf8Bytes(new { products, requires = _requires });
        Recipe = new(settings.Id, Convert.ToHexString(SHA256.HashData(rules)), startSet?.Id, startSet?.Fingerprint);
    }

    internal static BuildingVariants Resolve(IReadOnlyList<ResolvedSeat> seats, MatchInputs inputs)
    {
        var active = seats.Where(s => s.Faction != null).Select(s => (s.PlayerId, Side: inputs.Factions[s.Faction!.Id])).ToArray();
        return new(active.SelectMany(s => s.Side.Products.Select(b => (s.PlayerId, b.Key, b.Value))),
            active.SelectMany(s => s.Side._requires.Select(r => (s.PlayerId, r.Key, r.Value))));
    }
}
