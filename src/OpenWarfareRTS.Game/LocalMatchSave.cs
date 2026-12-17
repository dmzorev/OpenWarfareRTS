using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Game;

public sealed class LocalMatchSession : SimulationSession
{
    private readonly IReadOnlyList<(uint Player, ISkirmishPlanner Bot)> _planners;
    private readonly SemaphoreSlim _writing = new(1, 1);
    public PreparedMatch Match { get; }
    public LocalRunOptions Options { get; }
    public IReadOnlyList<BotStatus> Bots { get; }

    internal LocalMatchSession(PreparedMatch match, LocalRunOptions options,
        IReadOnlyList<(uint Player, ISkirmishPlanner Bot)> planners, IReadOnlyList<BotStatus> bots,
        Func<SimulationWorld, WorldCommand[]>? collect, LocalMatchSave? save)
        : base(() => save == null ? match.CreateWorld(options.Workers) : save.Restore(match, options.Workers, planners),
            endTick: options.EndTick, realtime: options.Realtime, maximumEventBacklog: options.MaximumEventBacklog,
            playbackSpeed: options.PlaybackSpeed, startPaused: options.StartPaused, collectCommands: collect,
            projectLaunchAim: options.ProjectLaunchAim, observeTick: options.ObserveTick, resume: save?.Boundary)
    {
        _planners = planners;
        Match = match;
        Options = options;
        Bots = bots;
        if (save != null) LastAutosaveTick = save.Tick;
    }

    public Task<LocalMatchSave> CaptureAsync() => CaptureBoundaryAsync((world, boundary) =>
        LocalMatchSave.Capture(Match.Recipe, world, boundary, _planners));

    public async Task SaveAsync(string path, CancellationToken stop = default)
    {
        await _writing.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            var save = await CaptureAsync().ConfigureAwait(false);
            await Task.Run(() => save.WriteFile(path, stop), stop).ConfigureAwait(false);
        }
        finally { _writing.Release(); }
    }

    public long LastAutosaveTick { get; private set; }

    /// <summary>Poll from the host with the current published tick. Never queues duplicate autosaves.</summary>
    public async Task<bool> TryAutosaveAsync(string path, long publishedTick, long intervalTicks, CancellationToken stop = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(intervalTicks);
        if (publishedTick - LastAutosaveTick < intervalTicks || IsFinished || !_writing.Wait(0, stop)) return false;
        try
        {
            if (publishedTick - LastAutosaveTick < intervalTicks) return false;
            var save = await CaptureAsync().ConfigureAwait(false);
            await Task.Run(() => save.WriteFile(path, stop), stop).ConfigureAwait(false);
            LastAutosaveTick = save.Tick;
            return true;
        }
        finally { _writing.Release(); }
    }
}

/// <summary>Versioned, detached local match. The recipe identifies seats, profiles, map and rules.
/// Only installed game code creates a world or reads planner data.</summary>
public sealed class LocalMatchSave
{
    public const int FormatVersion = 1;
    public const int MaximumBytes = 128 * 1024 * 1024;
    private const int PlannerLimit = 1024 * 1024;
    private const int CommandLimit = 48 * 1024 * 1024;
    private const int Header = 0x5653574F; // OWSV
    private sealed record PlannerState(uint Player, int Version, byte[] Payload);
    private readonly PlannerState[] _states;
    private readonly byte[] _snapshot;
    internal SessionBoundary<WorldCommand> Boundary { get; }
    public MatchRecipe Recipe { get; }
    public long Tick => Boundary.Tick;
    public int PendingCount => Boundary.Pending.Length;

    private LocalMatchSave(MatchRecipe recipe, SessionBoundary<WorldCommand> boundary, byte[] snapshot, PlannerState[] states) =>
        (Recipe, Boundary, _snapshot, _states) = (recipe, boundary, snapshot, states);

