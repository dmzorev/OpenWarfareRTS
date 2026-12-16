using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Samples;

public partial class Sandbox3D
{
    private EntityId _verifiedPlayerUnit;

    private void VerifyAiMatch(FrameExchange.FrameLease frame)
    {
        const int verificationTicks = 650;
        const uint bot = BaseMatchScenario.BotPlayer;
        var session = _session!;
        if (frame.Tick == 0 && _verifiedPlayerUnit == default)
        {
            Check(session.IsPaused && _opponent?.Diagnostics == "start" && session.GetCommandLog().Length == 0,
                "The bot planned while the local session was paused.");
            using var initialRed = session.Frames.AcquireLatest(bot)!;
            var initialTruck = initialRed.Poses.ToArray().Single(p => p.UnitType == FindType("match-truck") && p.Presentation.Owner == bot);
            Check(initialRed.Players.ToArray().Single(p => p.Id == bot).Credits == 0 &&
                initialTruck.Supply.Automatic,
                "The bot must start with an automatic truck and zero credits.");

            var rifleman = frame.Poses.ToArray().Single(p => p.UnitType == FindType("rifleman") && p.Presentation.Owner == 1);
            ChangeSelection([rifleman.Id], SelectionChange.Replace);
            Press(Key.F8);
            Check(_switchSide.Disabled && _player == 1 && _selection.Contains(rifleman.Id),
                "F8 transferred control to the bot or changed the human selection.");
            Press(Key.G, alt: true);
            _verifiedPlayerUnit = rifleman.Id;
            for (int i = 0; i < verificationTicks; i++) session.StepOnce();
            return;
        }
        if (frame.Tick < verificationTicks) return;

        Check(frame.Tick == verificationTicks && frame.Viewer == 1 && session.IsPaused,
            "The local AI session changed the human viewer or advanced past the requested ticks.");
        using var red = session.Frames.AcquireLatest(bot)!;
        Check(red.Tick == frame.Tick, "Verification requires both observations at the same completed tick.");
        var own = red.Poses.ToArray().Where(p => p.Presentation.Owner == bot).ToArray();
        var mine = own.Single(p => p.UnitType == FindType("match-mine"));
        var trucks = own.Where(p => p.UnitType == FindType("match-truck")).ToArray();
        int delivered = mine.Supply.Capacity - mine.Supply.Amount - trucks.Sum(p => p.Supply.Amount);
        long credits = red.Players.ToArray().Single(p => p.Id == bot).Credits;
        int riflemen = own.Count(p => p.UnitType == FindType("match-rifleman"));
        int rocketeers = own.Count(p => p.UnitType == FindType("match-infantry"));
        string state = $"{_opponent!.Diagnostics}. Delivered {delivered}, credits {credits}, troops {riflemen}/{rocketeers}. " +
            string.Join(", ", own.Select(p => $"{_baseCatalog.Units[p.UnitType].Id} {p.Current} {p.Order.Kind}/{p.Order.Phase}"));
        Check(delivered > 0 && trucks.Any(p => p.Supply.Automatic),
            $"The bot did not load and deliver resources. {state}");
        Check(own.Any(p => p.UnitType == FindType("match-barracks") && !p.Construction.Active) &&
            own.Any(p => p.UnitType == FindType("match-workshop") && !p.Construction.Active),
            $"The bot did not finish its barracks and workshop. {state}");
        Check(riflemen > 0 && rocketeers > 0, $"The bot did not release both troop types from its queues. {state}");

        var journal = session.GetCommandLog();
        Check(journal.Single(c => c.Issuer == 1) is { Kind: CommandKind.SetStance } input && input.Entity == _verifiedPlayerUnit &&
            journal.All(c => c.Issuer is 1 or bot) &&
            frame.Poses.ToArray().Any(p => p.Id == _verifiedPlayerUnit && p.Stance == UnitStance.HoldFire),
            "Human input and bot commands did not keep separate issuers.");
        Check(!journal.Any(c => c is { Issuer: bot, Kind: CommandKind.UseAbility, Action: "harvest" }) &&
            journal.Any(c => c is { Issuer: bot, Kind: CommandKind.PlanConstruction, Action: "site-barracks" }) &&
            journal.Any(c => c is { Issuer: bot, Kind: CommandKind.PlaceProduced, Action: "workshop" }) &&
            journal.Any(c => c is { Issuer: bot, Kind: CommandKind.EnqueueTask, Action: "riflemen" }) &&
            journal.Any(c => c is { Issuer: bot, Kind: CommandKind.EnqueueTask, Action: "infantry" }),
            "The bot overrode automatic hauling or failed to issue its construction and troop commands.");

        using var replay = _preparedMatch!.CreateWorld();
        DiagnosticScenario.Run(replay, verificationTicks, journal);
        var frames = new FrameExchange();
        frames.TryPublish(replay);
        using var restored = frames.AcquireLatest(bot)!;
        Check(red.Poses.SequenceEqual(restored.Poses) && red.Players.SequenceEqual(restored.Players) && red.Tasks.SequenceEqual(restored.Tasks),
            "The journal did not reproduce the bot's world projection.");
        GD.Print($"Sandbox3D AI match verified: red delivered {delivered}, built barracks and workshop, and fielded {riflemen} riflemen and {rocketeers} rocketeers at tick {frame.Tick}.");
        GetTree().Quit();
    }

