using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using Variation = TerrainRocks.Variation;

/// <summary>Optional visual scatter. Only the recipe and map exclusions are saved.</summary>
[Tool, GlobalClass]
public partial class TerrainNature : Resource
{
    [Export] public int Seed { get; set; } = 1;
    [Export] public ShaderMaterial? GrassMaterial { get; set; }
    [Export] public string[] Meadow { get; set; } = ["ground"];
    [Export(PropertyHint.Range, "0,2,0.05")] public float GrassDensity { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float StoneDensity { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float OutcropDensity { get; set; } = 1;

    internal enum Kind { Grass, Stone, Outcrop }
    internal readonly record struct Instance(Transform3D Transform, Color Tint);
    internal readonly record struct Batch(Kind Kind, Vector2I Chunk);
    private const int ChunkSize = 16;

    internal ShaderMaterial? Build(GameMap map, TerrainAppearance style, IEnumerable<Rect2I> exclusions,
        Node parent, ShaderMaterial terrain, TerrainRockContact contact)
    {
        var layout = Scatter(map, style, exclusions);
        ShaderMaterial? grass = null;
        var meshes = new Dictionary<Kind, ArrayMesh>();
        foreach (var (key, items) in layout)
        {
            bool blades = key.Kind == Kind.Grass;
            if (!meshes.TryGetValue(key.Kind, out var mesh))
            {
                if (blades)
                {
                    grass = (ShaderMaterial)(GrassMaterial ??
                        throw new InvalidDataException("Assign a grass material or set GrassDensity to zero.")).Duplicate();
                    grass.SetShaderParameter("map_size", terrain.GetShaderParameter("map_size"));
                    mesh = TerrainNatureMeshes.Tuft(grass);
                }
                else mesh = TerrainNatureMeshes.Rock(terrain, key.Kind == Kind.Outcrop);
                meshes.Add(key.Kind, mesh);
            }
            var batch = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh,
                UseCustomData = blades, InstanceCount = items.Count
            };
            for (int i = 0; i < items.Count; i++)
            {
                batch.SetInstanceTransform(i, items[i].Transform);
                if (blades) batch.SetInstanceCustomData(i, items[i].Tint);
                else contact.Stone(items[i].Transform);
            }
            parent.AddChild(new MultiMeshInstance3D
            {
                Name = $"{key.Kind}_{key.Chunk.X}_{key.Chunk.Y}", Multimesh = batch,
                CastShadow = blades ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On
            });
        }
        return grass;
    }

    internal Dictionary<Batch, List<Instance>> Scatter(GameMap map, TerrainAppearance style, IEnumerable<Rect2I> exclusions)
    {
        var grid = map.Grid;
        var layout = new Dictionary<Batch, List<Instance>>();
        var reserved = new bool[grid.CellCount];
        var bounds = new Rect2I(0, 0, grid.Width, grid.Height);
        foreach (var rect in exclusions) Reserve(rect.Abs());
        foreach (var pos in map.ObjectPositions) ClearAround(pos, 3);
        if (map.IsSkirmish)
            foreach (string slot in map.Slots) ClearAround(map.StartPosition(slot), 5);

        void ClearAround(WorldPosition p, int radius)
        {
            var center = new Vector2(p.X, p.Y) / grid.CellSize;
            Reserve(new((Vector2I)(center - Vector2.One * radius).Floor(), Vector2I.One * (2 * radius + 1)));
        }

        void Reserve(Rect2I rect)
        {
            var area = bounds.Intersection(rect);
            for (int y = area.Position.Y; y < area.End.Y; y++)
                Array.Fill(reserved, true, y * grid.Width + area.Position.X, area.Size.X);
        }

        var meadow = Meadow.ToHashSet(StringComparer.Ordinal);
        var rock = style.Rock.ToHashSet(StringComparer.Ordinal);
        var scree = style.Scree.ToHashSet(StringComparer.Ordinal);
        float size = grid.CellSize / (float)WorldPosition.UnitsPerCell;
        float grass = Math.Clamp(GrassDensity, 0, 2);
        float stones = Math.Clamp(StoneDensity, 0, 2);
        float beds = Math.Clamp(OutcropDensity, 0, 2);
        for (int y = 0; y < grid.Height; y++)
        for (int x = 0; x < grid.Width; x++)
        {
            int index = y * grid.Width + x;
            if (reserved[index] || grid.IsCliff(index) || map.TerrainAt(x, y) == "water") continue;
            string paint = map.VisualAt(x, y);
            bool turf = meadow.Contains(paint);
            bool shelf = rock.Contains(paint);
            if (!turf && !shelf && !scree.Contains(paint)) continue;
            var rise = grid.SurfaceRiseAt(index);
            var slope = new Vector2(rise.X, rise.Y) / grid.CellSize;
            if (slope.LengthSquared() > .25f * .25f) continue;
            var align = new Basis(new Quaternion(Vector3.Up, new Vector3(-slope.X, 1, -slope.Y).Normalized()));
            var center = new Vector2(x + .5f, y + .5f);
            float level = grid.SurfaceAt(index).Elevation / (float)WorldPosition.UnitsPerCell;
            var chunk = new Vector2I(x / ChunkSize, y / ChunkSize);

            // A common dip across a hillside, with broken ends echoing the cliff beds.
            float vein = Field(center * .24f, Seed + 3);
            var bed = new Variation(x, y, Seed + 7);
            float chance = shelf ? .22f : turf ? .021f : .07f;
            bool outcrop = rise == default && bed.Range(0, 1) < beds * chance * Mathf.SmoothStep(.22f, .68f, vein);
            if (outcrop)
            {
                float angle = (vein - .5f) * 2.8f - .4f + bed.Range(-.41f, .41f);
                if (bed.Range(0, 1) < .5f) angle += Mathf.Pi;
                float height = bed.Range(.22f, .46f);
                var axis = Vector2.FromAngle(-angle);
                var side = axis.Orthogonal();
                var origin = axis * bed.Range(-.08f, .08f) + side * bed.Range(-.08f, .08f);
                Add(Kind.Outcrop, origin, angle, new(bed.Range(.32f, .44f), height, bed.Range(.14f, .24f)));
                Add(Kind.Outcrop, origin + side * .2f + axis * bed.Range(-.15f, .15f), angle + bed.Range(-.23f, .23f),
                    new(bed.Range(.18f, .3f), height * bed.Range(.41f, .89f), .13f));
                if (bed.Range(0, 1) < .52f)
                    Add(Kind.Outcrop, origin - side * .2f + axis * .1f, angle - .19f,
                        new(.23f, height * .41f, .11f));

                // Continue the seam only across level, unreserved ground with the same paint.
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    var step = axis * sign;
                    int dx = Math.Sign(step.X), dy = Math.Sign(step.Y);
                    if (bed.Range(0, 1) < .32f || !Continues(dx, 0) || !Continues(0, dy) || !Continues(dx, dy)) continue;
                    Add(Kind.Outcrop, origin + step * bed.Range(.38f, .59f) + side * bed.Range(-.17f, .17f),
                        angle + bed.Range(-.35f, .35f), new(bed.Range(.16f, .36f), height * bed.Range(.17f, .68f), .13f));
                }

                bool Continues(int dx, int dy)
                {
                    if (!bounds.HasPoint(new(x + dx, y + dy))) return false;
                    int other = index + dy * grid.Width + dx;
                    return !reserved[other] && !grid.IsCliff(other) && map.VisualAt(x + dx, y + dy) == paint &&
                        map.TerrainAt(x + dx, y + dy) != "water" && grid.SurfaceRiseAt(other) == default &&
                        grid.SurfaceAt(other).Elevation == grid.SurfaceAt(index).Elevation;
                }
                continue;
            }

            var stone = new Variation(x, y, Seed + 11);
            if (stone.Range(0, 1) < stones * (shelf ? .21f : turf ? .052f : .12f))
            {
                float r = stone.Range(.095f, .285f);
                float limit = .5f - r;
                var p = new Vector2(stone.Range(-limit, limit), stone.Range(-limit, limit));
                Add(Kind.Stone, p, stone.Range(0, Mathf.Tau), new(r, r * stone.Range(.53f, .96f), r * stone.Range(.56f, .92f)));
            }

            if (!turf || grass <= 0) continue;
            var random = new Variation(x, y, Seed);
            float dryness = Field(center * .27f, Seed + 17);
            // Sample in continuous map coordinates so patch boundaries cross cell and batch seams.
            for (int i = 0; i < 10; i++)
            {
                var p = new Vector2(random.Range(-.49f, .49f), random.Range(-.49f, .49f));
                float roll = random.Range(0, 1);
                float scale = random.Range(.53f, 1.18f);
                float angle = random.Range(0, Mathf.Tau);
                float height = random.Range(.75f, 1.27f);
                var tint = new Color(Math.Clamp(dryness + random.Range(-.15f, .15f), 0, 1), random.Range(.77f, 1), 0);
                if (roll >= grass * (.018f + .66f)) continue;
                var point = center + p;
                float field = .59f * Field(point * .56f, Seed + 23) + .41f * Field(point * 1.65f, Seed + 29);
                float lush = Mathf.SmoothStep(.37f, .72f, field);
                if (roll < grass * (.018f + .66f * lush))
                    Add(Kind.Grass, p, angle, new Vector3(1, height, 1) * (scale * (.72f + .46f * lush)), tint);
            }

            void Add(Kind kind, Vector2 offset, float angle, Vector3 scale, Color tint = default)
            {
                var position = new Vector3((center.X + offset.X) * size, level + slope.Dot(offset) * size,
                    (center.Y + offset.Y) * size);
                var basis = align * new Basis(Vector3.Up, angle) * Basis.FromScale(scale * size);
                var key = new Batch(kind, chunk);
                if (!layout.TryGetValue(key, out var items)) layout.Add(key, items = []);
                items.Add(new(new(basis, position), tint));
            }
        }
        return layout;
    }

    private static float Field(Vector2 point, int seed)
    {
        var cell = point.Floor();
        var t = point - cell;
        t = t * t * (Vector2.One * 3 - 2 * t);
        int x = (int)cell.X, y = (int)cell.Y;
        return Mathf.Lerp(Mathf.Lerp(Sample(x, y), Sample(x + 1, y), t.X),
            Mathf.Lerp(Sample(x, y + 1), Sample(x + 1, y + 1), t.X), t.Y);

        float Sample(int u, int v) => new Variation(u, v, seed).Range(0, 1);
    }
}
