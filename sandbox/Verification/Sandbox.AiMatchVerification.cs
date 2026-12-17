using Godot;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private int _aiMatchStage;

    private void SelectAiVerificationMatch()
    {
        var setup = _matchSetup!;
        var fog = (OptionButton)setup.FindChild("Fog", owned: false); fog.Select(2); fog.EmitSignal(OptionButton.SignalName.ItemSelected, 2);
        var option = (CheckButton)setup.FindChild("AiOpponent", owned: false);
        if (_aiProfileId == SkirmishAiScenario.MechanizedProfileId)
        {
            var maps = (OptionButton)setup.FindChild("Maps", owned: false);
            maps.Select(1);
            maps.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
        }
        var modes = (OptionButton)setup.FindChild("Modes", owned: false);
        modes.Select(1);
        modes.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
        var hint = (Label)setup.FindChild("AiHint", owned: false);
        CheckSkirmish(option.Disabled && hint.Visible && hint.Text.Contains("construction-engineer"),
            "Missing engineer was not explained for the incompatible set.");
        modes.Select(0);
        modes.EmitSignal(OptionButton.SignalName.ItemSelected, 0);
        CheckSkirmish(!option.Disabled && !hint.Visible, "AI was not offered for the compatible set.");
        CheckSkirmish(setup.Options.TickRate == _manifest.Settings.Simulation.TickRate, "Local menu ignored the configured tick rate.");
        option.ButtonPressed = true;
        if (_aiProfileId is null && _setupMaps.ContainsKey("open-sea"))
        {
            var maps = (OptionButton)setup.FindChild("Maps", owned: false);
            int land = maps.Selected;
            int sea = Array.IndexOf(_setupMaps.Keys.ToArray(), "open-sea");
            maps.Select(sea);
            maps.EmitSignal(OptionButton.SignalName.ItemSelected, sea);
            CheckSkirmish(!option.Disabled && PrepareLocal(setup.Options).Recipe.Seats[1].Bot is
                { ProfileId: "naval-skirmish", Start.NavalRoute: not null }, "Switching maps lost the naval profile.");
            maps.Select(land);
            maps.EmitSignal(OptionButton.SignalName.ItemSelected, land);
        }
        // Exchange physical starts while keeping the human as player 1.
        var starts = (GridContainer)setup.FindChild("Players", owned: false);
        var blue = (OptionButton)starts.FindChild("Start1", owned: false);
        blue.Select(1);
        blue.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
        ((Button)setup.FindChild("Launch", owned: false)).EmitSignal(Button.SignalName.Pressed);
    }

    private void VerifyAiMatch(FrameExchange.FrameLease frame)
    {
        var session = _session!;
        bool mechanized = _aiProfileId == SkirmishAiScenario.MechanizedProfileId;
        int verificationTicks = mechanized ? 1000 : 550;
        if (_aiMatchStage == 0)
        {
            CheckSkirmish(session.IsPaused && frame.Tick == 0 && session.GetCommandLog().Length == 0 &&
                _opponent?.Diagnostics == "start", "AI planned while the match was paused at tick zero.");
            var seat = _localMatch!.Recipe.Seats[1];
            CheckSkirmish(seat.Bot?.ProfileId == _botInputs!.ProfileFor(seat.Faction?.Id), "The selected AI profile was not loaded.");
            CheckSkirmish(_localMatch!.Recipe.TickRate == _manifest.Settings.Simulation.TickRate &&
                _localMatch.Recipe.StartSetId == _configuredOptions!.Mode, "Menu choices were lost in the recipe.");
            var yards = frame.Poses.ToArray().Where(p => _catalog!.Units[p.UnitType].Id == "supply-center").ToArray();
            var own = yards.Single(p => p.Presentation.Owner == 1);
            var enemy = yards.Single(p => p.Presentation.Owner == 2);
            _selection.Change([enemy.Id], SelectionChange.Replace);
            RefreshSelection();
            CheckSkirmish(Controlled().Length == 0 && !CanIssue(UnitActionKind.Stop) && ActiveRecipients().Length == 0,
                "Inspecting the AI base allowed player commands.");
            var ownEngineer = frame.Poses.ToArray().Single(p => p.Presentation.Owner == 1 && _catalog!.Units[p.UnitType].ConstructionRange > 0);
            var enemyEngineer = frame.Poses.ToArray().Single(p => p.Presentation.Owner == 2 && _catalog!.Units[p.UnitType].ConstructionRange > 0);
            _selection.Change([ownEngineer.Id], SelectionChange.Replace);
            RefreshSelection();
            ActivateCustom("site-power", false, false);
            CheckSkirmish(_sitePlacement.HasValue, "The human could not arm power plant placement.");
            int buildingType = _sitePlacement!.Value.Type;
            var near = own.Current with { X = own.Current.X - 8192 };
            var site = new CompactBuildingSiteSearch().Candidates(_displayBaseGrid!, near, _catalog!.Units[buildingType])
                .First(candidate => candidate.QuarterTurns == 0 && CanPlanSite(buildingType, candidate.Position)).Position;
            HandleConstructionClick(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true }, site, null);
            session.Submit(CommandKind.PlanConstruction, site, recipients: new([enemyEngineer.Id]), action: "site-power");
            _aiMatchStage = 1;
            session.StepOnce();
            return;
        }

        if (_aiMatchStage == 1)
        {
            if (frame.Tick < 1) return;
            var first = session.GetCommandLog();
            int humanSites = frame.ConstructionProjects.ToArray().Count(project => project.Owner == 1) +
                frame.Poses.ToArray().Count(pose => pose.Presentation.Owner == 1 && pose.Construction.Active);
            CheckSkirmish(frame.Tick == 1 && session.IsPaused && humanSites == 1,
                "The human did not place exactly one project on the single step.");
            CheckSkirmish(first.All(c => c.Tick == 1) && first.Count(c => c.Issuer == 1) == 2,
                "Both human commands must be journaled on the single step.");
            _aiMatchStage = 2;
            for (int i = 1; i < verificationTicks; i++) session.StepOnce();
            return;
        }

        if (frame.Tick < verificationTicks) return;
        CheckSkirmish(frame.Tick == verificationTicks && session.IsPaused, "AI advanced past the requested paused steps.");
        var botStart = _localMatch!.Recipe.Seats[1].Bot!.Start.Center;
        var bot = frame.Poses.ToArray().Where(p => p.Presentation.Owner == 2).ToArray();
        CheckSkirmish(bot.Any(p => Math.Abs(p.Current.X - botStart.X) <= 16384 && Math.Abs(p.Current.Y - botStart.Y) <= 16384 &&
            _catalog!.Units[p.UnitType].Id == _game.Lobby.Product(_localMatch.Recipe.Seats[1].Faction?.Id, "barracks") && !p.Construction.Active),
            $"The bot did not finish its barracks near {botStart}. {_opponent?.Diagnostics}. " +
            string.Join(", ", bot.Select(p => $"{_catalog!.Units[p.UnitType].Id}@({p.Current.X},{p.Current.Y}) {p.Order.Kind}/{p.Order.Phase}")));
        if (mechanized)
            CheckSkirmish(bot.Any(p => _catalog!.Units[p.UnitType].Id == "apc-mg"),
                $"The mechanized profile did not produce an APC for its initial section. {_opponent?.Diagnostics}");
        var log = session.GetCommandLog();
        CheckSkirmish(log.Any(c => c.Issuer == 2 && c.Kind == CommandKind.PlanConstruction),
            "The bot's construction command was not journaled with its own issuer.");
        using var replay = _localMatch.CreateWorld(_workers);
        DiagnosticScenario.Run(replay, verificationTicks, log);
        var frames = new FrameExchange();
        frames.TryPublish(replay);
        using var verified = frames.AcquireLatest(frame.Viewer)!;
        CheckSkirmish(frame.Poses.SequenceEqual(verified.Poses) && frame.Players.SequenceEqual(verified.Players) &&
            frame.Tasks.SequenceEqual(verified.Tasks), "The interactive command journal did not reproduce the same world projection.");
        GD.Print("OPENRTS_AI_MATCH:PASS setup, command ownership, pause and journal replay");
        _verificationDone = true;
        GetTree().Quit();
    }
}