    private void VerifyStoneGatesPass()
    {
        var match = _baseMatch!;
        WorldPosition At(int x, int y)
        {
            var center = match.Grid.Center(match.Grid.Index(new(x, y)));
            return center with { Elevation = match.Grid.SurfaceElevationAt(center) };
        }

        var behind = At(61, 21);
        using (var standard = match.CreateWorld())
        {
            standard.AddInitialUnit(FindType("match-engineer"), At(56, 22), 1);
            var downhill = standard.AddInitialUnit(FindType("match-engineer"), behind, 2);
            standard.SynchronizeVisibility();
            Check(standard.Fog!.At(1, behind) == CellVisibility.Visible && standard.IsVisible(1, downhill),
                "Standard fog should allow looking down over the lip of the canyon.");
        }
        match.DownhillVision = false;
        using var world = match.CreateWorld();
        match.DownhillVision = true;
        var engineer = world.AddInitialUnit(FindType("match-engineer"), At(56, 22), 1);
        var western = world.AddInitialUnit(FindType("match-engineer"), At(17, 34), 1);
        var target = world.AddInitialUnit(FindType("match-engineer"), behind, 2);
        var scout = world.AddInitialUnit(FindType("match-apc"), At(80, 46), 1);
        world.SynchronizeVisibility();
        var fog = world.Fog!;
        Check(fog.At(1, At(56, 23)) == CellVisibility.Visible && fog.At(1, behind) == CellVisibility.Unknown &&
            !world.IsVisible(1, target), "The cliff should screen both the ground and the vehicle behind it.");
        world.Step([new(1, 1, 1, CommandKind.UseAbility, scout, behind, Action: "scout-area")]);
        Check(fog.At(1, behind) == CellVisibility.Visible && world.IsVisible(1, target), "Recon failed across the cliff.");
        while (world.Tick < 70) world.Step();
        Check(fog.At(1, behind) == CellVisibility.Explored && !world.IsVisible(1, target), "Recon did not expire.");

        var poses = new EntityPose[world.Count];
        bool Drive(EntityId unit, WorldPosition goal)
        {
            bool climbed = false;
            world.Step([new(world.Tick + 1, 1, 1, CommandKind.Move, unit, goal)]);
            WorldPosition position = default;
            for (int i = 0; i < 400; i++)
            {
                world.CopyPoses(poses);
                position = Array.Find(poses, p => p.Id == unit).Current;
                if (position.X < 59 * CellSize && position.Y < 18 * CellSize) climbed = true;
                if (position == goal) break;
                world.Step();
            }
            Check(position == goal, $"Engineer stopped at {position} on the way to {goal}.");
            return climbed;
        }
        // Drive back to the canyon floor, cross the shelf and descend to the mine.
        bool climbed = false;
        foreach (var goal in new[] { At(49, 25), At(64, 14), At(88, 8) })
            climbed |= Drive(engineer, goal);
        Check(climbed, "Engineer bypassed the upper pass via the eastern lowland.");
        Drive(western, At(34, 36));
        Drive(western, At(24, 50));
        GD.Print($"OPENRTS_STONE_GATES_PASS:PASS recon, north-east pass and south-west shelf at tick {world.Tick}");
    }

