using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class CoastalWaterView
{
    internal const string Marker = "water-surface";
    private const string SandyBank = "shore-sand";
    private const int ShoreRange = 5;
    private readonly string[] _ground;
    private readonly int _width;

    internal MeshInstance3D Node { get; }
    internal ShaderMaterial Material { get; }
    internal AmphibiousWaterView Amphibious { get; }
    internal IReadOnlyList<string> GroundIds { get; }

    internal CoastalWaterView(GameMap map)
    {
        int width = map.Grid.Width, height = map.Grid.Height;
        var wet = new bool[width * height];
        var ground = new string[wet.Length];
        var profiles = new Color[wet.Length];
        int left = width, right = 0, top = height, bottom = 0;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                string visual = map.VisualAt(x, y);
                ground[cell] = visual;
                if (visual == Marker)
                {
                    wet[cell] = true;
                    ground[cell] = "sand";
                    left = Math.Min(left, x); right = Math.Max(right, x + 1);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1);
                    continue;
                }

                if (visual == SandyBank || visual.StartsWith("water-mud-", StringComparison.Ordinal)) ground[cell] = "mud";
                else if (visual.StartsWith("water-grass-", StringComparison.Ordinal)) ground[cell] = "grass";
                profiles[cell] = (visual, map.TerrainAt(x, y)) switch
                {
                    (SandyBank or "sand", _) => Colors.Red,
                    ("rock-ramp", _) or (_, "mountains") => Colors.Blue,
                    (_, "road") => Colors.Black,
                    _ => Colors.Lime
                };
            }

        GroundIds = ground.Distinct(StringComparer.Ordinal).ToArray();
        using var field = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                bool water = wet[cell];
                int best = ShoreRange * ShoreRange;
                var profile = profiles[cell];
                for (int sy = Math.Max(0, y - ShoreRange); sy <= Math.Min(height - 1, y + ShoreRange); sy++)
                    for (int sx = Math.Max(0, x - ShoreRange); sx <= Math.Min(width - 1, x + ShoreRange); sx++)
                    {
                        int neighbor = sy * width + sx;
                        if (wet[neighbor] == water) continue;
                        int dx = sx - x, dy = sy - y;
                        int squared = dx * dx + dy * dy;
                        if (squared >= best) continue;
                        best = squared;
                        if (water) profile = profiles[neighbor];
                    }
                float distance = MathF.Sqrt(best) - 0.5f;
                profile.A = 0.5f + (water ? distance : -distance) / (2 * ShoreRange);
                field.SetPixel(x, y, profile);
            }

        Material = new ShaderMaterial
        {
            Shader = GD.Load<Shader>("res://shaders/coastal_water.gdshader"),
            RenderPriority = -3
        };
        var coast = ImageTexture.CreateFromImage(field);
        var mapSize = new Vector2(width, height);
        Material.SetShaderParameter("coast", coast);
        Material.SetShaderParameter("map_size", mapSize);
        Material.SetShaderParameter("sand", GD.Load<Texture2D>("res://assets/terrain/sand.png"));
        Amphibious = new(coast, mapSize);
        var size = new Vector2(right - left + 4, bottom - top + 4);
        Node = new MeshInstance3D
        {
            Name = "CoastalWater",
            Mesh = new PlaneMesh { Size = size },
            Position = new Vector3((left + right) * 0.5f, 0.014f, (top + bottom) * 0.5f),
            MaterialOverride = Material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };

        // The beds are cosmetic. Orders still target the original map surface.
        _ground = ground;
        _width = width;
    }

    internal string GroundAt(int x, int y) => _ground[y * _width + x];
}
