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
    internal readonly record struct Binding(UnitStance Stance, Key Key, string Label, string Icon);

    private static readonly Binding[] Bindings =
    [
        new(UnitStance.Aggressive, Key.A, "Преследовать", "stance-aggressive"),
        new(UnitStance.Defensive, Key.S, "Охранять зону", "stance-defensive"),
        new(UnitStance.MaintainFormation, Key.D, "Держать строй", "stance-maintain-formation"),
        new(UnitStance.ReturnFire, Key.F, "Ответный огонь", "stance-return-fire"),
        new(UnitStance.HoldFire, Key.G, "Не атаковать", "stance-hold-fire")
    ];

    private readonly Dictionary<UnitStance, Button> _buttons = [];
    private readonly Container _row;
    private readonly Color _activeColor;
    internal IReadOnlyDictionary<UnitStance, Button> Buttons => _buttons;

    internal StancePanel(Container row, Func<Binding, Button> createButton, Action<UnitStance> issue, Color activeColor)
    {
        _row = row;
        _activeColor = activeColor;
        foreach (var binding in Bindings)
        {
            var button = createButton(binding);
            button.Disabled = true;
            button.Pressed += () => issue(binding.Stance);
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

    internal static UnitStance? ForKey(Key key)
    {
        foreach (var binding in Bindings)
            if (binding.Key == key) return binding.Stance;
        return null;
    }

    internal static bool TryCommand(UnitStance stance, IEnumerable<EntityPose> recipients, out WorldCommand command)
    {
        var ids = recipients.Select(pose => pose.Id).ToArray();
        command = ids.Length == 0 ? default : SimulationSession.StanceCommand(new EntitySet(ids), stance);
        return ids.Length != 0;
    }
}
