using DeclarativeContent;
using OpenWarfareRTS.Content;

/// <summary>Frozen snapshot under sandbox/content/test; game changes must not affect these tests.</summary>
internal static class TestContent
{
    public const string DefaultMap = "maps/skirmish.yaml";
    public const string DefaultStartSet = "topdown/start-sets/supply.yaml";

    public static ContentFiles Files { get; } = ContentFiles.FromDirectory(Path.Combine("sandbox", "content"));
    public static GameManifest Manifest(string path) => GameManifest.Load(Files, UnderTest(path));
    public static ContentSource Read(string path) => Files.Read(UnderTest(path));
    private static string UnderTest(string path) =>
        path.StartsWith("test/", StringComparison.Ordinal) ? path : "test/" + path;
}
