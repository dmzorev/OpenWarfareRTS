using DeclarativeContent;
using System.Security.Cryptography;
using System.Text;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Content;

public sealed class StartingSet
{
    public sealed record Entry(string Type, WorldPosition Offset, Source Source)
    {
        public bool Airborne { get; init; }
        public int ReverseQuarterTurns { get; init; }
        public int QuarterTurns(bool reverse) => reverse ? ReverseQuarterTurns : 0;

        public WorldPosition At(WorldPosition anchor, bool reverse)
        {
            int sign = reverse ? -1 : 1;
            return new(anchor.X + sign * Offset.X, anchor.Y + sign * Offset.Y);
        }
    }
    public IReadOnlyList<Entry> Units { get; }
    public string Id { get; }
    public long Credits { get; }
    /// <summary>Lobby default only. The resolved victory rule belongs to the recipe, not the placement fingerprint.</summary>
    public string? Headquarters { get; private init; }
    public string Fingerprint { get; }

    private StartingSet(string id, long credits, Entry[] units)
    {
        Id = id;
        Credits = credits;
        Units = Array.AsReadOnly(units);
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
        // Preserve the fingerprint of every existing set without a reverse rotation.
        bool rotated = units.Any(entry => entry.ReverseQuarterTurns != 0);
        bool airborne = units.Any(entry => entry.Airborne);
        writer.Write(airborne ? 3 : rotated ? 2 : 1);
        writer.Write(id);
        writer.Write(credits);
        writer.Write(units.Length);
        foreach (var entry in units)
        {
            writer.Write(entry.Type);
            writer.Write(entry.Offset.X);
            writer.Write(entry.Offset.Y);
            if (rotated || airborne) writer.Write(entry.ReverseQuarterTurns);
            if (airborne) writer.Write(entry.Airborne);
        }
        writer.Flush();
        Fingerprint = Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length)));
    }

    public static StartingSet Load(ContentSource source)
    {
        var yaml = new MapYaml(source);
        var root = yaml.Root();
        var fields = yaml.Fields(root, source.Name, "version", "id", "credits", "units", "headquarters");
        yaml.Integer(yaml.Required(fields, "version", root, source.Name), "version", 1, 1);
        string id = yaml.Text(yaml.Required(fields, "id", root, source.Name), "id");
        long credits = yaml.Integer(yaml.Required(fields, "credits", root, id), "credits", 0, SimulationWorld.MaximumCredits);
        var list = yaml.Required(fields, "units", root, id);
        var units = yaml.Items(list, "units");
        if (units.Count == 0) throw yaml.Error(list, "units", "A starting set needs at least one unit.");
        var entries = units.Select((node, i) =>
        {
            string path = $"units[{i}]";
            var entry = yaml.Fields(node, path, "type", "offset", "reverseQuarterTurns", "airborne");
            string type = yaml.Text(yaml.Required(entry, "type", node, path), path + ".type");
            var offset = yaml.Pair(yaml.Required(entry, "offset", node, path), path + ".offset",
                -WorldPosition.MaximumExtent, WorldPosition.MaximumExtent);
            return new Entry(type, offset, yaml.Location(node))
            {
                Airborne = entry.TryGetValue("airborne", out var air) && (bool.TryParse(yaml.Text(air, path + ".airborne"), out bool enabled)
                    ? enabled : throw yaml.Error(air, path + ".airborne", "Expected true or false.")),
                ReverseQuarterTurns = entry.TryGetValue("reverseQuarterTurns", out var turns)
                    ? (int)yaml.Integer(turns, path + ".reverseQuarterTurns", 0, 3) : 0
            };
        }).ToArray();
        string? headquarters = null;
        if (fields.TryGetValue("headquarters", out var value))
        {
            headquarters = yaml.Text(value, "headquarters");
            if (!entries.Any(entry => entry.Type == headquarters))
                throw yaml.Error(value, "headquarters", "The headquarters must be present in the starting set.");
        }
        return new(id, credits, entries) { Headquarters = headquarters };
    }
}
