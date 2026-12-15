using Godot;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private readonly Dictionary<ActionCard, (Button Button, ProgressBar Cooldown)> _actionButtons = [];
    private GridContainer _actionRow = null!;
    private readonly Dictionary<ActionCard, Label> _actionBadges = [];
    private ActionCard? _armedAbility;
    private readonly ActionAvailability _availability = new();
    private long _actionSelectionRevision = -1;
    private ActionCard? _lastArmedAbility;

    private IEnumerable<ActionCard> SelectedActions() => AvailableActions(_selection.Snapshot(), global: false);

    private IEnumerable<ActionCard> AvailableActions(IEnumerable<EntityId> candidates, bool global) => candidates
        .Where(OwnsActor)
        .Where(id => !global || !_actors[id].Pose.Construction.Active)
        .Select(id => _actors[id].Type)
        .Distinct()
        .Order()
        .SelectMany(type => ActionCard.ForType(_baseCatalog, type, global))
        .Where(card => card.Ability.Kind is AbilityKind.Harvest or AbilityKind.Recon or AbilityKind.Build or AbilityKind.Capture ||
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
            if (ActionCard.Supports(_baseCatalog, card.UnitType, card.Ability, pose, card.Global) &&
                _availability.Recipient(type, pose, card.Ability.Id) is { } recipient) yield return recipient;
        }
    }

    private void UpdateActionHud(FrameExchange.FrameLease frame)
    {
        if (_availability.Tick == frame.Tick && _availability.Viewer == frame.Viewer && _actionSelectionRevision == _selection.Revision &&
            _lastArmedAbility == _armedAbility) return;
        _actionSelectionRevision = _selection.Revision;
        if (_availability.Tick != frame.Tick || _availability.Viewer != frame.Viewer) _availability.Update(frame);
        var cards = SelectedActions().Concat(AvailableActions(_actors.Keys, global: true)).ToArray();
        if (!cards.SequenceEqual(_actionButtons.Keys))
        {
            foreach (var (button, _) in _actionButtons.Values)
            {
                button.GetParent().RemoveChild(button);
                button.QueueFree();
            }
            _actionButtons.Clear();
            _actionBadges.Clear();
            foreach (var card in cards) AddActionButton(card);
        }
        if (_cargoPanel.Refresh(this, ProductIcon)) _hud.Layout(_rightHud);
        _unload.Visible = CanIssueOrder(UnitActionKind.Unload);
        _actionRow.Visible = _unload.Visible || cards.Any(card => !card.Global);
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
            var status = _availability.Status(recipients);
            bool ready = status.Ready > 0;
            int automatic = CanToggle(card) ? recipients.Count(entry => entry.Automatic) : 0;
            long remaining = status.Remaining;
            var shortcut = ActionKey(card);
            string key = shortcut == Key.None ? "" : $" · {shortcut}";
            string auto = automatic == 0 ? "" : automatic == recipients.Length ? " · авто" : " · частично авто";
            _actionBadges[card].Text = remaining > 0 ? $"{remaining / (double)_availability.TickRate:0.0}с" :
                (automatic > 0 ? "↻ " : "") + (shortcut == Key.None ? "" : shortcut.ToString());
            controls.Button.Disabled = recipients.Length == 0 || !ready && !CanToggle(card);
            controls.Button.Modulate = _armedAbility == card ? new Color("#72e5f4") :
                automatic > 0 ? new Color("#a6efa2") : Colors.White;
            controls.Button.TooltipText = card.Binding.Label + key + auto + "\n" + ActionHint(card);
            if (!ready && _availability.LowPower(_player) && _baseCatalog.Units[card.UnitType].Economy?.DisableWeapons == true &&
                card.Ability.Kind == AbilityKind.Weapon) controls.Button.TooltipText += "\nТребуется энергия";
            if (CanToggle(card)) controls.Button.TooltipText += "\nПКМ — переключить автоматическое действие";
            if (remaining > 0)
                controls.Button.TooltipText += $"\nГотовность через {remaining / (double)_availability.TickRate:0.0} с";
            else if (!ready && recipients.Length > 0)
                controls.Button.TooltipText += "\nЗанято";
            controls.Cooldown.Visible = remaining > 0;
            controls.Cooldown.Value = status.Duration > 0
                ? Math.Clamp(100.0 - 100.0 * remaining / status.Duration, 0, 100) : 0;
        }
    }

    private static bool CanToggle(ActionCard card) => !card.Global &&
        (card.Ability.Kind is AbilityKind.Harvest or AbilityKind.Build || card.Effect == WeaponEffect.Repair);

    private static string ActionHint(ActionCard card) => card.Ability.Kind switch
    {
        AbilityKind.Capture => "Выберите чужое здание для захвата",
        AbilityKind.Harvest => "Выберите шахту или центр снабжения",
        AbilityKind.Build => "Выберите свой проект или фундамент",
        AbilityKind.Recon => "Укажите область разведки",
        _ when card.Effect == WeaponEffect.Repair => "Выберите повреждённую дружественную технику",
        _ when card.Ability.GroundTarget => "Укажите точку удара",
        _ => "Выберите цель"
    };

    private void AddActionButton(ActionCard card)
    {
        var button = HudTiles.HudTile(_tiles.ActionIcon(card.Binding), card.Binding.Label,
            size: card.Global ? 52 : 44, iconWidth: card.Global ? 26 : 22);
        _actionBadges.Add(card, HudTiles.AddHudBadge(button));
        var cooldown = HudTiles.AddHudProgress(button);
        button.Pressed += () => ArmAbility(card);
        button.GuiInput += input =>
        {
            if (!CanToggle(card) || button.Disabled || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }) return;
            ToggleAbility(card);
            button.AcceptEvent();
        };
        Container row = card.Global ? _superweaponPanel : _actionRow;
        row.AddChild(button);
        _actionButtons.Add(card, (button, cooldown));
    }

    private Key ActionKey(ActionCard card)
    {
        var key = ActionCard.Hotkey(card.Binding.Hotkey);
        if (key is Key.A or Key.D or Key.F or Key.G or Key.H or Key.M or Key.S or Key.Space or Key.Escape or Key.F8 ||
            key is >= Key.Key1 and <= Key.Key9) return Key.None;
        foreach (var candidate in _actionButtons.Keys)
        {
            if (candidate == card)
            {
                if (key != Key.Q || !_unload.Visible) return key;
                return _actionButtons.Keys.Any(c => ActionCard.Hotkey(c.Binding.Hotkey) == Key.W) ? Key.None : Key.W;
            }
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

    private bool ReadyForAction(ActionRecipient recipient) => recipient.Ready(_availability.Tick);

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
        var type = _baseCatalog.Units[recipient.Pose.UnitType];
        var ability = recipient.Pose.UnitType == card.UnitType ? card.Ability :
            type.Abilities.First(candidate => candidate.Id == card.Ability.Id);
        return Orders.Targets.AbilityTarget(ability, type, target.Pose, recipient.Pose.Presentation.Owner);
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

    private bool CanTargetWithAbility(ActionCard card, EntityId target, WorldPosition? point = null, ContactKnowledge? radar = null)
    {
        if (target == default && radar is { } mark && !card.Ability.GroundTarget && card.Ability.Kind != AbilityKind.Build)
            return ActionRecipients(card).Any(entry => ReadyForAction(entry) && Orders.Contacts.CanUse(entry.Pose.Id, mark, card.Ability));
        target = AbilityTarget(card, target, point);
        return ActionRecipients(card).Any(entry => ReadyForAction(entry) && ValidAbilityAim(card, entry, target, point));
    }

    private ActionCard? ContextCapture(EntityId target)
    {
        if (_baseMatch is null || !_actors.TryGetValue(target, out var actor) ||
            _baseCatalog.Units[actor.Type].Capturable is null || actor.Owner == _player) return null;
        foreach (var card in SelectedActions())
            if (card.Ability.Kind == AbilityKind.Capture && CanTargetWithAbility(card, target)) return card;
        return null;
    }

    private ActionCard? ContextHarvest(EntityId target)
    {
        if (_baseMatch is null || !_actors.TryGetValue(target, out var actor) ||
            !Orders.Targets.HarvestTarget(actor.Pose, _player, mineOnly: false))
            return null;
        foreach (var card in SelectedActions())
            if (card.Ability.Kind == AbilityKind.Harvest && CanTargetWithAbility(card, target)) return card;
        return null;
    }

    private bool SubmitAbility(ActionCard card, EntityId target, WorldPosition? point = null, bool queued = false)
    {
        target = AbilityTarget(card, target, point);
        var available = ActionRecipients(card).Where(entry => ReadyForAction(entry) && ValidAbilityAim(card, entry, target, point))
            .Select(entry => entry.Pose.Id);
        var ids = (card.Global ? available.Take(1) : available).ToArray();
        if (ids.Length == 0) return false;
        SubmitCommand(CommandKind.UseAbility, card.Ability.GroundTarget ? point!.Value : default,
            recipients: new(ids), targetEntity: target, action: card.Ability.Id, queued: queued);
        _overlay.Orders.Reveal();
        _baseNotice = "";
        return true;
    }

    private void ConfirmAbility(ActionCard card, EntityId target, WorldPosition? point, ContactKnowledge? radar, bool queued)
    {
        if (target == default && radar is { } mark && Orders.Contacts.SubmitAbility(mark, card.Ability,
            ActionRecipients(card).Where(ReadyForAction).Select(entry => entry.Pose.Id), queued))
        {
            _armedAbility = null;
            _overlay.Orders.Reveal();
            _baseNotice = "";
        }
        else if (SubmitAbility(card, target, point, queued && card.Ability.Kind is (AbilityKind.Capture or AbilityKind.Build))) _armedAbility = null;
        else _baseNotice = "Выберите допустимую цель действия";
        UpdateStatus();
    }
}
