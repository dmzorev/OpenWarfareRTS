using DeclarativeContent;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Godot.Controls;

public sealed partial class MatchSetupScreen
{
    internal IReadOnlyList<string> CampaignPaths { get; init; } = [];
    internal Func<string, Campaign> LoadCampaign { get; init; } = null!;
    internal Func<string, CompiledMap> LoadMissionMap { get; init; } = null!;
    internal event Action<CampaignRun, CompiledMap>? MissionRequested;
    private Label? _missionStatus;
    private Button? _startMission;

    private static Label Paragraph(string text) => new()
    {
        Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
    };

    private void BuildCampaigns()
    {
        var list = Page("campaigns", Loc.Text("campaign.heading"));
        int number = 0;
        foreach (var path in CampaignPaths)
        {
            try
            {
                var campaign = LoadCampaign(path);
                var select = Button(Loc.Text(campaign.Title), () => OpenCampaign(new(campaign, 0)), "Campaign" + number++);
                list.AddChild(select);
                if (campaign.Description.Length != 0) list.AddChild(Paragraph(Loc.Text(campaign.Description)));
            }
            catch (Exception error) when (error is IOException or ArgumentException or ContentException)
            {
                list.AddChild(Paragraph(error.Message));
            }
        }
    }

    internal void OpenCampaign(CampaignRun run, bool launch = false)
    {
        if (_pages.Remove("missions", out var previous))
        {
            _root.RemoveChild(previous);
            previous.QueueFree();
        }
        _missionStatus = Paragraph("");
        var campaign = run.Campaign;
        var box = Page("missions", Loc.Text(campaign.Title));
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 24);
        box.AddChild(columns);
        var left = new VBoxContainer { CustomMinimumSize = new(285, 0) };
        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        columns.AddChild(left);
        columns.AddChild(new VSeparator());
        columns.AddChild(right);
        left.AddChild(new Label { Text = Loc.Text("campaign.missions"), Modulate = new("#b6c2a2") });
        var title = new Label();
        title.AddThemeFontSizeOverride("font_size", 22);
        right.AddChild(title);
        var preview = new MatchSetupPreview
        {
            CustomMinimumSize = new(0, 186), MouseFilter = Control.MouseFilterEnum.Ignore,
            TextureFilter = Control.TextureFilterEnum.Nearest
        };
        right.AddChild(preview);
        var briefing = Paragraph("");
        briefing.Name = "Briefing";
        right.AddChild(briefing);
        var settings = new Dictionary<string, string>(run.Variables);
        int selected = run.Index;
        CompiledMap? map = null;
        void Start()
        {
            if (!_busy && map != null) MissionRequested?.Invoke(new(campaign, selected, settings), map);
        }
        _startMission = Button(Loc.Text("campaign.start"), Start, "StartMission");
        var group = new ButtonGroup();
        for (int i = 0; i < campaign.Missions.Length; i++)
        {
            int index = i;
            var mission = campaign.Missions[i];
            void Select()
            {
                if (_busy) return;
                selected = index;
                title.Text = Loc.Text(mission.Title);
                briefing.Text = Loc.Text(mission.Briefing);
                try
                {
                    map = LoadMissionMap(mission.Map);
                    preview.SetMap(map.Map, _terrain);
                    preview.Show();
                    _missionStatus.Text = "";
                    _startMission.Disabled = false;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException
                    or ContentException or System.Text.Json.JsonException)
                {
                    map = null;
                    preview.Hide();
                    _missionStatus.Text = error.Message;
                    _startMission.Disabled = true;
                }
            }
            var button = Button($"{index + 1:00}   {Loc.Text(mission.Title)}", Select, "Mission" + i);
            button.Alignment = HorizontalAlignment.Left;
            button.ToggleMode = true;
            button.ButtonGroup = group;
            left.AddChild(button);
            if (i == run.Index) { button.ButtonPressed = true; Select(); }
        }
        if (campaign.Variables.Count != 0) left.AddChild(new HSeparator());
        int field = 0;
        foreach (var (key, variable) in campaign.Variables)
        {
            var option = new OptionButton { Name = "Variable" + field++ };
            var choices = variable.Choices.Keys.ToArray();
            foreach (string value in choices) option.AddItem(Loc.Text(variable.Choices[value]));
            option.Select(Array.IndexOf(choices, settings[key]));
            option.ItemSelected += index => settings[key] = choices[index];
            Field(left, Loc.Text(variable.Title), option);
        }
        right.AddChild(_missionStatus);
        right.AddChild(new Control { SizeFlagsVertical = Control.SizeFlags.ExpandFill });
        _startMission.AddThemeStyleboxOverride("normal", Sandbox.TerminalBox(new("#423b24"), new("#bdac73"), 9));
        right.AddChild(_startMission);
        ShowPage("missions");
        if (launch) Start();
    }
}
