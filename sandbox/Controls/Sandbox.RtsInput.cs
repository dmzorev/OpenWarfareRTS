using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox : IOrderView
{
    private OrderActions? _orders;
    private OrderActions Orders => _orders ??= new(this);
    UnitCatalog IOrderView.Catalog => _catalog!;
    SelectionState IOrderView.Selection => _selection;
    bool IOrderView.TryPose(EntityId id, out EntityPose pose) => _selectionPoses.TryGetValue(id, out pose);
    bool IOrderView.Controlled(EntityPose actor) => CanControlPose(actor) && IsContextRecipient(actor.Id);
    bool IOrderView.Allied(uint left, uint right) => SetupAllied(left, right);
    NavigationGrid? IOrderView.Ground => CommandGrid(WaterRouteSelected());
    NavigationGrid? IOrderView.Surface(EntityPose actor) => actor.UnderBridge ? _mapMatch?.Map.WaterBridgeFloor : _displayGrid;
    bool IOrderView.Bridge(EntityPose actor) => IsBridgeTarget(actor);
    bool IOrderView.OpenBridge(EntityId id) => IsBridgeOpen(id);
    IReadOnlyList<EntityPose> IOrderView.Cargo => _storedPoses;
    WeaponPose? IOrderView.Mounted(EntityPose actor, AbilityDefinition ability) => _availability.Mounted(_catalog!.Units[actor.UnitType], actor, ability);
    void IOrderView.Submit(WorldCommand command) => _session!.Submit(command);

    private UnitActionKind? _armedAction;
    private bool _queueArmed, _pointerDown, _dragAdd;
    private Vector2 _pointer, _dragStart;
    private RtsOverlay? _rtsOverlay;
    private readonly Dictionary<EntityId, EntityPose> _selectionPoses = new();
    private readonly HashSet<EntityId> _recallableDroneOperators = [];
    private float _displayAlpha = 1;
    private readonly Dictionary<UnitActionKind, Button> _actionButtons = new();
    private bool _patrolPointPlaced;
    private bool _issuingOrdersAlongsideRally;
    private float[] _ringBuffer = [];
    private readonly List<Control> _rtsPanels = [];
    private static readonly TargetCategories MunitionCategory = new(["munition"]);
    private static readonly TargetCategories AircraftCategory = new(["air"]);
    private readonly Dictionary<EntityId, (SensorDisplay Area, SensorDisplay Aircraft, SensorDisplay Munition, SensorDisplay DroneGround)> _radarWeapons = [];

    private void CreateSelectionRing()
    {
        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/selection.gdshader") };
        if (_manifest.Settings.Presentation.Camera == GameCamera.Isometric)
            material.RenderPriority = -1; // Blended sprites must cover the ring even when they don't write depth.
        _selectionRing = new() { Name = "Selection", Multimesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true, Mesh = new PlaneMesh { Size = new(2, 2), Material = material } } };
        AddChild(_selectionRing);
        _rtsOverlay = new();
        _rtsOverlay.Orders.Style = _orderLineStyle;
        var annotations = new CanvasLayer { Layer = 1 };
        AddChild(annotations);
        annotations.AddChild(_rtsOverlay.WorldAnnotations);
        _rtsOverlay.WorldAnnotations.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var cursor = new CanvasLayer { Layer = 20 };
        AddChild(cursor);
        cursor.AddChild(_rtsOverlay);
        if (_sensorVisibility)
            _rtsOverlay.RadarAtlas = GD.Load<Texture2D>("res://resources/ui/radar-contacts.png");
        _rtsOverlay.RegisterCursor("ability", new Color(1, 0.7f, 0.2f));
        _rtsOverlay.RegisterCursor("grenade", RtsOverlay.CursorColor(RtsCursor.Grenade), symbol: RtsCursor.Grenade);
        _rtsOverlay.RegisterCursor("harvest", RtsOverlay.CursorColor(RtsCursor.Harvest), symbol: RtsCursor.Harvest);
        _rtsOverlay.RegisterCursor("build", RtsOverlay.CursorColor(RtsCursor.Build), symbol: RtsCursor.Build);
        _rtsOverlay.RegisterCursor("upgrade", RtsOverlay.CursorColor(RtsCursor.Upgrade), symbol: RtsCursor.Upgrade);
        _rtsOverlay.RegisterCursor("capture", RtsOverlay.CursorColor(RtsCursor.Capture), symbol: RtsCursor.Capture);
        _rtsOverlay.RegisterCursor("repair", RtsOverlay.CursorColor(RtsCursor.Repair), symbol: RtsCursor.Repair);
        if (DisplayServer.GetName() != "headless")
        {
            _pointer = GetViewport().GetMousePosition();
            UpdateRtsCursorVisibility();
        }
    }

    private void UpdateRtsCursorVisibility()
    {
        if (_rtsOverlay is null) return;
        bool show = _matchMenu?.Visible != true && GetWindow().HasFocus() && Playfield().HasPoint(_pointer);
        _rtsOverlay.ShowCursor = show;
        var mode = show ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
        if (Input.MouseMode != mode) Input.MouseMode = mode;
    }

    private void UpdateRadarContacts(FrameExchange.FrameLease frame)
    {
        var overlay = _rtsOverlay!;
        overlay.RadarContacts.Clear();
        _radarWeapons.Clear();
        if (frame.Contacts.IsEmpty) return;
        var field = Playfield();
        foreach (var pose in frame.Contacts)
        {
            var contact = pose.Knowledge;
            var p = contact.Position;
            var point = _camera!.UnprojectPosition(new Vector3(p.X, p.Elevation, p.Y) / WorldPosition.UnitsPerCell);
            if (field.HasPoint(point)) overlay.RadarContacts.Add((contact, point));
        }
        foreach (var id in _selection.Ids)
        {
            if (!_selectionPoses.TryGetValue(id, out var pose) || !Controls(pose.Presentation.Owner) ||
                pose.DroneController != default || pose.Construction.Active || pose.Upgrade.Active) continue;
            var type = _catalog!.Units[pose.UnitType];
            var area = SensorDisplay.Model;
            var aircraft = SensorDisplay.Model;
            var munition = SensorDisplay.Model;
            var droneGround = SensorDisplay.Model;
            for (int m = 0; m < type.Weapons.Count; m++)
            {
                var mount = type.Weapons[m];
                if (mount.Weapon.MinimumContact == SensorDisplay.Model || !type.MountEnabled(m, pose.Upgrade, pose.Submergence.Depth >= 0.75f) ||
                    mount.Weapon.Effect == WeaponEffect.Designate) continue;
                bool autoCast = m < pose.WeaponCount && frame.Weapons[pose.WeaponOffset + m].AutoCast;
                if (!autoCast && type.Abilities.Any(a => a.Kind == AbilityKind.Weapon && a.Mount == mount.Id)) continue;
                var threshold = mount.Weapon.MinimumContact;
                if (!mount.Weapon.TrackRadar && threshold < area) area = threshold;
                if (mount.Weapon.TrackRadar && threshold < aircraft) aircraft = threshold;
                if (mount.Weapon.TrackRadar && mount.Weapon.CanTarget(MunitionCategory) && threshold < munition) munition = threshold;
            }
            IncludeDesignator(pose);
            if (type.TransportFor(pose.Upgrade.Completed) is { FireFromInside: true })
                foreach (var passenger in _storedPoses)
                    if (passenger.Carrier == id) IncludeDesignator(passenger);
            if (area < SensorDisplay.Model || aircraft < SensorDisplay.Model || munition < SensorDisplay.Model || droneGround < SensorDisplay.Model)
                _radarWeapons.Add(id, (area, aircraft, munition, droneGround));

            void IncludeDesignator(EntityPose operatorPose)
            {
                var (level, attacksAircraft) = DesignationContactLevel(operatorPose);
                if (level < droneGround) droneGround = level;
                if (attacksAircraft && level < aircraft) aircraft = level;
            }
        }
    }

    private (SensorDisplay Level, bool AttacksAircraft) DesignationContactLevel(EntityPose pose)
    {
        var type = _catalog!.Units[pose.UnitType];
        if (!pose.EscortArmed || type.EscortFor(pose.Upgrade.Completed) is not { } escort ||
            _catalog.Units.First(unit => unit.Id == escort.Unit).Weapon is not { } payload)
            return (SensorDisplay.Model, false);
        var level = SensorDisplay.Model;
        foreach (var mount in type.Weapons)
            if (mount.Weapon.Effect == WeaponEffect.Designate && (pose.Carrier == default || mount.FireFromTransport))
                level = (SensorDisplay)Math.Max((int)mount.Weapon.MinimumContact, (int)payload.MinimumContact);
        return (level, payload.CanTarget(AircraftCategory));
    }

    private ContactKnowledge? PickRadarContact(Vector2 pixel)
    {
        if (_rtsOverlay is null) return null;
        ContactKnowledge? picked = null;
        float best = 22 * 22;
        foreach (var (contact, position) in _rtsOverlay.RadarContacts)
        {
            if (contact.Id == 0) continue;
            float distance = pixel.DistanceSquaredTo(position);
            if (contact.Class == ContactClass.Munition && distance > 12 * 12) continue;
            if (distance >= best) continue;
            best = distance;
            picked = contact;
        }
        return picked;
    }

    private bool CanAttackRadarContact(EntityId id, ContactKnowledge contact) => _selection.Contains(id) &&
        _radarWeapons.TryGetValue(id, out var thresholds) && (contact.Class switch
        {
            ContactClass.Munition => thresholds.Munition,
            ContactClass.Aircraft => (SensorDisplay)Math.Min((int)thresholds.Aircraft, (int)thresholds.Area),
            ContactClass.Unknown => (SensorDisplay)Math.Min((int)thresholds.Aircraft, Math.Min((int)thresholds.DroneGround, (int)thresholds.Area)),
            _ => (SensorDisplay)Math.Min((int)thresholds.DroneGround, (int)thresholds.Area)
        }) <= contact.Level;

    private bool TakesRadarClick(ContactKnowledge contact, EntityPose? picked) => picked is null ||
        contact.Class == ContactClass.Munition && _radarWeapons.Keys.Any(id => CanAttackRadarContact(id, contact));

    private bool IssueRadarAttack(ContactKnowledge contact, bool queued)
    {
        var ids = _radarWeapons.Keys.Where(id => IsContextRecipient(id) && CanAttackRadarContact(id, contact)).ToArray();
        if (ids.Length == 0)
        {
            _notice = "Оружию выбранных юнитов нужно точнее опознать цель.";
            return false;
        }
        _session!.AttackContact(new EntitySet(ids), CommandOwner, contact.Id, queued);
        _rtsOverlay?.Orders.Reveal();
        _notice = "";
        return true;
    }
    private void RefreshSelection()
    {
        _selectionPoses.Clear(); _selectionPoses.EnsureCapacity(_displayCount);
        _recallableDroneOperators.Clear();
        foreach (var pose in _displayPoses.AsSpan(0, _displayCount))
        {
            _selectionPoses.Add(pose.Id, pose);
            if (pose.DroneController != default && pose.Flight.Ammo > 0 && pose.Flight.Ammo < pose.Flight.Capacity)
                _recallableDroneOperators.Add(pose.DroneController);
        }
        _selection.Prune(_selectionPoses.ContainsKey);
        RefreshCommandSelection();
        Orders.Refresh(_actionButtons, _armedAction, _hud, CanIssue);
    }

    private bool SetSelectedStance(UnitStance stance) => _session is not null && Orders.SetStance(stance);

    private EntityPose? Selected()
    {
        if (_selection.Preferred is { Value: > 0 } id && _selectionPoses.TryGetValue(id, out var primary) &&
            primary.UnitType == _activeType) return primary;
        return _selectionPoses.TryGetValue(_activeRecipients.Length > 0 ? _activeRecipients[0] : _selection.Primary, out var pose) ? pose : null;
    }
    private EntityPose? Pick(WorldPosition point)
    {
        EntityPose? selected = null; long best = 1100L * 1100; bool selectedFootprint = false, selectedAircraft = false;
        for (int i = 0; i < _displayCount; i++)
        {
            var pose = _displayPoses[i];
            if (IsBridgeTarget(pose) || !_catalog!.Presentations[pose.UnitType].Selectable) continue;
            var type = _catalog.Units[pose.UnitType].WithRotation(pose.QuarterTurns); bool footprint = type.Footprint is not null;
            if (_underpassScenario && type.Flight is null && Math.Abs(pose.Current.Elevation - point.Elevation) > 512) continue;
            if (type.Flight is not null)
            {
                var click = _camera!.UnprojectPosition(new(point.X / 1024f, point.Elevation / 1024f, point.Y / 1024f));
                float pixels = Screen(pose).DistanceSquaredTo(click);
                float radius = _sprites!.PickRadius(pose, _camera, _displayAlpha);
                if (pixels <= radius * radius && (selected is null || !selectedAircraft || pixels < best))
                { selected = pose; best = (long)pixels; selectedFootprint = false; selectedAircraft = true; }
                continue;
            }
            if (footprint)
            {
                bool inside = type.Footprint!.Cells.Any(c => { var b = type.Footprint.Bounds(c, pose.Current); return point.X >= b.MinX && point.X < b.MaxX && point.Y >= b.MinY && point.Y < b.MaxY; });
                if (!inside || selected is not null && !selectedFootprint || selectedFootprint && selected!.Value.Id.Value > pose.Id.Value) continue;
                selected = pose; selectedFootprint = true; continue;
            }
            if (selectedAircraft || !ObjectGeometry.WithinRadius(type, pose.Current, point, 600)) continue;
            long x = (long)pose.Current.X - point.X, y = (long)pose.Current.Y - point.Y, distance = x * x + y * y;
            if (selectedFootprint || distance < best || distance == best && selected is { } old && pose.Id.Value < old.Id.Value)
            { best = distance; selected = pose; selectedFootprint = false; }
        }
        return selected ?? PickBridge(point);
    }
    private Vector2 Screen(EntityPose pose) => _camera!.UnprojectPosition(_sprites!.DisplayPosition(pose, _displayAlpha));
    private bool OnScreen(EntityPose pose) => Playfield().HasPoint(Screen(pose));
    private bool Controls(uint owner)
    {
        if (_session?.Replay is not null) return false;
        if (_recordPlaytest) return owner == 1 && _session?.Completion.IsCompleted == false;
        if (_networkMode != 0)
            return _session?.Network is { Player: > 0 } n && !n.Completion.IsCompleted &&
                n.State.Phase is OpenWarfareRTS.Network.MatchPhase.Playing or OpenWarfareRTS.Network.MatchPhase.Paused &&
                n.State.Slots[(int)n.Player - 1].Controller == OpenWarfareRTS.Network.SlotController.Human && owner == _fogViewer;
        return PlayerFog ? owner == _fogViewer : owner == 1 || _opponentProfile is null && _mapMatch is not null && owner is >= 2 and <= MapScenario.MaximumPlayers;
    }
    private uint CommandOwner => _recordPlaytest ? 1 : _networkMode != 0 ? _fogViewer : PlayerFog ? _fogViewer : _opponentProfile is null ? Selected()?.Presentation.Owner ?? 1 : 1;
    private bool SetupAllied(uint a, uint b) => a != 0 && b != 0 && (a == b || _configuredOptions is { } options &&
        a <= options.Seats.Length && b <= options.Seats.Length && options.Seats[a - 1].Team != 0 && options.Seats[a - 1].Team == options.Seats[b - 1].Team);
    private bool Ally(EntityPose pose) => pose.Presentation.Owner != 0 && pose.Presentation.Owner == CommandOwner;
    private bool CapturableTarget(EntityPose pose) => !SetupAllied(pose.Presentation.Owner, CommandOwner) && _catalog!.Units[pose.UnitType].Capturable is not null;
    private bool AbilityTarget(AbilityDefinition ability, UnitDefinition type, EntityPose target, uint? owner = null) =>
        Orders.Targets.AbilityTarget(ability, type, target, owner ?? CommandOwner);

    private bool CanControlPose(EntityPose pose) => Controls(pose.Presentation.Owner) &&
        _catalog!.Units[pose.UnitType].TerrainSeeker is null &&
        (pose.DroneController == default || !pose.EscortReturning && (pose.Flight.Capacity == 0 || pose.Flight.Ammo > 0));

    private EntityId[] Controlled() => _selection.Snapshot().Where(id => _selectionPoses.TryGetValue(id, out var pose) &&
        CanControlPose(pose) && IsContextRecipient(id)).ToArray();

    private bool IsRallyProducer(EntityId id)
    {
        var pose = _selectionPoses[id];
        var type = _catalog!.Units[pose.UnitType];
        return ProductionCard.IsRallyProducer(type);
    }

    private bool IsContextRecipient(EntityId id) => !_issuingOrdersAlongsideRally || !IsRallyProducer(id);

    private string SelectionType(EntityPose pose)
    {
        var binding = _catalog!.Presentations[pose.UnitType];
        return binding.SelectionType ?? binding.UnitId;
    }
    private bool CanIssue(UnitActionKind kind)
    {
        if (_catalog is null) return false;
        if (kind is UnitActionKind.LaunchDrones or UnitActionKind.RecallDrones)
            return Controlled().Any(id => SupportsDronePatrol(_selectionPoses[id]));
        if (kind == UnitActionKind.ReloadDrone)
            return Controlled().Any(_recallableDroneOperators.Contains);
        if (Orders.Handles(kind)) return Orders.CanIssue(kind);
        if (kind is UnitActionKind.Land or UnitActionKind.ReturnToBase)
            return Controlled().Any(id => SupportsAirOrder(_selectionPoses[id], kind));
        if (kind == UnitActionKind.Enter) return Controlled().Any(id => _catalog.Units[_selectionPoses[id].UnitType].Passenger is not null);
        if (kind == UnitActionKind.Pickup) return CanPickupWithSelection();
        if (kind is UnitActionKind.Unload or UnitActionKind.UnloadAt) return SelectedTransports().Length > 0;
        return Controlled().Length > 0;
    }

    public bool ActivateAction(UnitActionKind kind, bool queued = false)
    {
        ResetPlacementRotation();
        _armedCustom = null; _armedGlobal = null; _panelDirty = true; _placing = false; _productionPlacement = null; _sitePlacement = null;
        if (!CanIssue(kind)) { _notice = "Действие недоступно текущему выбору."; return false; }
        if (Orders.Handles(kind) ? Orders.RequiresTarget(kind) :
            kind is UnitActionKind.Enter or UnitActionKind.Pickup or UnitActionKind.UnloadAt or UnitActionKind.Land)
        { _armedAction = kind; _queueArmed = queued; _patrolPointPlaced = false; _pointerDown = false; if (_rtsOverlay is not null) _rtsOverlay.Marquee = null; }
        else
        {
            _armedAction = null;
            IssueAction(kind, default, default, queued);
        }
        UpdateRtsCursor(); return true;
    }
    private bool IssueAction(UnitActionKind kind, WorldPosition point, EntityId target, bool queued)
    {
        if (_session is null) return false;
        if (Orders.Handles(kind))
        {
            if (!Orders.Submit(new(kind, point, target), queued))
            {
                _notice = kind switch
                {
                    UnitActionKind.Attack or UnitActionKind.ForceFire => "Выбранное оружие не поражает эту цель.",
                    UnitActionKind.Repair => "Выберите повреждённую союзную технику, здание или мост для ремонта.",
                    _ => "Нельзя отдать этот приказ выбранным юнитам."
                };
                return false;
            }
            _rtsOverlay?.Orders.Reveal();
            _notice = "";
            return true;
        }
        if (kind == UnitActionKind.Pickup)
        {
            if (!_selectionPoses.TryGetValue(target, out var vehicle) || PickupCarrier(vehicle) is not { Value: > 0 } pickup) return false;
            _rtsOverlay?.Orders.Reveal();
            _session.Issue(new(kind, new EntitySet([pickup]), Target: target, Queued: queued));
            return true;
        }
        if (kind == UnitActionKind.Enter)
        {
            if (!_selectionPoses.TryGetValue(target, out var carrier)) return false;
            var boarding = Controlled().Where(id => CanBoard(id, carrier)).ToArray();
            if (boarding.Length == 0) return false;
            _rtsOverlay?.Orders.Reveal();
            _session.Issue(new(kind, new EntitySet(boarding), Target: target, Queued: queued));
            return true;
        }
        if (kind is UnitActionKind.Unload or UnitActionKind.UnloadAt)
        {
            var carriers = SelectedTransports();
            if (carriers.Length == 0) return false;
            _rtsOverlay?.Orders.Reveal();
            _session.Issue(new(kind, new EntitySet(carriers), point, Queued: queued));
            return true;
        }
        if (kind == UnitActionKind.ReturnToBase && target != default)
        {
            if (!_selectionPoses.TryGetValue(target, out var station)) return false;
            var serviced = Controlled().Where(id => CanServiceAt(_selectionPoses[id], station)).ToArray();
            if (serviced.Length == 0) return false;
            _rtsOverlay?.Orders.Reveal();
            _session.Issue(new(kind, new EntitySet(serviced), point, Target: target, Queued: queued));
            return true;
        }
        if (!CanIssue(kind)) { _notice = "Нельзя отдать этот приказ выбранным юнитам."; return false; }
        var ids = Controlled().Where(id =>
        {
            return kind switch {
                UnitActionKind.Land => SupportsAirOrder(_selectionPoses[id], kind) && Orders.Targets.InRange(_selectionPoses[id], point),
                UnitActionKind.ReturnToBase => SupportsAirOrder(_selectionPoses[id], kind),
                UnitActionKind.ReloadDrone => _recallableDroneOperators.Contains(id),
                UnitActionKind.LaunchDrones or UnitActionKind.RecallDrones => SupportsDronePatrol(_selectionPoses[id]),
                _ => true };
        });
        var recipients = ids.ToArray();
        if (recipients.Length == 0) return false;
        _rtsOverlay?.Orders.Reveal();
        _session.Issue(new(kind, new EntitySet(recipients), point, target, queued)); _notice = ""; return true;
    }

    private bool WaterRouteSelected()
    {
        if (_mapMatch?.Map.WaterBridgeFloor is null) return false;
        var terrain = _catalog!.Locomotion!;
        byte water = terrain.TerrainIndex("water"), road = terrain.TerrainIndex("road");
        bool hasShip = false;
        foreach (var id in _selection.Ids)
        {
            if (!_selectionPoses.TryGetValue(id, out var pose) || !CanControlPose(pose)) continue;
            var unit = _catalog.Units[pose.UnitType];
            if (!unit.Movable) continue;
            if (!unit.Locomotor.Rules[water].Traverse || unit.Locomotor.Rules[road].Traverse) return false;
            hasShip = true;
        }
        return hasShip;
    }

    private WorldPosition? CommandPoint(Vector2 pixel, bool preferWater = false)
    {
        if (_terminal is not null && (!Playfield().HasPoint(pixel) || OverRtsPanel(pixel))) return null;
        if (_rampTerrain is not null) return _underpassScenario && _pickUnderpassFloor ? RampPick(pixel) :
            BridgeSurfacePoint(pixel, preferWater || _pickUnderpassFloor) ?? RampPick(pixel);
        if (GroundPoint(pixel) is not { } ground || ground.X < 0 || ground.Z < 0 || ground.X > _mapWidth || ground.Z > _mapDepth) return null;
        return MousePoint(pixel);
    }

    private NavigationGrid? CommandGrid(bool preferWater) => _pickUnderpassFloor && _underpassFloor is not null ? _underpassFloor :
        preferWater || _pickUnderpassFloor ? _mapMatch?.Map.WaterBridgeFloor : _displayGrid;
    private void HandleShowcaseClick(InputEventMouseButton click)
    {
        _pointer = click.Position;
        if (OverRtsPanel(click.Position)) return;
        if (!click.Pressed)
        { if (click.ButtonIndex == MouseButton.Left && _pointerDown) FinishSelection(click.Position); return; }
        if (_sitePlacement is not null && click.ButtonIndex == MouseButton.Right) { ResetPlacementRotation(); _sitePlacement = null; _panelDirty = true; return; }
        if (_placing && click.ButtonIndex == MouseButton.Right) { ResetPlacementRotation(); _placing = false; _productionPlacement = null; return; }
        if (CancelTargetingClick(click)) return;
        bool preferWater = (click.ButtonIndex == MouseButton.Right || _armedAction is UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol) &&
            WaterRouteSelected();
        if (CommandPoint(click.Position, preferWater) is not { } point) { _notice = "Точка вне карты."; return; }
        if (IsPlacingBuilding)
        {
            if (click.ButtonIndex == MouseButton.Left)
                _placementDrag = (point, click.Position, _placementTurns);
            return;
        }
        var picked = Pick(point);
        var radar = PickRadarContact(click.Position);
        if (HandleTargetClick(click, point, picked, radar)) return;
        if (click.ButtonIndex == MouseButton.Left)
        {
            if ((click.DoubleClick || click.CtrlPressed) && picked is { } same)
            {
                string selectionType = SelectionType(same);
                var ids = _displayPoses.Take(_displayCount).Where(p => _catalog!.Presentations[p.UnitType].Selectable &&
                    SelectionType(p) == selectionType && p.Presentation.Owner == same.Presentation.Owner && OnScreen(p)).Select(p => p.Id);
                if (!click.ShiftPressed || Controls(same.Presentation.Owner)) _selection.Change(ids, click.ShiftPressed && CanIssue(UnitActionKind.Stop) ? SelectionChange.Add : SelectionChange.Replace);
                _pointerDown = false; RefreshSelection(); return;
            }
            _pointerDown = true; _dragStart = click.Position; _dragAdd = click.ShiftPressed;
            return;
        }
        IssueContextOrder(click, point, picked, radar);
    }

    private void HandleMinimapOrder(Vector2 world, InputEventMouseButton click)
    {
        if (_verifySimulation || _session is not { Replay: null } || _matchMenu?.Visible == true || IsPlacingBuilding) return;
        if (CancelTargetingClick(click)) return;
        var point = new WorldPosition(Mathf.RoundToInt(world.X * WorldPosition.UnitsPerCell),
            Mathf.RoundToInt(world.Y * WorldPosition.UnitsPerCell));
        var commandGrid = CommandGrid(WaterRouteSelected());
        if (_rampTerrain is not null && commandGrid is { } grid)
            point = point with { Elevation = grid.SurfaceElevationAt(point) };
        var (entity, radar) = _minimap!.Pick(world, id => _selectionPoses.TryGetValue(id, out var pose) &&
            _catalog!.Presentations[pose.UnitType].Selectable);
        EntityPose? picked = _selectionPoses.TryGetValue(entity, out var target) ? target : null;
        if (!HandleTargetClick(click, point, picked, radar))
            IssueContextOrder(click, point, picked, radar);
    }

    private bool CancelTargetingClick(InputEventMouseButton click)
    {
        if (_armedAction == UnitActionKind.Patrol && _patrolPointPlaced &&
            (click.ButtonIndex == MouseButton.Left && !click.ShiftPressed || click.ButtonIndex == MouseButton.Right && click.ShiftPressed))
            _armedAction = null;
        if (click.ButtonIndex != MouseButton.Right || (_armedAction is null && _armedCustom is null && _armedGlobal is null && !_pointerDown)) return false;
        _armedAction = null; _armedCustom = null; _armedGlobal = null; _panelDirty = true; _pointerDown = false;
        if (_rtsOverlay is not null) _rtsOverlay.Marquee = null;
        UpdateRtsCursor();
        return true;
    }

    private bool HandleTargetClick(InputEventMouseButton click, WorldPosition point, EntityPose? picked, ContactKnowledge? radar)
    {
        if (HandleGlobalTarget(click, point, picked)) return true;
        if (click.ButtonIndex == MouseButton.Right && !click.AltPressed && IssueRallyClick(click, point, picked, radar))
            return true;
        if (HandleConstructionClick(click, point, picked)) return true;
        if (HandleCustomTarget(click, point, picked)) return true;
        if (click.ButtonIndex == MouseButton.Left && _armedAction is { } armed)
        {
            if (armed is UnitActionKind.Attack or UnitActionKind.AttackMove && CanIssue(UnitActionKind.Attack) &&
                radar is { } contact && TakesRadarClick(contact, picked))
            {
                if (IssueRadarAttack(contact, click.ShiftPressed || _queueArmed) && !click.ShiftPressed) _armedAction = null;
                UpdateRtsCursor();
                return true;
            }
            var aim = Orders.Handles(armed) ? Orders.Resolve(armed, point, picked, CommandOwner) :
                new OrderAim(armed, point, armed is UnitActionKind.Enter or UnitActionKind.Pickup ? picked?.Id ?? default : default);
            if (aim is { } order && IssueAction(order.Kind, point, order.Target, click.ShiftPressed || _queueArmed))
            {
                if (order.Kind == UnitActionKind.Patrol) _patrolPointPlaced = true;
                else if (!click.ShiftPressed) _armedAction = null;
            }
            UpdateRtsCursor();
            return true;
        }
        return HandleTransportClick(click, picked);
    }

    private bool IssueRallyClick(InputEventMouseButton click, WorldPosition point, EntityPose? picked, ContactKnowledge? radar)
    {
        var controlled = Controlled();
        var producers = controlled.Where(IsRallyProducer).ToArray();
        if (producers.Length == 0) return false;
        var target = !click.CtrlPressed && picked is { } actor && (actor.Presentation.Owner != 0 ||
            _catalog!.Units[actor.UnitType].TransportFor(actor.Upgrade.Completed) is { UsesPickupOrder: false })
            ? actor.Id : default;
        _session!.Submit(CommandKind.SetRally, point, recipients: new(producers), targetEntity: target);
        _rtsOverlay?.Orders.Reveal();
        _notice = "";
        if (producers.Length == controlled.Length) return true;

        _issuingOrdersAlongsideRally = true;
        try
        {
            if (!HandleConstructionClick(click, point, picked) && !HandleTransportClick(click, picked))
                IssueContextOrder(click, point, picked, radar);
        }
        finally { _issuingOrdersAlongsideRally = false; }
        return true;
    }

    private bool CanServiceAt(EntityPose actor, EntityPose station)
    {
        if (actor.Construction.Active || actor.Presentation.Owner != station.Presentation.Owner) return false;
        var type = _catalog!.Units[actor.UnitType];
        var provider = _catalog.Units[station.UnitType];
        return type.Flight is { } flight && provider.Airbase is { } service &&
            (actor.DroneController == default || provider.Movable && flight.ServiceType == "rotorcraft") &&
            service.Accepts.Contains(flight.ServiceType) && (!flight.NeedsRunway || service.RunwayStart.HasValue) &&
            (service.RequiredEquipment is null || provider.HasEquipment(service.RequiredEquipment, station.Upgrade));
    }

    private void IssueContextOrder(InputEventMouseButton click, WorldPosition point, EntityPose? picked, ContactKnowledge? radar)
    {
        if (!CanIssue(UnitActionKind.Stop)) { _notice = "Выберите свои юниты."; return; }
        if (click.AltPressed && Selected() is { } unit)
        { _session!.Submit(CommandKind.Aim, point, unit.Id, targetEntity: picked?.Id ?? default); return; }
        if (!click.CtrlPressed && radar is { } contact && TakesRadarClick(contact, picked))
        { IssueRadarAttack(contact, click.ShiftPressed); return; }
        if (picked is { } airbase && Ally(airbase) &&
            Controlled().Any(id => CanServiceAt(_selectionPoses[id], airbase)))
        { IssueAction(UnitActionKind.ReturnToBase, point, airbase.Id, click.ShiftPressed); return; }
        if (!click.CtrlPressed && picked is { } supply && (TryContextUpgrade(supply, click.ShiftPressed) || ContextSupply(supply))) return;
        if (picked is { } capturable && CapturableTarget(capturable) && ContextCapture(capturable, click.ShiftPressed)) return;
        if (Orders.Resolve(null, point, picked, CommandOwner, click.CtrlPressed) is not { } aim) return;
        if (aim.Kind == UnitActionKind.Repair && picked is { } ally && !IsBridgeTarget(ally) && ContextRepair(ally)) return;
        IssueAction(aim.Kind, point, aim.Target, click.ShiftPressed);
    }

    public override void _Input(InputEvent input)
    {
        if (!_showcase || _matchSetup is not null) return;
        if (input is InputEventMouseMotion pointer) _pointer = pointer.Position;
        else if (input is InputEventMouseButton button) _pointer = button.Position;
        if (_rtsOverlay is not null) _rtsOverlay.Pointer = _pointer;
        if (_placementDrag is not null)
        {
            if (input is InputEventMouseMotion drag) UpdatePlacementDrag(drag.Position);
            else if (input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } place)
            {
                FinishPlacementDrag(place);
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (!_pointerDown) return;
        if (input is InputEventMouseMotion move)
        {
            _pointer = move.Position;
            if (_rtsOverlay is not null && _pointer.DistanceTo(_dragStart) >= 6) _rtsOverlay.Marquee = new Rect2(_dragStart, _pointer - _dragStart).Abs();
        }
        else if (input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } release)
        { FinishSelection(release.Position); GetViewport().SetInputAsHandled(); }
    }
    private void FinishSelection(Vector2 end)
    {
        _pointerDown = false; _pointer = end; if (_rtsOverlay is not null) _rtsOverlay.Marquee = null;
        _selectedProject = default; RefreshProjectButton();
        if (_dragStart.DistanceTo(end) >= 6)
        {
            var box = new Rect2(_dragStart, end - _dragStart).Abs();
            var candidates = _displayPoses.Take(_displayCount).Where(p => Controls(p.Presentation.Owner) &&
                _catalog!.Presentations[p.UnitType].Selectable && OnScreen(p) && box.HasPoint(Screen(p))).ToArray();
            int priority = candidates.Select(p => _catalog!.Presentations[p.UnitType].SelectionPriority).DefaultIfEmpty().Max();
            var ids = candidates.Where(p => _catalog!.Presentations[p.UnitType].SelectionPriority == priority).Select(p => p.Id);
            _selection.Change(ids, _dragAdd && CanIssue(UnitActionKind.Stop) ? SelectionChange.Add : SelectionChange.Replace);
        }
        else if (CommandPoint(end) is { } point)
        {
            var picked = Pick(point);
            if (!_dragAdd && PickProject(point) is { } project && (picked is null || _catalog!.Units[picked.Value.UnitType].Footprint is not null))
            {
                SelectProject(project);
                UpdateSelection(1);
                UpdateRtsCursor();
                return;
            }
            if (!_dragAdd || picked is { } controlled && Controls(controlled.Presentation.Owner))
                _selection.Change(picked is { } pose ? [pose.Id] : [], _dragAdd && CanIssue(UnitActionKind.Stop) ? SelectionChange.Toggle : SelectionChange.Replace);
        }
        RefreshSelection(); UpdateSelection(1); UpdateRtsCursor();
    }
    private bool HasTargetingMode() => _sitePlacement is not null || _placing || _armedAction is not null || _armedCustom is not null || _armedGlobal is not null || _pointerDown;

    private bool HandleRtsKey(InputEventKey key, Key code)
    {
        if ((_underpassScenario || _mapMatch?.Map.WaterBridgeFloor is not null) && code == Key.U)
        {
            _pickUnderpassFloor = !_pickUnderpassFloor;
            UpdateRtsCursor();
            return true;
        }
        if (RotatePlacement(code)) return true;
        if (code is Key.Delete or Key.Backspace && _selectedProject.Value != 0) { CancelProject(); return true; }
        if (code == Key.Escape && _sitePlacement is not null) { ResetPlacementRotation(); _sitePlacement = null; _panelDirty = true; return true; }
        if (code == Key.Escape && _placing) { ResetPlacementRotation(); _placing = false; _productionPlacement = null; _panelDirty = true; return true; }
        if (code == Key.Escape && _selectedProject.Value != 0) { _selectedProject = default; RefreshProjectButton(); return true; }
        if ((key.AltPressed || key.MetaPressed) && Orders.StanceForKey(code) is { } stance)
            return SetSelectedStance(stance);
        if (!key.CtrlPressed && !key.AltPressed && !key.MetaPressed && code is Key.D or Key.F or Key.G &&
            OrderActions.Shortcut(code) is { } shortcut && CanIssue(shortcut)) return ActivateAction(shortcut, key.ShiftPressed);
        if (HandleCustomKey(key, code) || HandleGlobalKey(key, code)) return true;
        if (code == Key.Tab) return CycleCommandType(key.ShiftPressed);
        if (HandleBuildingKey(code)) return true;
        if (code == Key.Escape)
        { if (_armedAction is not null || _armedCustom is not null || _armedGlobal is not null || _pointerDown) { _armedAction = null; _armedCustom = null; _armedGlobal = null; _panelDirty = true; _pointerDown = false; } else _selection.Change([], SelectionChange.Replace);
            if (_rtsOverlay is not null) _rtsOverlay.Marquee = null; RefreshSelection(); UpdateRtsCursor(); return true; }
        if (code >= Key.Key0 && code <= Key.Key9)
        {
            int group = code == Key.Key0 ? QuickSelector.SlotsPerPage : (int)(code - Key.Key0);
            if (key.CtrlPressed || key.MetaPressed)
            {
                if (CanIssue(UnitActionKind.Stop)) _selection.StoreGroup(group);
                else _notice = "Контрольные группы доступны для своих юнитов.";
            }
            else _quick?.UseControlGroup(group, key.ShiftPressed && CanIssue(UnitActionKind.Stop), doubleClick: false, create: false);
            _quick?.Refresh();
            return true;
        }
        if (code == Key.A && key.CtrlPressed)
        { _selection.Change(_displayPoses.Take(_displayCount).Where(p => Controls(p.Presentation.Owner) && _catalog!.Presentations[p.UnitType].Selectable).Select(p => p.Id), SelectionChange.Replace); RefreshSelection(); return true; }
        if (code == Key.Space)
        {
            var poses = _selection.Snapshot().Where(_selectionPoses.ContainsKey).Select(id => _selectionPoses[id]).ToArray();
            if (poses.Length > 0)
                CenterCamera(new((float)poses.Average(p => p.Current.X) / 1024, (float)poses.Average(p => p.Current.Y) / 1024));
            return true;
        }
        var action = code switch
        {
            Key.Enter => DefaultBoardingAction(),
            Key.A when !CanIssue(UnitActionKind.AttackMove) => UnitActionKind.Attack,
            _ => OrderActions.Shortcut(code)
        };
        return action is { } kind && ActivateAction(kind, key.ShiftPressed);
    }
    private void UpdateRtsCursor()
    {
        if (_rtsOverlay is null) return;
        _rtsOverlay.Pointer = _pointer;
        var cursor = RtsCursor.Default;
        bool preferWater = WaterRouteSelected();
        var pointerPoint = CommandPoint(_pointer, preferWater);
        var hovered = pointerPoint is { } groundPoint ? Pick(groundPoint) : null;
        if (pointerPoint is { } point)
        {
            if (_armedAction is not null && !CanIssue(_armedAction.Value)) cursor = RtsCursor.Unavailable;
            else if (_armedAction is { } armed && Orders.Handles(armed) &&
                armed is not (UnitActionKind.Attack or UnitActionKind.AttackMove))
                cursor = Orders.Resolve(armed, point, hovered, CommandOwner) is { } explicitAim
                    ? Orders.Cursor(explicitAim) : RtsCursor.Unavailable;
            else if (_armedAction == UnitActionKind.UnloadAt) cursor = RtsCursor.UnloadAt;
            else if (_armedAction == UnitActionKind.Land)
                cursor = Controlled().Any(id => SupportsAirOrder(_selectionPoses[id], UnitActionKind.Land) &&
                    Orders.Targets.InRange(_selectionPoses[id], point)) ? RtsCursor.Land : RtsCursor.Unavailable;
            else if (_armedAction == UnitActionKind.Enter)
                cursor = hovered is { } entry && CanBoardSelected(entry) ? RtsCursor.Enter : RtsCursor.Unavailable;
            else if (_armedAction == UnitActionKind.Pickup)
                cursor = hovered is { } pickup && PickupCarrier(pickup) != default ? RtsCursor.Enter : RtsCursor.Unavailable;
            else if (_armedCustom is null && (_armedAction is null or UnitActionKind.Attack or UnitActionKind.AttackMove) &&
                !Input.IsPhysicalKeyPressed(Key.Ctrl) && !Input.IsPhysicalKeyPressed(Key.Alt) &&
                PickRadarContact(_pointer) is { } contact && TakesRadarClick(contact, hovered))
                cursor = !CanIssue(UnitActionKind.Stop) ? RtsCursor.Inspect :
                    _radarWeapons.Keys.Any(id => CanAttackRadarContact(id, contact)) ? RtsCursor.Attack : RtsCursor.Unavailable;
            else if (_armedAction is null && _armedCustom is null && !Input.IsPhysicalKeyPressed(Key.Ctrl) && !Input.IsPhysicalKeyPressed(Key.Alt) && hovered is { } host && CanUnload(host))
                cursor = RtsCursor.Unload;
            else if (_armedAction is null && _armedCustom is null && !Input.IsPhysicalKeyPressed(Key.Ctrl) && !Input.IsPhysicalKeyPressed(Key.Alt) && hovered is { } transport &&
                (CanBoardSelected(transport) || PickupCarrier(transport) != default))
                cursor = RtsCursor.Enter;
            else if (_armedAction is null && _armedCustom is null && !Input.IsPhysicalKeyPressed(Key.Alt) &&
                hovered is { } station && Ally(station) && Controlled().Any(id => CanServiceAt(_selectionPoses[id], station)))
                cursor = RtsCursor.AirService;
            else if (CanIssue(UnitActionKind.Stop))
            {
                var aim = Orders.Resolve(_armedAction, point, hovered, CommandOwner, Input.IsPhysicalKeyPressed(Key.Ctrl));
                cursor = _armedAction is null && aim is { Kind: UnitActionKind.Move } && hovered is { } ally && Ally(ally)
                    ? RtsCursor.Select : aim is { } order ? Orders.Cursor(order) : RtsCursor.Unavailable;
            }
            else if (hovered is { } pose) cursor = Controls(pose.Presentation.Owner) ? RtsCursor.Select : RtsCursor.Inspect;
        }
        else if (_armedAction is null or UnitActionKind.Move && CanIssue(UnitActionKind.Move)) cursor = RtsCursor.BlockedMove;
        else if (_armedAction is not null) cursor = RtsCursor.Unavailable;
        _rtsOverlay.CustomCursor = null;
        if (_armedCustom is { } custom && _activeType >= 0)
        {
            var binding = _catalog!.Presentations[_activeType].Actions!.First(a => a.Id == custom);
            var ability = _catalog.Units[_activeType].Abilities.First(a => a.Id == custom);
            var project = ability.Kind == AbilityKind.Build && pointerPoint is { } ground ? PickProject(ground) : null;
            bool valid = pointerPoint.HasValue && ActionRecipients(ability).Any(id =>
                CustomTarget(ability, id, hovered) != default || CanCastAtGround(ability, id) ||
                project?.Owner == _selectionPoses[id].Presentation.Owner);
            if (valid) _rtsOverlay.CustomCursor = binding.Cursor; else cursor = RtsCursor.Unavailable;
        }
        if (cursor is not (RtsCursor.Enter or RtsCursor.Unload) && _armedCustom is null && _armedAction is null && hovered is { } captureHover && CapturableTarget(captureHover) && Controlled().Any(id => _catalog!.Units[_selectionPoses[id].UnitType].Abilities.Any(a => a.Kind == AbilityKind.Capture))) _rtsOverlay.CustomCursor = "capture";
        if (IsPlacingBuilding)
        {
            _rtsOverlay.CustomCursor = null;
            cursor = BuildingPreview() is { } building &&
                PlacementPreviewValid(building, _catalog!.Units[building.UnitType].WithRotation(building.QuarterTurns).Footprint!)
                ? RtsCursor.Place : RtsCursor.Unavailable;
        }
        else if (_armedAction is null && _armedCustom is null && !Input.IsPhysicalKeyPressed(Key.Ctrl) &&
            !Input.IsPhysicalKeyPressed(Key.Alt) && pointerPoint is { } workPoint)
        {
            if (hovered is { } supply)
            {
                if (ContextUpgrade(supply) is not null) _rtsOverlay.CustomCursor = "upgrade";
                else if (ContextSupplyAction(supply) is not null) _rtsOverlay.CustomCursor = "harvest";
            }
            var ghost = PickProject(workPoint);
            if (ghost is { Upgrade: not null } upgrade && BuildersFor(upgrade.Owner, upgrade.Position).Length > 0)
                _rtsOverlay.CustomCursor = "upgrade";
            else if (ghost is { } plan && BuildersFor(plan.Owner, plan.Position).Length > 0 ||
                hovered is { } unfinished && unfinished.Construction.Active && BuildersFor(unfinished.Presentation.Owner, unfinished.Current).Length > 0)
                _rtsOverlay.CustomCursor = "build";
        }
        _rtsOverlay.Rally = _rtsOverlay.RallyExit = null;
        var rally = ActiveRecipients().FirstOrDefault(id => _selectionPoses[id].HasRally);
        if (rally.Value != 0)
        {
            var producer = _selectionPoses[rally];
            _rtsOverlay.Rally = _selectionPoses.TryGetValue(producer.RallyTarget, out var target) ? Screen(target) :
                Screen(producer with { Previous = producer.Rally, Current = producer.Rally });
            var offset = _catalog!.Units[producer.UnitType].TaskQueues.FirstOrDefault()?.Exit ?? default;
            var (x, y) = producer.QuarterTurns switch { 1 => (-offset.Y, offset.X), 2 => (-offset.X, -offset.Y), 3 => (offset.Y, -offset.X), _ => (offset.X, offset.Y) };
            var exit = new WorldPosition(producer.Current.X + x, producer.Current.Y + y, producer.Current.Elevation);
            _rtsOverlay.RallyExit = Screen(producer with { Previous = exit, Current = exit });
        }
        if (pointerPoint.HasValue && _armedAction is null && _armedCustom is null && !IsPlacingBuilding &&
            Selected() is { } selectedProducer && IsRallyProducer(selectedProducer.Id))
        {
            var controlled = Controlled();
            if (controlled.Length > 0 && controlled.All(id => IsRallyProducer(id) && !_selectionPoses[id].Construction.Active))
            {
                _rtsOverlay.CustomCursor = null;
                cursor = RtsCursor.Rally;
            }
        }
        if (_armedGlobal is { } global && _globalBindings.TryGetValue(global, out var bindingGlobal))
        {
            cursor = pointerPoint.HasValue ? RtsCursor.Default : RtsCursor.Unavailable;
            _rtsOverlay.CustomCursor = pointerPoint.HasValue ? bindingGlobal.Cursor : null;
        }
        if (OverRtsPanel(_pointer))
        { _rtsOverlay.CustomCursor = null; cursor = _actionButtons.Values.Any(button => button.IsVisibleInTree() && button.Disabled && button.GetGlobalRect().HasPoint(_pointer)) ? RtsCursor.Unavailable : RtsCursor.Default; }
        if (_camera is not null && _matchMenu?.Visible != true && Playfield().HasPoint(_pointer))
        {
            var edge = KeyboardPanDirection() == Vector2I.Zero ? EdgePanDirection(_pointer) : Vector2I.Zero;
            bool cameraDrag = Input.IsMouseButtonPressed(MouseButton.Middle) && !OverRtsPanel(_pointer);
            if (cameraDrag || edge != Vector2I.Zero)
            {
                _rtsOverlay.CustomCursor = null;
                if (cameraDrag) cursor = RtsCursor.CameraPan;
                else if (PlanarCamera.GroundPoint(_camera, Playfield().GetCenter()) is { } focus)
                    (cursor, _rtsOverlay.ScrollDirection) = PlanarCamera.EdgeCursor(edge, focus, new(_mapWidth, _mapDepth),
                        PanDirection(Vector2I.Right), PanDirection(Vector2I.Down));
            }
        }
        _rtsOverlay.Cursor = cursor;
    }
    private void UpdateSelection(float alpha)
    {
        if (_selectionRing is null) return;
        bool isometric = _manifest.Settings.Presentation.Camera == GameCamera.Isometric;
        int count = _selection.Count;
        if (_ringBuffer.Length / 16 < count)
        { Array.Resize(ref _ringBuffer, Math.Max(16, Math.Max(count, _ringBuffer.Length / 8)) * 16); _selectionRing.Multimesh.InstanceCount = _ringBuffer.Length / 16; }
        int ring = 0;
        for (int i = 0; i < _displayCount; i++) if (_selection.Contains(_displayPoses[i].Id))
        {
            var p = _displayPoses[i]; int at = ring++ * 16;
            var type = _catalog!.Units[p.UnitType].WithRotation(p.QuarterTurns);
            float halfWidth = (type.Footprint?.HalfWidth ?? type.Body.HalfWidth) / 1024f;
            float halfHeight = (type.Footprint?.HalfHeight ?? type.Body.HalfHeight) / 1024f;
            var position = _sprites!.DisplayPosition(p, alpha);
            if (isometric)
            {
                if (type.Footprint is not null)
                {
                    // Fit the footprint's corners inside the ellipse so its front arc clears the building.
                    halfWidth *= MathF.Sqrt(2);
                    halfHeight *= MathF.Sqrt(2);
                }
                else if (_catalog.Presentations[p.UnitType].Model is { } model)
                {
                    var definition = _modelCatalog!.Models[model];
                    float scale = (float)(definition.Scale * (_sprites.ObjectScales?.GetValueOrDefault(p.Id, 1) ?? 1));
                    foreach (var part in definition.Parts)
                    {
                        if (part.Parent >= 0) continue;
                        float radius = (float)Math.Max(part.Width, part.Height) * scale / 3;
                        halfWidth = Math.Max(halfWidth, radius);
                        halfHeight = Math.Max(halfHeight, radius);
                    }
                }
                if (p.Flight.Airborne)
                {
                    position.Z = Mathf.Lerp(p.Previous.Y, p.Current.Y, alpha) / 1024f;
                    position.Y = (_displayGrid?.SurfaceElevationAt(p.Current) ?? 0) / 1024f;
                }
            }
            _ringBuffer[at] = (halfWidth + 0.2f) / 0.88f;
            _ringBuffer[at + 10] = (halfHeight + 0.2f) / 0.88f;
            _ringBuffer[at + 5] = 1;
            _ringBuffer[at + 3] = position.X;
            _ringBuffer[at + 7] = position.Y + (isometric ? SpriteWorldView.GroundMarkerHeight : SpriteWorldView.OverlayHeight);
            _ringBuffer[at + 11] = position.Z;
            var color = ConfiguredColor(p.Presentation.Owner) is int configured and > 0 ? PlayerPalette.Marker(configured) : p.Presentation.Owner switch
            {
                1 => new Color(0.6f, 1, 0.6f),
                >= 3 and <= MapScenario.MaximumPlayers => TeamMarkerColor(p.Presentation.Owner),
                _ => new Color(1, 0.35f, 0.6f)
            };
            _ringBuffer[at + 12] = color.R; _ringBuffer[at + 13] = color.G;
            _ringBuffer[at + 14] = color.B; _ringBuffer[at + 15] = 1;
        }
        _selectionRing.Visible = ring > 0; _selectionRing.Multimesh.VisibleInstanceCount = ring;
        if (ring > 0) _selectionRing.Multimesh.Buffer = _ringBuffer;
    }
}
