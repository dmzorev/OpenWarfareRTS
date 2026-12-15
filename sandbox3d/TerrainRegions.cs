using Godot;
using OpenWarfareRTS.Core.Navigation;
using static TerrainNature;

/// <summary>Map-local influences in cell coordinates. Bounds enclose a feathered ellipse.</summary>
[Tool, GlobalClass]
public partial class TerrainRegions : Resource
{
    [Export] public int Seed { get; set; } = -1;
    [Export(PropertyHint.Range, "-1,1,0.01")] public float BaseMoisture { get; set; } = -1;
    [Export] public Godot.Collections.Array<Rect2> WetMeadows { get; set; } = [];
    [Export] public Godot.Collections.Array<Rect2> DryUplands { get; set; } = [];
    [Export] public Godot.Collections.Array<Rect2> RockySlopes { get; set; } = [];
    [Export] public Godot.Collections.Array<Rect2> WoodlandEdges { get; set; } = [];
    [Export] public Godot.Collections.Array<Rect2> AlluvialFans { get; set; } = [];
    [Export] public bool PreviewMoisture { get; set; }

    internal static TerrainMoisture Bake(NavigationGrid grid, TerrainErosion? erosion, DirectionalLight3D? sun,
        float baseMoisture, int seed, TerrainRegions? regions)
    {
        var light = sun?.Transform.Basis.Z ?? Vector3.Up;
        var direction = new Vector2(light.X, light.Z);
        var upSun = (Vector2I)(direction.Normalized() * 2).Round();
        var field = new Color[grid.CellCount];
        float Height(int x, int y) => grid.SurfaceAt(Math.Clamp(y, 0, grid.Height - 1) * grid.Width +
            Math.Clamp(x, 0, grid.Width - 1)).Elevation / (float)grid.CellSize;

        // Drain ridges towards the valley floor. A slope facing the light dries
        // faster, while a higher shelf on the sunward side shelters its foot.
        for (int y = 0; y < grid.Height; y++)
        for (int x = 0; x < grid.Width; x++)
        {
            int i = y * grid.Width + x;
            float z = Height(x, y);
            float basin = (Height(x - 3, y) + Height(x + 3, y) + Height(x, y - 3) + Height(x, y + 3)) * .25f - z;
            var rise = grid.SurfaceRiseAt(i);
            var slope = new Vector2(rise.X, rise.Y) / grid.CellSize;
            float shelter = Mathf.SmoothStep(.35f, 2.4f, Height(x + upSun.X, y + upSun.Y) - z);
            var p = new Vector2(x + .5f, y + .5f);
            float moisture = baseMoisture + .09f - .29f * Mathf.SmoothStep(0, 5, z)
                + .10f * Math.Clamp(basin, -1, 1) + .13f * shelter
                + Math.Clamp(.55f * slope.Dot(direction) - .18f * slope.Length(), -.16f, .13f)
                + .39f * (Field(p * .081f, seed) - .5f);
            field[i] = new(moisture, 0, 0, 0);
        }

        // Stamps of the same kind form a union, including where two lobes
        // overlap. Each pass visits only the bounds painted by the author.
        var weights = regions == null ? [] : new float[grid.CellCount];
        if (regions != null)
        {
            Apply(regions.WetMeadows, new(.32f, 0, 0, 0));
            Apply(regions.DryUplands, new(-.31f, 0, 0, 0));
            Apply(regions.RockySlopes, new(-.13f, 1, 0, 0));
            Apply(regions.WoodlandEdges, new(.17f, 0, 1, 0));
            Apply(regions.AlluvialFans, new(.08f, 0, 0, 1));
        }
        return new TerrainMoisture(grid.Width, grid.Height, field, seed, erosion);

        void Apply(IEnumerable<Rect2> areas, Color effect)
        {
            Array.Clear(weights);
            foreach (var rect in areas)
            {
                var area = rect.Abs();
                if (!area.HasArea()) continue;
                var start = (Vector2I)area.Position.Floor().Max(Vector2.Zero);
                var end = (Vector2I)area.End.Ceil().Min(new Vector2(grid.Width, grid.Height));
                for (int y = start.Y; y < end.Y; y++)
                for (int x = start.X; x < end.X; x++)
                {
                    var p = new Vector2(x + .5f, y + .5f);
                    float radius = ((p - area.GetCenter()) * 2 / area.Size).Length();
                    if (radius >= 1) continue;
                    float fringe = (Field(p * .27f, seed + 3) - .5f) * .54f;
                    float weight = 1 - Mathf.SmoothStep(.21f, 1, radius + fringe * radius * (1 - radius));
                    int i = y * grid.Width + x;
                    weights[i] = Math.Max(weights[i], weight);
                }
            }
            for (int i = 0; i < field.Length; i++) field[i] += effect * weights[i];
        }
    }
}

