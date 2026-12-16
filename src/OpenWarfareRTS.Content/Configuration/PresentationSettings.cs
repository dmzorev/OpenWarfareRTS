using System.ComponentModel.DataAnnotations;

namespace OpenWarfareRTS.Content;

public enum GameRenderer { Godot3D }
public enum GameCamera { Default, Isometric }

public sealed class PresentationSettings
{
    [Range(1, 60)] public int EventIntervalSeconds { get; init; } = 8;
    [Range(0, 60)] public int SoundIntervalSeconds { get; init; } = 4;
    public GameRenderer Renderer { get; init; } = GameRenderer.Godot3D;
    public GameCamera Camera { get; init; } = GameCamera.Default;
    public Dictionary<string, string> ModelOverrides { get; init; } = new(StringComparer.Ordinal);
}
