using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class TerrainDecorationView
{
    internal Node3D Node { get; } = new() { Name = "TerrainDecorations" };
    private readonly Dictionary<string, SpriteBatch> _batches = new(StringComparer.Ordinal);

    internal TerrainDecorationView(IReadOnlyList<MapDecoration> layout)
    {
        foreach (var group in layout.GroupBy(item => item.Variant, StringComparer.Ordinal))
        {
            var (texture, size) = Artwork(group.Key);
            var resolved = SpriteBatch.Resolve(texture);
            var batch = new SpriteBatch(resolved.Texture, resolved.Region, false);
            batch.Node.Name = group.Key;
            foreach (var item in group)
                batch.Add(new(item.Cell.X + 0.5f, 0.01f, item.Cell.Y + 0.5f), 0, size, Colors.White, Colors.Transparent);
            batch.Publish();
            Node.AddChild(batch.Node);
            _batches.Add(group.Key, batch);
        }
    }

    internal void VerifyLayout(IReadOnlyList<MapDecoration> layout)
    {
        var rendered = new List<MapDecoration>(layout.Count);
        foreach (var (variant, batch) in _batches)
        {
            if (batch.Node.Multimesh.VisibleInstanceCount != batch.Count)
                throw new InvalidOperationException("The decoration batch did not publish every placement.");
            for (int i = 0; i < batch.Count; i++)
            {
                var position = batch.PositionAt(i);
                int x = Mathf.FloorToInt(position.X), y = Mathf.FloorToInt(position.Z);
                if (position.X != x + 0.5f || position.Z != y + 0.5f)
                    throw new InvalidOperationException("The decoration batch shifted a cell anchor.");
                rendered.Add(new(new(x, y), variant));
            }
        }
        if (!rendered.OrderBy(item => item.Cell.Y).ThenBy(item => item.Cell.X).SequenceEqual(layout))
            throw new InvalidOperationException("The rendered decoration layout differs from the compiled map.");
    }

    internal static (Texture2D Texture, Vector2 Size) Artwork(string variant)
    {
        var (art, size) = variant switch
        {
            "trees" => ("trees", new Vector2(0.98f, 0.92f)),
            "trees-small" => ("trees", new Vector2(0.68f, 0.64f)),
            "rocks" => ("rocks", new Vector2(0.8f, 0.8f)),
            "cliff" => ("cliff", new Vector2(0.96f, 0.96f)),
            _ => throw new ArgumentException("Unknown terrain decoration: " + variant)
        };
        var path = "res://assets/buildings/" + art + ".png";
        return (GD.Load<Texture2D>(path) ?? throw new IOException("Missing terrain decoration: " + path), size);
    }
}
