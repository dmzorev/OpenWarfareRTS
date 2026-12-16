using Godot;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Client-only bindings. The simulation sees commands, never keys or profile IDs.</summary>
internal static class Hotkeys
{
    internal sealed class Definition
    {
        public string Name { get; set; } = "";
        public string Group { get; set; } = "";
        public string Context { get; set; } = "battlefield";
        public string[] Default { get; set; } = [];
        public bool Queue { get; set; }
    }

    internal sealed class Preset
    {
        public string Name { get; set; } = "";
        public Dictionary<string, string[]> Overrides { get; set; } = [];
    }

    private sealed class Pack
    {
        public Dictionary<string, Definition> Actions { get; set; } = [];
        public Dictionary<string, Preset> Presets { get; set; } = [];
    }

    internal readonly record struct Slot(string Id, int Index);
    internal sealed class Profile(string preset)
    {
        internal string Preset = preset;
        internal Dictionary<string, Dictionary<Slot, Hotkey>> Maps = [];
        internal Dictionary<Slot, Hotkey> Map => Maps[Preset];
        internal Profile Copy() => new(Preset) { Maps = Maps.ToDictionary(p => p.Key, p => new Dictionary<Slot, Hotkey>(p.Value)) };
        internal bool Changed => Preset != Current.Preset || Maps.Any(p => p.Value.Any(v => Current.Maps[p.Key][v.Key] != v.Value));
    }

    internal static readonly Dictionary<string, Definition> Actions = [];
    internal static readonly Dictionary<string, Preset> Presets = [];
    internal static readonly Dictionary<string, Dictionary<Slot, Hotkey>> Defaults = [];
    private static readonly Dictionary<Hotkey, List<string>> Index = [];
    internal static string[] PanelSlots { get; private set; } = [];
    private static readonly Dictionary<string, string> Labels = [];
    private static readonly Dictionary<string, Key> Codes = [];
    private static Profile? _current;
    internal static Profile Current => _current ?? Load(null, "classic", null);
    private static string? _profilePath;

    internal static void Initialize(ContentFiles files, ConfigFile cfg, string path, bool verifying)
    {
        var custom = DirAccess.DirExistsAbsolute("res://content/input") ? files.Expand(["input"]) : [];
        string profile = path == "user://terminal.cfg" ? "user://hotkeys.cfg" : path + ".hotkeys.cfg";
        Load(custom, cfg.GetValue("input", "preset", "classic").AsString(), verifying ? null : profile);
    }

    private static Profile Load(IEnumerable<ContentSource>? custom, string preset, string? path)
    {
        _profilePath = path;
        Actions.Clear();
        Presets.Clear();
        Defaults.Clear();
        var yaml = new DeserializerBuilder().WithDuplicateKeyChecking().Build();
        foreach (var file in Shared().Concat(custom ?? []))
        {
            Pack pack;
            try { pack = yaml.Deserialize<Pack>(file.Text) ?? throw new InvalidDataException(file.Name); }
            catch (YamlException e) { throw new InvalidDataException($"{file.Name} ({e.Start}): {e.Message}", e); }
            foreach (var (id, action) in pack.Actions)
                if (!ValidId(id) || action == null || !ValidName(action.Name) || !ValidName("hotkeys.group-" + action.Group) ||
                    !ValidName("hotkeys.context-" + action.Context) || !Actions.TryAdd(id, action))
                    throw new InvalidDataException($"{file.Name}: duplicate or invalid action '{id}'.");
            foreach (var (id, item) in pack.Presets)
                if (!ValidId(id) || item?.Overrides == null || !ValidName(item.Name) || !Presets.TryAdd(id, item))
                    throw new InvalidDataException($"{file.Name}: duplicate or invalid preset '{id}'.");
        }
        PanelSlots = Enumerable.Range(1, Actions.Count).Select(i => SlotId("panel", i)).TakeWhile(id => id.Length > 0).ToArray();
        foreach (var (id, item) in Presets)
        {
            var map = Defaults[id] = [];
            foreach (var (action, definition) in Actions) Set(map, action, definition.Default);
            foreach (var (action, values) in item.Overrides) Set(map, action, values);
            Validate(id, map);
        }
        var result = new Profile(Presets.ContainsKey(preset) ? preset : "classic");
        using var fileConfig = new ConfigFile();
        var error = path == null ? Error.FileNotFound : fileConfig.Load(path);
        if (error is not (Error.Ok or Error.FileNotFound)) GD.PushWarning($"Cannot read {path}: {error}");
        foreach (var (id, original) in Defaults)
        {
            var map = result.Maps[id] = new(original);
            if (error != Error.Ok || !fileConfig.HasSection(id)) continue;
            try
            {
                foreach (string action in fileConfig.GetSectionKeys(id))
                {
                    if (!Actions.ContainsKey(action)) continue;
                    var value = fileConfig.GetValue(id, action);
                    if (value.VariantType != Variant.Type.PackedStringArray) throw new InvalidDataException(action);
                    Set(map, action, value.AsStringArray());
                }
                Validate(id, map);
            }
            catch (InvalidDataException e)
            {
                GD.PushWarning($"Ignoring invalid hotkeys for {id}: {e.Message}");
                result.Maps[id] = new(original);
            }
        }
        Activate(result);
        return result;

        static bool ValidId(string id) => id.Length is > 0 and <= 80 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
        static bool ValidName(string key) => !string.IsNullOrWhiteSpace(key) && Loc.Text(key) != key;
        static IEnumerable<ContentSource> Shared()
        {
            var assembly = typeof(GodotContent).Assembly;
            foreach (string name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
            {
                if (!name.StartsWith("input/", StringComparison.Ordinal)) continue;
                using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                yield return new(name, reader.ReadToEnd());
            }
        }
    }

    private static void Set(Dictionary<Slot, Hotkey> map, string id, string[] values)
    {
        if (!Actions.ContainsKey(id) || values is null || values.Length > 2)
            throw new InvalidDataException($"Invalid shortcut '{id}'.");
        for (int i = 0; i < 2; i++) map[new(id, i)] = i < values.Length ? Parse(values[i]) : default;
    }

    internal static Hotkey Parse(string text)
    {
        if (text == "") return default;
        var parts = text?.Split('+', StringSplitOptions.TrimEntries) ?? [];
        if (parts.Length == 0 || !Enum.TryParse<Key>(parts[^1], true, out var key) ||
            !string.Equals(Enum.GetName(key), parts[^1], StringComparison.OrdinalIgnoreCase) || !Assignable(key))
            throw new InvalidDataException($"Invalid physical key '{text}'.");
        InputModifiers mods = 0;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (!Enum.TryParse<InputModifiers>(parts[i], true, out var flag) ||
                !string.Equals(Enum.GetName(flag), parts[i], StringComparison.OrdinalIgnoreCase) ||
                flag == 0 || (flag & mods) != 0) throw new InvalidDataException($"Invalid modifiers '{text}'.");
            mods |= flag;
        }
        return new(key.ToString(), mods);
    }

