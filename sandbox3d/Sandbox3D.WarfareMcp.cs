using System.Diagnostics;
using System.IO;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Automation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private sealed record WarfareMove(long Sequence, EntityId Unit, long SubmittedAfterTick, WorldPosition Destination);

    private WarfareMcpHost? _warfareMcp;
    private WarfareMove? _warfareMove;
    private bool _warfareEmbedded;
    private long _warfarePresentedTick = -1;
    private string? _warfareCaptureDirectory;

    private WarfareMcpRegistry RegisterWarfareTools()
    {
        const string noArguments = """{"type":"object","additionalProperties":false}""";
        var registry = new WarfareMcpRegistry();
        registry.RegisterTool("match_status", "Get the loaded map, local player, last presented tick and window focus.",
            noArguments, _ => new(new
            {
                map = _preparedMatch!.Recipe.MapId, player = _player, tick = _warfarePresentedTick,
                display = DisplayServer.GetName(), window_focused = _warfareEmbedded ? (bool?)null : GetWindow().HasFocus()
            }), readOnly: true);
        registry.RegisterTool("list_units", "List up to 64 local units. Filter by catalog ID, for example match-engineer.",
            """{"type":"object","properties":{"type":{"type":"string"}},"additionalProperties":false}""",
            args => new(WarfareUnits(args.TryGetProperty("type", out var type) ? type.GetString() : null)), readOnly: true);
        registry.RegisterTool("select_unit", "Select one local unit by entity ID and focus the in-game camera on it.",
            """{"type":"object","properties":{"id":{"type":"integer"}},"required":["id"],"additionalProperties":false}""",
            args => new(WarfareSelect(new(args.GetProperty("id").GetUInt32()))));
        registry.RegisterTool("move_selected", "Queue a move for the selected unit to a zero-based map cell. Returns a sequence.",
            """
            {"type":"object","properties":{"cell_x":{"type":"integer"},"cell_y":{"type":"integer"}},
             "required":["cell_x","cell_y"],"additionalProperties":false}
            """,
            args => new(WarfareMoveSelected(args.GetProperty("cell_x").GetInt32(), args.GetProperty("cell_y").GetInt32())));
        registry.RegisterTool("wait_for_arrival", "Wait for the move sequence and report whether it came to rest at the destination.",
            """{"type":"object","properties":{"sequence":{"type":"integer"}},"required":["sequence"],"additionalProperties":false}""",
            args => new(WarfareWaitForArrival(args.GetProperty("sequence").GetInt64())), readOnly: true);
        registry.RegisterTool("capture_frame", "Save the current gameplay viewport as a PNG and return its path and tick.",
            noArguments, _ => new(WarfareCapture()));
        return registry;
    }

    private object WarfareUnits(string? type)
    {
        using var frame = WarfareFrame();
        var units = new List<object>();
        foreach (var pose in frame.Poses)
        {
            if (pose.Presentation.Owner != _player) continue;
            var definition = _orderCatalog.Units[pose.UnitType];
            if (type is not null && definition.Id != type) continue;
            if (units.Count == 64) return new { tick = frame.Tick, units, truncated = true };
            units.Add(new { id = pose.Id.Value, type = definition.Id, position = WarfarePosition(pose.Current) });
        }
        return new { tick = frame.Tick, units, truncated = false };
    }

    private object WarfareSelect(EntityId id)
    {
        if (MenuOpen || !OwnsActor(id)) throw new InvalidOperationException("The unit must belong to the current player in an active match.");
        ChangeSelection([id], SelectionChange.Replace);
        CenterOnSelection();
        return new { selected = id.Value };
    }

    private object WarfareMoveSelected(int cellX, int cellY)
    {
        if (MenuOpen || _selection.Count != 1) throw new InvalidOperationException("Select one unit in an active match first.");
        var id = _selection.Ids[0];
        using var frame = WarfareFrame();
        var pose = WarfarePose(frame, id);
        var grid = OrderGrid!;
        var destination = grid.Center(grid.Index(new(cellX, cellY)));
        destination = destination with { Elevation = grid.SurfaceElevationAt(destination) };
        if (!Orders.CanTarget(new(UnitActionKind.Move, destination)))
            throw new InvalidOperationException("The selected unit cannot move to this target.");
        var action = new UnitAction(UnitActionKind.Move, new([id]), destination);
        long sequence = _session!.SubmitForPlayer(_player, SimulationSession.ToCommand(action));
        _warfareMove = new(sequence, id, frame.Tick, destination);
        _overlay.Orders.Reveal();
        return new { sequence, id = id.Value, submitted_after_tick = frame.Tick, origin = WarfarePosition(pose.Current), destination = WarfarePosition(destination) };
    }

    private async Task<object> WarfareWaitForArrival(long sequence)
    {
        if (_warfareMove is not { } move || move.Sequence != sequence)
            throw new ArgumentException("Use the sequence returned by the latest move_selected call.");
        long started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(15))
        {
            using (var frame = WarfareFrame())
            {
                var pose = WarfarePose(frame, move.Unit);
                long x = (long)pose.Current.X - move.Destination.X, y = (long)pose.Current.Y - move.Destination.Y;
                long tolerance = CellSize / 4;
                bool arrived = frame.Tick > move.SubmittedAfterTick && pose.Order.Phase == OrderPhase.Idle &&
                    pose.Current == pose.Previous && x * x + y * y <= tolerance * tolerance;
                if (arrived || frame.Tick - move.SubmittedAfterTick >= 300 || _session!.Completion.IsCompleted)
                    return new { arrived, tick = frame.Tick, id = move.Unit.Value, position = WarfarePosition(pose.Current), phase = pose.Order.Phase.ToString() };
            }
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        throw new TimeoutException("The arrival check exceeded 15 seconds.");
    }

    private async Task<object> WarfareCapture()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Frame capture requires a graphics renderer.");
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetViewport().GetTexture().GetImage();
        if (image is null || image.IsEmpty()) throw new InvalidOperationException("The viewport has no rendered frame.");
        _warfareCaptureDirectory ??= System.IO.Path.Combine(ProjectSettings.GlobalizePath("res://artifacts/warfare-mcp"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_warfareCaptureDirectory);
        var path = System.IO.Path.Combine(_warfareCaptureDirectory, $"frame-{_warfarePresentedTick}-{Guid.NewGuid():N}.png");
        if (image.SavePng(path) != Error.Ok) throw new IOException("Could not save the rendered frame.");
        return new { path, tick = _warfarePresentedTick, width = image.GetWidth(), height = image.GetHeight() };
    }

    private FrameExchange.FrameLease WarfareFrame() =>
        _session!.Frames.AcquireLatest(ObservationViewer) ?? throw new InvalidOperationException("The match is still starting.");

    private EntityPose WarfarePose(FrameExchange.FrameLease frame, EntityId id)
    {
        foreach (var pose in frame.Poses)
            if (pose.Id == id && pose.Presentation.Owner == _player) return pose;
        throw new InvalidOperationException("The unit is no longer available to the current player.");
    }

    private static object WarfarePosition(WorldPosition point) => new { x = point.X, y = point.Y, elevation = point.Elevation };
}
