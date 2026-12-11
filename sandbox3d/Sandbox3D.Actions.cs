using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private readonly record struct ActionRecipient(EntityPose Pose, WeaponPose? Mount, WeaponDefinition? Weapon,
        long CooldownUntil = 0, int CooldownTicks = 0)
    {
        public bool Automatic => Mount?.AutoCast ?? Pose.Supply.Automatic;
        public long ReadyTick => Mount?.ReadyTick ?? CooldownUntil;
        public int Recovery => Weapon?.CooldownTicks ?? CooldownTicks;
        public bool Ready(long tick) => ReadyTick <= tick && (Mount is not { } mount ||
            !mount.Busy && !Pose.TerrainStranded && Pose.Guide?.Kind != UnitActionKind.Ability);
    }

    private readonly Dictionary<ActionCard, (Button Button, ProgressBar Cooldown)> _actionButtons = [];
    private HBoxContainer _actionRow = null!;
    private VBoxContainer _superweaponRow = null!;
    private ActionCard? _armedAbility;
    private WeaponPose[] _actionWeapons = [];
    private int _actionWeaponCount, _actionTickRate;
    private long _actionTick = -1;
    private uint _actionViewer;
    private bool _actionLowPower;
    private readonly Dictionary<(EntityId, int), long> _abilityCooldowns = [];
    private long _actionSelectionRevision = -1;
    private ActionCard? _lastArmedAbility;

    private void CreateSuperweaponPanel(VBoxContainer panel)
    {
        panel.AddChild(TerminalStyle.Heading("СУПЕРОРУЖИЕ"));
        _superweaponRow = new VBoxContainer { Name = "GlobalActions" };
        panel.AddChild(_superweaponRow);
    }

    private IEnumerable<ActionCard> SelectedActions() => AvailableActions(_selection.Snapshot(), global: false);

    private IEnumerable<ActionCard> AvailableActions(IEnumerable<EntityId> candidates, bool global) => candidates
        .Where(OwnsActor)
        .Where(id => !global || !_actors[id].Pose.Construction.Active)
        .Select(id => _actors[id].Type)
        .Distinct()
        .Order()
        .SelectMany(type => ActionCard.ForType(_baseCatalog, type, global))
        .Where(card => card.Ability.Kind is AbilityKind.Harvest or AbilityKind.Recon or AbilityKind.Build ||
            card.Ability.Kind == AbilityKind.Weapon)
        .DistinctBy(card => (card.Ability.Id, card.Ability.Kind, card.Ability.GroundTarget, card.Effect))
        .OrderBy(card => card.Binding.Order)
        .ThenBy(card => card.Binding.Id, StringComparer.Ordinal);

    private IEnumerable<ActionRecipient> ActionRecipients(ActionCard card)
    {
        IEnumerable<EntityId> candidates = card.Global ? _actors.Keys.OrderBy(id => id.Value) : _selection.Snapshot();
        foreach (var id in candidates)
        {
            if (!_actors.TryGetValue(id, out var actor) || actor.Owner != _player) continue;
            var pose = actor.Pose;
            var type = _baseCatalog.Units[pose.UnitType];
            if (pose.Carrier != default || pose.Upgrade.Active && type.Movable ||
                !ActionCard.Supports(_baseCatalog, card.UnitType, card.Ability, pose, card.Global)) continue;
            if (card.Ability.Kind == AbilityKind.Weapon && type.Economy?.DisableWeapons == true && _actionLowPower) continue;
            int index = 0;
            while (type.Abilities[index].Id != card.Ability.Id) index++;
            var action = type.Abilities[index];
            if (action.Kind != AbilityKind.Weapon)
            {
                yield return new(pose, null, null, _abilityCooldowns.GetValueOrDefault((pose.Id, index)), action.CooldownTicks);
                continue;
            }
            if (ActionCard.MountedPose(type, pose, action, _actionWeapons.AsSpan(0, _actionWeaponCount)) is { } mount &&
                type.MountEnabled(mount.Mount, pose.Upgrade, pose.Submergence.Depth >= 0.75f))
                yield return new(pose, mount, type.Weapons[mount.Mount].Weapon);
        }
    }

    private void UpdateActionHud(FrameExchange.FrameLease frame)
    {
        if (_actionTick == frame.Tick && _actionViewer == frame.Viewer && _actionSelectionRevision == _selection.Revision &&
            _lastArmedAbility == _armedAbility) return;
        _actionSelectionRevision = _selection.Revision;
        if (_actionTick != frame.Tick || _actionViewer != frame.Viewer)
        {
            _actionTick = frame.Tick;
            _actionViewer = frame.Viewer;
            _actionLowPower = false;
            foreach (var player in frame.Players)
                if (player.Id == _player) _actionLowPower = player.LowPower;
            _actionTickRate = frame.TickRate;
            _actionWeaponCount = frame.Weapons.Length;
            if (_actionWeapons.Length < _actionWeaponCount) Array.Resize(ref _actionWeapons, _actionWeaponCount);
            frame.Weapons.CopyTo(_actionWeapons);
            _abilityCooldowns.Clear();
            foreach (var cooldown in frame.AbilityCooldowns)
                _abilityCooldowns.Add((cooldown.Actor, cooldown.Ability), cooldown.ReadyTick);
        }
        var cards = SelectedActions().Concat(AvailableActions(_actors.Keys, global: true)).ToArray();
        if (!cards.SequenceEqual(_actionButtons.Keys))
        {
            foreach (var (button, _) in _actionButtons.Values)
            {
                var column = button.GetParent();
                column.GetParent().RemoveChild(column);
                column.QueueFree();
            }
            _actionButtons.Clear();
            foreach (var card in cards) AddActionButton(card);
        }
        _actionRow.Visible = cards.Any(card => !card.Global);
        _superweaponPanel.Visible = cards.Any(card => card.Global);
        if (_armedAbility is { } armed && (!cards.Contains(armed) || !ActionRecipients(armed).Any(ReadyForAction)))
        {
            CancelAbility();
            UpdateStatus();
        }
        _lastArmedAbility = _armedAbility;

        foreach (var (card, controls) in _actionButtons)
        {
            var recipients = ActionRecipients(card).ToArray();
            bool ready = recipients.Any(ReadyForAction);
            int automatic = CanToggle(card) ? recipients.Count(entry => entry.Automatic) : 0;
            var cooldown = ready ? default : recipients.Where(entry => entry.ReadyTick > _actionTick)
                .OrderBy(entry => entry.ReadyTick).FirstOrDefault();
            long remaining = Math.Max(0, cooldown.ReadyTick - _actionTick);
            string key = ActionKey(card) == Key.None ? "" : $" · {card.Binding.Hotkey}";
            string auto = automatic == 0 ? "" : automatic == recipients.Length ? " · авто" : " · частично авто";
            controls.Button.Text = card.Binding.Label + key + auto +
                (card.Global && remaining > 0 ? $" · {remaining / (double)_actionTickRate:0.0} с" : "");
            controls.Button.Disabled = recipients.Length == 0 || !ready && !CanToggle(card);
            controls.Button.Modulate = _armedAbility == card ? new Color("#72e5f4") :
                automatic > 0 ? new Color("#a6efa2") : Colors.White;
            controls.Button.TooltipText = ActionHint(card);
            if (!ready && _actionLowPower && _baseCatalog.Units[card.UnitType].Economy?.DisableWeapons == true &&
                card.Ability.Kind == AbilityKind.Weapon) controls.Button.TooltipText += "\nТребуется энергия";
            if (CanToggle(card)) controls.Button.TooltipText += "\nПКМ — переключить автоматическое действие";
            if (remaining > 0)
                controls.Button.TooltipText += $"\nГотовность через {remaining / (double)_actionTickRate:0.0} с";
            else if (!ready && recipients.Length > 0)
                controls.Button.TooltipText += "\nЗанято";
            controls.Cooldown.Visible = remaining > 0;
            controls.Cooldown.Value = cooldown.Recovery > 0
                ? Math.Clamp(100.0 - 100.0 * remaining / cooldown.Recovery, 0, 100) : 0;
        }
    }

    private static bool CanToggle(ActionCard card) => !card.Global &&
        (card.Ability.Kind == AbilityKind.Harvest || card.Effect == WeaponEffect.Repair);

    private static string ActionHint(ActionCard card) => card.Ability.Kind switch
    {
        AbilityKind.Harvest => "Выберите шахту или центр снабжения",
        AbilityKind.Build => "Выберите свой проект или фундамент",
        AbilityKind.Recon => "Укажите область разведки",
        _ when card.Effect == WeaponEffect.Repair => "Выберите повреждённую дружественную технику",
        _ when card.Ability.GroundTarget => "Укажите точку удара",
        _ => "Выберите цель"
    };

    private void AddActionButton(ActionCard card)
    {
        var column = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var button = new Button { FocusMode = Control.FocusModeEnum.None, AccessibilityName = card.Binding.Label };
        if (card.Binding.Icon is { } icon) button.Icon = GD.Load<Texture2D>(icon);
        var cooldown = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new(0, 4) };
        button.Pressed += () => ArmAbility(card);
        button.GuiInput += input =>
        {
            if (!CanToggle(card) || button.Disabled || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }) return;
            ToggleAbility(card);
            button.AcceptEvent();
        };
        column.AddChild(button);
        column.AddChild(cooldown);
        Container row = card.Global ? _superweaponRow : _actionRow;
        row.AddChild(column);
        _actionButtons.Add(card, (button, cooldown));
    }

    private Key ActionKey(ActionCard card)
    {
        var key = ActionCard.Hotkey(card.Binding.Hotkey);
        if (key is Key.A or Key.D or Key.F or Key.G or Key.H or Key.M or Key.S or Key.Space or Key.Escape or Key.F8 ||
            key is >= Key.Key1 and <= Key.Key9) return Key.None;
        foreach (var candidate in _actionButtons.Keys)
        {
            if (candidate == card) return key;
            if (ActionCard.Hotkey(candidate.Binding.Hotkey) == key) return Key.None;
        }
        return Key.None;
    }

    private bool HandleAbilityKey(Key code)
    {
        if (code == Key.None) return false;
        foreach (var card in _actionButtons.Keys)
            if (ActionKey(card) == code)
            {
                ArmAbility(card);
                return true;
            }
        return false;
    }

    private bool ReadyForAction(ActionRecipient recipient) => recipient.Ready(_actionTick);

    private bool CancelAbility()
    {
        if (_armedAbility is null) return false;
        _armedAbility = null;
        _baseNotice = "";
        return true;
    }

    private void ArmAbility(ActionCard card)
    {
        if (!ActionRecipients(card).Any(ReadyForAction)) return;
        CancelPlacement();
        CancelDrag();
        _groundAction = null;
        _baseNotice = "";
        _armedAbility = card;
        UpdateStatus();
    }

    private void ToggleAbility(ActionCard card)
    {
        var recipients = ActionRecipients(card).ToArray();
        if (recipients.Length == 0) return;
        SubmitCommand(CommandKind.SetAutoCast, recipients: new(recipients.Select(entry => entry.Pose.Id)),
            action: card.Ability.Id, enabled: !recipients.All(entry => entry.Automatic));
    }

    private bool ValidAbilityTarget(ActionCard card, ActionRecipient recipient, ActorView target)
    {
        if (target.Pose.Id == recipient.Pose.Id || target.Pose.Carrier != default) return false;
        var type = _baseCatalog.Units[target.Type];
        uint owner = recipient.Pose.Presentation.Owner;
        if (card.Ability.Kind == AbilityKind.Harvest)
        {
            if (target.Pose.Construction.Active) return false;
            return type.Supply?.Role switch
            {
                SupplyRole.Mine => (target.Owner == 0 || target.Owner == owner) && target.Pose.Supply.Amount > 0,
                SupplyRole.Depot => target.Owner == owner &&
                    _baseCatalog.Units[recipient.Pose.UnitType].DroneEscort?.Role != DroneEscortRole.Supply,
                _ => false
            };
        }
        if (card.Ability.Kind == AbilityKind.Build)
            return target.Owner == owner && target.Pose.Construction.Active;
        if (recipient.Weapon is not { } weapon || type.Destruction == DestructionPolicy.Invulnerable ||
            !weapon.CanTarget(type.TargetCategories) || weapon.Modifier(type.Armor) <= 0) return false;
        return card.Effect == WeaponEffect.Repair ? target.Owner == owner && target.Pose.Health < type.MaxHealth :
            target.Owner != owner;
    }

    private EntityId AbilityTarget(ActionCard card, EntityId target, WorldPosition? point) =>
        card.Ability.GroundTarget ? default :
        card.Ability.Kind == AbilityKind.Build && target == default ? PickProject(point)?.Id ?? default : target;

    private bool ValidAbilityAim(ActionCard card, ActionRecipient caster, EntityId target, WorldPosition? point)
    {
        if (card.Ability.GroundTarget)
        {
            if (point is not { } ground || ground.X < 0 || ground.Y < 0 ||
                ground.X >= SiteGrid.Width * SiteGrid.CellSize || ground.Y >= SiteGrid.Height * SiteGrid.CellSize) return false;
            return card.Ability.Kind == AbilityKind.Recon || caster.Weapon is { } weapon &&
                (_baseCatalog.Units[caster.Pose.UnitType].Movable ||
                MovementMath.DistanceSquared(caster.Pose.Current, ground) <= (long)weapon.Range * weapon.Range);
        }
        if (_actors.TryGetValue(target, out var actor)) return ValidAbilityTarget(card, caster, actor);
        return card.Ability.Kind == AbilityKind.Build && target != default && _projects.Any(project => project.Id == target);
    }

    private bool CanTargetWithAbility(ActionCard card, EntityId target, WorldPosition? point = null)
    {
        target = AbilityTarget(card, target, point);
        return ActionRecipients(card).Any(entry => ReadyForAction(entry) && ValidAbilityAim(card, entry, target, point));
    }

    private ActionCard? ContextHarvest(EntityId target)
    {
        if (_baseMatch is null || !_actors.TryGetValue(target, out var actor) ||
            _baseCatalog.Units[actor.Type].Supply?.Role != SupplyRole.Mine)
            return null;
        foreach (var card in SelectedActions())
            if (card.Ability.Kind == AbilityKind.Harvest && CanTargetWithAbility(card, target)) return card;
        return null;
    }

    private bool SubmitAbility(ActionCard card, EntityId target, WorldPosition? point = null)
    {
        target = AbilityTarget(card, target, point);
        var available = ActionRecipients(card).Where(entry => ReadyForAction(entry) && ValidAbilityAim(card, entry, target, point))
            .Select(entry => entry.Pose.Id);
        var ids = (card.Global ? available.Take(1) : available).ToArray();
        if (ids.Length == 0) return false;
        SubmitCommand(CommandKind.UseAbility, card.Ability.GroundTarget ? point!.Value : default,
            recipients: new(ids), targetEntity: target, action: card.Ability.Id);
        _overlay.Orders.Reveal();
        _baseNotice = "";
        return true;
    }

    private void ConfirmAbility(ActionCard card, EntityId target, WorldPosition? point)
    {
        if (SubmitAbility(card, target, point)) _armedAbility = null;
        else _baseNotice = "Выберите допустимую цель действия";
        UpdateStatus();
    }
}
