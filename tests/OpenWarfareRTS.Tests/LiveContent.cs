using DeclarativeContent;
using OpenWarfareRTS.Content;

/// <summary>Live game content; used only by checks that intentionally validate game manifests.</summary>
internal static class LiveContent
{
    public static ContentFiles Files { get; } = ContentFiles.FromDirectory(Path.Combine("sandbox", "content"));
    public static GameManifest Manifest(string path) => GameManifest.Load(Files, path);
    public static ContentSource Read(string path) => Files.Read(path);
}
