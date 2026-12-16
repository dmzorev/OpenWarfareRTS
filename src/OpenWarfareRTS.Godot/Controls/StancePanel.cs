using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class StancePanel
{
    internal readonly record struct Binding(UnitStance Stance, string Shortcut, string LabelKey, string Icon)
    {
        internal string Label => Loc.Text(LabelKey);
    }

    internal static IReadOnlyList<Binding> Standard =>
    [
        new(UnitStance.Aggressive, "stance-aggressive", "stances.pursue", "stance-aggressive"),
        new(UnitStance.Defensive, "stance-defensive", "stances.guard-area", "stance-defensive"),
        new(UnitStance.MaintainFormation, "stance-maintain-formation", "stances.hold-formation", "stance-maintain-formation"),
        new(UnitStance.ReturnFire, "stance-return-fire", "stances.return-fire", "stance-return-fire"),
        new(UnitStance.HoldFire, "stance-hold-fire", "stances.hold-fire", "stance-hold-fire")
    ];

    private readonly Dictionary<UnitStance, Button> _buttons = [];
    private readonly Container _row;
    private readonly Color _activeColor;
    internal IReadOnlyDictionary<UnitStance, Button> Buttons => _buttons;

    internal StancePanel(Container row, Func<Binding, Button> createButton, OrderActions actions, Color activeColor)
    {
        _row = row;
        _activeColor = activeColor;
        foreach (var binding in actions.Bindings)
        {
            var button = createButton(binding);
            button.Disabled = true;
            button.Pressed += () => actions.SetStance(binding.Stance);
            _buttons.Add(binding.Stance, button);
            row.AddChild(button);
        }
    }

    internal bool Refresh(IEnumerable<EntityPose> recipients, bool hideWhenUnavailable = false)
    {
        UnitStance? common = null;
        bool mixed = false;
        foreach (var pose in recipients)
        {
            if (common is { } stance && stance != pose.Stance)
            {
                mixed = true;
                break;
            }
            common = pose.Stance;
        }
        if (hideWhenUnavailable) _row.Visible = common.HasValue;
        foreach (var (stance, button) in _buttons)
        {
            button.Disabled = common is null;
            button.Modulate = !mixed && common == stance ? _activeColor : Colors.White;
        }
        return mixed;
    }
}
