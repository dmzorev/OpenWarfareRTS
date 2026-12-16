using DeclarativeContent;
using System.Security.Cryptography;
using System.Text;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Content;

public sealed class StartingSet
{
    public sealed record Entry(string Type, WorldPosition Offset, Source Source)
    {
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
        writer.Write(rotated ? 2 : 1);
        writer.Write(id);
        writer.Write(credits);
        writer.Write(units.Length);
        foreach (var entry in units)
        {
            writer.Write(entry.Type);
            writer.Write(entry.Offset.X);
            writer.Write(entry.Offset.Y);
            if (rotated) writer.Write(entry.ReverseQuarterTurns);
        }
        writer.Flush();
        Fingerprint = Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length)));
    }

    public static StartingSet Load(ContentSource source)
    {
        var yaml = new MapYaml(source);
        var root = yaml.Root();
        var fields = yaml.Fields(root, source.Name, "version", "id", "credits", "units");
        yaml.Integer(yaml.Required(fields, "version", root, source.Name), "version", 1, 1);
        string id = yaml.Text(yaml.Required(fields, "id", root, source.Name), "id");
        long credits = yaml.Integer(yaml.Required(fields, "credits", root, id), "credits", 0, SimulationWorld.MaximumCredits);
        var list = yaml.Required(fields, "units", root, id);
        var units = yaml.Items(list, "units");
        if (units.Count == 0) throw yaml.Error(list, "units", "A starting set needs at least one unit.");
        return new(id, credits, units.Select((node, i) =>
        {
            string path = $"units[{i}]";
            var entry = yaml.Fields(node, path, "type", "offset", "reverseQuarterTurns");
            string type = yaml.Text(yaml.Required(entry, "type", node, path), path + ".type");
            var offset = yaml.Pair(yaml.Required(entry, "offset", node, path), path + ".offset",
                -WorldPosition.MaximumExtent, WorldPosition.MaximumExtent);
            return new Entry(type, offset, yaml.Location(node))
            {
                ReverseQuarterTurns = entry.TryGetValue("reverseQuarterTurns", out var turns)
                    ? (int)yaml.Integer(turns, path + ".reverseQuarterTurns", 0, 3) : 0
            };
        }).ToArray());
    }
}
