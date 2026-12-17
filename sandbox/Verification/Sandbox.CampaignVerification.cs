using Godot;
using OpenWarfareRTS.Core;

public partial class Sandbox
{
    private bool _verifyCampaign;

    private async Task VerifyCampaignFlow()
    {
        try
        {
            async Task WaitFor(Func<bool> ready, string step)
            {
                ulong deadline = Time.GetTicksMsec() + 15000;
                while (!ready())
                {
                    if (Time.GetTicksMsec() >= deadline) throw new TimeoutException(step);
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }
            }
            void Press(string name)
            {
                if (FindChild(name, owned: false) is not Button button || !button.IsVisibleInTree() || button.Disabled)
                    throw new InvalidOperationException("Missing campaign control " + name);
                button.EmitSignal(Button.SignalName.Pressed);
            }
            void Choose(string name)
            {
                var option = (OptionButton)FindChild(name, owned: false);
                option.Select(1);
                option.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            }

            bool first = _campaign == null;
            if (first)
            {
                Press("MainCampaigns");
                Press("Campaign0");
                Choose("Variable0");
                Choose("Variable1");
                var briefing = (Label)FindChild("Briefing", owned: false);
                string original = briefing.Text;
                Press("Mission1");
                CheckSkirmish(original.Length > 40 && briefing.Text != original, "Briefing did not change.");
                Press("Mission0");
                Press("StartMission");
            }
            await WaitFor(() => _matchSetup == null && _progress != null, "Mission launch");
            CheckSkirmish(_campaign!.Variables["difficulty"] == "hard" && _campaign.Variables["support"] == "infantry" &&
                _mapMatch!.Map.Id == (first ? "valley-ford" : "valley-pass") && Controls(1) && !Controls(2),
                "Incorrect mission, variables or command ownership.");
            if (first)
            {
                ToggleMatchMenu();
                Press("QuickSave");
                await WaitFor(() => !_saves!.Busy, "Save");
                foreach (string action in new[] { "RestartMission", "LoadMission" })
                {
                    var before = _session;
                    Press("MatchAction");
                    Press("ConfirmSurrender");
                    await WaitFor(() => _results!.Modal && _progress?.Outcome != null, "Defeat");
                    CheckSkirmish(FindChild("ReturnToMenu", owned: false) != null &&
                        FindChild("LoadMissionAuto", owned: false) != null, "Missing recovery controls.");
                    Press(action);
                    await WaitFor(() => _session != before && _progress is { Outcome: null } && !_results!.Modal, action);
                }
                GD.Print("OPENRTS_CAMPAIGN_RECOVERY:passed");
            }
            _session!.Submit(WorldCommand.Surrender(), 2);
            if (first) return; // A new scene verifies the next map.
            await WaitFor(() => _progress?.Outcome != null && _results!.Modal, "Campaign completion");
            CheckSkirmish(FindChild("ReturnToMenu", owned: false) != null && FindChild("RestartMission", owned: false) == null,
                "The final victory opened defeat controls.");
            GD.Print("OPENRTS_CAMPAIGN_PASS: selection, briefing, restart, load, advancement and final victory");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