/// <summary>RGBA stores moisture, exposed stone, woodland edge and alluvium.
/// Both plant placement and the shader read the same quantized samples.</summary>
internal sealed class TerrainMoisture
{
    private readonly int _width, _height;
    private readonly Vector2 _scale;
    private readonly byte[] _pixels;
    internal ReadOnlySpan<byte> Pixels => _pixels;

    internal TerrainMoisture(int width, int height, Color[] field, int seed, TerrainErosion? erosion)
    {
        float resolution = Math.Min(4, 1024f / Math.Max(width, height));
        _width = Math.Clamp(Mathf.CeilToInt(width * resolution), 1, 1024);
        _height = Math.Clamp(Mathf.CeilToInt(height * resolution), 1, 1024);
        _scale = new(_width / (float)width, _height / (float)height);
        _pixels = new byte[_width * _height * 4];
        for (int y = 0; y < _height; y++)
        for (int x = 0; x < _width; x++)
        {
            var p = new Vector2(x + .5f, y + .5f) / _scale;
            var value = Linear(p, width, height, field);
            float fine = Field(p * .38f, seed + 7) - .5f;
            value.R += fine * .25f;
            if (erosion != null)
            {
                var marks = erosion.Sample(p);
                value.R += .29f * marks.Hollow + .1f * marks.Runoff - .16f * marks.Bedrock - .12f * marks.Talus;
            }
            int i = (y * _width + x) * 4;
            _pixels[i] = (byte)Mathf.RoundToInt(Math.Clamp(value.R, 0, 1) * 255);
            _pixels[i + 1] = (byte)value.G8;
            _pixels[i + 2] = (byte)value.B8;
            _pixels[i + 3] = (byte)value.A8;
        }
    }

    private Color Linear(Vector2 p, int width, int height, Color[]? field = null)
    {
        var q = (p - Vector2.One * .5f).Clamp(Vector2.Zero, new(width - 1, height - 1));
        int x = (int)q.X, y = (int)q.Y, right = Math.Min(x + 1, width - 1);
        int a = y * width, b = Math.Min(y + 1, height - 1) * width;
        return Read(a + x).Lerp(Read(a + right), q.X - x)
            .Lerp(Read(b + x).Lerp(Read(b + right), q.X - x), q.Y - y);

        Color Read(int i) => field == null ? ReadPixel(i) : field[i];
    }

    internal Color Sample(Vector2 cells) => Linear(cells * _scale, _width, _height);

    private Color ReadPixel(int i) => Color.Color8(_pixels[4 * i], _pixels[4 * i + 1], _pixels[4 * i + 2], _pixels[4 * i + 3]);

    internal void Bind(ShaderMaterial material, bool preview)
    {
        using var image = Image.CreateFromData(_width, _height, false, Image.Format.Rgba8, _pixels);
        image.GenerateMipmaps();
        material.SetShaderParameter("nature_map", ImageTexture.CreateFromImage(image));
        material.SetShaderParameter("has_regions", true);
        material.SetShaderParameter("preview_moisture", preview && Engine.IsEditorHint());
    }
}
