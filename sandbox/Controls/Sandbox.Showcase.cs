using System;
using Godot;
using System.Linq;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

public partial class Sandbox
{
    private bool HandleShowcaseKey(Key key)
    {
        if (_networkMode != 0) return false;
        if (key is not (Key.F or Key.K or Key.V)) return false;
        if (Selected() is not { } unit) return true;
        if (unit.Presentation.Owner != 1) { _notice = "Чужим юнитам нельзя отдавать приказы."; return true; }
        var type = _catalog!.Units[unit.UnitType];
        if (key == Key.F)
            _session!.Submit(CommandKind.PlayAnimation, entity: unit.Id, animation: type.AnimationIndex(type.Weapons.Count > 0 ? type.Weapons[0].Animation : "fire"), durationTicks: 12);
        else
        {
            string state = key == Key.K ? "damaged" : "swimming";
            if (!type.States.Contains(state)) { _notice = "Это состояние недоступно выбранному юниту."; return true; }
            _session!.Submit(CommandKind.ToggleVisualState, entity: unit.Id, states: type.StateMask(state));
        }
        return true;
    }
    private string ShowcaseLabel(long tick)
    {
        if (_bridges)
        {
            string picked = Selected() is { } selected
                ? _selection.Count > 1 ? $"Выбрано: {_selection.Count}" : _catalog!.Presentations[selected.UnitType].Name
                : "Выберите отряд";
            string crossing = _underpassScenario ? (_pickUnderpassFloor ? "Клики по низине" : "Клики по полотну") :
                BridgeStatus(CrossBridgeId, "Поперечный мост");
            if (Selected() is { UnderBridge: true }) picked += " · под мостом";
            return $"{BridgeStatus(BridgeId, "Основной мост")}\n{crossing}\n{picked}" +
                (_notice.Length == 0 ? "" : "\n" + _notice);

            string BridgeStatus(EntityId id, string name)
            {
                if (!_selectionPoses.TryGetValue(id, out var bridge)) return name;
                string state = _bridgeViews[id].Row switch { 2 => "закрыт", 1 => "повреждён", _ => "открыт" };
                return $"{name} · {bridge.Health}/{_catalog!.Units[bridge.UnitType].MaxHealth} HP · {state}";
            }
        }
        string selection = "Выберите юнита";
        if (Selected() is { } pose)
        {
            uint owner = pose.Presentation.Owner;
            string side = DisplayPlayerName(owner, owner switch
            {
                0 => "Нейтральный объект",
                <= MapScenario.MaximumPlayers => MapScenario.PlayerName((int)owner - 1),
                _ => $"Игрок {owner}"
            });
            selection = (_selection.Count > 1 ? $"Выбрано: {_selection.Count} · " : "") + side + " · " + _catalog!.Presentations[pose.UnitType].Name;
            var type = _catalog.Units[pose.UnitType];
            if (_displayGrid is { } grid && _catalog.Locomotion is { } locomotion)
            {
                int terrain = grid.TerrainAt(pose.Current);
                string ground = locomotion.Terrains[terrain] switch
                { "road" => "бетон", "grass" => "трава", "mud" => "грязь", "water" => "вода", "forest" => "лес", "swamp" => "болото", _ => "горы" };
                string phase = pose.Order.Phase switch { OpenWarfareRTS.Core.Orders.OrderPhase.Moving => "идёт", OpenWarfareRTS.Core.Orders.OrderPhase.Approaching => "сближается",
                    OpenWarfareRTS.Core.Orders.OrderPhase.Withdrawing => "отходит",
                    OpenWarfareRTS.Core.Orders.OrderPhase.Engaging => "бой", OpenWarfareRTS.Core.Orders.OrderPhase.Holding => "держит позицию", _ => "ожидает" };
                string armor = type.Armor switch
                {
                    "Living" => "живой", "Light" => "лёгкая броня", "Mechanical" => "техника",
                    "Building" => "здание", null => "без брони", _ => type.Armor
                };
                string movement = type.Movable ? $"скорость {type.Locomotor.Rules[terrain].Speed * 100.0 / 1024:0.#}%" : "неподвижный";
                selection += $"\nHP {pose.Health}/{type.MaxHealth} · {armor} · {phase} · приказы в очереди {pose.Order.QueuedCount}\nГрунт: {ground} · {movement}";
                if (_rampTerrain is not null) selection += $" · высота {pose.Current.Elevation / 1024f:0.00}";
            }
            if (type.TaskQueues.Count > 0) selection += $"\nПроизводство: {_displayTasks.Take(_displayTaskCount).Count(t => t.Producer == pose.Id)} задач · {type.TaskQueues.Count} очередей";
            selection += "\n" + string.Join(" · ", type.Weapons.Select(m => m.Weapon.MinRange > 0
                ? $"{WeaponName(m.Weapon.Id)} ({m.Weapon.MinRange / 1024.0:0.#}–{m.Weapon.Range / 1024.0:0.#})"
                : $"{WeaponName(m.Weapon.Id)} ({m.Weapon.Range / 1024.0:0.#})"));
            if (_buildings && type.Footprint is { } fp) selection += $"\nFootprint {fp.Width}×{fp.Height} · O — дверь · C/F — визуальные клипы";
            if (pose.TerrainStranded) selection += "\nНет допустимого грунта: ожидает восстановления.";
            for (int i = 0; i < type.States.Count; i++) if ((pose.Presentation.States & (1u << i)) != 0)
                selection += type.States[i] switch { "damaged" => " · повреждён", "working" => " · работает", "destroyed" => " · уничтожен", "swimming" => " · в воде", _ => " · " + type.States[i] };
        }
        string title = _rampTerrain is not null ? "РЕЛЬЕФ" : _buildings ? "ПРОИЗВОДСТВО И ЗДАНИЯ" : "ПОЛИГОН";
        return $"OPENWARFARE RTS  /  {title}\n\n{selection}\n{_displayCount} объектов · тик {tick} · ×{_playbackSpeed:0.###}{(_paused ? " · ПАУЗА" : "")}" +
            (_notice.Length == 0 ? "" : "\n" + _notice);
    }
    private static string WeaponName(string id) => id switch { "rifle" => "автомат", "cannon" => "пушка", "missile" => "ракеты", "grenade" => "граната", "repair" => "ремонт", _ => id };
    private void AddShowcaseFooter()
    {
        var layer = new CanvasLayer { Layer = 2 }; AddChild(layer);
        AddGlobalActionPanel(layer);
        var panel = new PanelContainer { AnchorTop = 1, AnchorBottom = 1, AnchorRight = 1,
            OffsetTop = _buildings ? -230 : -158, OffsetBottom = -18, OffsetLeft = 24, OffsetRight = -24, MouseFilter = Control.MouseFilterEnum.Stop };
        layer.AddChild(panel);
        _rtsPanels.Add(panel);
        var margin = new MarginContainer(); foreach (string side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, 10);
        panel.AddChild(margin); var column = new VBoxContainer(); margin.AddChild(column);
        AddCommandPanel(column);
        var row = new HBoxContainer(); column.AddChild(row);
        AddOrderButtons(row);
        if (_buildings) AddBuildingTools(column);
        else if (_underpassScenario) AddFootprintView();
        var label = new Label { Text = _underpassScenario
            ? "U — выбрать полотно или низину. ПКМ — идти. H — удерживать позицию. F8 — сменить сторону. R — сброс."
            : _bridges
            ? "ПКМ — идти, в том числе на мост. H — удерживать позицию. A + ЛКМ по мосту — атака. ПКМ инженером по руинам — ремонт. R — сброс."
            : "Tab / Shift+Tab — тип · Q–Y — действия · ПКМ по способности — авто · Shift — 5 заказов · ПКМ по заказу — повтор · очередь: ЛКМ −1 / Shift −5 / ПКМ всё" };
        label.AddThemeFontSizeOverride("font_size", 12); column.AddChild(label);
    }

