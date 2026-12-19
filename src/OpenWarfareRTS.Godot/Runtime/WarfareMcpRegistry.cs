using System.Text.Json;

namespace OpenWarfareRTS.Godot.Automation;

/// <summary>Registers the tools and JSON resources of one local game host before it starts listening.</summary>
public sealed class WarfareMcpRegistry
{
    private sealed record Tool(string Description, JsonElement Schema, bool ReadOnly, Func<JsonElement, ValueTask<object>> Invoke);
    private sealed record Resource(string Name, string Description, Func<object> Read);
    private readonly Dictionary<string, Tool> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Resource> _resources = new(StringComparer.Ordinal);
    private bool _frozen;

    /// <summary>Register a tool with a JSON Schema object. The callback validates game-specific arguments and returns a JSON object.</summary>
    public void RegisterTool(string name, string description, string inputSchema, Func<JsonElement, ValueTask<object>> invoke, bool readOnly = false)
    {
        CheckRegistration();
        if (name is not { Length: > 0 and <= 128 } || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            throw new ArgumentException("Invalid MCP tool name.", nameof(name));
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(invoke);
        using var schema = JsonDocument.Parse(inputSchema);
        if (schema.RootElement.ValueKind != JsonValueKind.Object || !schema.RootElement.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String || type.GetString() != "object")
            throw new ArgumentException("Expected an object input schema.", nameof(inputSchema));
        if (!_tools.TryAdd(name, new(description, schema.RootElement.Clone(), readOnly, invoke)))
            throw new ArgumentException($"Duplicate MCP tool '{name}'.", nameof(name));
    }

    /// <summary>Register a read-only JSON resource at a stable, absolute URI. Its callback runs on the game thread.</summary>
    public void RegisterResource(string uri, string name, string description, Func<object> read)
    {
        CheckRegistration();
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var address) || address.Scheme != "warfare" || address.Host.Length == 0)
            throw new ArgumentException("Expected a warfare:// resource URI with a game namespace.", nameof(uri));
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(read);
        if (!_resources.TryAdd(uri, new(name, description, read)))
            throw new ArgumentException($"Duplicate MCP resource '{uri}'.", nameof(uri));
    }

    private void CheckRegistration()
    {
        if (_frozen) throw new InvalidOperationException("The MCP registry is frozen after host startup.");
    }

    internal void Freeze() => _frozen = true;

    internal async ValueTask<object> Dispatch(JsonElement request) => request.GetProperty("method").GetString() switch
    {
        "catalogue" => new
        {
            tools = _tools.Select(pair => new { name = pair.Key, description = pair.Value.Description, inputSchema = pair.Value.Schema,
                annotations = new { readOnlyHint = pair.Value.ReadOnly } }).ToArray(),
            resources = _resources.Select(pair => new { uri = pair.Key, name = pair.Value.Name, description = pair.Value.Description,
                mimeType = "application/json" }).ToArray()
        },
        "call" when request.GetProperty("name").GetString() is { } name && _tools.TryGetValue(name, out var tool) =>
            await tool.Invoke(request.GetProperty("arguments")),
        "read" when request.GetProperty("uri").GetString() is { } uri && _resources.TryGetValue(uri, out var resource) =>
            resource.Read(),
        _ => throw new ArgumentException("Unregistered Warfare-MCP operation.")
    };
}
