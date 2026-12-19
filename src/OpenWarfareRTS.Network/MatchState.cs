using System.Globalization;
using System.Text;

namespace OpenWarfareRTS.Network;

public static class PlayerNames
{
    public const int Limit = 24;

    public static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var text = new StringBuilder();
        int count = 0;
        foreach (var rune in value.Trim().EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) continue;
            text.Append(rune);
            if (++count == Limit) break;
        }
        return text.ToString().Trim().Normalize();
    }

    internal static string Read(BinaryReader reader)
    {
        var name = Wire.Text(reader);
        if (name != Clean(name)) throw new InvalidDataException("Invalid player name.");
        return name;
    }

    public static string Label(uint player, string name) =>
        name.Length != 0 ? name : player == 0 ? "Зритель" : $"Игрок {player}";
}

public enum LobbyField : byte { Color, Team, Start, Faction }

/// <summary>One field of the sender's seat. Starts are zero-based, factions use stable content IDs.</summary>
public readonly record struct LobbyChoice(LobbyField Field, int Value = 0, string? FactionId = null)
{
    internal bool Valid => Field switch
    {
        LobbyField.Faction => Value == 0 && FactionId is { Length: > 0 and <= 64 } &&
            FactionId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'),
        LobbyField.Color => Value > 0 && FactionId == null,
        LobbyField.Team or LobbyField.Start => Value >= 0 && FactionId == null,
        _ => false
    };
}

public enum MatchPhase : byte { Lobby, Playing, Paused, Finished }
public enum StarSessionProfile : byte { Standard, DebugLan }
public enum SlotController : byte { Human, Ai, None }
public sealed record MatchSlot(uint Player, SlotController Controller, bool Connected, bool Ready)
{
    public string Name { get; init; } = "";
    public string DisplayName => PlayerNames.Label(Player, Name);
}

/// <summary>Immutable coordinator publication. Revision binds Ready to the exact lobby composition.</summary>
public sealed class MatchState
{
    public Guid Match { get; }
    public long Revision { get; }
    public long Tick { get; }
    public MatchPhase Phase { get; }
    public IReadOnlyList<MatchSlot> Slots { get; }
    public string Reason { get; }
    public int Spectators { get; }
    internal MatchState(Guid match, long revision, long tick, MatchPhase phase, IEnumerable<MatchSlot> slots, string reason, int spectators = 0)
    {
        Match = match; Revision = revision; Tick = tick; Phase = phase;
        Slots = Array.AsReadOnly(slots.ToArray()); Reason = reason; Spectators = spectators;
    }
}

public sealed record MatchChat(uint Player, string Text)
{
    public string Name { get; init; } = "";
    public string DisplayName => PlayerNames.Label(Player, Name);
    public bool AlliesOnly { get; init; }
}

/// <summary>Transient allied marker in fixed-point world coordinates. No entity or visibility data.</summary>
public readonly record struct MapPing(uint Player, int X, int Y);