    private void VerifyBoundaryHint()
    {
        var material = _boundaryMaterial ?? throw new InvalidOperationException("No Stone Gates boundary material.");
        Vector4 Hint() => material.GetShaderParameter("boundary_hint").AsVector4();
        var focus = _cameraFocus;
        CenterBaseCamera(new(94, 54));
        var pixel = ViewRect.GetCenter();
        UpdateBoundaryHint(pixel, true, 1);
        var idle = Hint();
        _groundAction = UnitActionKind.Move;
        UpdateBoundaryHint(pixel, true, .016f);
        var rising = Hint();
        UpdateBoundaryHint(pixel, true, 1);
        var order = Hint();
        Check(idle.W > 0 && idle.W < rising.W && rising.W < order.W && idle.Z < order.Z,
            "The boundary hint must ease into the stronger order highlight.");
        var rim = _camera.UnprojectPosition(new(96, 0, 52));
        var outward = (_camera.UnprojectPosition(new(96, 0, 50)) - rim).Orthogonal().Normalized();
        if (outward.Dot(pixel - rim) > 0) outward = -outward;
        UpdateBoundaryHint(rim + outward * 40, true, 1);
        var outside = Hint();
        UpdateBoundaryHint(rim + outward * 180, true, 1);
        var far = Hint();
        Check(new Vector2(order.X, order.Y).IsEqualApprox(pixel / ViewRect.Size) &&
            (new Vector2(outside.X, outside.Y) * ViewRect.Size).DistanceTo(rim) < 1 &&
            (new Vector2(far.X, far.Y) * ViewRect.Size).DistanceTo(rim) < 1 &&
            order.Z < outside.Z && outside.Z < far.Z && order.W == far.W,
            "Moving beyond the map must widen the hint while keeping it on the nearest edge.");
        var corner = _camera.UnprojectPosition(new(96, 0, 56));
        UpdateBoundaryHint(corner + (corner - pixel).Normalized() * 90, true, 1);
        Check((new Vector2(Hint().X, Hint().Y) * ViewRect.Size).DistanceTo(corner) < 1,
            "The nearest corner did not retain both highlighted sides.");
        _groundAction = null;

        BeginPlacement(_baseCatalog.Units[FindType("match-engineer")].Products.Single(p => p.Id == "site-barracks"), null);
        UpdateSitePreview(pixel);
        UpdateBoundaryHint(pixel, true, 1);
        Check(_sitePreview.Visible && Hint().Z > order.Z && Hint().W > order.W,
            "Building placement must extend the highlighted perimeter.");
        _placementDrag = (_previewStamp!.Value.Position, pixel, _placementTurns);
        var pointer = pixel + new Vector2(150, 0);
        UpdatePlacementDrag(pointer);
        UpdateSitePreview(pointer);
        UpdateBoundaryHint(pointer, true, 1);
        var anchor = _camera.UnprojectPosition(Display(_previewStamp!.Value.Position)) / ViewRect.Size;
        Check(new Vector2(Hint().X, Hint().Y).IsEqualApprox(anchor), "Rotating moved the hint off the foundation.");
        CancelPlacement();
        UpdateBoundaryHint(pixel, false, .016f);
        Check(Hint().W is > 0 and < 1, "The boundary hint disappeared abruptly.");
        UpdateBoundaryHint(pixel, false, 1);
        Check(Hint().W == 0, "The boundary hint remained over the HUD.");
        _cameraFocus = focus;
        PositionCamera();

        GD.Print("Sandbox3D boundary verified: cursor, closest edge, corner, widening, order, placement, rotation and fade.");
    }

    private const int StoneTicks = 1100;
    private WorldCommand _stoneExpansion;
    private int _stoneSteps;

