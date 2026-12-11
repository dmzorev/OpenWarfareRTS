using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private enum BaseStage { Harvest, StartHaul, Deliver, Place, Construct, Train, Deploy, Orders, Patrol, Stop }
    private BaseStage _baseStage;
    private long _baseCheckTick = -1;
    private long _baseStageTick;
    private bool _cargoSeen, _foundationSeen, _queueSeen;

    private void VerifyBaseMatch(FrameExchange.FrameLease frame)
    {
        if (frame.Tick == _baseCheckTick) return;
        _baseCheckTick = frame.Tick;
        var truck = Find("match-truck", _player);
        var engineer = Find("match-engineer", _player);
        var mine = Find("match-mine", _player);
        var barracks = Find("match-barracks", _player);
        var credits = Credits(_player);
        var spent = mine.Supply.Capacity - mine.Supply.Amount - truck.Supply.Amount - credits;
        uint other = _player == 1 ? 2u : 1u;
        var site = _baseMatch!.Point(_player, 15.5f, 13);
        var rally = _baseMatch.Point(_player, 18.5f, 13);
        if (frame.Tick - _baseStageTick >= 300)
        {
            var infantry = frame.Poses.ToArray().Where(p => p.UnitType == _infantryType && p.Presentation.Owner == _player)
                .Select(p => $"{p.Current} ({p.Order.Phase} toward {p.Order.Destination})");
            throw new InvalidOperationException($"Player {_player} stalled at {_baseStage}, tick {frame.Tick}, credits {credits}, " +
                $"cargo {truck.Supply.Amount}, builder {engineer.Order}, rally {barracks.Rally} expected {rally}, " +
                $"infantry [{string.Join(", ", infantry)}], HUD {_baseNotice}.");
        }
        switch (_baseStage)
        {
            case BaseStage.Harvest:
                Check(credits == 0 && !truck.Supply.Automatic &&
                    Find("match-truck", other).Id != default, "The two-player match must start without passive credits.");
                Select(mine);
                Check(_build.Disabled && _harvest.Disabled, "Selecting the mine offered a truck or builder action.");
                Select(truck);
                Advance(BaseStage.StartHaul);
                break;
            case BaseStage.StartHaul:
                Check(!_harvest.Disabled && _build.Disabled && _train.Disabled, "The truck HUD did not offer harvest.");
                var mineLabel = _camera.UnprojectPosition(_actors[mine.Id].LabelCenter);
                UpdateCursorAt(mineLabel);
                Check(_overlay.Cursor == RtsCursor.Harvest && !_groundCursor.Visible, "The mine did not offer a harvest cursor.");
                if (_player == 1) ClickButton(_harvest);
                else Click(MouseButton.Right, mineLabel);
                Check(_baseNotice == "Грузовик возит ресурс с шахты в центр снабжения", "The harvest interaction did not submit the order.");
                Advance(BaseStage.Deliver);
                break;
            case BaseStage.Deliver:
                _cargoSeen |= truck.Supply.Amount > 0;
                if (credits < _buildCost + _squadCost) break;
                Check(_cargoSeen && mine.Supply.Amount < mine.Supply.Capacity &&
                    (_player == 2 || Credits(other) == 0), "Credits did not come from the active player's delivery.");
                ClickButton(_quickSelect["match-engineer"]);
                Check(_selection.Count == 1 && _selection.Contains(engineer.Id), "The engineer shortcut did not select the builder.");
                Advance(BaseStage.Place);
                break;
            case BaseStage.Place:
                Check(!_build.Disabled, "The funded engineer HUD did not offer construction.");
                ClickButton(_build);
                Check(_placingBarracks, "The build button did not arm placement.");
                var depot = Pixel(Find("match-depot", _player).Current);
                UpdateCursorAt(depot);
                Check(_overlay.Cursor == RtsCursor.Unavailable, "The occupied footprint did not show a blocked cursor.");
                Click(MouseButton.Left, depot);
                Check(_placingBarracks && _baseNotice == "Выберите свободную площадку", "An occupied footprint was accepted.");
                Motion(ViewRect.GetCenter(), new Vector2(54, 15), MouseButtonMask.Middle, shift: true);
                var cursor = Pixel(site);
                Motion(cursor, Vector2.Zero, 0);
                Check(_sitePreview.Visible && SiteAt(cursor) == site && _overlay.Cursor == RtsCursor.Build,
                    "The rotated camera missed the valid building site cursor.");
                Click(MouseButton.Left, cursor);
                Check(!_placingBarracks, "The free site did not submit the construction order.");
                Advance(BaseStage.Construct);
                break;
            case BaseStage.Construct:
                _foundationSeen |= barracks.Id != default && barracks.Construction.Active;
                if (barracks.Id == default || barracks.Construction.Active) break;
                Check(_foundationSeen && barracks.Current == site && spent == _buildCost,
                    "The builder must finish a paid foundation at the chosen position.");
                SelectBarracksRoof();
                Advance(BaseStage.Train);
                break;
            case BaseStage.Train:
                if (credits < _squadCost) break;
                Check(!_train.Disabled, "Completed barracks did not offer the squad.");
                UpdateCursorAt(Pixel(rally));
                Check(_overlay.Cursor == RtsCursor.Rally && _groundCursor.Visible, "The barracks did not offer a rally cursor.");
                if (_player == 1) Click(MouseButton.Right, Pixel(rally));
                else
                {
                    ClickButton(_rally);
                    Check(_groundAction == UnitActionKind.Move, "The rally button did not ask for a location.");
                    Click(MouseButton.Left, Pixel(rally));
                }
                Check(_baseNotice == "Точка сбора отряда задана", "The HUD did not submit the rally point.");
                ClickButton(_train);
                Advance(BaseStage.Deploy);
                break;
            case BaseStage.Deploy:
                Check(barracks.HasRally && MovementMath.DistanceSquared(barracks.Rally, rally) <= 1 &&
                    Math.Abs(barracks.Rally.Elevation - rally.Elevation) <= 1,
                    $"The game used rally point {barracks.Rally} instead of {rally}.");
                foreach (var task in frame.Tasks)
                    _queueSeen |= task.Producer == barracks.Id && task.UnitType == _infantryType;
                int deployed = 0;
                foreach (var pose in frame.Poses)
                    if (pose.Presentation.Owner == _player && pose.UnitType == _infantryType &&
                        MovementMath.DistanceSquared(pose.Current, rally) <= 4L * CellSize * CellSize)
                        deployed++;
                if (deployed < BaseMatchScenario.SquadSize) break;
                Check(_queueSeen && spent == _buildCost + _squadCost,
                    "The HUD did not deploy the squad from the barracks at the player's rally point.");
                GD.Print($"Sandbox3D local match: player {_player} delivered resource, built barracks, and rallied {deployed} infantry at tick {frame.Tick}.");
                if (_player == 2)
                {
                    Advance(BaseStage.Orders);
                    break;
                }
                ClickButton(_switchSide);
                UpdateBaseHud(frame);
                Check(_player == 2 && _selection.Count == 0, "Switching sides kept the former player's selection.");
                _cargoSeen = _foundationSeen = _queueSeen = false;
                Advance(BaseStage.Harvest);
                break;
            case BaseStage.Orders:
                VerifyMatchOrders();
                Advance(BaseStage.Patrol);
                break;
            case BaseStage.Patrol:
                int patrolling = 0;
                foreach (var pose in frame.Poses)
                    if (pose.Presentation.Owner == _player && pose.UnitType == _infantryType && pose.Order.Kind == UnitActionKind.Patrol)
                        patrolling++;
                Check(patrolling == BaseMatchScenario.SquadSize, "The formation did not receive the minimap patrol in simulation.");
                ClickButton(_orderButtons[UnitActionKind.Stop]);
                Advance(BaseStage.Stop);
                break;
            case BaseStage.Stop:
                Check(!truck.Supply.Automatic, "Stop did not suspend the selected supply truck.");
                foreach (var pose in frame.Poses)
                    if (pose.Presentation.Owner == _player && pose.UnitType == _infantryType)
                        Check(pose.Order.Phase == OrderPhase.Idle && pose.Order.QueuedCount == 0,
                            "Stop from the command panel did not clear the squad's patrol.");
                GD.Print("Sandbox3D base match verified: both players completed the cycle through the HUD, selected a roof and used RTS orders.");
                GetTree().Quit();
                return;
        }

        for (int i = 0; i < 4; i++) _session!.StepOnce();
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

        void Select(EntityPose pose)
        {
            Click(MouseButton.Left, _camera.UnprojectPosition(_actors[pose.Id].PickCenter));
            Check(_selection.Count == 1 && _selection.Contains(pose.Id), $"Player {_player} could not select {pose.Id}.");
            UpdateBaseHud(frame);
        }
        void ClickButton(Button button) => Click(MouseButton.Left, button.GetGlobalRect().GetCenter());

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
            var field = _baseMatch.Point(_player, 21, 12);
            var previousFocus = _cameraFocus;
            CenterBaseCamera(new Vector2(field.X, field.Y) / CellSize);
            var destination = Pixel(field);
            UpdateCursorAt(destination);
            Check(_overlay.Cursor == RtsCursor.AttackMove && _groundCursor.Visible,
                $"Attack move on terrain showed {_overlay.Cursor} at {destination}.");
            Press(Key.Escape);
            Press(Key.G);
            Check(_groundAction == UnitActionKind.Patrol, "G did not arm patrol.");
            UpdateCursorAt(destination);
            Check(_overlay.Cursor == RtsCursor.Patrol && _groundCursor.Visible, "Patrol did not show its ground cursor.");
            _cameraFocus = previousFocus;
            PositionCamera();
            var (map, _) = _minimap.Layout();
            var miniGoal = _baseMatch.Point(_player, 21, 12);
            var screen = _minimap.GetGlobalRect().Position + map * (new Vector2(miniGoal.X, miniGoal.Y) / CellSize);
            UpdateCursorAt(screen);
            Check(_overlay.Cursor == RtsCursor.Default && !_groundCursor.Visible, "A ground cursor leaked over the minimap.");
            Click(MouseButton.Left, screen);
            Check(_cameraFocus.DistanceTo(Display(miniGoal)) < 0.01f, "The minimap did not center the orbit camera.");
            Click(MouseButton.Right, screen);
            Check(!_groundAction.HasValue && _goal.Visible, "The minimap did not submit the patrol order.");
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