    private void AddOrderButtons(Container row)
    {
        if (_terminal is not null)
        {
            Add(UnitActionKind.AttackMove, "A", "A → атаковать цель или двигаться с боем", "order-attack-move");
            Add(UnitActionKind.Stop, "S", "S → остановить и очистить очередь", "order-stop");
            Add(UnitActionKind.Defend, "D", "D → охранять точку или сопровождать объект", "order-defend");
            Add(UnitActionKind.ForceFire, "F", "F → непрерывный огонь по точке или объекту", "order-force-fire");
            Add(UnitActionKind.Patrol, "G", "G → патрулировать · Shift+ЛКМ добавляет точки", "order-patrol");
            Add(UnitActionKind.Enter, "Enter", "Enter → войти в транспорт или здание", "action-load");
            Add(UnitActionKind.ReturnToBase, "J", "J → вернуться на площадку для обслуживания", "action-rally");
            Add(UnitActionKind.Land, "L", "L → выбрать место посадки VTOL", "action-deploy");
            Add(UnitActionKind.ReloadDrone, "", "Вернуть дрон для перезарядки", "action-upgrade");
        }
        else
        {
            Add(UnitActionKind.Move, "M · Идти", "M → указать место");
            Add(UnitActionKind.AttackMove, "A · Атаковать / идти", "A → атаковать цель или двигаться с боем");
            if (!_bridges) Add(UnitActionKind.Enter, "Enter · Войти", "Enter → войти в транспорт или здание");
            Add(UnitActionKind.Stop, "S · Стоп", "S → остановить и очистить очередь");
            Add(UnitActionKind.Defend, "D · Охранять", "D → охранять точку или сопровождать объект");
            Add(UnitActionKind.ForceFire, "F · Принудительный огонь", "F → непрерывный огонь по точке или объекту");
            Add(UnitActionKind.Patrol, "G · Патруль", "G → патрулировать · Shift+ЛКМ добавляет точки");
            if (!_bridges)
            {
                Add(UnitActionKind.ReturnToBase, "J · На базу", "Вернуться на площадку для обслуживания");
                Add(UnitActionKind.Land, "L · Посадка", "L → выбрать место посадки VTOL");
                Add(UnitActionKind.ReloadDrone, "Отозвать дрон", "Вернуть дрон с частичным боезапасом. Перезарядка начнётся автоматически рядом с остановившимся оператором.");
            }
            Add(UnitActionKind.HoldPosition, "H · Удерживать", "H → удерживать позицию");
        }

        void Add(UnitActionKind kind, string text, string tooltip, string? icon = null)
        {
            void Activate() => ActivateAction(kind == UnitActionKind.Enter ? DefaultBoardingAction() : kind,
                Input.IsPhysicalKeyPressed(Key.Shift));
            var button = icon is null ? TerminalButton(text, tooltip, Activate) : HudTile(HudGlyph(icon), tooltip, text);
            if (icon is null) button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            else
            {
                button.TooltipText = tooltip;
                button.Pressed += Activate;
            }
            _actionButtons.Add(kind, button);
            row.AddChild(button);
        }
    }
}
