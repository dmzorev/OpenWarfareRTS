using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Network;

namespace OpenWarfareRTS.Game.Networking;

// The transport owns delay and lobby presentation. The recipe owns all world decisions.
// A legacy document is upgraded only after finding the exact local map and starting set.
public sealed record MatchDocument(MatchSetupOptions Options, MatchRecipe? Recipe)
{
    public const string Rules = "openrts-lobby-v6";
    private const int Limit = 16384;

    public static string GameId(string relativeManifest, string? mod) => relativeManifest switch
    {
        "isometric/game.yaml" => "isometric",
        "topdown/game.yaml" => "topdown",
        _ => mod != null && !GameContent.LooksLikePath(mod) ? mod : "sandbox"
    };

    public static SlotController Controller(ResolvedSeat seat) => seat.StartId == null
        ? SlotController.None : seat.Bot == null ? SlotController.Human : SlotController.Ai;

    public static MatchRequest Request(MatchSetupOptions options, GameMap map, bool commandsOnly = false,
        bool standby = false, CommandAuthority authority = CommandAuthority.Players)
    {
        var seats = options.Seats.Select((s, i) =>
        {
            uint player = (uint)i + 1;
            if (s.Controller == SlotController.None) return Seat.Closed(player);
            var slot = map.Slots[s.Start];
            var seat = !commandsOnly && (s.Controller == SlotController.Ai || standby && player > 1)
                ? Seat.Bot(player, slot, s.Team) : Seat.Human(player, slot, s.Team);
            return seat with { FactionId = s.FactionId };
        }).ToArray();
        return new()
        {
            Seed = 1, Seats = seats, TickRate = options.TickRate, SpeedPerTick = options.SpeedPerTick,
            Authority = authority, Fog = (FogMode)options.Fog, Vision = new(FogVisibilityHoldTicks: options.FogHoldTicks,
                ColoredRadar: options.ColoredRadar, RadarStyle: options.RadarStyle ?? ContactDisplayStyle.BuildingModels)
        };
    }

    public PreparedMatch Bind(GameDefinition game, MatchInputs inputs)
    {
        Options.ValidateMap(inputs.Map, inputs.StartSet, legacy: Recipe is null);
        if (Recipe is null)
        {
            var legacy = game.Prepare(inputs, Request(Options, inputs.Map, commandsOnly: true)).Require();
            if (legacy.Recipe.Rules.Count != 0)
                throw new InvalidDataException("Legacy journals require the standard simulation rules.");
            return legacy;
        }
        for (int i = 0; i < Options.Seats.Length; i++)
            if (Recipe.Seats[i].StartId is { } start && inputs.Map.Slots[Options.Seats[i].Start] != start)
                throw new InvalidDataException("Lobby start index does not match the recorded start ID.");
        return game.Bind(inputs, Recipe).Require();
    }

    public string Write()
    {
        var recipe = Recipe ?? throw new InvalidOperationException("Legacy settings are read-only.");
        ValidateLayout(recipe, Options.Seats, Options.Local, Options.Delay, Options.ColorSeed);
        return Encode(recipe);
    }

    private static MatchSetupOptions ValidateLayout(MatchRecipe recipe, MatchSeat[] layout, bool local, int delay, ulong colorSeed)
    {
        if (recipe.Authority != CommandAuthority.Players || layout == null || layout.Length != recipe.Seats.Count ||
            !local && recipe.StartSetId is null)
            throw new InvalidDataException("Invalid lobby authority, layout or map kind.");
        var seats = new MatchSeat[layout.Length];
        for (int i = 0; i < seats.Length; i++)
        {
            var seat = recipe.Seats[i];
            if (layout[i] == null || seat.PlayerId != i + 1 || local && seat.Bot != null ||
                layout[i].Controller != Controller(seat))
                throw new InvalidDataException($"Invalid lobby seat or controller at layout[{i}].");
            seats[i] = new(Controller(seat), layout[i].Start, seat.Team, layout[i].Color, seat.Faction?.Id);
        }
        try
        {
            return MatchSetupOptions.Validate(new(recipe.MapId, recipe.StartSetId ?? "", (int)recipe.Fog,
                delay, recipe.TickRate, seats, recipe.SpeedPerTick, recipe.Vision.FogVisibilityHoldTicks,
                recipe.GameplayFingerprint, recipe.StartSetFingerprint, recipe.EffectiveContentFingerprint,
                local, colorSeed, recipe.Vision.ColoredRadar, recipe.Vision.RadarStyle), localDuel: true);
        }
        catch (ArgumentException e) { throw new InvalidDataException("Invalid lobby settings.", e); }
    }