    internal static bool Assignable(Key k) => k is not (Key.None or Key.Escape or Key.Unknown or Key.Ctrl or Key.Shift or Key.Alt or Key.Meta) && Enum.IsDefined(k);
    internal static Key Code(InputEventKey key) => key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
    internal static Hotkey Capture(InputEventKey key) => new(Code(key).ToString(), GodotActionInput.Modifiers(key));
    internal static string Display(Hotkey key, bool storage = false)
    {
        if (key == default) return "";
        string name = Enum.Parse<Key>(key.Key, true).ToString();
        if (!storage && name == "Bracketleft") return DisplaySymbol("[", key.Modifiers);
        if (!storage && name == "Bracketright") return DisplaySymbol("]", key.Modifiers);
        if (!storage && name.Length == 4 && name.StartsWith("Key", StringComparison.Ordinal)) name = name[3..];
        return DisplaySymbol(name, key.Modifiers);
    }

    private static string DisplaySymbol(string name, InputModifiers m)
    {
        return (m.HasFlag(InputModifiers.Ctrl) ? "Ctrl+" : "") + (m.HasFlag(InputModifiers.Meta) ? "Meta+" : "") +
            (m.HasFlag(InputModifiers.Alt) ? "Alt+" : "") + (m.HasFlag(InputModifiers.Shift) ? "Shift+" : "") + name;
    }

    // Only the active type's panel can issue sandbox abilities. Global actions and mixed selection
    // use battlefield and therefore conflict with every panel.
    private static bool Overlap(string a, string b)
    {
        if (a == b) return true;
        if (a == "lab" || b == "lab") return false;
        if (a == "all" || b == "all") return true;
        if (a == "replay" || b == "replay") return false;
        if (a is "network" or "solo" && b is "network" or "solo") return false;
        return !a.StartsWith("panel-", StringComparison.Ordinal) || !b.StartsWith("panel-", StringComparison.Ordinal);
    }

    private static Hotkey Queued(Hotkey key) => new(key.Key, key.Modifiers | InputModifiers.Shift);
    internal static IEnumerable<Slot> Conflicts(Dictionary<Slot, Hotkey> map, Slot slot, Hotkey key)
    {
        if (key == default) yield break;
        var def = Actions[slot.Id];
        foreach (var (other, value) in map)
        {
            if (other == slot || value == default || key.Key != value.Key) continue;
            var candidate = Actions[other.Id];
            if (Overlap(def.Context, candidate.Context) &&
                (key == value || def.Queue && Queued(key) == value || candidate.Queue && Queued(value) == key))
                yield return other;
        }
    }

    private static void Validate(string preset, Dictionary<Slot, Hotkey> map)
    {
        foreach (var (slot, key) in map)
            foreach (var conflict in Conflicts(map, slot, key))
                throw new InvalidDataException($"{preset}: {slot.Id} / {conflict.Id} ({Display(key)})");
    }

