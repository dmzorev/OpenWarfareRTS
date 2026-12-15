using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private sealed record SpanView(MapBridgeDeck Deck, int Level, Node3D[] States)
    {
        public bool Open => !States[2].Visible;

        public void Show(int state)
        {
            for (int i = 0; i < States.Length; i++) States[i].Visible = i == state;
        }
    }

    private readonly Dictionary<EntityId, SpanView> _bridgeViews = [];

    internal static BridgeArtwork BridgeRenderer(FogWorldView? fog)
    {
        using var stream = typeof(Sandbox3D).Assembly.GetManifestResourceStream("bridge/sections.png")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        using var image = new Image();
        if (image.LoadPngFromBuffer(bytes.ToArray()) != Error.Ok)
            throw new InvalidDataException("Cannot decode bridge sections.");
        image.GenerateMipmaps();
        return new(ImageTexture.CreateFromImage(image), fog);
    }

    private void BuildBridges(MapMatch match)
    {
        var renderer = BridgeRenderer(_fogView);
        foreach (var (actor, deck) in match.Bridges)
        {
            var grid = match.Map.Grid;
            int level = grid.SurfaceAt(grid.Index(new(deck.X, deck.Y))).Elevation;
            var states = renderer.Build(deck, level / (float)CellSize, match.Map.HasWaterUnderpass(deck));
            foreach (var state in states)
            {
                foreach (var mesh in state.GetChildren().OfType<MeshInstance3D>())
                    mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.DoubleSided;
                AddChild(state);
            }
            _bridgeViews.Add(actor, new(deck, level, states));
        }
    }

    private NavigationGrid? _bridgeGrid;
    private bool WaterOrder
    {
        get
        {
            if (_bridgeViews.Count == 0 || _selection.Count == 0) return false;
            foreach (var id in _selection.Ids)
                if (!_actors.TryGetValue(id, out var actor) || !actor.Model.WaterDraft.HasValue) return false;
            return true;
        }
    }

    private NavigationGrid? OrderGrid => WaterOrder ? _baseMatch?.Match?.Map.WaterBridgeFloor : _bridgeGrid ?? _baseMatch?.Grid;

    private WorldPosition? PickSurface(Vector2 pixel, out float depth, bool water = false)
    {
        var point = _terrain.Pick(_camera, pixel, out depth);
        if (water || _bridgeViews.Count == 0) return point;
        var origin = _camera.ProjectRayOrigin(pixel);
        var ray = _camera.ProjectRayNormal(pixel);
        foreach (var span in _bridgeViews.Values)
        {
            if (!span.Open || ray.Y >= 0) continue;
            float t = (span.Level / (float)CellSize - origin.Y) / ray.Y;
            if (t <= 0 || t * t >= depth) continue;
            var hit = origin + ray * t;
            if (!span.Deck.Contains(Mathf.FloorToInt(hit.X), Mathf.FloorToInt(hit.Z))) continue;
            depth = t * t;
            point = new((int)(hit.X * CellSize), (int)(hit.Z * CellSize), span.Level);
        }
        return point;
    }
}
