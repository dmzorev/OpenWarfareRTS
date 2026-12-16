using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DeclarativeContent;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace OpenWarfareRTS.Content;

/// <summary>Presentation only. Each layer can override the preceding layer, never itself.</summary>
public sealed class LocalizedText(string language)
{
    private readonly CultureInfo _culture = CultureInfo.GetCultureInfo(language);
    private readonly Dictionary<string, string> _text = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompositeFormat> _formats = new(StringComparer.Ordinal);

    public const string FallbackLanguage = "en";

    public static string SelectLanguage(string? preference, string? systemLanguage, IEnumerable<string> supported)
    {
        string? code = string.IsNullOrWhiteSpace(preference) ? systemLanguage : preference;
        return supported.FirstOrDefault(id => string.Equals(id, code, StringComparison.OrdinalIgnoreCase))
            ?? FallbackLanguage;
    }

    public static LocalizedText Load(string language, Func<string, IEnumerable<ContentSource>> shared,
        Func<string, IEnumerable<ContentSource>> game)
    {
        var catalog = new LocalizedText(language);
        void Add(string locale)
        {
            catalog.AddLayer(shared(locale));
            catalog.AddLayer(game(locale));
        }
        Add(FallbackLanguage);
        if (language != FallbackLanguage) Add(language);
        return catalog;
    }

    public static Dictionary<string, T> ReadMap<T>(ContentSource source)
    {
        try
        {
            return new DeserializerBuilder().WithDuplicateKeyChecking().Build()
                .Deserialize<Dictionary<string, T>>(source.Text) ?? [];
        }
        catch (YamlException error)
        {
            throw new InvalidDataException($"{source.Name} ({error.Start}): {error.Message}", error);
        }
    }

    public void AddLayer(IEnumerable<ContentSource> files)
    {
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        foreach (var (key, value) in ReadMap<string>(file))
        {
            if (string.IsNullOrWhiteSpace(key) || value is null)
                throw new InvalidDataException($"{file.Name}: missing localization key or value for '{key}'.");
            if (!seen.TryAdd(key, file.Name))
                throw new InvalidDataException($"{file.Name}: duplicate '{key}' from {seen[key]}.");
            try
            {
                if (value.Contains('{') || value.Contains('}') || _formats.ContainsKey(key))
                {
                    var format = CompositeFormat.Parse(value);
                    if (_text.TryGetValue(key, out string? original) && !Arguments(original).SetEquals(Arguments(value)))
                        throw new FormatException("Placeholder indices differ from the original.");
                    _formats[key] = format;
                }
                _text[key] = value;
            }
            catch (FormatException error)
            {
                throw new InvalidDataException($"{file.Name}: {key}: {error.Message}", error);
            }
        }

        static HashSet<int> Arguments(string pattern) => Regex.Matches(pattern, @"(?<!\{)\{([0-9]+)")
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToHashSet();
    }

    public string Text(string key) => _text.GetValueOrDefault(key, key);
    public string Format(string key, params object?[] values) => _formats.TryGetValue(key, out var pattern)
        ? string.Format(_culture, pattern, values) : Text(key);
}

public sealed class Announcer
{
    public string Name { get; init; } = "";
    public Dictionary<string, string> Clips { get; init; } = new(StringComparer.Ordinal);
}
