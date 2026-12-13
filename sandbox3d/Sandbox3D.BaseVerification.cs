using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private enum BaseStage
    {
        Harvest, AutoHaul, PauseHaul, ResumeHaul, ManualMove, StartHaul, Deliver, Place, Blueprint, ResumeBlueprint, CancelBlueprint, Construct, Train, CancelTask, Requeue, Deploy,
        FundWorkshop, PrepareWorkshop, PlaceWorkshop, ReleaseTruck, FundUpgrade, StartUpgrade, CancelUpgrade, RestartUpgrade,
        CompleteUpgrade, ReleaseSniper, Orders, Patrol, Stop,
        MixedStance, DefendActor, DefendPoint, Repair, RepeatRepair, ContextRepair, ToggleAutoRepair,
        RidgeApproach, RidgeReveal, AttackRevealed, BuildHeadquarters, BuildPowerPlant, VerifySatellite,
        FireSupport, VerifyBarrage, TrainVehicles, ScoutArea, VerifyScoutCooldown, Follow, AttackMove, ForceFire, Hold
    }
    private BaseStage _baseStage;
    private long _baseCheckTick = -1;
    private long _baseNextTick;
    private long _baseStageTick;
    private bool _cargoSeen, _foundationSeen, _queueSeen;
    private long _beforeHaul;
    private bool _cancelledBlueprint;
    private long _upgradeSpendBefore, _pausedTask;
    private int _pausedWork;
    private bool _sniperQueued;

    private void VerifyBaseMatch(FrameExchange.FrameLease frame)
    {
        if (frame.Tick < _baseNextTick) return;
        _baseCheckTick = frame.Tick;
        var truck = Find("match-truck", _player);
        var engineer = Find("match-engineer", _player);
        var mine = Find("match-mine", _player);
        var barracks = Find("match-barracks", _player);
        var depotPose = Find("match-depot", _player);
        var workshop = Find("match-workshop", _player);
        int infantryType = FindType("match-infantry");
        int buildCost = _baseCatalog.Units[FindType("match-barracks")].Build!.Cost;
        int squadCost = BaseMatchScenario.SquadSize * _baseCatalog.Units[infantryType].Build!.Cost;
        int workshopCost = _baseCatalog.Units[FindType("match-workshop")].Build!.Cost;
        const string training = "marksman-training";
        int trainingCost = _baseCatalog.Units[FindType("match-barracks")].Upgrades.Single(upgrade => upgrade.Id == training).Cost;
        int sniperType = FindType("match-sniper");
        int sniperCost = _baseCatalog.Units[sniperType].Build!.Cost;
        var credits = Credits(_player);
        long spent = mine.Supply.Capacity - mine.Supply.Amount - credits;
        foreach (var pose in frame.Poses)
            if (pose.Presentation.Owner == _player && pose.UnitType == truck.UnitType) spent -= pose.Supply.Amount;
        uint other = _player == 1 ? 2u : 1u;
        var site = _baseMatch!.Point(_player, 15.5f, 13);
        var rally = _baseMatch.Point(_player, 18.5f, 13);
        var sniperRally = _baseMatch.Point(_player, 16.5f, 18);
        var lookout = _baseMatch.Point(1, 22.5f, 9.5f);
        var approach = _baseMatch.Point(1, 37.5f, 9.5f);
        var tankGoal = _baseMatch.Point(1, 21, 17);
        var crest = _baseMatch.Point(1, 30.5f, 9.5f);
        Check(frame.Viewer == _player, "The HUD rendered a frame for the previous side.");
        if (frame.Tick - _baseStageTick >= 300)
        {
            var infantry = frame.Poses.ToArray().Where(p => p.UnitType == infantryType && p.Presentation.Owner == _player)
                .Select(p => $"{p.Current} ({p.Order.Phase} toward {p.Order.Destination})");
            var releasedSniper = Find("match-sniper", _player);
            throw new InvalidOperationException($"Player {_player} stalled at {_baseStage}, tick {frame.Tick}, credits {credits}, " +
                $"cargo {truck.Supply.Amount}, builder {engineer.Current} {engineer.Order}, rally {barracks.Rally} expected {rally}, " +
                $"infantry [{string.Join(", ", infantry)}], sniper {releasedSniper.Id} at {releasedSniper.Current}, " +
                $"tasks [{string.Join(", ", _selectedTasks)}], HUD {_baseNotice}.");
        }
        switch (_baseStage)
        {
            case BaseStage.Harvest:
                Check(truck.Supply.Automatic && (_player == 1 ? credits == 0 : credits > 0),
                    "The first player must start at zero and the other side must haul independently before F8.");
                Check(Find("match-truck", other).Id == default &&
                    !FiringEffectsView.Visible(frame, _baseMatch.Base(other)), "The other base appeared through fog.");
                if (_player == 1) VerifySameTickSwitch();
                Select(mine);
                Check(_productButtons.Count == 0 && _actionButtons.Count == 0, "Selecting the mine offered a truck or builder action.");
                // An active hauler can be behind the mine when switching sides.
                if (_player == 2)
                {
                    _camera.RotationDegrees = _camera.RotationDegrees with { X = -80 };
                    Focus(truck.Current);
                }
                Select(truck);
                _beforeHaul = credits;
                Advance(BaseStage.AutoHaul);
                break;
            case BaseStage.AutoHaul:
                Check(truck.Supply.Automatic && truck.Supply.Mine == default && truck.Supply.Depot == default &&
                    ActionButton("harvest").TooltipText.Contains(" · авто", StringComparison.Ordinal),
                    "Automatic hauling should not pin a station or require a command.");
                Check(_actors[truck.Id].CarryingSupply == (truck.Supply.Amount > 0),
                    "The cargo model does not match the live supply amount.");
                if (truck.Supply.Station != default)
                {
                    Check(truck.Guide?.Target == truck.Supply.Station, "Automatic route line missed its station.");
                    Check(_hud.Selection.Text.Contains(SupplyStatus.Describe(this, truck), StringComparison.Ordinal),
                        "The selected truck card does not reflect its supply leg.");
                }
                _cargoSeen |= truck.Supply.Amount > 0;
                if (!_cargoSeen || credits <= _beforeHaul || truck.Supply.Station != mine.Id) break;
                Check(spent == 0 && !_session!.GetCommandLog().Any(c => c.Issuer == _player && c.Action == "harvest"),
                    "The autonomous delivery required input or lost resources.");
                Click(MouseButton.Right, ActionButton("harvest").GetGlobalRect().GetCenter());
                Advance(BaseStage.PauseHaul);
                break;
            case BaseStage.PauseHaul:
                Check(!truck.Supply.Automatic && truck.Supply.Station == default && truck.Guide is null &&
                    truck.Order.Phase == OrderPhase.Idle && truck.Current == truck.Previous,
                    "Turning off harvesting did not release the dock and stop the truck.");
                Click(MouseButton.Right, ActionButton("harvest").GetGlobalRect().GetCenter());
                Advance(BaseStage.ResumeHaul);
                break;
            case BaseStage.ResumeHaul:
                Check(truck.Supply.Automatic && truck.Supply.Station == mine.Id && truck.Guide?.Target == mine.Id,
                    "Turning harvesting back on did not resume the route.");
                _cargoSeen = false;
                _beforeHaul = credits;
                var manual = _baseMatch.Point(_player, 17, 7);
                Focus(_baseMatch.Base(_player));
                Click(MouseButton.Right, Pixel(manual));
                Click(MouseButton.Right, Pixel(_baseMatch.Point(_player, 17, 15)), shift: true);
                Advance(BaseStage.ManualMove);
                break;
            case BaseStage.ManualMove:
                Check(truck.Guide is { Kind: UnitActionKind.Move } && truck.Order.QueuedCount == 1 &&
                    truck.Supply.Station == default, $"Movement did not interrupt hauling: {truck.Order}");
                var depotLabel = _camera.UnprojectPosition(_actors[depotPose.Id].LabelCenter);
                UpdateCursorAt(depotLabel);
                Check(_overlay.Cursor == RtsCursor.Harvest, "The depot did not offer the same supply cursor as the mine.");
                Click(MouseButton.Right, depotLabel);
                Advance(BaseStage.StartHaul);
                break;
            case BaseStage.StartHaul:
                Check(truck.Supply.Depot == depotPose.Id && truck.Order.QueuedCount == 0 &&
                    _session!.GetCommandLog()[^1] is { Kind: CommandKind.UseAbility, Action: "harvest" } pin &&
                    pin.Issuer == _player && pin.TargetEntity == depotPose.Id,
                    "Right-clicking the depot did not replace the group route and pin the unloading station.");
                Check(!ActionButton("harvest").Disabled && _productButtons.Count == 0, "The truck HUD did not offer harvest.");
                var mineLabel = _camera.UnprojectPosition(_actors[mine.Id].LabelCenter);
                UpdateCursorAt(mineLabel);
                Check(_overlay.Cursor == RtsCursor.Harvest, "The mine did not offer a harvest cursor.");
                if (_player == 1)
                {
                    ClickButton(ActionButton("harvest"));
                    Check(_armedAbility?.Ability.Id == "harvest", "Harvest did not ask for a target.");
                    Press(Key.Escape);
                    Check(_armedAbility is null && _selection.Contains(truck.Id), "Escape did not cancel just the action.");
                    Press(Key.Q);
                    Check(_armedAbility?.Ability.Id == "harvest", "The configured harvest hotkey did not arm it.");
                    Click(MouseButton.Left, mineLabel);
                    Check(_armedAbility is null, "Harvest targeting stayed active after choosing the mine.");
                }
                else
                {
                    ChangeSelection([truck.Id, engineer.Id], SelectionChange.Replace);
                    UpdateBaseHud(frame);
                    Click(MouseButton.Right, mineLabel);
                }
                Advance(BaseStage.Deliver);
                break;
            case BaseStage.Deliver:
                Check(truck.Supply.Automatic && truck.Supply.Mine == mine.Id, "The mine did not activate hauling in simulation.");
                var haul = _session!.GetCommandLog().Last(c => c.Kind == CommandKind.UseAbility);
                Check(haul.Issuer == _player && haul.Action == "harvest" && haul.TargetEntity == mine.Id && !haul.Queued &&
                    haul.Recipients!.Ids.SequenceEqual(new[] { truck.Id }), "The HUD and context must submit the same harvest contract.");
                _cargoSeen |= truck.Supply.Amount > 0;
                Check(truck.Order is { Kind: UnitActionKind.Ability, QueuedCount: 0 } &&
                    (truck.Supply.Station == default || truck.Guide?.Target == truck.Supply.Station) &&
                    Math.Abs(truck.Order.Destination.X - depotPose.Current.X) < 6 * CellSize,
                    $"A previous waypoint reappeared during the haul: {truck.Order}, {truck.Supply}");
                if (!_cargoSeen || credits <= _beforeHaul || truck.Supply.Station != mine.Id || credits < buildCost + squadCost) break;
                Check(_cargoSeen && mine.Supply.Amount < mine.Supply.Capacity, "Credits did not come from the active player's delivery.");
                SelectBuilder();
                Check(_selection.Count == 1 && _selection.Contains(engineer.Id), "The engineer shortcut did not select the builder.");
                Advance(BaseStage.Place);
                break;
            case BaseStage.Place:
                var buildBarracks = ProductButton("site-barracks");
                if (!ButtonLaidOut(buildBarracks)) break;
                Check(!buildBarracks.Disabled, "The funded engineer HUD did not offer construction.");
                ClickButton(buildBarracks);
                Check(_placement?.Recipe.Id == "site-barracks", $"The build button armed {_placement?.Recipe.Id}.");
                var depot = Pixel(Find("match-depot", _player).Current);
                UpdateCursorAt(depot);
                Check(_overlay.Cursor == RtsCursor.Unavailable, "The occupied footprint did not show a blocked cursor.");
                Click(MouseButton.Left, depot);
                Check(IsPlacing && _baseNotice == "Площадка занята зданием", "An occupied footprint was accepted.");
                if (_player == 1 && !_cancelledBlueprint)
                {
                    var blueprint = _baseMatch.Point(_player, 24, 9.5f);
                    Focus(blueprint);
                    Press(Key.Bracketright);
                    Check(_placementTurns == 1 && SiteAt(Pixel(blueprint)) == blueprint,
                        $"Rotated footprint did not snap to {blueprint}. Turns {_placementTurns}, hit {SiteAt(Pixel(blueprint))}, pixel {Pixel(blueprint)}.");
                    Click(MouseButton.Left, Pixel(blueprint), shift: true);
                    Check(IsPlacing, "Shift did not keep blueprint placement active.");
                    Press(Key.S);
                    Advance(BaseStage.Blueprint);
                    break;
                }
                Motion(ViewRect.GetCenter(), new Vector2(54, 15), MouseButtonMask.Middle, shift: true);
                var cursor = Pixel(site);
                Motion(cursor, Vector2.Zero, 0);
                Check(_sitePreview.Visible && SiteAt(cursor) == site && _overlay.Cursor == RtsCursor.Place,
                    "The rotated camera missed the valid building site cursor.");
                Click(MouseButton.Left, cursor);
                Check(!IsPlacing, "The free site did not submit the construction order.");
                Advance(BaseStage.Construct);
                break;
            case BaseStage.Blueprint:
                Check(_projects.Count == 1 && _projectView.Visible && spent == buildCost &&
                    _projects[0].QuarterTurns == 1, "The paid rotated project was not shown before foundation.");
                var projectPixel = Pixel(_projects[0].Position);
                UpdateCursorAt(projectPixel);
                Check(_overlay.Cursor == RtsCursor.Build, "The stopped engineer could not resume the project.");
                Click(MouseButton.Right, projectPixel);
                Advance(BaseStage.ResumeBlueprint);
                break;
            case BaseStage.ResumeBlueprint:
                Check(_projects.Count == 1 && engineer.Guide?.Target == _projects[0].Id &&
                    _session!.GetCommandLog()[^1].Kind == CommandKind.BuildSite,
                    "The scene did not assign the selected builder to the published project.");
                Click(MouseButton.Left, Pixel(_projects[0].Position));
                UpdateBaseHud(frame);
                Check(_cancelProject.Visible && _selectedProject == _projects[0].Id, "The project could not be selected.");
                Press(Key.Delete);
                Advance(BaseStage.CancelBlueprint);
                break;
            case BaseStage.CancelBlueprint:
                Check(_projects.Count == 0 && !_projectView.Visible && spent == 0, "Cancellation did not remove the project and refund its cost.");
                _cancelledBlueprint = true;
                SelectBuilder();
                Advance(BaseStage.Place);
                break;
            case BaseStage.Construct:
                _foundationSeen |= barracks.Id != default && barracks.Construction.Active;
                if (barracks.Id == default || barracks.Construction.Active) break;
                Check(_foundationSeen && barracks.Current == site && spent == buildCost,
                    "The builder must finish a paid foundation at the chosen position.");
                SelectBarracksRoof();
                UpdateBaseHud(frame);
                Advance(BaseStage.Train);
                break;
            case BaseStage.Train:
                if (credits < squadCost) break;
                if (!ButtonLaidOut(ProductButton("infantry"))) break;
                Check(!ProductButton("infantry").Disabled, "Completed barracks did not offer the squad.");
                Check(_productButtons.Keys.Any(card => card.Recipe.Id == "riflemen"), "Barracks did not offer the second catalog recipe.");
                UpdateCursorAt(Pixel(rally));
                Check(_overlay.Cursor == RtsCursor.Rally, "The barracks did not offer a rally cursor.");
                if (_player == 1) Click(MouseButton.Right, Pixel(rally));
                else
                {
                    ClickButton(_rally);
                    Check(_groundAction == UnitActionKind.Move, "The rally button did not ask for a location.");
                    Click(MouseButton.Left, Pixel(rally));
                }
                Check(_baseNotice == "Точка сбора отряда задана", "The HUD did not submit the rally point.");
                for (int i = 0; i < BaseMatchScenario.SquadSize; i++) ClickButton(ProductButton("infantry"));
                Advance(_player == 1 ? BaseStage.CancelTask : BaseStage.Deploy);
                break;
            case BaseStage.CancelTask:
                Check(_selectedTasks.Length == BaseMatchScenario.SquadSize && _queue.Buttons.Count == 2 &&
                    _queue.Buttons[_selectedTasks[1].Id].Badge.Text == $"×{_selectedTasks.Length - 1}" &&
                    _selectedTasks[0].Progress > 0, $"The queue did not show every order and active progress at {frame.Tick}. " +
                    $"Tasks {string.Join(", ", _selectedTasks.Select(task => $"{task.Id}:{task.Progress}"))}, rows {_queue.Buttons.Count}, " +
                    $"recent commands {string.Join(", ", _session!.GetCommandLog().TakeLast(6).Select(command => command.Kind))}.");
                if (!ButtonLaidOut(_queue.Buttons[_selectedTasks[1].Id].Button)) break;
                ClickButton(_queue.Buttons[_selectedTasks[1].Id].Button);
                Advance(BaseStage.Requeue);
                break;
            case BaseStage.Requeue:
                Check(_selectedTasks.Length == BaseMatchScenario.SquadSize - 1 &&
                    spent == buildCost + squadCost - _baseCatalog.Units[infantryType].Build!.Cost,
                    "Cancelling the last queued order did not preserve the other orders and refund its cost.");
                ClickButton(ProductButton("infantry"));
                Advance(BaseStage.Deploy);
                break;
            case BaseStage.Deploy:
                Check(barracks.HasRally && MovementMath.DistanceSquared(barracks.Rally, rally) <= 1 &&
                    Math.Abs(barracks.Rally.Elevation - rally.Elevation) <= 1,
                    $"The game used rally point {barracks.Rally} instead of {rally}.");
                foreach (var task in frame.Tasks)
                    _queueSeen |= task.Producer == barracks.Id && task.UnitType == infantryType;
                int deployed = 0;
                foreach (var pose in frame.Poses)
                    if (pose.Presentation.Owner == _player && pose.UnitType == infantryType &&
                        MovementMath.DistanceSquared(pose.Current, rally) <= 4L * CellSize * CellSize)
                        deployed++;
                if (deployed < BaseMatchScenario.SquadSize) break;
                Check(_queueSeen && spent == buildCost + squadCost,
                    "The HUD did not deploy the squad from the barracks at the player's rally point.");
                GD.Print($"Sandbox3D local match: player {_player} delivered resource, built barracks, and rallied {deployed} infantry at tick {frame.Tick}.");
                if (_player == 2)
                {
                    QueueMixedRally();
                    Advance(BaseStage.Orders);
                    break;
                }
                ChangeSelection([depotPose.Id], SelectionChange.Replace);
                UpdateBaseHud(frame);
                Advance(BaseStage.FundWorkshop);
                break;
            case BaseStage.FundWorkshop:
                if (credits < workshopCost || !ButtonLaidOut(ProductButton("workshop"))) break;
                ClickButton(ProductButton("workshop"));
                Advance(BaseStage.PrepareWorkshop);
                break;
            case BaseStage.PrepareWorkshop:
                if (_selectedTasks.Length == 0 || !_selectedTasks[0].Ready) break;
                Check(_queue.Buttons.Values.Single().Button.TooltipText.Contains("к размещению", StringComparison.Ordinal) &&
                    workshop.Id == default, "The workshop did not wait for placement after production.");
                ClickButton(ProductButton("workshop"));
                Check(_placement?.Task?.Id == _selectedTasks[0].Id, "The workshop card did not arm its ready task.");
                Press(Key.Bracketright);
                var slope = _baseMatch.Point(_player, 25.5f, 20);
                Focus(slope);
                UpdateCursorAt(Pixel(slope));
                Check(_overlay.Cursor == RtsCursor.Unavailable, "The building preview accepted a slope across its footprint.");
                Click(MouseButton.Left, Pixel(slope));
                Check(IsPlacing, "The invalid slope consumed ready placement.");
                var workshopPoint = _baseMatch.Point(_player, 12.5f, 6);
                Focus(workshopPoint);
                UpdateCursorAt(Pixel(workshopPoint));
                Check(_overlay.Cursor == RtsCursor.Place && SiteAt(Pixel(workshopPoint)) == workshopPoint,
                    "The rotated workshop could not be placed at the selected point.");
                Click(MouseButton.Left, Pixel(workshopPoint));
                Advance(BaseStage.PlaceWorkshop);
                break;
            case BaseStage.PlaceWorkshop:
                Check(workshop.Id != default && workshop.QuarterTurns == 1 &&
                    workshop.Current == _baseMatch.Point(_player, 12.5f, 6) && _selectedTasks.Length == 0,
                    "The ready task did not place the rotated workshop.");
                ChangeSelection([workshop.Id], SelectionChange.Replace);
                UpdateBaseHud(frame);
                Advance(BaseStage.ReleaseTruck);
                break;
            case BaseStage.ReleaseTruck:
                if (_session!.GetCommandLog()[^1].Kind == CommandKind.PlaceProduced)
                {
                    if (!ButtonLaidOut(ProductButton("truck"))) break;
                    Check(credits >= _baseCatalog.Units[truck.UnitType].Build!.Cost && !ProductButton("truck").Disabled,
                        "The workshop did not expose its vehicle recipe.");
                    ClickButton(ProductButton("truck"));
                    break;
                }
                var produced = frame.Poses.ToArray().FirstOrDefault(pose =>
                    pose.UnitType == truck.UnitType && pose.Presentation.Owner == _player && pose.Id != truck.Id);
                if (produced.Id == default) break;
                Check(produced.Current.X < workshop.Current.X && produced.Supply.Automatic,
                    "The new truck did not use the rotated workshop exit or start with automatic harvesting.");
                ChangeSelection([barracks.Id], SelectionChange.Replace);
                UpdateBaseHud(frame);
                Advance(BaseStage.FundUpgrade);
                break;
            case BaseStage.FundUpgrade:
                var trainingTile = TrainingTile();
                int rifleCost = _baseCatalog.Units[FindType("match-rifleman")].Build!.Cost;
                if (credits < trainingCost + sniperCost + rifleCost || !ButtonLaidOut(trainingTile.Start)) break;
                Check(!trainingTile.Start.Disabled && !trainingTile.Cancel.Visible && ProductButton("snipers").Disabled &&
                    ProductButton("snipers").TooltipText.Contains("Подготовка снайперов", StringComparison.Ordinal),
                    "The catalog did not present the available upgrade and its locked recipe.");
                ClickButton(ProductButton("snipers"));
                ClickButton(ProductButton("riflemen"));
                Advance(BaseStage.StartUpgrade);
                break;
            case BaseStage.StartUpgrade:
                Check(_selectedTasks.Length == 1 && _selectedTasks[0].UnitType == FindType("match-rifleman") &&
                    _selectedTasks[0].Progress > 0, "A locked recipe entered the queue or the existing recipe did not make progress.");
                _upgradeSpendBefore = spent;
                _pausedTask = _selectedTasks[0].Id;
                _pausedWork = _selectedTasks[0].Progress;
                ClickButton(TrainingTile().Start);
                Advance(BaseStage.CancelUpgrade);
                break;
            case BaseStage.CancelUpgrade:
                var running = TrainingTile();
                Check(barracks.Upgrade is { Project: training, Payer: 1, Work: > 0 } &&
                    spent == _upgradeSpendBefore + trainingCost && ProductButton("snipers").Disabled &&
                    running.Start.Disabled && running.Progress.Visible && running.Cancel.Visible &&
                    Math.Abs(running.Progress.Value - UpgradeCard.Progress(barracks.Upgrade)) < 0.01,
                    "The paid upgrade, progress and cancellation did not appear in the HUD.");
                Check(_selectedTasks.Single().Progress == _pausedWork &&
                    _queue.Buttons[_pausedTask].Button.TooltipText.Contains("пауза", StringComparison.Ordinal),
                    "Production did not pause while the barracks were upgrading.");
                if (!ButtonLaidOut(running.Cancel)) break;
                ClickButton(running.Cancel);
                Advance(BaseStage.RestartUpgrade);
                break;
            case BaseStage.RestartUpgrade:
                var cancelled = TrainingTile();
                Check(barracks.Upgrade == default && spent == _upgradeSpendBefore &&
                    !cancelled.Start.Disabled && !cancelled.Cancel.Visible && !cancelled.Progress.Visible &&
                    ProductButton("snipers").Disabled && _selectedTasks.Single().Progress > _pausedWork,
                    "Cancelling did not refund the upgrade and resume production with the new recipe still locked.");
                Check(_session!.GetCommandLog()[^1] is { Kind: CommandKind.CancelUpgrade, Owner: 1 } cancel &&
                    cancel.TargetEntity == barracks.Id, "The cancel button did not send the upgrade payer and target.");
                ClickButton(cancelled.Start);
                Advance(BaseStage.CompleteUpgrade);
                break;
            case BaseStage.CompleteUpgrade:
                if (barracks.Upgrade.Completed != training) break;
                var completed = TrainingTile();
                Check(completed.Start.Disabled && completed.Start.Text.EndsWith("готово", StringComparison.Ordinal) &&
                    !completed.Cancel.Visible && !completed.Progress.Visible &&
                    !ProductButton("snipers").Disabled && spent == _upgradeSpendBefore + trainingCost,
                    "Completing the upgrade did not unlock the recipe or clear the progress controls.");
                Focus(sniperRally);
                Click(MouseButton.Right, Pixel(sniperRally));
                ClickButton(ProductButton("snipers"));
                Advance(BaseStage.ReleaseSniper);
                break;
            case BaseStage.ReleaseSniper:
                _sniperQueued |= _selectedTasks.Any(task => task.UnitType == sniperType);
                var sniper = Find("match-sniper", _player);
                if (sniper.Id == default) break;
                Check(_sniperQueued && spent == _upgradeSpendBefore + trainingCost + sniperCost &&
                    sniper.Guide is { Kind: UnitActionKind.Move } guide &&
                    MovementMath.DistanceSquared(guide.Position, sniperRally) <= 2,
                    "The unlocked recipe did not use the ordinary queue, payment and rally.");
                ChangeSelection([Find("rifleman", 1).Id], SelectionChange.Replace);
                Press(Key.G, alt: true);
                Focus(lookout);
                Click(MouseButton.Right, Pixel(lookout));
                ChangeSelection([truck.Id], SelectionChange.Replace);
                UpdateBaseHud(frame);
                Press(Key.Q);
                Check(_armedAbility.HasValue, "Expected active targeting before switching sides.");
                Press(Key.F8);
                Check(_player == 2 && _selection.Count == 0 && _armedAbility is null,
                    "Switching sides kept the former player's selection or action.");
                _cargoSeen = _foundationSeen = _queueSeen = false;
                Advance(BaseStage.Harvest);
                break;
            case BaseStage.Orders:
                var orders = _session!.GetCommandLog();
                Check(orders[^2] is { Kind: CommandKind.SetRally } set && set.Recipients!.Ids.SequenceEqual(new[] { barracks.Id }) &&
                    orders[^1] is { Kind: CommandKind.MoveSelected } move && move.Recipients!.Ids.SequenceEqual(Squad()),
                    $"A mixed selection did not split rally and group movement: {string.Join(", ", orders.TakeLast(4).Select(c => c.Kind))}.");
                VerifyMatchOrders();
                Advance(BaseStage.Patrol);
                break;
            case BaseStage.Patrol:
                int patrolling = 0;
                foreach (var pose in frame.Poses)
                    if (pose.Presentation.Owner == _player && pose.UnitType == infantryType && pose.Order.Kind == UnitActionKind.Patrol)
                        patrolling++;
                Check(patrolling == BaseMatchScenario.SquadSize, "The formation did not receive the minimap patrol in simulation.");
                ClickButton(_orderButtons[UnitActionKind.Stop]);
                Advance(BaseStage.Stop);
                break;
            case BaseStage.Stop:
                Check(!truck.Supply.Automatic, "Stop did not suspend the selected supply truck.");
                foreach (var pose in frame.Poses)
                    if (pose.Presentation.Owner == _player && pose.UnitType == infantryType)
                        Check(pose.Order.Phase == OrderPhase.Idle && pose.Order.QueuedCount == 0,
                            "Stop from the command panel did not clear the squad's patrol.");
                var squad = Squad();
                ChangeSelection([squad[0]], SelectionChange.Replace);
                Press(Key.G, alt: true);
                Advance(BaseStage.MixedStance);
                break;
            case BaseStage.MixedStance:
                VerifyStanceAndDefendInput();
                Advance(BaseStage.DefendActor);
                break;
            case BaseStage.DefendActor:
                VerifyDefendActor();
                QueueDefendPoint();
                Advance(BaseStage.DefendPoint);
                break;
            case BaseStage.DefendPoint:
                VerifyDefendPoint();
                VerifyRepairInput();
                Advance(BaseStage.Repair);
                break;
            case BaseStage.Repair:
                var repair = _session!.GetCommandLog()[^1];
                Check(repair is { Kind: CommandKind.UseAbility, Action: "repair", Queued: false } &&
                    repair.TargetEntity == truck.Id && repair.Recipients!.Ids.SequenceEqual(new[] { engineer.Id }),
                    "Repair did not select the engineer from the mixed group.");
                if (truck.Health <= _baseCatalog.Units[truck.UnitType].MaxHealth / 2) break;
                var (_, cooldown) = _actionButtons.Single(pair => pair.Key.Ability.Id == "repair").Value;
                Check(cooldown.Visible && cooldown.Value < 100, "The repair card did not show recovery after a repair.");
                Advance(BaseStage.RepeatRepair);
                break;
            case BaseStage.RepeatRepair:
                if (Cooldown("repair").Visible) break;
                Press(Key.R);
                Check(_armedAbility?.Ability.Id == "repair", "A completed ability blocked repair after cooldown.");
                Press(Key.Escape);
                var damagedPixel = _camera.UnprojectPosition(_actors[truck.Id].PickCenter);
                UpdateCursorAt(damagedPixel);
                Check(_overlay.Cursor == RtsCursor.Repair, "Right-click did not offer repair on the damaged truck.");
                Click(MouseButton.Right, damagedPixel);
                Advance(BaseStage.ContextRepair);
                break;
            case BaseStage.ContextRepair:
                Check(_session!.GetCommandLog()[^1] is { Kind: CommandKind.UseAbility, Action: "repair", Issuer: 2 } contextRepair &&
                    contextRepair.TargetEntity == truck.Id && contextRepair.Recipients!.Ids.SequenceEqual(new[] { engineer.Id }) &&
                    Cooldown("repair").Visible, "Right-click did not reuse the engineer's ready repair ability.");
                Click(MouseButton.Right, ActionButton("repair").GetGlobalRect().GetCenter());
                Advance(BaseStage.ToggleAutoRepair);
                break;
            case BaseStage.ToggleAutoRepair:
                var toggle = _session!.GetCommandLog()[^1];
                Check(toggle.Kind == CommandKind.SetAutoCast && toggle.Enabled && toggle.Action == "repair" &&
                    toggle.Recipients!.Ids.SequenceEqual(new[] { engineer.Id }) &&
                    ActionButton("repair").Modulate != Colors.White && ActionButton("repair").TooltipText.Contains(" · авто", StringComparison.Ordinal),
                    "The repair card did not toggle autocast and reflect it from the frame.");
                ChangeSelection([Find("rifleman", 2).Id], SelectionChange.Replace);
                Press(Key.G, alt: true);
                Focus(approach);
                Click(MouseButton.Right, Pixel(approach));
                Advance(BaseStage.RidgeApproach);
                break;
            case BaseStage.RidgeApproach:
                var scout = Find("rifleman", 2);
                if (!Near(scout.Current, approach)) break;
                using (var all = _session!.Frames.AcquireLatest()!)
                {
                    var target = all.Poses.ToArray().Single(p => p.UnitType == FindType("rifleman") && p.Presentation.Owner == 1);
                    Check(Near(target.Current, lookout), "The blue lookout did not receive its move before F8.");
                    Check(MovementMath.DistanceSquared(scout.Current, target.Current) <
                        (long)_baseCatalog.Units[scout.UnitType].VisionRadius * _baseCatalog.Units[scout.UnitType].VisionRadius,
                        "The lookout must be in circular range to test terrain occlusion.");
                    Check(!FiringEffectsView.Visible(frame, target.Current) && !_actors.ContainsKey(target.Id) &&
                        MarkerAt(target) != target.Id, "The ridge did not hide the lookout from the scene and minimap.");
                    Focus(lookout);
                    var pixel = _camera.UnprojectPosition(Display(target.Current) + Vector3.Up * 0.6f);
                    UpdateCursorAt(pixel);
                    Check(Pick(pixel) == default && _overlay.Cursor != RtsCursor.Attack, "A hidden lookout offered an attack target.");
                }
                Focus(crest);
                Click(MouseButton.Right, Pixel(crest));
                Advance(BaseStage.RidgeReveal);
                break;
            case BaseStage.RidgeReveal:
                var revealed = Find("rifleman", 1);
                if (revealed.Id == default) break;
                Check(_actors.ContainsKey(revealed.Id) && MarkerAt(revealed) == revealed.Id &&
                    FiringEffectsView.Visible(frame, revealed.Current), "The scene and minimap did not reveal the same lookout.");
                Focus(revealed.Current);
                var enemyPixel = _camera.UnprojectPosition(_actors[revealed.Id].PickCenter);
                UpdateCursorAt(enemyPixel);
                Check(Pick(enemyPixel) == revealed.Id && _overlay.Cursor == RtsCursor.Attack, "A revealed lookout was not targetable.");
                Click(MouseButton.Right, enemyPixel);
                Advance(BaseStage.AttackRevealed);
                break;
            case BaseStage.AttackRevealed:
                var journal = _session!.GetCommandLog();
                var attack = journal[^1];
                var red = Find("rifleman", 2);
                var enemy = Find("rifleman", 1);
                Check(attack is { Kind: CommandKind.AttackTarget, Issuer: 2 } && attack.Entity == red.Id &&
                    attack.TargetEntity == enemy.Id && red.Order is { Kind: UnitActionKind.Attack } && red.Order.Target == enemy.Id,
                    "The red attack did not use player two's authority and visibility.");
                int firstRed = Array.FindIndex(journal, command => command.Issuer == 2);
                Check(firstRed > 0 && journal[..firstRed].All(command => command.Issuer == 1) &&
                    journal[firstRed..].All(command => command.Issuer == 2), "A command crossed sides in the input journal.");
                Press(Key.F8);
                Advance(BaseStage.BuildHeadquarters);
                break;
            case BaseStage.BuildHeadquarters:
                ChangeSelection([engineer.Id], SelectionChange.Replace);
                UpdateBaseHud(frame);
                Check(_unitPortrait.View.Visible && _hud.Selection.Text.Contains("Здоровье", StringComparison.Ordinal) &&
                    _hud.BuildPanel.Visible && _hud.BuildTitle.Text.StartsWith("СТРОИТЕЛЬСТВО", StringComparison.Ordinal) && !_superweaponPanel.Visible,
                    "The engineer did not show a unit card and a separate construction catalogue.");
                if (!PlaceFromCatalogue("site-headquarters", _baseMatch.Point(1, 16.5f, 8))) break;
                Advance(BaseStage.BuildPowerPlant);
                break;
            case BaseStage.BuildPowerPlant:
                var headquarters = Find("match-headquarters", 1);
                if (headquarters.Id == default || headquarters.Construction.Active) break;
                Check(_superweaponPanel.Visible && !ActionButton("satellite-recon").Disabled &&
                    ActionButton("artillery-support").Disabled, "The completed unpowered headquarters did not expose both global actions.");
                if (!PlaceFromCatalogue("site-power-plant", _baseMatch.Point(1, 20, 10))) break;
                ChangeSelection([], SelectionChange.Replace);
                UpdateBaseHud(frame);
                Check(!_unitPortrait.View.Visible && !_actionRow.Visible && _superweaponPanel.Visible,
                    "The global panel depended on the selected unit.");
                Press(Key.F6);
                Check(_armedAbility is { Global: true, Ability.Id: "satellite-recon" }, "F6 did not arm global reconnaissance.");
                Click(MouseButton.Right, MinimapPixel(_baseMatch.Point(2, 10.5f, 13)));
                Advance(BaseStage.VerifySatellite);
                break;
            case BaseStage.VerifySatellite:
                var reconDepot = Find("match-depot", 2);
                Check(reconDepot.Id != default && MarkerAt(reconDepot) == reconDepot.Id &&
                    ActionButton("satellite-recon").Disabled && Cooldown("satellite-recon").Visible,
                    "Satellite recon did not reveal the opposing depot or show its recharge.");
                Check(_session!.GetCommandLog()[^1] is { Kind: CommandKind.UseAbility, Issuer: 1, Action: "satellite-recon" },
                    "The minimap did not submit the global ability for the active side.");
                Press(Key.F8);
                Check(!_superweaponPanel.Visible && _armedAbility is null, "F8 kept the old side's superweapons.");
                Press(Key.F8);
                Check(_superweaponPanel.Visible && ActionButton("satellite-recon").Disabled,
                    "The same-tick side switch lost the original cooldown.");
                Advance(BaseStage.FireSupport);
                break;
            case BaseStage.FireSupport:
                var plant = Find("match-power-plant", 1);
                if (plant.Id == default || plant.Construction.Active || ActionButton("artillery-support").Disabled) break;
                var aim = _baseMatch.Point(1, 15.5f, 22.5f);
                Focus(aim);
                Press(Key.F7);
                UpdateCursorAt(Pixel(aim));
                Check(_armedAbility is { Global: true, Ability.Id: "artillery-support" } && _overlay.Cursor == RtsCursor.Ability,
                    "The powered support weapon did not allow ground targeting.");
                Click(MouseButton.Left, Pixel(aim));
                Advance(BaseStage.VerifyBarrage);
                break;
            case BaseStage.VerifyBarrage:
                var support = Find("match-headquarters", 1);
                if (!frame.Projectiles.ToArray().Any(projectile => projectile.Departure.Source == support.Id)) break;
                Check(ActionButton("artillery-support").Disabled && Cooldown("artillery-support").Visible &&
                    _session!.GetCommandLog()[^1] is { Kind: CommandKind.UseAbility, Issuer: 1, Action: "artillery-support" },
                    "Artillery support did not launch a projectile and enter recharge.");
                ChangeSelection([workshop.Id], SelectionChange.Replace);
                UpdateBaseHud(frame);
                Advance(BaseStage.TrainVehicles);
                break;
            case BaseStage.TrainVehicles:
                if (credits < 108 || !ButtonLaidOut(ProductButton("tank"))) break;
                Check(_hud.BuildPanel.Visible && _hud.BuildTitle.Text.StartsWith("ПРОИЗВОДСТВО", StringComparison.Ordinal) &&
                    !ProductButton("apc").Disabled && !ProductButton("tank").Disabled,
                    "The workshop did not expose the new vehicle recipes.");
                ClickButton(ProductButton("apc"));
                ClickButton(ProductButton("tank"));
                Advance(BaseStage.ScoutArea);
                break;
            case BaseStage.ScoutArea:
                var apc = Find("match-apc", 1);
                if (apc.Id == default || Find("match-tank", 1).Id == default) break;
                ChangeSelection([apc.Id], SelectionChange.Replace);
                UpdateBaseHud(frame);
                Check(_actionRow.Visible && !ActionButton("scout-area").Disabled && _unitPortrait.View.Visible,
                    "The produced APC did not show its local action and 3D portrait.");
                Press(Key.T);
                Check(_armedAbility is { Global: false, Ability.Id: "scout-area" }, "The APC action hotkey did not arm targeting.");
                Click(MouseButton.Right, MinimapPixel(_baseMatch.Point(1, 30.5f, 22.5f)));
                Advance(BaseStage.VerifyScoutCooldown);
                break;
            case BaseStage.VerifyScoutCooldown:
                Check(_armedAbility is null && Cooldown("scout-area").Visible &&
                    _session!.GetCommandLog()[^1] is { Kind: CommandKind.UseAbility, Issuer: 1, Action: "scout-area" },
                    "The selected APC did not use its reconnaissance action and enter recharge.");
                ChangeSelection([Find("match-tank", 1).Id], SelectionChange.Replace);
                Focus(barracks.Current);
                Press(Key.M);
                Click(MouseButton.Left, _camera.UnprojectPosition(_actors[barracks.Id].LabelCenter));
                Advance(BaseStage.Follow);
                break;
            case BaseStage.Follow:
                Check(Find("match-tank", 1).Guide is { Kind: UnitActionKind.Follow } follow && follow.Target == barracks.Id,
                    "The M shortcut did not activate follow in the simulation.");
                Press(Key.A);
                Click(MouseButton.Right, MinimapPixel(tankGoal));
                Advance(BaseStage.AttackMove);
                break;
            case BaseStage.AttackMove:
                Check(Find("match-tank", 1).Guide is { Kind: UnitActionKind.AttackMove } attackMove &&
                    Near(attackMove.Position, tankGoal), "Attack-move lost its minimap destination on the slope.");
                Press(Key.F);
                Click(MouseButton.Right, MinimapPixel(tankGoal));
                Advance(BaseStage.ForceFire);
                break;
            case BaseStage.ForceFire:
                Check(Find("match-tank", 1).Guide is { Kind: UnitActionKind.ForceFire } fire &&
                    Near(fire.Position, tankGoal) && fire.Target == default, "Force fire lost its ground target.");
                Press(Key.H);
                Advance(BaseStage.Hold);
                break;
            case BaseStage.Hold:
                Check(Find("match-tank", 1).Order is { Kind: UnitActionKind.HoldPosition, Phase: OrderPhase.Holding },
                    "Holding position did not end force fire.");
                GD.Print("Sandbox3D base match verified: automatic hauling, route replacement, repair, construction, production, upgrade, fog and F8, headquarters actions, APC and tank orders.");
                GetTree().Quit();
                return;
        }

        const int steps = 4;
        _baseNextTick = frame.Tick + steps;
        for (int i = 0; i < steps; i++) _session!.StepOnce();
        return;

        void Advance(BaseStage stage)
        {
            _baseStage = stage;
            _baseStageTick = _baseCheckTick;
        }

        long Credits(uint player)
        {
            foreach (var p in frame.Players)
                if (p.Id == player) return p.Credits;
            throw new InvalidOperationException($"Local match is missing player {player}.");
        }

        void SelectBuilder()
        {
            var selection = _selection.Snapshot();
            ClickButton(_quick.Tabs[QuickSelectorType.Builders]);
            UpdateBaseHud(frame);
            Check(_selection.Ids.SequenceEqual(selection) && _quick.Producers.SequenceEqual(new[] { engineer.Id }) &&
                _productButtons.Keys.Any(card => card.Recipe.Id == "site-barracks"),
                "Opening the builders catalogue changed selection or used the wrong player's producers.");
            _quick.Numbers[1].EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton
            {
                Pressed = true, ButtonIndex = MouseButton.Left, DoubleClick = true
            });
            CenterOnSelection();
        }

        void Select(EntityPose pose)
        {
            Click(MouseButton.Left, _camera.UnprojectPosition(_actors[pose.Id].PickCenter));
            Check(_selection.Count == 1 && _selection.Contains(pose.Id), $"Player {_player} could not select {pose.Id}.");
            UpdateBaseHud(frame);
        }
        void ClickButton(Button button) => Click(MouseButton.Left, button.GetGlobalRect().GetCenter());
        static bool ButtonLaidOut(Button button) => button.IsVisibleInTree() && button.Size.X > 0 && button.Size.Y > 0 &&
            !button.GetParent().GetChildren().OfType<Button>().Any(other =>
                other != button && other.Visible && other.GetGlobalRect().Intersects(button.GetGlobalRect()));
        Button ProductButton(string id) => _productButtons.Single(pair => pair.Key.Recipe.Id == id).Value;
        UpgradeTile TrainingTile() => _upgradeCards.Single(pair => pair.Key.Definition.Id == training).Value;
        void Focus(WorldPosition point) => CenterBaseCamera(new Vector2(point.X, point.Y) / CellSize);
        static bool Near(WorldPosition a, WorldPosition b) => MovementMath.DistanceSquared(a, b) <= 64L * 64;
        EntityId MarkerAt(EntityPose pose) =>
            _minimap.Pick(new Vector2(pose.Current.X, pose.Current.Y) / CellSize, id => id == pose.Id).Entity;
        Vector2 MinimapPixel(WorldPosition point) =>
            _minimap.GetGlobalRect().Position + _minimap.Layout().Map * (new Vector2(point.X, point.Y) / CellSize);
        ProgressBar Cooldown(string id) => _actionButtons.Single(pair => pair.Key.Ability.Id == id).Value.Cooldown;

        bool PlaceFromCatalogue(string id, WorldPosition point)
        {
            var button = ProductButton(id);
            if (!ButtonLaidOut(button) || button.Disabled) return false;
            ClickButton(button);
            Check(IsPlacing, $"The construction card {id} did not arm placement.");
            Focus(point);
            Click(MouseButton.Left, Pixel(point));
            Check(!IsPlacing, $"The construction card {id} could not place the building. {_baseNotice}");
            return true;
        }

        void VerifySameTickSwitch()
        {
            using var redFrame = _session!.Frames.AcquireLatest(2)!;
            var redTruck = redFrame.Poses.ToArray().Single(p => p.UnitType == truck.UnitType && p.Presentation.Owner == 2);
            Check(redFrame.Tick == frame.Tick && !_actors.ContainsKey(redTruck.Id) && MarkerAt(redTruck) == default &&
                _actors.ContainsKey(truck.Id) && MarkerAt(truck) == truck.Id, "The blue view contains red markers or lost its own truck.");
            Press(Key.F8);
            Check(_player == 2 && _actors.ContainsKey(redTruck.Id) && MarkerAt(redTruck) == redTruck.Id &&
                !_actors.ContainsKey(truck.Id) && MarkerAt(truck) == default, "F8 left blue actors or markers in the same-tick red view.");
            Press(Key.F8);
            Check(_player == 1 && _actors.ContainsKey(truck.Id) && MarkerAt(truck) == truck.Id &&
                !_actors.ContainsKey(redTruck.Id) && MarkerAt(redTruck) == default, "F8 did not restore the same-tick blue view.");
        }

        void QueueMixedRally()
        {
            ChangeSelection([barracks.Id, .. Squad()], SelectionChange.Replace);
            Focus(rally);
            Click(MouseButton.Right, Pixel(rally));
        }
        Button ActionButton(string id) => _actionButtons.Single(pair => pair.Key.Ability.Id == id).Value.Button;

        void VerifyRepairInput()
        {
            ChangeSelection([engineer.Id, truck.Id], SelectionChange.Replace);
            UpdateBaseHud(frame);
            Check(_actionButtons.Count == 2 && !ActionButton("repair").Disabled && !ActionButton("harvest").Disabled &&
                _orderButtons[UnitActionKind.AttackMove].Disabled, "The mixed group should offer both cards, with no attack order.");
            Press(Key.R);
            Check(_armedAbility?.Ability.Id == "repair", "The repair hotkey did not arm repair.");
            Check(_armedAbility is { } ability && !CanTargetWithAbility(ability, engineer.Id),
                "Repair accepted its own caster as a target.");
            var empty = Display(_baseMatch.Point(_player, 23, 18));
            CenterBaseCamera(new Vector2(empty.X, empty.Z));
            var ground = _camera.UnprojectPosition(empty);
            UpdateCursorAt(ground);
            Check(Pick(ground) == default && _overlay.Cursor == RtsCursor.Unavailable, "Repair accepted an empty field as a target.");
            Click(MouseButton.Left, ground);
            Check(_armedAbility.HasValue && _baseNotice.Length > 0, "An invalid target did not preserve repair targeting.");
            var damaged = _actors[truck.Id].PickCenter;
            _camera.RotationDegrees = _camera.RotationDegrees with { X = -80 };
            CenterBaseCamera(new Vector2(damaged.X, damaged.Z));
            var target = _camera.UnprojectPosition(damaged);
            UpdateCursorAt(target);
            Check(Pick(target) == truck.Id && _overlay.Cursor == RtsCursor.Repair,
                $"The damaged truck did not offer the repair cursor. Picked {Pick(target)}, cursor {_overlay.Cursor}.");
            Click(MouseButton.Left, target);
            Check(_armedAbility is null, "Repair stayed armed after choosing a valid target.");
        }

        EntityId[] Squad() => frame.Poses.ToArray()
            .Where(p => p.Presentation.Owner == _player && p.UnitType == infantryType)
            .Select(p => p.Id).ToArray();

        void VerifyStanceAndDefendInput()
        {
            var squad = Squad();
            Check(_actors[squad[0]].Pose.Stance == UnitStance.HoldFire &&
                _actors[squad[1]].Pose.Stance == UnitStance.Defensive,
                "Alt+G did not set Hold Fire on just the selected infantry.");
            ChangeSelection([.. squad, barracks.Id], SelectionChange.Replace);
            UpdateBaseHud(frame);
            Check(_hud.MixedStances.Visible && _hud.Stances.Buttons.Values.All(button => !button.Disabled && button.Modulate == Colors.White),
                "The mixed selection highlighted a single stance.");
            ClickButton(_orderButtons[UnitActionKind.Defend]);
            ClickButton(_hud.Stances.Buttons[UnitStance.MaintainFormation]);
            Check(_groundAction == UnitActionKind.Defend, "A stance click leaked through the HUD into the armed order.");

            var center = Display(barracks.Current);
            CenterBaseCamera(new Vector2(center.X, center.Z));
            var anchor = _camera.UnprojectPosition(_actors[barracks.Id].LabelCenter);
            UpdateCursorAt(anchor);
            Check(_overlay.Cursor == RtsCursor.Defend && Pick(anchor) == barracks.Id,
                "The building did not show a Defend target after the camera turned.");
            Click(MouseButton.Left, anchor);
            Check(_groundAction is null, "Confirming an object order left Defend armed.");
        }

        void QueueDefendPoint()
        {
            Press(Key.D);
            var goal = _baseMatch.Point(_player, 22, 12);
            var (map, _) = _minimap.Layout();
            var pixel = _minimap.GetGlobalRect().Position + map * (new Vector2(goal.X, goal.Y) / CellSize);
            Click(MouseButton.Right, pixel, shift: true);
            Check(_groundAction == UnitActionKind.Defend, "Queueing Defend on the minimap should keep targeting active.");
            Press(Key.Escape);
            Check(_groundAction is null && _selection.Count == BaseMatchScenario.SquadSize + 1,
                "Escape should cancel Defend targeting and preserve selection.");
        }

        void VerifyDefendActor()
        {
            var squad = Squad();
            var journal = _session!.GetCommandLog();
            Check(journal[^3] is { Kind: CommandKind.SetStance, Amount: (int)UnitStance.HoldFire } hold &&
                hold.Recipients!.Ids.SequenceEqual(squad.AsSpan(0, 1)) &&
                journal[^2] is { Kind: CommandKind.SetStance, Amount: (int)UnitStance.MaintainFormation } formation &&
                formation.Recipients!.Ids.SequenceEqual(squad),
                "Stance commands did not preserve the eligible recipients of each selection.");
            Check(journal[^1] is { Kind: CommandKind.Defend, Queued: false } guard &&
                guard.TargetEntity == barracks.Id && guard.Recipients!.Ids.SequenceEqual(squad),
                "Defend did not submit the building to the chosen infantry.");
            Check(!_hud.MixedStances.Visible && _hud.Stances.Buttons[UnitStance.MaintainFormation].Modulate != Colors.White,
                "The HUD did not show the common stance from the frame.");
            foreach (var id in squad)
            {
                var pose = _actors[id].Pose;
                Check(pose.Stance == UnitStance.MaintainFormation &&
                    pose.Guide is { Kind: UnitActionKind.Defend } guide && guide.Target == barracks.Id,
                    $"The simulation did not accept the stance and Defend actor order for {id}: {pose.Order}.");
            }
        }

        void VerifyDefendPoint()
        {
            var squad = Squad();
            var goal = _baseMatch.Point(_player, 22, 12);
            Check(_session!.GetCommandLog()[^1] is { Kind: CommandKind.Defend, Queued: true, TargetEntity.Value: 0 } queued &&
                MovementMath.DistanceSquared(queued.Position, goal) <= 2 && queued.Recipients!.Ids.SequenceEqual(squad),
                "Defend did not queue the minimap point.");
            foreach (var id in squad)
            {
                var pose = _actors[id].Pose;
                bool accepted = pose.Guide is { Kind: UnitActionKind.Defend } guide &&
                    (guide.Target == barracks.Id && pose.Order.QueuedCount == 1 ||
                        guide.Target == default && MovementMath.DistanceSquared(guide.Position, goal) <= 2);
                Check(accepted, $"The queued minimap order was neither pending nor active for {id}: {pose.Order}.");
            }
        }

        void SelectBarracksRoof()
        {
            var actor = _actors[barracks.Id];
            var oldCenter = _camera.UnprojectPosition(actor.PickCenter);
            float previousRadius = actor.PickRadius(_camera, oldCenter);
            Vector2? roofPixel = null;
            foreach (float x in new[] { -1.65f, -1.2f, 0, 1.2f, 1.65f })
                foreach (float z in new[] { -1.2f, -0.8f, 0, 0.8f, 1.2f })
                {
                    if (actor.HitBuilding(actor.Node.Position + new Vector3(x, 6, z), Vector3.Down) is not { } roof ||
                        roof.Y < actor.Node.Position.Y + 1) continue;
                    var pixel = _camera.UnprojectPosition(roof);
                    if (!ViewRect.HasPoint(pixel) || OverBaseHud(pixel) || pixel.DistanceTo(oldCenter) <= previousRadius ||
                        Pick(pixel) != barracks.Id) continue;
                    roofPixel = pixel;
                    break;
                }
            Check(roofPixel.HasValue, "Expected a visible roof outside the old selection circle.");
            Click(MouseButton.Left, roofPixel.GetValueOrDefault());
            Check(_selection.Count == 1 && _selection.Contains(barracks.Id), "Clicking the visible roof did not select the barracks.");
            Click(MouseButton.Left, _camera.UnprojectPosition(actor.LabelCenter));
            Check(_selection.Count == 1 && _selection.Contains(barracks.Id), "Clicking the building's name lost the selection.");
        }

        void VerifyMatchOrders()
        {
            Press(Key.A, control: true);
            Check(!_selection.Contains(barracks.Id) && _selection.Count == 6, "Select all should group only mobile actors.");
            Press(Key.A);
            Check(_groundAction == UnitActionKind.AttackMove, "A did not arm attack move for the produced troops.");
            Check(_hud.Shortcuts.GetGlobalRect().End.X <= _hud.Root.Size.X, "Production controls extend past the viewport.");
            const UnitStance sentry = (UnitStance)16;
            var local = new OrderActions(this, CombatStances.Standard.With(sentry, new(Pursuit.None, AutomaticFire.Engage)),
                [.. StancePanel.Standard, new(sentry, Key.H, "Часовой", "stance-defensive")]);
            Check(local.StanceForKey(Key.H) == sentry && Orders.StanceForKey(Key.H) is null,
                "A custom stance binding leaked into the standard HUD.");
            bool originalLayout = _rightHud;
            Press(Key.F10);
            Check(_rightHud != originalLayout && _groundAction == UnitActionKind.AttackMove && _selection.Count == 6,
                "Switching the HUD layout lost selection or targeting.");
            Press(Key.F10);
            Check(_rightHud == originalLayout, "F10 did not restore the original layout.");
            Check(Orders.Resolve(UnitActionKind.Move, barracks.Current, barracks, _player) is
                { Kind: UnitActionKind.Follow } follow && follow.Target == barracks.Id && Orders.Cursor(follow) == RtsCursor.Follow,
                "Move on a building did not delegate to Follow.");
            Check(Orders.Resolve(UnitActionKind.ForceFire, barracks.Current, barracks, _player) is
                { Kind: UnitActionKind.ForceFire } fire && fire.Target == barracks.Id && Orders.Cursor(fire) == RtsCursor.ForceFire,
                "Force fire dropped the picked actor.");
            var field = _baseMatch.Point(_player, 21, 12);
            var previousFocus = _cameraFocus;
            CenterBaseCamera(new Vector2(field.X, field.Y) / CellSize);
            var destination = Pixel(field);
            UpdateCursorAt(destination);
            Check(_overlay.Cursor == RtsCursor.AttackMove,
                $"Attack move on terrain showed {_overlay.Cursor} at {destination}.");
            Press(Key.Escape);
            Press(Key.G);
            Check(_groundAction == UnitActionKind.Patrol, "G did not arm patrol.");
            UpdateCursorAt(destination);
            Check(_overlay.Cursor == RtsCursor.Patrol, "Patrol did not show its ground cursor.");
            _cameraFocus = previousFocus;
            PositionCamera();
            var (map, _) = _minimap.Layout();
            var miniGoal = _baseMatch.Point(_player, 21, 12);
            var screen = _minimap.GetGlobalRect().Position + map * (new Vector2(miniGoal.X, miniGoal.Y) / CellSize);
            UpdateCursorAt(screen);
            Check(_overlay.Cursor == RtsCursor.Default, "A ground cursor leaked over the minimap.");
            Click(MouseButton.Left, screen);
            Check(_cameraFocus.DistanceTo(Display(miniGoal)) < 0.01f, "The minimap did not center the orbit camera.");
            Click(MouseButton.Right, screen);
            Check(!_groundAction.HasValue, "The minimap did not submit the patrol order.");
        }
    }

    private EntityPose Find(string type, uint owner)
    {
        int index = FindType(type);
        foreach (var actor in _actors.Values)
            if (actor.Type == index && actor.Owner == owner) return actor.Pose;
        return default;
    }
}
