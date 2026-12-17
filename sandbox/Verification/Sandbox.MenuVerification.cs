using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private bool _verifyMenu;
    private string? _menuCaptures;
    private async Task VerifyMenuFlow()
    {
        try
        {
            var screen = _matchSetup!;
            void Click(string name) => ((Button)screen.FindChild(name, owned: false)).EmitSignal(Button.SignalName.Pressed);
            void Choose(string name, int value)
            {
                var option = (OptionButton)screen.FindChild(name, owned: false); option.Select(value); option.EmitSignal(OptionButton.SignalName.ItemSelected, value);
            }
            void Back(string page)
            {
                var node = screen.FindChild(page + "Page", owned: false);
                var button = Descendants(node).OfType<Button>().First(b => b.Text == "‹ Назад"); button.EmitSignal(Button.SignalName.Pressed);
            }
            CheckSkirmish(_session is null && screen.MainPageVisible && _menuBattle is not null,
                "Main menu did not start its own spectator session.");
            ulong deadline = Time.GetTicksMsec() + 5000;
            while (_menuBattle!.DisplayTick < 1 && Time.GetTicksMsec() < deadline)
                await ToSignal(GetTree().CreateTimer(0.025), SceneTreeTimer.SignalName.Timeout);
            CheckSkirmish(_menuBattle.SpriteCount > 0 && _menuBattle.DisplayTick > 0, "Main menu did not render a running battle.");
            var camera = GetViewport().GetCamera3D();
            var cameraPosition = camera.Position;
            foreach (var button in new[] { MouseButton.Left, MouseButton.Right, MouseButton.Middle, MouseButton.WheelUp })
            {
                var input = new InputEventMouseButton { Pressed = true, Position = new(1010, 420), ButtonIndex = button };
                _Input(input);
                _UnhandledInput(input);
            }
            CheckSkirmish(camera.Name == "MenuBattleCamera" && camera.Position == cameraPosition && !_pointerDown && _selected == default,
                "Map input reached the spectator session.");
            await CaptureMenu("main");
            if (_menuCaptures is not null && DisplayServer.GetName() != "headless")
            {
                var otherBase = new Vector3(53.5f, 0, 24.5f);
                bool AtOtherBase() => camera.Position.X - camera.Basis.Z.X * 72 > otherBase.X - 7 &&
                    camera.UnprojectPosition(otherBase).X > GetViewport().GetVisibleRect().Size.X * 0.53f;
                deadline = Time.GetTicksMsec() + 40000;
                while (!AtOtherBase() && Time.GetTicksMsec() < deadline)
                    await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
                CheckSkirmish(AtOtherBase(), $"Spectator camera did not move to the other base by tick {_menuBattle.DisplayTick}.");
                await CaptureMenu("opposing-base");
            }
            VerifyMenuBattleScenario();
            Click("MainSkirmish"); Click("ChooseMap"); await CaptureMenu("maps"); Click("SelectMap1");
            Choose("Role2", 1); Choose("Role3", 1); Choose("Role4", 1); Choose("Team1", 1); Choose("Team2", 1);
            var colors = (OptionButton)screen.FindChild("Color1", owned: false);
            var popup = colors.GetPopup();
            CheckSkirmish(colors.Selected == 0 && colors.GetItemId(0) == MatchSeat.RandomColor &&
                colors.ItemCount == 17 && colors.GetItemText(PlayerPalette.Black) == "" && popup.GetItemTooltip(PlayerPalette.Black) == "Чёрный" &&
                Enumerable.Range(0, colors.ItemCount).All(i => colors.GetItemIcon(i) is not null &&
                    !popup.IsItemRadioCheckable(i) && !popup.IsItemCheckable(i) && !colors.IsItemDisabled(i)),
                "The lobby palette should default to Random and show swatches without radio buttons.");
            Choose("Color2", 2); Choose("Color4", 4); Choose("Role4", 2);
            colors = (OptionButton)screen.FindChild("Color1", owned: false);
            CheckSkirmish(colors.IsItemDisabled(2) && colors.GetItemIcon(2) == PlayerPalette.Swatch(2, muted: true) &&
                !colors.IsItemDisabled(4) && colors.GetItemIcon(4) == PlayerPalette.Swatch(4),
                "The palette should mute occupied colors and restore freed colors.");
            if (_menuCaptures is not null && DisplayServer.GetName() != "headless")
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                colors.ShowPopup();
                await CaptureMenu("lobby-colors");
                colors.GetPopup().Hide();
            }
            Choose("Color1", 2);
            CheckSkirmish(colors.Selected == 0, "A disabled color was selected.");
            Choose("Color1", 4);
            Choose("Role4", 1);
            CheckSkirmish(screen.Options.Seats[0].ColorFor(0) == 4 && screen.Options.Seats[3].ColorFor(3) == MatchSeat.RandomColor,
                "Reopening a seat overrode a selected color.");
            Choose("Role4", 2); Choose("Color1", PlayerPalette.Black);
            Choose("Start1", 1);
            CheckSkirmish(((OptionButton)screen.FindChild("Start2", owned: false)).Selected == 0, "Occupied starts did not swap.");
            CheckSkirmish(screen.Options.Seats[0].ColorFor(0) == PlayerPalette.Black && screen.Options.Seats[1].ColorFor(1) == 2,
                "Exchanging starts exchanged colors.");
            await CaptureMenu("lobby"); Click("AdvancedOptions");
            var radar = (CheckButton)screen.FindChild("ColoredRadar", owned: false);
            var standard = screen.Options;
            radar.ButtonPressed = true;
            CheckSkirmish(!standard.ColoredRadar && MatchSetupOptions.Parse(screen.Options.Serialize()).ColoredRadar &&
                standard.Describe("test", 1) != screen.Options.Describe("test", 1), "Radar rules are missing from match identity.");
            radar.ButtonPressed = false;
            await CaptureMenu("advanced"); Back("advanced"); Back("lobby");
            Click("MainSettings");
            void Category(Node root, string category, string expected)
            {
                var tab = (Button)root.FindChild("Settings" + category, owned: false);
                CheckSkirmish(tab.IsVisibleInTree(), $"Missing settings category {category}");
                tab.EmitSignal(Button.SignalName.Pressed);
                CheckSkirmish(tab.ButtonPressed && ((Control)root.FindChild(expected, owned: false)).IsVisibleInTree() &&
                    Descendants(root.FindChild("SettingsCategories", owned: false)).OfType<Button>().Count(b => b.ButtonPressed) == 1 &&
                    ((Control)root.FindChild("TextLanguage", owned: false)).IsVisibleInTree() == (category == "General"),
                    $"Wrong visible preferences for {category}");
            }
            Category(screen, "General", "PlayerName");
            var playerName = (LineEdit)screen.FindChild("PlayerName", owned: false);
            playerName.Text = "  Сокол  ";
            playerName.EmitSignal(LineEdit.SignalName.TextSubmitted, playerName.Text);
            Category(screen, "Hotkeys", "HotkeyPreset");
            await CaptureMenu("hotkeys");
            Choose("HotkeyPreset", 1);
            Click("Bind-screen-to-event-0");
            using (var shortcut = new InputEventKey { Pressed = true, PhysicalKeycode = Key.Space })
            {
                _Input(shortcut);
                Click("HotkeySwap");
                Click("HotkeyApply");
                CheckSkirmish(Hotkeys.Current.Preset == "modern" && Hotkeys.Resolve(shortcut, Key.Space) == "screen-to-event",
                    "Key swap was not applied to the active preset");
                Click("Bind-panel-slot-1-0");
                shortcut.PhysicalKeycode = Key.M;
                shortcut.ShiftPressed = true;
                _Input(shortcut);
                Click("HotkeyReplace");
                CheckSkirmish(((Button)screen.FindChild("Bind-move-0", owned: false)).Text == "+", "Queued move conflict");
                Click("HotkeyCancel");
                Click("HotkeyReset");
                Choose("HotkeyPreset", 0);
                Click("HotkeyApply");
                CheckSkirmish(Hotkeys.Label("move") == "M" && Hotkeys.Current.Preset == "classic", "Reset hotkeys");
            }
            GD.Print("OPENRTS_HOTKEYS:passed");
            Category(screen, "Camera", "EdgeScrolling");
            await CaptureMenu("camera");
            var edgeScroll = (CheckButton)screen.FindChild("EdgeScrolling", owned: false);
            var edgeSpeed = (HSlider)screen.FindChild("EdgeSpeed", owned: false);
            edgeScroll.ButtonPressed = false;
            CheckSkirmish(!edgeSpeed.Editable, "Edge controls still enabled when scrolling is off.");
            edgeScroll.ButtonPressed = true;
            edgeSpeed.Value = .4;
            ((HSlider)screen.FindChild("KeyboardSpeed", owned: false)).Value = 1.2;
            ((HSlider)screen.FindChild("EdgeWidth", owned: false)).Value = 22;
            ((CheckButton)screen.FindChild("ZoomToCursor", owned: false)).ButtonPressed = false;
            Category(screen, "Controls", "ProductionSelection");
            var productionOption = (OptionButton)screen.FindChild("ProductionSelection", owned: false);
            CheckSkirmish(productionOption.Selected == 1 && ReadFollowProductionSelection(new ConfigFile()),
                "New games must follow production selection by default");
            Choose("ProductionSelection", 0);
            Category(screen, "Alerts", "VoiceLanguage");
            Choose("EventInterval", 5);
            Choose("SoundInterval", 3);
            Category(screen, "Interface", "HudLayout");
            Category(screen, "Ranges", "SensorRangeSettings");
            Category(screen, "Graphics", "FogStyle");
            var menuShadows = (CheckButton)screen.FindChild("UnitShadows", owned: false);
            CheckSkirmish(menuShadows.ButtonPressed && ReadUnitShadows(new ConfigFile()), "Unit shadows should be enabled by default.");
            menuShadows.ButtonPressed = false;
            var preferences = new ConfigFile();
            WriteTerminalSettings(preferences);
            var cameraSettings = new CameraPreferences(.7f);
            cameraSettings.Load(preferences);
            CheckSkirmish(cameraSettings.KeyboardSpeed == 1.2f && cameraSettings.EdgeSpeed == .4f &&
                cameraSettings.EdgeWidth == 22 && cameraSettings.EdgeScroll && !cameraSettings.ZoomToCursor,
                "Camera settings were not saved independently.");
            CheckSkirmish(preferences.GetValue("network", "player_name").AsString() == "Сокол",
                "The player name was not saved with terminal settings.");
            CheckSkirmish(preferences.GetValue("alerts", "event_seconds").AsInt32() == 5 &&
                preferences.GetValue("alerts", "sound_seconds").AsInt32() == 2, "Alert preferences were not saved.");
            CheckSkirmish(!ReadFollowProductionSelection(preferences), "Production selection preference was not saved in settings");
            CheckSkirmish(!ReadUnitShadows(preferences), "Unit shadows preference was not saved in settings.");
            await CaptureMenu("settings"); Back("settings");
            Click("MainMultiplayer"); await CaptureMenu("multiplayer"); Back("browser"); Click("MainSkirmish");
            Click("Launch");
            for (int i = 0; i < 120 && _matchSetup is not null; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            CheckSkirmish(_matchSetup is null && _menuBattle is null && _session is not null && _localMatch?.Recipe.Seats is
                [{ Team: 1, Bot: null }, { Team: 1, Bot: not null }, { Bot: not null }, { StartId: null }], "Shell did not replace the spectator session with the selected match.");
            ToggleMatchMenu();
            CheckSkirmish(_matchMenu!.FindChild("ProductionSelection", owned: false) is null && _session!.IsPaused,
                "Settings controls appeared directly in the pause menu");
            ((Button)_matchMenu.FindChild("MatchSettings", owned: false)).EmitSignal(Button.SignalName.Pressed);
            Category(_matchSettingsPage!, "Hotkeys", "HotkeyPreset");
            void MatchClick(string name) => ((Button)_matchSettingsPage!.FindChild(name, owned: false)).EmitSignal(Button.SignalName.Pressed);
            MatchClick("Bind-attack-move-0");
            using (var remap = new InputEventKey { Pressed = true, PhysicalKeycode = Key.F4 })
            {
                _Input(remap);
                MatchClick("HotkeyApply");
                CheckSkirmish(Hotkeys.Resolve(remap, Key.F4) == "attack-move" && Hotkeys.Resolve(remap, Key.A) == "" &&
                    _actionButtons[OpenWarfareRTS.Core.Orders.UnitActionKind.AttackMove].TooltipText.Contains("F4"),
                    "A live reassignment failed to update HUD and input together");
            }
            MatchClick("HotkeyReset");
            MatchClick("HotkeyApply");
            Category(_matchSettingsPage!, "Alerts", "EventInterval");
            var option = (OptionButton)_matchSettingsPage!.FindChild("ProductionSelection", owned: false);
            CheckSkirmish(((OptionButton)_matchSettingsPage.FindChild("EventInterval", owned: false)).Selected == 5 &&
                ((OptionButton)_matchSettingsPage.FindChild("SoundInterval", owned: false)).Selected == 3,
                "The match did not inherit local alert intervals.");
            Category(_matchSettingsPage, "Graphics", "UnitShadows");
            var matchShadows = (CheckButton)_matchSettingsPage.FindChild("UnitShadows", owned: false);
            CheckSkirmish(!matchShadows.ButtonPressed && !_sprites!.ShadowsEnabled, "The match did not inherit disabled shadows.");
            matchShadows.ButtonPressed = true;
            CheckSkirmish(_sprites!.ShadowsEnabled, "Shadows could not be enabled in the paused match.");
            CheckSkirmish(MatchSettingsOpen && !_matchMenuPage!.Visible && option.Selected == 0 && _session!.IsPaused,
                "The match did not open the shared settings with preferences from the main menu");
            Category(_matchSettingsPage, "Camera", "KeyboardSpeed");
            CheckSkirmish(!((CheckButton)_matchSettingsPage.FindChild("ZoomToCursor", owned: false)).ButtonPressed,
                "Match did not inherit the zoom preference.");
            Category(_matchSettingsPage, "Controls", "ProductionSelection");
            option.Select(1);
            option.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            Category(_matchSettingsPage, "Ranges", "SensorRangeSettings");
            Category(_matchSettingsPage, "Interface", "OrderLineStyle");
            Category(_matchSettingsPage, "General", "TextLanguage");
            GD.Print("OPENRTS_SETTINGS_CATEGORIES:passed");
            var activeSession = _session!;
            // The first presented frame selects the starting base.
            for (int i = 0; _focusStartingBase && i < 120; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            CheckSkirmish(_selection.Count > 0, "The starting base was not selected");
            var selected = _selection.Revision;
            _eventLog!.Ping(null, default);
            var row = (Button)_hud!.Root.FindChild("MatchEvent0", owned: false);
            var voice = ((OptionButton)_matchSettingsPage.FindChild("VoiceLanguage", owned: false)).Selected;
            foreach (int lang in new[] { 1, 0 })
            {
                var language = (OptionButton)_matchSettingsPage.FindChild("TextLanguage", owned: false);
                language.Select(lang);
                language.EmitSignal(OptionButton.SignalName.ItemSelected, lang);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                CheckSkirmish(MatchSettingsOpen && _session == activeSession && activeSession.IsPaused &&
                    selected == _selection.Revision && row.Text.Contains(lang == 1 ? "Your ping" : "Ваша метка") &&
                    _hud.Minimap.TooltipText.Contains(lang == 1 ? "Ping allies" : "метка союзникам") &&
                    ((OptionButton)_matchSettingsPage.FindChild("HudLayout", owned: false)).GetItemText(0) == (lang == 1 ? "Right" : "Справа") &&
                    ((OptionButton)_matchSettingsPage.FindChild("VoiceLanguage", owned: false)).Selected == voice &&
                    ((OptionButton)_matchSettingsPage.FindChild("ProductionSelection", owned: false)).Selected == 1,
                    "Language change must keep the match paused, retain the selection and refresh the HUD, history and settings");
            }
            GD.Print("OPENRTS_MATCH_LANGUAGE:passed");
            _UnhandledInput(new InputEventKey { Pressed = true, Keycode = Key.Escape });
            CheckSkirmish(_followProductionSelection && !MatchSettingsOpen && _matchMenu.Visible && _session!.IsPaused,
                "Closing settings did not return to the paused match menu");
            ToggleMatchMenu();
            using (var frame = _session!.Frames.AcquireLatest())
            {
                CheckSkirmish(frame is not null && !frame.Poses.ToArray().Any(p => p.Presentation.Owner == 4) && frame.Poses.ToArray().Any(p => p.Presentation.Owner == 3), "Closed slot spawned units or the third AI was lost.");
                var expectedPaint = PlayerPalette.Paint(PlayerPalette.Black);
                CheckSkirmish(TeamMarkerColor(1) == PlayerPalette.Marker(PlayerPalette.Black) && _configuredOptions!.Seats[0].Start == 1 &&
                    ConfiguredColor(3) is >= 1 and <= MatchSeat.ColorCount and not (2 or PlayerPalette.Black),
                    "The match lost the selected color or start, or reused an occupied color.");
                foreach (string unit in new[] { "supply-center", "supply-truck" })
                {
                    var pose = frame!.Poses.ToArray().Single(p => p.Presentation.Owner == 1 && _catalog!.Units[p.UnitType].Id == unit);
                    _sprites!.Apply([pose], 1, frame.Tick, frame.TickRate);
                    CheckSkirmish(_sprites.Node.GetChildren().OfType<MultiMeshInstance3D>().Any(batch =>
                    {
                        if (batch.Multimesh.VisibleInstanceCount == 0 || !batch.Multimesh.UseCustomData) return false;
                        var buffer = batch.Multimesh.Buffer;
                        return buffer.Length >= 20 && SameChannel(buffer[16], expectedPaint.R) &&
                            SameChannel(buffer[17], expectedPaint.G) && SameChannel(buffer[18], expectedPaint.B);
                    }), "Sprite instances lost the selected color for " + unit);
                }
            }
            static bool SameChannel(float actual, float expected) => Mathf.Abs(actual - expected) <= 1f / 255;
            void Press(string name)
            {
                if (FindChild(name, owned: false) is not Button button || !button.IsVisibleInTree())
                    throw new InvalidOperationException("Missing match control " + name);
                button.EmitSignal(Button.SignalName.Pressed);
            }
            _paused = true;
            ToggleMatchMenu();
            Press("QuickSave");
            while (_saves!.Busy) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            ToggleMatchMenu();
            Press("QuickLoad");
            while (_saves.Busy) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            CheckSkirmish(_session != activeSession && _session.IsPaused && _session.Local!.Bots.Count > 0,
                "Quick load did not replace the paused match with its bots.");
            GD.Print("OPENRTS_LOCAL_SAVE:passed");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Press("MatchAction");
            Press("ConfirmSurrender");
            _session!.SetPlayback(1, false);
            for (int i = 0; i < 180 && _progress?.IsActive(1) != false; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            CheckSkirmish(_progress is { Outcome: null } && !_progress.IsActive(1) && _progress.IsActive(2),
                "Surrender should keep the allied match running.");
            GD.Print("OPENRTS_ALLY_SURRENDER:passed");
            GD.Print("OPENRTS_MENU_PASS: main, skirmish, multiplayer, map catalog, palette, shared settings, independent starts, painted buildings and vehicles, AI and closed slots");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private void VerifyMenuBattleScenario()
    {
        var scenario = new MenuBattleScenario(LoadManifest(ContentRoot + "isometric/game.yaml"));
        var units = scenario.Map.Catalog.Units;
        using var world = scenario.CreateWorld();
        var initial = new EntityPose[world.Count];
        world.CopyPoses(initial);
        var buildings = initial.Where(p => units[p.UnitType].Footprint is not null).ToDictionary(p => p.Id);
        CheckSkirmish(world.Fog is null && buildings.Values.All(p => units[p.UnitType].Destruction == DestructionPolicy.Invulnerable),
            "The menu map must be fully visible with invulnerable structures.");

        var director = new MenuBattleScenario.Director(scenario.Map);
        var production = new int[3];
        var defenses = new HashSet<uint>();
        var battleLanes = new HashSet<int>();
        int peakActors = 0;
        for (int tick = 0; tick < world.TickRate * 120; tick++)
        {
            world.Step(director.Plan(world));
            peakActors = Math.Max(peakActors, world.Count);
            foreach (var e in world.Events)
            {
                if (e.Kind == WorldEventKind.Produced && buildings.TryGetValue(e.Entity, out var producer))
                    production[producer.Presentation.Owner]++;
                if (e.Kind != WorldEventKind.WeaponFired || e.TargetEntity == default || e.UnitType < 0 ||
                    units[e.UnitType].Weapons[e.Mount].Weapon.Damage <= 0) continue;
                if (buildings.TryGetValue(e.Entity, out var defender)) defenses.Add(defender.Presentation.Owner);
                if (e.Position.X is >= 30 * 1024 and <= 42 * 1024) battleLanes.Add(e.Position.Y / (8 * 1024));
            }
        }
        var players = new PlayerPose[world.PlayerCount];
        world.CopyPlayers(players);
        var final = new EntityPose[world.Count];
        world.CopyPoses(final);
        var survivingStructures = final.Where(p => buildings.ContainsKey(p.Id)).ToArray();
        CheckSkirmish(production[1] >= 15 && production[2] >= 15 && defenses.Count == 2 && battleLanes.Count >= 3 &&
            peakActors < 130 && players.Where(p => p.Id != 0).All(p => !p.LowPower && p.Credits > 0) &&
            survivingStructures.Length == buildings.Count && survivingStructures.All(p => p.Health == buildings[p.Id].Health) &&
            survivingStructures.Where(p => units[p.UnitType].Id == "menu-mine").All(p => p.Supply.Amount < p.Supply.Capacity),
            $"Menu battle stalled (production {production[1]}/{production[2]}, defenses {defenses.Count}, lanes {battleLanes.Count}, peak {peakActors}).");
        GD.Print($"OPENRTS_MENU_BATTLE_PASS: {production[1]}/{production[2]} units produced, defenses on both sides, {battleLanes.Count} battle sectors, peak {peakActors} actors");
    }
    private static System.Collections.Generic.IEnumerable<Node> Descendants(Node parent)
    {
        foreach (var child in parent.GetChildren()) { yield return child; foreach (var next in Descendants(child)) yield return next; }
    }
    private async Task CaptureMenu(string name)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (_menuCaptures is null || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(_menuCaptures); DisplayServer.WindowMoveToForeground(); RenderingServer.ForceDraw(false);
        using var image = GetViewport().GetTexture().GetImage();
        if (image.SavePng(Path.Combine(_menuCaptures, name + ".png")) != Error.Ok) throw new IOException("Menu capture failed.");
    }
}
