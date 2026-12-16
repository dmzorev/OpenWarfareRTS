using System.Collections;
using DeclarativeContent;

namespace OpenWarfareRTS.Content;

/// <summary>Canonical order and binary representation for typed extension settings.</summary>
public static class ExtensionOptions
{
    // Sort after inheritance. Factories see the same dictionary order even if YAML fields were reordered.
    public static ContentNode Ordered(ContentNode node) => node with
    {
        Fields = node.Fields?.OrderBy(f => f.Key, StringComparer.Ordinal)
            .ToDictionary(f => f.Key, f => Ordered(f.Value), StringComparer.Ordinal),
        Items = node.Items?.Select(Ordered).ToArray()
    };

    // Mirror Options.Bind's public settable properties, including defaults. JSON attributes have no effect.
    public static void WriteOption(BinaryWriter writer, object? value)
    {
        writer.Write(value != null);
        switch (value)
        {
            case null: return;
            case string text: writer.Write(text); return;
            case int number: writer.Write(number); return;
            case bool flag: writer.Write(flag); return;
            case double real: writer.Write(real); return;
            case Enum item: writer.Write(item.ToString("D")); return;
            case Array array:
                writer.Write(array.Length);
                foreach (var element in array) WriteOption(writer, element);
                return;
            case IDictionary map:
                writer.Write(map.Count);
                foreach (var key in map.Keys.Cast<string>().Order(StringComparer.Ordinal))
                {
                    writer.Write(key);
                    WriteOption(writer, map[key]);
                }
                return;
        }
        var properties = value.GetType().GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)
            .Where(p => p.SetMethod != null).OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        writer.Write(properties.Length);
        foreach (var property in properties)
        {
            writer.Write(property.Name);
            WriteOption(writer, property.GetValue(value));
        }
    }
}
