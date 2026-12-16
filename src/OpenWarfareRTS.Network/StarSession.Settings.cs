using System.Text;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Network;

public sealed partial class StarSession
{
    private readonly Func<string, (MatchDescriptor Descriptor, SimulationWorld World)>? _prepare;
    private readonly Func<string, uint, LobbyChoice, string?>? _applyLobbyChoice;
    private readonly HashSet<string> _lobbyContentHashes;
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Data, SlotController[] Slots, string Expected)> _configuration = new();
    private string _settings = "", _initialHash = "";
    private SimulationWorld? _ownedWorld;
    private MatchDescriptor _descriptor = null!;
    private int _rejectedSettings;
    public int RejectedLobbyChanges => Volatile.Read(ref _rejectedSettings);
    private void RejectSettings(string message)
    {
        Volatile.Write(ref _status, message);
        Interlocked.Increment(ref _rejectedSettings);
    }

    public string LobbySettings => Volatile.Read(ref _settings);

    public void SelectLobbyColor(int color) => SelectLobby(new(LobbyField.Color, color));

    public void SelectLobby(LobbyChoice choice)
    {
        RequirePlayer();
        var state = State;
        if (_prepare is null || state.Match == Guid.Empty || state.Phase != MatchPhase.Lobby)
            throw new InvalidOperationException("Изменение места доступно в лобби.");
        if (!choice.Valid) throw new ArgumentOutOfRangeException(nameof(choice));
        Enqueue(StarProtocol.ChoiceFrame(state.Revision, choice));
    }

    /// <summary>Game-owned bounded recipe. Only the host can change it, only before Start.</summary>
    /// <param name="expectedSettings">Document displayed while editing, to avoid overwriting a concurrent guest choice.</param>
    public void ConfigureLobby(string settings, IReadOnlyList<SlotController> slots, string? expectedSettings = null)
    {
        RequireHost();
        if (State.Phase != MatchPhase.Lobby || _prepare is null) throw new InvalidOperationException("Lobby configuration is unavailable.");
        ValidateSettings(settings);
        if (slots.Count != State.Slots.Count || slots[0] != SlotController.Human || slots.Any(s => !Enum.IsDefined(s)))
            throw new ArgumentException("Invalid lobby controllers.");
        if (!_configuration.IsEmpty) throw new InvalidOperationException("A configuration update is pending.");
        _configuration.Enqueue((settings, slots.ToArray(), expectedSettings ?? LobbySettings));
    }
    private static void ValidateSettings(string data)
    {
        if (Encoding.UTF8.GetByteCount(data) is < 1 or > 16384) throw new ArgumentException("Lobby recipe must contain 1..16384 UTF-8 bytes.");
    }
    private byte[] SettingsFrame() => Wire.Pack(w => {
        byte[] data = Encoding.UTF8.GetBytes(LobbySettings);
        w.Write(StarProtocol.Settings); w.Write((ushort)data.Length); w.Write(data);
        Wire.Text(w, Wire.Hash(DirectMatch.Descriptor(Descriptor))); Wire.Text(w, _initialHash);
    });
    private static (string Data, string Digest, string Hash) ReadSettings(byte[] bytes) => Wire.Unpack(bytes, r => {
        if (r.ReadByte() != StarProtocol.Settings) throw new InvalidDataException("Expected lobby recipe.");
        int size = r.ReadUInt16();
        if (size is < 1 or > 16384) throw new InvalidDataException("Lobby recipe limit.");
        var data = r.ReadBytes(size); if (data.Length != size) throw new EndOfStreamException();
        return (new UTF8Encoding(false, true).GetString(data), Wire.Text(r), Wire.Text(r));
    });
    private SimulationWorld PrepareSettings(string data)
    {
        ValidateSettings(data);
        var prepared = _prepare!(data);
        try
        {
            _ = DirectMatch.Descriptor(prepared.Descriptor);
            if (prepared.Descriptor.Rules != Descriptor.Rules || !_lobbyContentHashes.Contains(prepared.Descriptor.ContentHash) ||
                prepared.World.Tick != 0 || prepared.World.TickRate != prepared.Descriptor.TickRate)
                throw new InvalidDataException("Lobby rules/content/world mismatch.");
            prepared.World.RestrictCommandsToPlayers();
            string hash = prepared.World.Report().StateHash;
            _ownedWorld?.Dispose(); _ownedWorld = prepared.World;
            Volatile.Write(ref _descriptor, prepared.Descriptor); Volatile.Write(ref _settings, data); Volatile.Write(ref _initialHash, hash);
            return prepared.World;
        }
        catch { prepared.World.Dispose(); throw; }
    }
    private string SettingsDigest => Wire.Hash(Encoding.UTF8.GetBytes(LobbySettings));
}