internal static class StarProtocol
{
    internal const int Version = 15;
    internal const byte MapPingFrame = 45;
    internal static byte[] WriteMapPing(MapPing ping) => Wire.Pack(w => {
        w.Write(MapPingFrame); w.Write(ping.Player); w.Write(ping.X); w.Write(ping.Y);
    });
    internal static MapPing ReadMapPing(byte[] bytes) => Wire.Unpack(bytes, r => {
        if (r.ReadByte() != MapPingFrame) throw new InvalidDataException("Expected map ping.");
        return new MapPing(r.ReadUInt32(), r.ReadInt32(), r.ReadInt32());
    });
    internal const byte PasswordChallenge = 42, PasswordProof = 43, SeatAssigned = 44;
    internal const uint AnySeat = uint.MaxValue;
    internal const byte Waiting = 39, Pong = 41;
    internal static byte[] Probe(byte kind, long nonce) => Wire.Pack(w => {
        if (kind is not (Ping or Pong) || nonce < 1) throw new InvalidDataException("Invalid latency probe.");
        w.Write(kind); w.Write(nonce);
    });
    internal static long ReadProbe(byte[] bytes, byte kind) => Wire.Unpack(bytes, r => {
        if (r.ReadByte() != kind || kind is not (Ping or Pong)) throw new InvalidDataException("Invalid latency probe.");
        long nonce = r.ReadInt64(); if (nonce < 1) throw new InvalidDataException("Invalid latency nonce."); return nonce;
    });
    internal static byte[] WaitFrame(long tick, uint[] players, int milliseconds) => Wire.Pack(w => {
        if (tick < 1 || players.Length is < 1 or > 8 || milliseconds is < 0 or > 60000 ||
            players.Any(p => p is < 1 or > 8) || !players.SequenceEqual(players.Distinct().Order())) throw new InvalidDataException("Invalid wait report.");
        w.Write(Waiting); w.Write(tick); w.Write(milliseconds); w.Write((byte)players.Length);
        foreach (uint player in players) w.Write(player);
    });
    internal static (long Tick, uint[] Players, int Milliseconds) ReadWait(byte[] bytes) => Wire.Unpack(bytes, r => {
        if (r.ReadByte() != Waiting) throw new InvalidDataException("Expected wait report.");
        long tick = r.ReadInt64(); int milliseconds = r.ReadInt32(), count = r.ReadByte();
        if (count is < 1 or > 8) throw new InvalidDataException("Invalid wait count.");
        uint[] players = new uint[count]; for (int i = 0; i < count; i++) players[i] = r.ReadUInt32();
        _ = WaitFrame(tick, players, milliseconds); return (tick, players, milliseconds);
    });
    internal const byte AdmissionChallenge = 36, AdmissionProof = 37, Rejected = 38;
    internal const byte Credential = 32, Recovery = 33, RecoveryChunk = 34, RecoveryReady = 35;
    internal const byte Settings = 30, SettingsAck = 31;
    internal const byte State = 20, Hello = 21, Request = 22, Chat = 23, Turn = 24,
        Hash = 25, Finish = 26, Ack = 27, Complete = 28, Ping = 29;
    internal enum Operation : byte { Ready, Start, Pause, Leave, Ai, Stop, LobbyChoice }
    internal static byte[] WriteState(MatchState s) => Wire.Pack(w => {
        w.Write(State); w.Write(s.Match.ToByteArray()); w.Write(s.Revision); w.Write(s.Tick); w.Write((byte)s.Phase);
        w.Write((byte)s.Slots.Count);
        foreach (var p in s.Slots) { w.Write((byte)p.Controller); w.Write(p.Connected); w.Write(p.Ready); }
        w.Write((byte)s.Spectators); Wire.Text(w, s.Reason);
        // Older journals end immediately after the reason.
        if (s.Slots.Any(slot => slot.Name.Length != 0))
            foreach (var slot in s.Slots) Wire.Text(w, slot.Name);
    });
    internal static MatchState ReadState(byte[] bytes) => Wire.Unpack(bytes, r => {
        if (r.ReadByte() != State) throw new InvalidDataException("Expected match state.");
        Guid id = new(r.ReadBytes(16)); long revision = r.ReadInt64(), tick = r.ReadInt64();
        var phase = (MatchPhase)r.ReadByte(); int count = r.ReadByte();
        if (id == Guid.Empty || revision < 1 || tick < 0 || count is < 2 or > 8 || !Enum.IsDefined(phase))
            throw new InvalidDataException("Invalid match state.");
        var slots = new MatchSlot[count];
        for (uint p = 1; p <= count; p++)
        {
            var controller = (SlotController)r.ReadByte(); byte connected = r.ReadByte(), ready = r.ReadByte();
            if (!Enum.IsDefined(controller) || connected > 1 || ready > 1 ||
                (controller != SlotController.Human && (connected != 0 || ready != 0)) || ready != 0 && connected == 0)
                throw new InvalidDataException("Invalid slot state.");
            slots[p - 1] = new(p, controller, connected != 0, ready != 0);
        }
        if (slots[0].Controller != SlotController.Human || !slots[0].Connected)
            throw new InvalidDataException("Missing coordinator.");
        int spectators = r.ReadByte(); if (spectators > 8) throw new InvalidDataException("Spectator limit.");
        string reason = Wire.Text(r);
        if (r.BaseStream.Position < r.BaseStream.Length)
            for (int i = 0; i < count; i++) slots[i] = slots[i] with { Name = PlayerNames.Read(r) };
        return new MatchState(id, revision, tick, phase, slots, reason, spectators);
    });
    internal static byte[] RequestFrame(Operation op, long revision, uint value = 0, bool enabled = false) =>
        Wire.Pack(w => { w.Write(Request); w.Write((byte)op); w.Write(revision); w.Write(value); w.Write(enabled); });
    internal static byte[] ChoiceFrame(long revision, LobbyChoice choice) => Wire.Pack(w => {
        w.Write(Request); w.Write((byte)Operation.LobbyChoice); w.Write(revision); w.Write((uint)choice.Value);
        w.Write(false); w.Write((byte)choice.Field);
        if (choice.Field == LobbyField.Faction) Wire.Text(w, choice.FactionId!);
    });
    internal static (Operation Op, long Revision, uint Value, bool Enabled, LobbyChoice Choice) ReadRequest(byte[] bytes) => Wire.Unpack(bytes, r => {
        if (r.ReadByte() != Request) throw new InvalidDataException("Expected request.");
        var op = (Operation)r.ReadByte(); long revision = r.ReadInt64(); uint value = r.ReadUInt32(); byte enabled = r.ReadByte();
        if (!Enum.IsDefined(op) || revision < 1 || enabled > 1 || op is not (Operation.Ai or Operation.LobbyChoice) && value != 0 ||
            op is not (Operation.Ai or Operation.Pause) && enabled != 0) throw new InvalidDataException("Invalid request.");
        LobbyChoice choice = default;
        if (op == Operation.LobbyChoice)
        {
            var field = (LobbyField)r.ReadByte();
            choice = new(field, (int)value, field == LobbyField.Faction ? Wire.Text(r) : null);
            if (!choice.Valid) throw new InvalidDataException("Invalid lobby choice.");
        }
        return (op, revision, value, enabled != 0, choice);
    });
    internal static byte[] Check(byte kind, long tick, string hash) => Wire.Pack(w => { w.Write(kind); w.Write(tick); Wire.Text(w, hash); });
    internal static (long Tick, string Hash) ReadCheck(byte[] frame, byte kind) => Wire.Unpack(frame, r => {
        if (r.ReadByte() != kind) throw new InvalidDataException("Unexpected checkpoint.");
        long tick = r.ReadInt64(); string hash = Wire.Text(r);
        if (tick < 0 || hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid checkpoint.");
        return (tick, hash);
    });
    internal static byte[] TurnFrame(long tick, long revision) => Wire.Pack(w => { w.Write(Turn); w.Write(tick); w.Write(revision); });
    internal static long ReadTurn(byte[] bytes, long tick, MatchState state) => Wire.Unpack(bytes, r => {
        if (r.ReadByte() != Turn || r.ReadInt64() != tick || r.ReadInt64() != state.Revision || state.Phase != MatchPhase.Playing)
            throw new InvalidDataException("Turn/control order mismatch.");
        return tick;
    });
    internal static byte[] ChatFrame(uint player, string text, string name = "", bool alliesOnly = false) => Wire.Pack(w => {
        if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl) || text.Contains('\u2028') || text.Contains('\u2029') ||
            Encoding.UTF8.GetByteCount(text) > 256)
            throw new ArgumentException("Chat accepts 1..256 UTF-8 bytes.");
        w.Write(Chat); w.Write(player); Wire.Text(w, text); Wire.Text(w, name); w.Write(alliesOnly);
    });
    internal static MatchChat ReadChat(byte[] bytes) => Wire.Unpack(bytes, r => {
        if (r.ReadByte() != Chat) throw new InvalidDataException("Expected chat.");
        uint player = r.ReadUInt32(); string text = Wire.Text(r);
        _ = ChatFrame(player, text);
        string name = PlayerNames.Read(r);
        byte channel = r.ReadByte();
        if (channel > 1 || channel == 1 && player == 0) throw new InvalidDataException("Invalid chat channel.");
        return new MatchChat(player, text) { Name = name, AlliesOnly = channel == 1 };
    });
}
