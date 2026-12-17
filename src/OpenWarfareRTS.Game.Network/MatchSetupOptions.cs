using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Network;

namespace OpenWarfareRTS.Game.Networking;

public sealed record MatchSeat(SlotController Controller, int Start, uint Team = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Color = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FactionId = null)
{
    public const int ColorCount = 16;
    public const int RandomColor = 255;
    public int ColorFor(int seat) => Color == 0 ? seat + 1 : Color;

    public static bool ColorAvailable(MatchSeat[] seats, int seat, int color)
    {
        if (color == RandomColor) return true;
        if (color is < 1 or > ColorCount) return false;
        for (int i = 0; i < seats.Length; i++)
            if (i != seat && seats[i].Controller != SlotController.None && seats[i].ColorFor(i) == color) return false;
        return true;
    }
}
public sealed record MatchSetupOptions(string Map, string Mode, int Fog, int Delay, int TickRate, MatchSeat[] Seats,
    int SpeedPerTick = 128, int FogHoldTicks = 0, string? MapFingerprint = null, string? StartingSetFingerprint = null,
    string? EffectiveContentFingerprint = null, bool Local = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ulong ColorSeed = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ColoredRadar = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ContactDisplayStyle? RadarStyle = null)
{
    public const string Rules = "openrts-lobby-v5";
    private const string MapIdentityRules = "openrts-lobby-v4";
    public const int LegacySeatCount = 4;

    // Only the legacy v2–v5 journal adapter requires this particular starting set.
    public static bool SupportsLegacyAi(StartingSet? set) => set?.Id == "supply";

    public static bool SupportsSeatCount(int count) => count is LegacySeatCount or GameDefinition.MaximumPlayers;

    public MatchSetupOptions Bind(GameMap map, StartingSet? set) => this with
    {
        MapFingerprint = map.GameplayFingerprint, StartingSetFingerprint = set?.Fingerprint,
        EffectiveContentFingerprint = map.Catalog.Summary.Fingerprint
    };

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public MatchDescriptor Describe(string content, ulong seed) =>
        new(Rules, content, Digest(Serialize()), seed, TickRate: TickRate, InputDelay: Delay, EndTick: 0);

    public static MatchSetupOptions ReadReplay(ReplayInfo info, string content)
    {
        if (info.Descriptor.Rules is not ("openrts-lobby-v2" or "openrts-lobby-v3" or MapIdentityRules or Rules) || info.Descriptor.ContentHash != content)
            throw new InvalidDataException("Правила или версия контента повтора не совпадают с установленными.");
        var options = Parse(info.Recipe);
        if (info.Descriptor.Rules is Rules or MapIdentityRules)
        {
            options.RequireIdentity();
            if (info.Descriptor.ScenarioHash != Digest(info.Recipe) || info.Descriptor.TickRate != options.TickRate ||
                info.Descriptor.InputDelay != options.Delay)
                throw new InvalidDataException("Параметры повтора не совпадают с описанием матча.");
        }
        else if (options.Seats.Length != LegacySeatCount || options.Local || options.MapFingerprint is not null ||
            options.EffectiveContentFingerprint is not null || options.StartingSetFingerprint is not null)
            throw new InvalidDataException("Старая версия повтора не поддерживает идентификаторы карт B6.");
        return options;
    }

    public void RequireIdentity()
    {
        static bool Valid(string? digest) => digest is { Length: 64 } && digest.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
        if (!Valid(MapFingerprint) || !Valid(EffectiveContentFingerprint) ||
            (Mode.Length == 0 ? !Local || StartingSetFingerprint is not null : !Valid(StartingSetFingerprint)))
            throw new InvalidDataException("В параметрах матча отсутствует точная версия карты, стартового набора или правил.");
    }

    public string[] PlayerSlots(GameMap map) =>
        Seats.Take(map.Slots.Count).Select(s => map.Slots[s.Start]).ToArray();

    public void ValidateMap(GameMap map, StartingSet? set, bool legacy)
    {
        if (map.Id != Map || MapFingerprint is not null && map.GameplayFingerprint != MapFingerprint)
            throw new InvalidDataException($"Не установлена версия карты '{Map}' с отпечатком {MapFingerprint}.");
        if (EffectiveContentFingerprint is not null && map.Catalog.Summary.Fingerprint != EffectiveContentFingerprint)
            throw new InvalidDataException("Правила карты не совпадают с параметрами матча.");
        if ((set?.Id ?? "") != Mode || MapFingerprint is not null && set?.Fingerprint != StartingSetFingerprint)
            throw new InvalidDataException($"Не установлена версия стартового набора '{Mode}' с отпечатком {StartingSetFingerprint}.");
        int capacity = Math.Min(map.Slots.Count, Seats.Length);
        if (Seats.Take(capacity).Any(seat => seat.Start >= map.Slots.Count) ||
            Seats.Skip(capacity).Any(seat => seat.Controller != SlotController.None) ||
            (Local || legacy && !SupportsLegacyAi(set)) && Seats.Any(seat => seat.Controller == SlotController.Ai))
            throw new ArgumentException("Недоступные места или ИИ для этой карты/режима.");
    }

    public MatchSetupOptions? WithPlayerChoice(uint player, LobbyChoice choice, GameMap map, LobbySettings lobby)
    {
        int count = Math.Min(map.Slots.Count, Seats.Length);
        if (Map != map.Id || player == 0 || player > count || Seats[player - 1].Controller != SlotController.Human)
            return null;
        int row = (int)player - 1;
        var seats = (MatchSeat[])Seats.Clone();
        var seat = seats[row];
        switch (choice.Field)
        {
            case LobbyField.Color: return WithPlayerColor(player, choice.Value);
            case LobbyField.Team when choice.Value is >= 0 and <= GameDefinition.MaximumPlayers:
                seats[row] = seat with { Team = (uint)choice.Value };
                break;
            case LobbyField.Faction when lobby.CanSelect(choice.FactionId):
                seats[row] = seat with { FactionId = choice.FactionId };
                break;
            case LobbyField.Start when choice.Value >= 0 && choice.Value < map.Slots.Count:
                int other = Array.FindIndex(seats, 0, count, s => s.Start == choice.Value);
                if (other >= 0) seats[other] = seats[other] with { Start = seat.Start };
                seats[row] = seat with { Start = choice.Value };
                break;
            default: return null;
        }
        return seats[row] == seat ? null : this with { Seats = seats };
    }

    public MatchSetupOptions? WithPlayerColor(uint player, int color)
    {
        if (player == 0 || player > Seats.Length) return null;
        int seat = (int)player - 1;
        if (Seats[seat].Controller == SlotController.None || Seats[seat].ColorFor(seat) == color ||
            color == MatchSeat.RandomColor && ColorSeed == 0 || !MatchSeat.ColorAvailable(Seats, seat, color)) return null;
        var seats = (MatchSeat[])Seats.Clone();
        seats[seat] = seats[seat] with { Color = color == seat + 1 ? 0 : color };
        return this with { Seats = seats };
    }

    public int[] ResolveColors()
    {
        var colors = Seats.Select((seat, index) => seat.Controller == SlotController.None ? 0 : seat.ColorFor(index)).ToArray();
        if (!colors.Contains(MatchSeat.RandomColor)) return colors;
        var available = Enumerable.Range(1, MatchSeat.ColorCount).Where(color => !colors.Contains(color)).ToList();
        var random = new DeterministicRandom(ColorSeed);
        for (int i = 0; i < colors.Length; i++)
        {
            if (colors[i] != MatchSeat.RandomColor) continue;
            int choice = random.NextInt(available.Count);
            colors[i] = available[choice];
            available.RemoveAt(choice);
        }
        return colors;
    }

    public string Serialize() => JsonSerializer.Serialize(this);
    public static MatchSetupOptions Parse(string data)
    {
        var options = JsonSerializer.Deserialize<MatchSetupOptions>(data) ?? throw new ArgumentException("Нет настроек матча.");
        return Validate(options);
    }

    public static MatchSetupOptions Validate(MatchSetupOptions options) => Validate(options, localDuel: false);

    internal static MatchSetupOptions Validate(MatchSetupOptions options, bool localDuel)
    {
        if (options.RadarStyle is { } style && !Enum.IsDefined(style) ||
            string.IsNullOrWhiteSpace(options.Map) || options.Mode is null ||
            (options.Mode.Length != 0 ? string.IsNullOrWhiteSpace(options.Mode) : !options.Local) || options.Fog is < 0 or > 2 ||
            options.Delay is < 1 or > 16 || (options.Local ? options.TickRate is < 1 or > 1000 : options.TickRate is not (15 or 25 or 40)) ||
            options.Seats is null || !SupportsSeatCount(options.Seats.Length) && !(localDuel && options.Local && options.Seats.Length == 2) ||
            options.Seats.Any(s => s is null || !Enum.IsDefined(s.Controller) || s.Start is < 0 or >= MapCompiler.MaximumSlots ||
                s.Team > GameDefinition.MaximumPlayers || (s.Color == MatchSeat.RandomColor ? options.ColorSeed == 0 : s.Color is < 0 or > MatchSeat.ColorCount)) ||
            options.Seats[0].Controller != SlotController.Human || options.SpeedPerTick is < 1 or > 1024 || options.FogHoldTicks is < 0 or > 250)
            throw new ArgumentException("Неверные настройки матча.");
        for (int i = 0; i < options.Seats.Length; i++)
            if (options.Seats[i].Controller != SlotController.None && !MatchSeat.ColorAvailable(options.Seats, i, options.Seats[i].ColorFor(i)))
                throw new ArgumentException("У игровых мест должны быть разные цвета.");
        return options;
    }
}