    internal static bool Apply(Profile profile)
    {
        using var file = new ConfigFile();
        foreach (var (id, map) in profile.Maps)
        {
            Validate(id, map);
            foreach (var action in Actions.Keys)
            {
                var a = new Slot(action, 0);
                var b = new Slot(action, 1);
                if (map[a] == Defaults[id][a] && map[b] == Defaults[id][b]) continue;
                string[] keys = map[b] != default ? [Display(map[a], true), Display(map[b], true)] :
                    map[a] != default ? [Display(map[a], true)] : [];
                file.SetValue(id, action, keys);
            }
        }
        if (_profilePath != null && file.Save(_profilePath) != Error.Ok) return false;
        Activate(profile.Copy());
        return true;
    }

    private static void Activate(Profile profile)
    {
        _current = profile;
        Index.Clear();
        Labels.Clear();
        Codes.Clear();
        foreach (string id in Actions.Keys)
        {
            var first = profile.Map[new(id, 0)];
            Labels[id] = Display(first == default ? profile.Map[new(id, 1)] : first);
        }
        foreach (var (slot, key) in profile.Map)
        {
            if (key == default) continue;
            Add(key, slot.Id);
            if (Actions[slot.Id].Queue && !key.Modifiers.HasFlag(InputModifiers.Shift)) Add(Queued(key), slot.Id);
        }

        static void Add(Hotkey key, string id)
        {
            Codes[key.Key] = Enum.Parse<Key>(key.Key, true);
            if (!Index.TryGetValue(key, out var ids)) Index[key] = ids = [];
            ids.Add(id);
        }
    }

    internal static void ValidateButtons(UnitCatalog catalog, UnitActionMenu? menu = null)
    {
        if (menu != null)
        {
            foreach (var id in menu.ShortcutIds)
                if (!Actions.ContainsKey(id)) throw new InvalidDataException($"Unknown module shortcut '{id}'.");
            for (int type = 0; type < catalog.Units.Count; type++)
                foreach (var card in menu.ForType(type))
                    if (card.Binding.Shortcut.Length > 0 && !Actions.ContainsKey(card.Binding.Shortcut))
                        throw new InvalidDataException($"Unknown module button shortcut '{card.Binding.Shortcut}'.");
        }
        foreach (var unit in catalog.Presentations)
        foreach (var button in (unit.Actions ?? []).Concat(unit.Production).Concat(unit.GlobalActions).Concat(unit.UpgradeButtons))
            if (button.Shortcut.Length > 0 && !Actions.ContainsKey(button.Shortcut))
                throw new InvalidDataException($"Unknown shortcut '{button.Shortcut}' for {unit.UnitId}.{button.Id}.");
    }

    internal static string SlotId(string prefix, int index)
    {
        var id = $"{prefix}-slot-{index}";
        return Actions.ContainsKey(id) ? id : "";
    }

    internal static string Hint(string text, string id) => Label(id) is { Length: > 0 } key ? $"{text} · {key}" : text;

    internal static string Label(string id)
    {
        if (id == "") return "";
        _ = Current;
        return Labels.TryGetValue(id, out var label) ? label : throw new InvalidDataException($"Unknown shortcut '{id}'.");
    }

    internal static string Lab(InputEventKey key, Key code)
    {
        if (code == Key.Escape) return "cancel";
        if (!Assignable(code) || !Index.TryGetValue(new(code.ToString(), GodotActionInput.Modifiers(key)), out var ids)) return "";
        return ids.FirstOrDefault(id => Actions[id].Context == "lab") ?? "";
    }

    internal static string Resolve(InputEventKey input, Key code, bool network = false, bool replay = false, string panel = "")
    {
        if (code == Key.Escape) return "cancel";
        if (!Assignable(code)) return "";
        _ = Current;
        if (!Index.TryGetValue(new(code.ToString(), GodotActionInput.Modifiers(input)), out var ids)) return "";
        foreach (var id in ids)
        {
            var context = Actions[id].Context;
            if (context == "all") return id;
            if (replay ? context == "replay" : context == "battlefield" || context == panel ||
                context == (network ? "network" : "solo")) return id;
        }
        return "";
    }

    // An explicitly recorded Shift chord is an ordinary press. Only an extra Shift means queue/add.
    internal static bool QueueModifier(string id, InputEventKey key, Key code)
    {
        if (!key.ShiftPressed || id == "" || !Actions.TryGetValue(id, out var action) || !action.Queue) return false;
        var chord = new Hotkey(code.ToString(), GodotActionInput.Modifiers(key));
        return Current.Map[new(id, 0)] != chord && Current.Map[new(id, 1)] != chord;
    }

    internal static bool Held(string id)
    {
        var map = Current.Map;
        for (int i = 0; i < 2; i++)
        {
            var key = map[new(id, i)];
            if (key != default && Input.IsPhysicalKeyPressed(Codes[key.Key]) &&
                key.Modifiers == GodotActionInput.Modifiers()) return true;
        }
        return false;
    }

    internal static bool Group(string action, out int number, out bool create)
    {
        create = action.StartsWith("create-group-", StringComparison.Ordinal);
        number = 0;
        return (create || action.StartsWith("select-group-", StringComparison.Ordinal)) &&
            int.TryParse(action.AsSpan(13), out number) && number is >= 1 and <= 10;
    }
}