    private void VerifyStoneGates()
    {
        const uint bot = BaseMatchScenario.BotPlayer;
        const int ticks = StoneTicks;
        VerifyBoundaryHint();
        VerifyStoneGatesPass();
        // The resource tests deliberately issue orders to distant targets on the first tick.
        _baseMatch!.Visibility = FogMode.Visible;
        using var world = _baseMatch.CreateWorld();
        var start = new EntityPose[world.Count];
        world.CopyPoses(start);
        var mines = start.Where(p => p.UnitType == FindType("match-mine")).ToArray();
        var oil = start.Where(p => p.UnitType == FindType("match-oil-derrick")).ToArray();
        Check(mines.Length == 4 && oil.Length == 4 && mines.Concat(oil).All(p => p.Presentation.Owner == 0),
            "Stone Gates needs four neutral mines and four neutral derricks.");
        EntityPose Unit(uint player, string type) => start.Single(p =>
            p.UnitType == FindType(type) && p.Presentation.Owner == player);
        uint Basin(EntityPose site) => site.Current.X < world.Width / 2 ? bot : 1;

        // Work each row of sites from both bases, with all footprints in place.
        foreach (bool north in new[] { true, false })
        {
            using var match = _baseMatch.CreateWorld();
            var orders = new List<WorldCommand>();
            foreach (uint player in new[] { 1u, bot })
            {
                bool InCorner(EntityPose site) => Basin(site) == player && (site.Current.Y < world.Depth / 2) == north;
                orders.Add(new(1, player, 1, CommandKind.UseAbility, Unit(player, "match-engineer").Id,
                    TargetEntity: oil.Single(InCorner).Id, Action: "capture"));
                orders.Add(new(1, player, 2, CommandKind.UseAbility, Unit(player, "match-truck").Id,
                    TargetEntity: mines.Single(InCorner).Id, Action: "harvest"));
            }
            match.Step(orders.ToArray());
            while (match.Tick < ticks) match.Step();
            var result = new EntityPose[match.Count];
            match.CopyPoses(result);
            foreach (var order in orders)
            {
                var target = result.Single(p => p.Id == order.TargetEntity);
                if (order.Action == "capture")
                    Check(target.Presentation.Owner == order.Issuer, $"Could not capture oil site at {target.Current}.");
                else
                {
                    var truck = result.Single(p => p.Id == order.Entity);
                    Check(target.Supply.Capacity - target.Supply.Amount > truck.Supply.Amount,
                        $"No delivery from the mine at {target.Current}.");
                }
            }
        }

        // While the bot opens in the west, build a second supply centre at the eastern expansion.
        var site = _baseMatch.Base(1) with { Y = _baseMatch.Base(bot).Y };
        _stoneExpansion = new WorldCommand(1, 1, 1, CommandKind.PlanConstruction, Unit(1, "match-engineer").Id, site, Action: "site-depot");
    }

    private void VerifyStoneSession(FrameExchange.FrameLease frame, PreparedMatch prepared)
    {
        const uint bot = BaseMatchScenario.BotPlayer;
        var session = _session!;
        if (frame.Tick < _stoneSteps) return;
        Check(session.IsPaused && frame.Tick == _stoneSteps, "Stone Gates advanced beyond the requested tick.");
        if (_stoneSteps == 0)
        {
            var seats = prepared.Recipe.Seats;
            Check(_switchSide.Disabled && session.GetCommandLog().Length == 0 && seats[0].StartId == "east" &&
                seats[1] is { StartId: "west", Bot: { ProfileId: "ridge-skirmish", Start.Rally: { X: 16896, Y: 17920 } } } &&
                seats[1].Bot!.Start.Objective == _baseMatch!.Base(1), "Incorrect bot assignment, rally or initial orders.");
            session.Submit(_stoneExpansion);
        }
        if (_stoneSteps < StoneTicks)
        {
            // The session limits the backlog of paused steps.
            for (int i = 0; i < StoneTicks / 2; i++) session.StepOnce();
            _stoneSteps += StoneTicks / 2;
            return;
        }

        var log = session.GetCommandLog();
        Check(log.Any(c => c.Issuer == bot), "No orders from the western bot.");
        using var replay = prepared.CreateWorld();
        DiagnosticScenario.Run(replay, StoneTicks, log);
        var poses = new EntityPose[replay.Count];
        replay.CopyPoses(poses);
        Check(frame.Poses.SequenceEqual(poses), "Stone Gates command playback differs from the live session.");
        uint Basin(EntityPose site) => site.Current.X < replay.Width / 2 ? bot : 1;
        int Completed(uint player, string type) => poses.Count(p => p.Presentation.Owner == player &&
            p.UnitType == FindType(type) && !p.Construction.Active);
        Check(Completed(1, "match-depot") == 2, "The eastern expansion did not accept a second supply centre.");
        Check(Completed(bot, "match-barracks") == 1 && Completed(bot, "match-workshop") == 1 &&
            Completed(bot, "match-oil-derrick") == 1, "The bot failed to develop its base.");
        int capacity = poses.First(p => p.UnitType == FindType("match-truck")).Supply.Capacity;
        var worked = poses.Where(p => p.UnitType == FindType("match-mine") &&
            p.Supply.Amount < p.Supply.Capacity - capacity).ToArray();
        Check(worked.Any(p => Basin(p) == bot) && worked.Any(p => Basin(p) == 1),
            "Trucks must haul more than one load in each basin.");
        GD.Print($"OPENRTS_STONE_GATES_AI:PASS tick={StoneTicks} orders={log.Length} replay verified");
        GetTree().Quit();
    }
}
