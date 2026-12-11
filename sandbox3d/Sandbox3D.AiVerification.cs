using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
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
                !initialTruck.Supply.Automatic,
                "The bot must start without credits or an automatic truck.");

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
        Check(delivered > 0 && trucks.Any(p => p.Supply.Automatic && p.Supply.Mine == mine.Id),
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
        Check(journal.Any(c => c is { Issuer: bot, Kind: CommandKind.UseAbility, Action: "harvest" } && c.TargetEntity == mine.Id) &&
            journal.Any(c => c is { Issuer: bot, Kind: CommandKind.PlanConstruction, Action: "site-barracks" }) &&
            journal.Any(c => c is { Issuer: bot, Kind: CommandKind.PlaceProduced, Action: "workshop" }) &&
            journal.Any(c => c is { Issuer: bot, Kind: CommandKind.EnqueueTask, Action: "riflemen" }) &&
            journal.Any(c => c is { Issuer: bot, Kind: CommandKind.EnqueueTask, Action: "infantry" }),
            "The bot's logistics, construction and troop commands were not journaled under its own issuer.");

        using var replay = _baseMatch!.CreateWorld();
        DiagnosticScenario.Run(replay, verificationTicks, journal);
        var frames = new FrameExchange();
        frames.TryPublish(replay);
        using var restored = frames.AcquireLatest(bot)!;
        Check(red.Poses.SequenceEqual(restored.Poses) && red.Players.SequenceEqual(restored.Players) && red.Tasks.SequenceEqual(restored.Tasks),
            "The journal did not reproduce the bot's world projection.");
        GD.Print($"Sandbox3D AI match verified: red delivered {delivered}, built barracks and workshop, and fielded {riflemen} riflemen and {rocketeers} rocketeers at tick {frame.Tick}.");
        GetTree().Quit();
    }
}
