using System.Security.Cryptography;
using System.Text.Json;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Game;

public sealed partial class MatchRecipe
{
    public const int FormatVersion = 1;
    public const int ExtendedFormatVersion = 2;
    public const int FactionFormatVersion = 3;
    public const int PlayerStartFormatVersion = 4;
    public int Version => Seats.Any(s => s.Faction?.StartSetId != null) ? PlayerStartFormatVersion :
        Seats.Any(s => s.Faction != null) ? FactionFormatVersion : Rules.Count == 0 ? FormatVersion : ExtendedFormatVersion;
    public const int MaximumBytes = 16384;
    public string Digest => Convert.ToHexString(SHA256.HashData(Write()));

    /// <summary>Canonical UTF-8. Field order, enum codes and point coordinates are part of the format.</summary>
    public byte[] Write()
    {
        using var buffer = new MemoryStream();
        WriteTo(buffer);
        return buffer.ToArray();
    }

    internal void EnsureWritable()
    {
        using var buffer = new MemoryStream();
        WriteTo(buffer);
    }

    private void WriteTo(MemoryStream buffer)
    {
        using var w = new Utf8JsonWriter(buffer);
        w.WriteStartObject();
        w.WriteNumber("version", Version);
        if (Rules.Count != 0)
        {
            w.WritePropertyName("rules");
            MatchRule.Write(w, Rules);
        }
        w.WriteString("game", GameId);
        w.WriteString("content", ContentFingerprint);
        w.WriteString("map", MapId);
        w.WriteString("gameplay", GameplayFingerprint);
        w.WriteString("effective", EffectiveContentFingerprint);
        w.WriteString("set", StartSetId);
        w.WriteString("setHash", StartSetFingerprint);
        w.WriteNumber("seed", Seed);
        w.WriteNumber("tickRate", TickRate);
        w.WriteNumber("speedPerTick", SpeedPerTick);
        w.WriteString("authority", Authority == CommandAuthority.Players ? "players" : "local");
        w.WriteString("fog", Fog switch { FogMode.Hidden => "hidden", FogMode.Explored => "explored", _ => "visible" });
        w.WriteStartObject("vision");
        w.WriteNumber("cell", Vision.FogCellSize);
        w.WriteNumber("hold", Vision.FogVisibilityHoldTicks);
        w.WriteBoolean("occludeVision", Vision.TerrainOccludesVision);
        w.WriteBoolean("occludeFog", Vision.TerrainOccludesFog);
        w.WriteBoolean("downhill", Vision.DownhillVision);
        w.WriteBoolean("coloredRadar", Vision.ColoredRadar);
        w.WriteString("radar", Vision.RadarStyle switch
        {
            ContactDisplayStyle.Icons => "icons", ContactDisplayStyle.IdentifiedModels => "identified", _ => "buildings"
        });
        w.WriteEndObject();
        w.WriteStartArray("seats");
        foreach (var seat in Seats)
        {
            w.WriteStartObject();
            w.WriteNumber("player", seat.PlayerId);
            w.WriteString("start", seat.StartId);
            w.WriteNumber("team", seat.Team);
            w.WriteString("name", seat.WorldName);
            if (seat.Faction is { } faction)
            {
                w.WriteString("faction", faction.Id);
                w.WriteString("factionHash", faction.Fingerprint);
                if (faction.StartSetId != null)
                {
                    w.WriteString("playerSet", faction.StartSetId);
                    w.WriteString("playerSetHash", faction.StartSetFingerprint);
                }
            }
            if (seat.Bot is { } bot)
            {
                w.WriteStartObject("bot");
                w.WriteString("profile", bot.ProfileId);
                w.WriteString("hash", bot.ProfileFingerprint);
                w.WriteNumber("policy", bot.PolicyVersion);
                Point("center", bot.Start.Center);
                Point("rally", bot.Start.Rally);
                Point("objective", bot.Start.Objective);
                if (bot.Start.NavalRoute is { } sea)
                {
                    Point("seaRally", sea.Rally);
                    Point("seaObjective", sea.Objective);
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        w.Flush();
        if (buffer.Length > MaximumBytes) throw new InvalidDataException("Match recipe exceeds 16384 bytes.");

        void Point(string name, WorldPosition p)
        {
            w.WriteStartArray(name);
            w.WriteNumberValue(p.X);
            w.WriteNumberValue(p.Y);
            w.WriteNumberValue(p.Elevation);
            w.WriteEndArray();
        }
    }

    public static MatchRecipe Read(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length is 0 or > MaximumBytes) throw new InvalidDataException("Invalid match recipe length.");
        try
        {
            using var json = JsonDocument.Parse(utf8.ToArray(), new() { MaxDepth = 8 });
            var recipe = Decode(json.RootElement);
            // Also rejects duplicate/unknown fields, noncanonical numbers, ordering, escapes and trailing bytes.
            if (!utf8.SequenceEqual(recipe.Write())) throw new InvalidDataException("Noncanonical match recipe.");
            return recipe;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("Malformed match recipe.", e);
        }
    }

    private static MatchRecipe Decode(JsonElement root)
    {
        static void Check(bool valid, string field)
        {
            if (!valid) throw new InvalidDataException($"Invalid match recipe field '{field}'.");
        }
        static string Text(JsonElement obj, string field)
        {
            string? value = obj.GetProperty(field).GetString();
            Check(!string.IsNullOrWhiteSpace(value), field);
            return value!;
        }
        static string Hash(JsonElement obj, string field)
        {
            var value = Text(obj, field);
            Check(value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'), field);
            return value;
        }
        static WorldPosition Point(JsonElement p)
        {
            Check(p.GetArrayLength() == 3, "point");
            return new(p[0].GetInt32(), p[1].GetInt32(), p[2].GetInt32());
        }
        int version = root.GetProperty("version").GetInt32();
        Check(version is FormatVersion or ExtendedFormatVersion or FactionFormatVersion or PlayerStartFormatVersion, "version");
        MatchRule[] rules = [];
        if (version == ExtendedFormatVersion || version >= FactionFormatVersion && root.TryGetProperty("rules", out _))
        {
            var entries = root.GetProperty("rules");
            Check(entries.GetArrayLength() is > 0 and <= MatchRule.Limit, "rules");
            rules = entries.EnumerateArray().Select(e => new MatchRule(Text(e, "module"),
                e.GetProperty("version").GetInt32(), Text(e, "operation"),
                e.GetProperty("parameters").GetString() ?? throw new InvalidDataException("Null parameters."))).ToArray();
            MatchRule.Validate(rules);
        }
        int rate = root.GetProperty("tickRate").GetInt32(), speed = root.GetProperty("speedPerTick").GetInt32();
        Check(rate is >= 1 and <= 1000 && speed is >= 1 and <= 1024, "timing");
        var authority = Text(root, "authority") switch
        {
            "players" => CommandAuthority.Players, "local" => CommandAuthority.LocalSandbox,
            _ => throw new InvalidDataException("Invalid command authority.")
        };
        var fog = Text(root, "fog") switch
        {
            "hidden" => FogMode.Hidden, "explored" => FogMode.Explored, "visible" => FogMode.Visible,
            _ => throw new InvalidDataException("Invalid fog mode.")
        };
        var v = root.GetProperty("vision");
        var vision = new VisionOptions(v.GetProperty("cell").GetInt32(), v.GetProperty("hold").GetInt32(),
            v.GetProperty("occludeVision").GetBoolean(), v.GetProperty("occludeFog").GetBoolean(),
            v.GetProperty("downhill").GetBoolean(), v.GetProperty("coloredRadar").GetBoolean(),
            Text(v, "radar") switch
            {
                "icons" => ContactDisplayStyle.Icons, "buildings" => ContactDisplayStyle.BuildingModels,
                "identified" => ContactDisplayStyle.IdentifiedModels, _ => throw new InvalidDataException("Invalid radar style.")
            });
        Check(vision.FogCellSize > 0 && vision.FogVisibilityHoldTicks is >= 0 and <= 250 &&
            (fog != FogMode.Visible || vision == new VisionOptions(ColoredRadar: vision.ColoredRadar, RadarStyle: vision.RadarStyle)), "vision");

        bool fixedMap = root.GetProperty("set").ValueKind == JsonValueKind.Null;
        var seats = new List<ResolvedSeat>();
        var starts = new HashSet<string>(StringComparer.Ordinal);
        uint last = 0;
        foreach (var s in root.GetProperty("seats").EnumerateArray())
        {
            uint player = s.GetProperty("player").GetUInt32(), team = s.GetProperty("team").GetUInt32();
            Check(player > last && player <= GameDefinition.MaximumPlayers && team <= GameDefinition.MaximumPlayers, "player/team");
            last = player;
            string? start = s.GetProperty("start").GetString();
            string? name = s.GetProperty("name").GetString();
            Check(start is null ? name is null && team == 0 :
                !string.IsNullOrWhiteSpace(start) && !string.IsNullOrWhiteSpace(name) && starts.Add(start), "start/name");
            BotRecipe? bot = null;
            if (s.TryGetProperty("bot", out var b))
            {
                int policy = b.GetProperty("policy").GetInt32();
                Check(!fixedMap && start != null && player > 1 && policy > 0, "bot");
                var route = new SkirmishStart(Point(b.GetProperty("center")), Point(b.GetProperty("rally")),
                    Point(b.GetProperty("objective")), b.TryGetProperty("seaRally", out var sea)
                        ? (Point(sea), Point(b.GetProperty("seaObjective"))) : null);
                bot = new(Text(b, "profile"), Hash(b, "hash"), policy, route);
            }
            FactionRecipe? faction = null;
            if (s.TryGetProperty("faction", out _))
            {
                var id = Text(s, "faction");
                Check(start != null && !fixedMap && MatchRule.ValidId(id) && id.Length <= 64, "faction");
                Check(id != OpenWarfareRTS.Content.LobbySettings.RandomFaction, "faction");
                faction = s.TryGetProperty("playerSet", out _)
                    ? new(id, Hash(s, "factionHash"), Text(s, "playerSet"), Hash(s, "playerSetHash"))
                    : new(id, Hash(s, "factionHash"));
            }
            seats.Add(new(player, start, team, name, bot, faction));
        }
        Check(starts.Count > 0 || fixedMap, "seats");
        Check(!rules.Any(r => r.IsBot) || seats.Any(s => s.Bot != null), "rules.bot");
        return new(Text(root, "game"), Hash(root, "content"), Text(root, "map"), Hash(root, "gameplay"),
            Hash(root, "effective"), fixedMap ? null : Text(root, "set"), fixedMap ? null : Hash(root, "setHash"),
            root.GetProperty("seed").GetUInt64(), rate, speed, authority, fog, vision, seats.ToArray(), rules);
    }
}
