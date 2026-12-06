using System;
using System.IO;
using System.Threading.Tasks;
using Godot;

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
            CheckSkirmish(_session is null && ((Control)screen.FindChild("MainMenu", owned: false)).Visible, "Main menu started a world.");
            await CaptureMenu("main"); Click("MainSkirmish"); Click("ChooseMap"); await CaptureMenu("maps"); Click("SelectMap1");
            Choose("Role2", 1); Choose("Role3", 1); Choose("Role4", 1); Choose("Team1", 1); Choose("Team2", 1);
            var colors = (OptionButton)screen.FindChild("Color1", owned: false);
            var popup = colors.GetPopup();
            CheckSkirmish(colors.Selected == 0 && colors.GetItemId(0) == MatchSeat.RandomColor &&
                colors.ItemCount == 17 && colors.GetItemText(PlayerPalette.Black) == "Чёрный" &&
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
            await CaptureMenu("lobby"); Click("AdvancedOptions"); await CaptureMenu("advanced"); Back("advanced"); Back("lobby");
            Click("MainSettings");
            var productionOption = (OptionButton)screen.FindChild("ProductionSelection", owned: false);
            CheckSkirmish(productionOption.Selected == 1 && ReadFollowProductionSelection(new ConfigFile()),
                "New games must follow production selection by default");
            Choose("ProductionSelection", 0);
            var preferences = new ConfigFile();
            WriteTerminalSettings(preferences);
            CheckSkirmish(!ReadFollowProductionSelection(preferences), "Production selection preference was not saved in settings");
            await CaptureMenu("settings"); Back("settings");
            Click("MainMultiplayer"); await CaptureMenu("multiplayer"); Back("browser"); Click("MainSkirmish");
            Click("Launch");
            for (int i = 0; i < 120 && _matchSetup is not null; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            CheckSkirmish(_matchSetup is null && _session is not null && _configuredOptions!.Seats[2].Controller == OpenWarfareRTS.Network.SlotController.Ai, "Shell did not launch the selected setup.");
            ToggleMatchMenu();
            CheckSkirmish(_matchMenu!.FindChild("ProductionSelection", owned: false) is null && _session!.IsPaused,
                "Settings controls appeared directly in the pause menu");
            ((Button)_matchMenu.FindChild("MatchSettings", owned: false)).EmitSignal(Button.SignalName.Pressed);
            var option = (OptionButton)_matchSettingsPage!.FindChild("ProductionSelection", owned: false);
            CheckSkirmish(MatchSettingsOpen && !_matchMenuPage!.Visible && option.Selected == 0 && _session!.IsPaused,
                "The match did not open the shared settings with preferences from the main menu");
            option.Select(1);
            option.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            _UnhandledInput(new InputEventKey { Pressed = true, Keycode = Key.Escape });
            CheckSkirmish(_followProductionSelection && !MatchSettingsOpen && _matchMenu.Visible && _session!.IsPaused,
                "Closing settings did not return to the paused match menu");
            ToggleMatchMenu();
            using var frame = _session!.Frames.AcquireLatest();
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
            static bool SameChannel(float actual, float expected) => Mathf.Abs(actual - expected) <= 1f / 255;
            GD.Print("OPENRTS_MENU_PASS: main, skirmish, multiplayer, map catalog, palette, shared settings, independent starts, painted buildings and vehicles, AI and closed slots");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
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