    private static ISavableSkirmishPlanner Require(ISkirmishPlanner bot) =>
        bot is ISavableSkirmishPlanner { StateVersion: > 0 } saved ? saved :
            throw new NotSupportedException("Local saves require a versioned ISavableSkirmishPlanner.");

    internal static LocalMatchSave Capture(MatchRecipe recipe, SimulationWorld world, SessionBoundary<WorldCommand> boundary,
        IReadOnlyList<(uint Player, ISkirmishPlanner Bot)> planners)
    {
        foreach (var command in boundary.Pending) world.ValidateRecordedCommand(command);
        var states = new PlannerState[planners.Count];
        for (int i = 0; i < planners.Count; i++)
        {
            var (player, bot) = planners[i];
            var planner = Require(bot);
            using var buffer = new MemoryStream();
            using (var writer = new BinaryWriter(buffer, Encoding.UTF8, true)) planner.WriteState(writer, world);
            if (buffer.Length > PlannerLimit) throw new InvalidDataException("Planner state exceeds 1 MiB.");
            states[i] = new(player, planner.StateVersion, buffer.ToArray());
        }
        return new(recipe, boundary, world.CaptureSnapshot(), states);
    }

    internal SimulationWorld Restore(PreparedMatch match, int workers, IReadOnlyList<(uint Player, ISkirmishPlanner Bot)> planners)
    {
        var world = SimulationWorld.RestoreSnapshot(_snapshot, () => match.CreateWorld(workers));
        try
        {
            if (world.Tick != Tick || world.IsFinished || planners.Count != _states.Length)
                throw new InvalidDataException("Wrong save boundary or controller count.");
            foreach (var command in Boundary.Applied) world.ValidateRecordedCommand(command);
            foreach (var command in Boundary.Pending) world.ValidateRecordedCommand(command);
            for (int i = 0; i < planners.Count; i++)
            {
                var state = _states[i];
                var planner = Require(planners[i].Bot);
                if (state.Player != planners[i].Player || state.Version != planner.StateVersion)
                    throw new InvalidDataException($"Incompatible planner for seat {state.Player}.");
                using var buffer = new MemoryStream(state.Payload, writable: false);
                using var reader = new BinaryReader(buffer);
                planner.ReadState(reader, world);
                if (buffer.Position != buffer.Length) throw new InvalidDataException("Trailing planner state.");
            }
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    public void WriteFile(string path, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        byte[] content = Write();
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(content);
                file.Flush(flushToDisk: true);
            }
            stop.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public static LocalMatchSave ReadFile(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > MaximumBytes) throw new InvalidDataException("Save exceeds 128 MiB.");
        byte[] bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return Read(bytes);
    }

    private void ValidateOrders()
    {
        WorldCommand previous = default;
        foreach (var command in Boundary.Applied)
        {
            if (command.Tick < 1 || command.Tick > Tick || command.Issuer is < 1 or > 8 ||
                command.Sequence < 1 || !Enum.IsDefined(command.Kind) ||
                (previous.Tick, previous.Issuer, previous.Sequence).CompareTo((command.Tick, command.Issuer, command.Sequence)) >= 0)
                throw new InvalidDataException("Invalid applied command order.");
            previous = command;
        }
        long sequence = Boundary.InputSequence - PendingCount;
        if (sequence < 0 || PendingCount > 1024) throw new InvalidDataException("Invalid pending input count.");
        foreach (var command in Boundary.Pending)
            if (command.Tick != 0 || command.Issuer is < 1 or > 8 || command.Sequence != ++sequence ||
                !Enum.IsDefined(command.Kind) || Recipe.Authority == CommandAuthority.Players &&
                !Recipe.Seats.Any(s => s.PlayerId == command.Issuer && s.StartId != null && s.Bot == null))
                throw new InvalidDataException("Invalid pending player input.");
    }

    public byte[] Write()
    {
        ValidateOrders();
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.UTF8, true);
        void Section(byte[] value)
        {
            if (data.Length + 4 + value.Length + 32 > MaximumBytes) throw new InvalidDataException("Save exceeds 128 MiB.");
            writer.Write(value.Length);
            writer.Write(value);
        }
        writer.Write(Header); writer.Write(FormatVersion);
        Section(Recipe.Write());
        writer.Write(Tick); writer.Write(Boundary.InputSequence);
        Section(_snapshot);
        writer.Write(_states.Length);
        foreach (var state in _states)
        {
            writer.Write(state.Player); writer.Write(state.Version); Section(state.Payload);
        }
        var commands = JsonSerializer.SerializeToUtf8Bytes(new Orders(Boundary.Applied, Boundary.Pending), Json);
        if (commands.Length > CommandLimit) throw new InvalidDataException("Command log exceeds 48 MiB.");
        Section(commands);
        writer.Write(SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length)));
        return data.ToArray();
    }

    public static LocalMatchSave Read(byte[] bytes)
    {
        if (bytes.Length is < 40 or > MaximumBytes ||
            !SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32)).AsSpan().SequenceEqual(bytes.AsSpan(bytes.Length - 32)))
            throw new InvalidDataException("Invalid save size or checksum.");
        using var data = new MemoryStream(bytes, 0, bytes.Length - 32, writable: false);
        using var reader = new BinaryReader(data);
        byte[] Section(int limit)
        {
            int length = reader.ReadInt32();
            if (length < 0 || length > limit || length > data.Length - data.Position)
                throw new InvalidDataException("Invalid save section length.");
            return reader.ReadBytes(length);
        }
        try
        {
            if (reader.ReadInt32() != Header || reader.ReadInt32() != FormatVersion)
                throw new InvalidDataException("Unknown local save format.");
            var recipe = MatchRecipe.Read(Section(MatchRecipe.MaximumBytes));
            long tick = reader.ReadInt64(), sequence = reader.ReadInt64();
            var snapshot = Section(SimulationWorld.MaximumSnapshotBytes + 128); // Runtime envelope plus payload.
            var bots = recipe.Seats.Where(s => s.Bot != null).ToArray();
            if (tick < 0 || sequence < 0 || reader.ReadInt32() != bots.Length)
                throw new InvalidDataException("Invalid saved turn or bot count.");
            var states = new PlannerState[bots.Length];
            for (int i = 0; i < states.Length; i++)
            {
                var state = new PlannerState(reader.ReadUInt32(), reader.ReadInt32(), Section(PlannerLimit));
                if (state.Player != bots[i].PlayerId || state.Version <= 0) throw new InvalidDataException("Wrong saved controller.");
                states[i] = state;
            }
            var orders = JsonSerializer.Deserialize<Orders>(Section(CommandLimit), Json);
            if (data.Position != data.Length || orders is not { Applied: not null, Pending: not null })
                throw new InvalidDataException("Invalid command history or pending input.");
            var save = new LocalMatchSave(recipe, new(tick, sequence, orders.Applied, orders.Pending), snapshot, states);
            save.ValidateOrders();
            return save;
        }
        catch (Exception e) when (e is EndOfStreamException or JsonException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Invalid local save.", e);
        }
    }

    private sealed record Orders(WorldCommand[] Applied, WorldCommand[] Pending);
    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new Recipients() }
    };

    private sealed class Recipients : JsonConverter<EntitySet>
    {
        public override EntitySet Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
            var ids = new List<EntityId>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (ids.Count >= 1000000 || reader.TokenType != JsonTokenType.Number || !reader.TryGetUInt32(out uint id) ||
                    id == 0 || ids.Count > 0 && ids[^1].Value >= id) throw new JsonException();
                ids.Add(new(id));
            }
            return new(ids);
        }

        public override void Write(Utf8JsonWriter writer, EntitySet value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var id in value.Ids) writer.WriteNumberValue(id.Value);
            writer.WriteEndArray();
        }
    }
}
