using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

public partial class Sandbox
{
    private bool _ramps, _verifyRamps;
    private RampScenario? _rampScenario;
    private TerrainSurface? _rampTerrain;
    private CoastalWaterView? _coastalWater;

    private UnitCatalog LoadRampCatalog()
    {
        var locomotion = LocomotionCatalog.Load(_manifest.Terrain.Append(_manifest.Files.Read("labs/ramp-locomotors.yaml")));
        var weapons = WeaponCatalog.Load(_manifest.Weapons, _manifest.Armor, locomotion);
        return UnitCatalog.Load(_manifest.Rules.Append(_manifest.Files.Read("labs/ramp-units.yaml")), locomotion, weapons, _manifest.Armor);
    }

    private void AddRampTerrain(NavigationGrid grid, GameMap? map, Func<string, Texture2D> textureFor)
    {
        var covers = (_coastalWater?.GroundIds ?? map?.VisualIds ??
            (_bridges ? ["water", "road", "mud", "grass"] : ["grass", "rock-ramp", "mountains"]))
            .ToDictionary(id => id, textureFor, StringComparer.Ordinal);
        var cliff = GD.Load<Texture2D>("res://assets/terrain/cliff-face.png")
            ?? throw new InvalidOperationException("Missing terrain texture: cliff-face");
        var overWater = _bridgeViews.Values.Where(view => view.Elevation > 0).Select(view => view.Deck).ToArray();
        _rampTerrain = new(grid, (x, y) => covers[_bridges ? BridgeTerrainAt(x, y) : _coastalWater?.GroundAt(x, y) ?? map?.VisualAt(x, y) ??
            (grid.IsCliff(grid.Index(new(x, y))) ? "mountains" : grid.SurfaceRiseAt(grid.Index(new(x, y))) == default ? "grass" : "rock-ramp")], cliff,
            (x, y) => map?.UpperVisualAt(x, y) is { } id ? covers.GetValueOrDefault(id) ?? textureFor(id) : null,
            _bridges ? (x, y) => BridgeTerrainAt(x, y) == "water" ? -410 : null :
            overWater.Length == 0 ? null : (x, y) => overWater.Any(deck => deck.Contains(x, y)) ? 0 : null);
        AddChild(new MeshInstance3D { Name = "RaisedTerrain", Mesh = _rampTerrain.Mesh });
    }

    private WorldPosition? RampPick(Vector2 pixel) =>
        _rampTerrain is { } terrain && _camera is { } camera ? terrain.Pick(camera, pixel) : null;
}
