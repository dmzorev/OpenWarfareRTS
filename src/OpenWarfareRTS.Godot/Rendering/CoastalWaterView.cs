using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class CoastalWaterView
{
    internal const string Marker = "water-surface";
    private const string Shoal = "water-surface-shoal";
    private const string Trench = "water-surface-trench";
    private const string SandyBank = "shore-sand";
    private const int ShoreRange = 5;
    private readonly string[] _ground;
    private readonly int _width;

    internal MeshInstance3D Node { get; }
    internal ShaderMaterial Material { get; }
    internal AmphibiousWaterView Amphibious { get; }
    internal IReadOnlyList<string> GroundIds { get; }
    internal static bool IsWater(string visual) => visual is Marker or Shoal or Trench;

    internal CoastalWaterView(GameMap map)
    {
        int width = map.Grid.Width, height = map.Grid.Height;
        var wet = new bool[width * height];
        var ground = new string[wet.Length];
        var profiles = new Color[wet.Length];
        bool bathymetric = map.VisualIds.Any(id => id is Shoal or Trench);
        var bedProfiles = bathymetric ? new float[wet.Length] : null;
        int left = width, right = 0, top = height, bottom = 0;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                string visual = map.VisualAt(x, y);
                ground[cell] = visual;
                if (IsWater(visual))
                {
                    wet[cell] = true;
                    ground[cell] = "sand";
                    if (bedProfiles is not null)
                        bedProfiles[cell] = visual switch { Shoal => 0.21f, Trench => 1f, _ => 0.54f };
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
        using var bed = bathymetric ? Image.CreateEmpty(width, height, false, Image.Format.R8) : null;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                bool water = wet[cell];
                int best = ShoreRange * ShoreRange;
                var profile = profiles[cell];
                float depth = 0, weight = 0;
                for (int sy = Math.Max(0, y - ShoreRange); sy <= Math.Min(height - 1, y + ShoreRange); sy++)
                    for (int sx = Math.Max(0, x - ShoreRange); sx <= Math.Min(width - 1, x + ShoreRange); sx++)
                    {
                        int neighbor = sy * width + sx;
                        int dx = sx - x, dy = sy - y;
                        int squared = dx * dx + dy * dy;
                        if (wet[neighbor] == water)
                        {
                            if (water && bedProfiles is not null && squared < 16)
                            {
                                int sampleWeight = 16 - squared;
                                depth += bedProfiles[neighbor] * sampleWeight;
                                weight += sampleWeight;
                            }
                            continue;
                        }
                        if (squared >= best) continue;
                        best = squared;
                        if (water) profile = profiles[neighbor];
                    }
                float distance = MathF.Sqrt(best) - 0.5f;
                profile.A = 0.5f + (water ? distance : -distance) / (2 * ShoreRange);
                field.SetPixel(x, y, profile);
                if (water && bed is not null)
                {
                    float shelf = 1f - MathF.Exp(-distance * (0.32f + profile.G * 0.45f + profile.B * 0.63f));
                    bed.SetPixel(x, y, new Color(depth / weight * shelf, 0, 0));
                }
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
        if (bed is not null)
        {
            Material.SetShaderParameter("bed_depth", ImageTexture.CreateFromImage(bed));
            Material.SetShaderParameter("bathymetric", true);
        }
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