    private string Encode(MatchRecipe recipe)
    {
        using var buffer = new MemoryStream();
        using var w = new Utf8JsonWriter(buffer);
        w.WriteStartObject();
        w.WritePropertyName("recipe");
        w.WriteRawValue(recipe.Write());
        w.WriteBoolean("local", Options.Local);
        w.WriteNumber("delay", Options.Delay);
        w.WriteNumber("colorSeed", Options.ColorSeed);
        w.WriteStartArray("layout");
        foreach (var seat in Options.Seats)
        {
            w.WriteStartArray();
            w.WriteNumberValue(seat.Start);
            w.WriteNumberValue(seat.Color);
            w.WriteEndArray();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        w.Flush();
        if (buffer.Length > Limit) throw new InvalidDataException("Lobby document exceeds 16384 bytes.");
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public MatchDescriptor Describe()
    {
        var recipe = Recipe!;
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Write())));
        return new(Rules, recipe.ContentFingerprint, digest, recipe.Seed, recipe.TickRate, Options.Delay, EndTick: 0);
    }

    public static MatchDocument Read(string data)
    {
        if (Encoding.UTF8.GetByteCount(data) is < 1 or > Limit)
            throw new InvalidDataException("Invalid lobby document length.");
        try
        {
            using var json = JsonDocument.Parse(data, new() { MaxDepth = 10 });
            var root = json.RootElement;
            var recipe = MatchRecipe.Read(Encoding.UTF8.GetBytes(root.GetProperty("recipe").GetRawText()));
            var layout = root.GetProperty("layout");
            bool local = root.GetProperty("local").GetBoolean();
            if (layout.GetArrayLength() != recipe.Seats.Count) throw new InvalidDataException("Invalid lobby layout.");
            var seats = recipe.Seats.Select((seat, i) =>
            {
                var row = layout[i];
                if (row.GetArrayLength() != 2) throw new InvalidDataException("Invalid lobby seat.");
                return new MatchSeat(Controller(seat), row[0].GetInt32(), Color: row[1].GetInt32());
            }).ToArray();
            var options = ValidateLayout(recipe, seats, local, root.GetProperty("delay").GetInt32(),
                root.GetProperty("colorSeed").GetUInt64());
            var document = new MatchDocument(options, recipe);
            if (document.Encode(recipe) != data) throw new InvalidDataException("Noncanonical lobby document.");
            return document;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("Invalid lobby document.", e);
        }
    }

    public static MatchDocument ReadReplay(ReplayInfo info, string content)
    {
        if (info.Descriptor.Rules != Rules)
        {
            var legacy = MatchSetupOptions.ReadReplay(info, content);
            if (info.Descriptor.Seed != 1) throw new InvalidDataException("Legacy replay seed does not match its map factory.");
            return new(legacy, null);
        }
        var document = Read(info.Recipe);
        if (document.Recipe!.ContentFingerprint != content || document.Describe() != info.Descriptor ||
            !info.InitialState.Slots.Select(s => s.Controller).SequenceEqual(document.Options.Seats.Select(s => s.Controller)))
            throw new InvalidDataException("Replay descriptor or initial seats do not match the recipe.");
        return document;
    }
}
