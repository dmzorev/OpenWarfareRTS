using Godot;
using DeclarativeContent;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Local preferences for one Godot client. Never put translated strings in match rules.</summary>
internal static class Loc
{
    // Hosts without a game localization pack use the original Russian HUD.
    private const string StandaloneHud = "ru";
    private const string Tones = "tones";
    private static Dictionary<string, string> _languages = new() { [StandaloneHud] = "Русский" };
    private static Dictionary<string, Announcer> _voices = [];
    private static string _language = StandaloneHud;
    private static LocalizedText? _catalog;
    private static LocalizedText Catalog => _catalog ??= Load(StandaloneHud, null);
    internal static string Voice { get; private set; } = Tones;

    internal static string Text(string key) => Catalog.Text(key);
    internal static string Format(string key, params object?[] values) => Catalog.Format(key, values);
    internal static string Player(uint id, string name) =>
        name.Length > 0 ? name : id == 0 ? Text("lobby.spectator") : Format("lobby.player-number", id);

    internal static string? Clip(string key) =>
        _voices.GetValueOrDefault(Voice)?.Clips.GetValueOrDefault(key);

    internal static void Initialize(ConfigFile config, string settingsPath)
    {
        // Verification scenarios assert Russian labels and must not read or seed the player's profile.
        bool verifying = OS.GetCmdlineUserArgs().Any(arg => arg.StartsWith("--verify", StringComparison.Ordinal));
        var result = verifying ? Error.Ok : config.Load(settingsPath);
        var files = new GodotContent().Files;
        _languages = LocalizedText.ReadMap<string>(files.Read("localization/languages.yaml"));
        _voices = LocalizedText.ReadMap<Announcer>(files.Read("audio/announcers.yaml"));
        string language = verifying ? "ru" : config.GetValue("localization", "language", "").AsString();
        string voice = verifying ? "ru" : config.GetValue("localization", "voice", "").AsString();
        bool firstRun = string.IsNullOrWhiteSpace(language) || string.IsNullOrWhiteSpace(voice);
        string? systemLanguage = firstRun ? OS.GetLocaleLanguage() : null;
        _language = LocalizedText.SelectLanguage(language, systemLanguage, _languages.Keys);
        Voice = voice == Tones ? Tones : LocalizedText.SelectLanguage(voice, systemLanguage, _voices.Keys);
        if (!_voices.ContainsKey(Voice)) Voice = Tones;
        _catalog = Load(_language, files);

        // Preserve other sections and never replace a file that failed to parse.
        if (firstRun && result is Error.Ok or Error.FileNotFound)
        {
            Save(config);
            if (config.Save(settingsPath) != Error.Ok) GD.PushWarning(Text("settings.could-not-save-game-settings"));
        }
    }

    private static LocalizedText Load(string language, ContentFiles? files)
    {
        return LocalizedText.Load(language, Shared, Game);

        static IEnumerable<ContentSource> Shared(string locale)
        {
            var assembly = typeof(GodotContent).Assembly;
            string prefix = $"localization/{locale}/";
            foreach (string name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
            {
                if (!name.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal)) continue;
                using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                yield return new ContentSource(name, reader.ReadToEnd());
            }
        }

        IEnumerable<ContentSource> Game(string locale)
        {
            string path = $"localization/{locale}";
            return files != null && DirAccess.DirExistsAbsolute("res://content/" + path) ? files.Expand([path]) : [];
        }
    }

    internal static void Save(ConfigFile file)
    {
        file.SetValue("localization", "language", _language);
        file.SetValue("localization", "voice", Voice);
    }

    internal static void AddSettings(VBoxContainer controls, Action save, Action refresh)
    {
        string[] languages = _languages.Keys.ToArray();
        MatchMenu.AddChoice(controls, Text("settings.language"), "TextLanguage", _languages.Values.ToArray(),
            Array.IndexOf(languages, _language), i =>
            {
                if (_language == languages[i]) return;
                _catalog = Load(languages[i], new GodotContent().Files);
                _language = languages[i];
                save();
                // Rebuild settings after the OptionButton has finished emitting ItemSelected.
                Callable.From(() =>
                {
                    if (GodotObject.IsInstanceValid(controls) && controls.IsInsideTree()) refresh();
                }).CallDeferred();
            });
        string[] voices = [Tones, .. _voices.Keys];
        MatchMenu.AddChoice(controls, Text("settings.voice"), "VoiceLanguage",
            [Text("settings.tones"), .. _voices.Values.Select(v => v.Name)], Array.IndexOf(voices, Voice), i =>
            {
                Voice = voices[i];
                save();
            });
    }
}

/// <summary>Bindings for controls that live for the entire match. Dynamic panels refresh from their own data.</summary>
internal sealed class MatchText
{
    private readonly List<Action> _bindings = [];

    internal void Bind(Action update)
    {
        update();
        _bindings.Add(update);
    }

    internal Button Button(string label, string tip, Action pressed, params object?[] args)
    {
        var button = HudTiles.TerminalButton("", "", pressed);
        Bind(() =>
        {
            button.Text = Loc.Format(label, args);
            button.TooltipText = Loc.Text(tip);
        });
        return button;
    }

    internal void Refresh()
    {
        foreach (var update in _bindings) update();
    }
}
