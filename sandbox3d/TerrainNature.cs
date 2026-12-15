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
    [Export(PropertyHint.Range, "0,2,0.05")] public float DryStemDensity { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float HerbDensity { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float ShrubDensity { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float TreeDensity { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float LitterDensity { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float DeadwoodDensity { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float StoneDensity { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float OutcropDensity { get; set; } = 1;

    internal enum Kind { Grass, FineGrass, DryStems, Herbs, Shrub, Stone, Outcrop, Bank, Gravel, VergeGrass,
        Pine, Oak, Leaves, Needles, Log, Stump }
    internal static bool IsTree(Kind kind) => kind is Kind.Pine or Kind.Oak;
    internal static bool IsForest(Kind kind) => IsTree(kind) || kind is Kind.Leaves or Kind.Needles or Kind.Log or Kind.Stump;
    internal static bool IsPlant(Kind kind) => kind is not (Kind.Stone or Kind.Outcrop or Kind.Bank or Kind.Gravel);
    internal static bool IsRoadside(Kind kind) => kind is Kind.Bank or Kind.Gravel or Kind.VergeGrass;

    internal static bool FitsVerge(RoadMask roads, Vector2 point)
    {
        var m = roads.Sample(point);
        return m.Lane is >= 12 and <= 122 && m.Rut == 0 && m.Haul == 0 && m.Yard == 0;
    }
    internal readonly record struct Instance(Transform3D Transform, Color Tint);
    internal readonly record struct Batch(Kind Kind, Vector2I Chunk);
    internal const int ChunkSize = 16;
    private static readonly Vector2I[] Sides = [Vector2I.Up, Vector2I.Right, Vector2I.Down, Vector2I.Left];

    internal ShaderMaterial? Build(GameMap map, TerrainAppearance style, IEnumerable<Rect2I> exclusions, IEnumerable<Rect2> groves,
        Node parent, ShaderMaterial terrain, TerrainRockContact contact, RoadMask? roads, TerrainClearings? clearings,
        TerrainBackdrop? backdrop, TerrainErosion? erosion, TerrainMoisture? regions)
    {
        var layout = Scatter(map, style, exclusions, groves, roads, erosion, regions);
        ShaderMaterial? grass = null;
        var meshes = new Dictionary<Kind, ArrayMesh>();
        foreach (var (key, items) in layout) AddBatch(parent, key, items, contact, clearings);
        if (backdrop is not null)
        {
            foreach (var (key, items) in backdrop.Decorations) AddBatch(backdrop.Surface, key, items, null, null);
            grass?.SetShaderParameter("backdrop_width", terrain.GetShaderParameter("backdrop_width"));
        }
        return grass;

        void AddBatch(Node target, Batch key, List<Instance> items, TerrainRockContact? marks, TerrainClearings? registry)
        {
            bool plant = IsPlant(key.Kind);
            if (!meshes.TryGetValue(key.Kind, out var mesh))
            {
                if (plant)
                {
                    if (grass is null)
                    {
                        grass = (ShaderMaterial)(GrassMaterial ??
                            throw new InvalidDataException("Assign a grass material for vegetation.")).Duplicate();
                        grass.SetShaderParameter("map_size", terrain.GetShaderParameter("map_size"));
                        grass.SetShaderParameter("bark_pattern", terrain.GetShaderParameter("cover_pattern"));
                    }
                    mesh = TerrainNatureMeshes.Plant(grass, key.Kind);
                }
                else mesh = key.Kind switch
                {
                    Kind.Bank => TerrainNatureMeshes.Bank(terrain),
                    Kind.Gravel => TerrainRocks.ChipMesh(terrain),
                    _ => TerrainNatureMeshes.Rock(terrain, key.Kind == Kind.Outcrop)
                };
                meshes.Add(key.Kind, mesh);
            }
            var batch = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh,
                UseCustomData = plant, InstanceCount = items.Count
            };
            for (int i = 0; i < items.Count; i++)
            {
                batch.SetInstanceTransform(i, items[i].Transform);
                if (plant) batch.SetInstanceCustomData(i, items[i].Tint);
                else if (key.Kind != Kind.Bank) marks?.Stone(items[i].Transform);
                if (IsTree(key.Kind)) marks?.Tree(items[i].Transform, key.Kind == Kind.Pine, LitterDensity);
                if (key.Kind == Kind.Shrub) marks?.Shrub(items[i].Transform);
                if (key.Kind is Kind.Log or Kind.Stump) marks?.Wood(items[i].Transform, key.Kind == Kind.Log);
            }
            registry?.Register(batch, key.Kind, items);
            target.AddChild(new MultiMeshInstance3D
            {
                Name = $"{key.Kind}_{key.Chunk.X}_{key.Chunk.Y}", Multimesh = batch,
                CastShadow = key.Kind is Kind.Grass or Kind.FineGrass or Kind.Herbs or Kind.VergeGrass or
                    Kind.DryStems or Kind.Gravel or Kind.Needles or Kind.Leaves
                    ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On
            });
        }
    }

    internal Dictionary<Batch, List<Instance>> Scatter(GameMap map, TerrainAppearance style,
        IEnumerable<Rect2I> exclusions, IEnumerable<Rect2> groves, RoadMask? roads, TerrainErosion? erosion,
        TerrainMoisture? regions)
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
        float stems = Math.Clamp(DryStemDensity, 0, 2);
        float herbs = Math.Clamp(HerbDensity, 0, 2);
        float shrubs = Math.Clamp(ShrubDensity, 0, 2);
        float stones = Math.Clamp(StoneDensity, 0, 2);
        float beds = Math.Clamp(OutcropDensity, 0, 2);
        var trees = TreeSites(bounds, groves);
        for (int y = 0; y < grid.Height; y++)
        for (int x = 0; x < grid.Width; x++)
        {
            int index = y * grid.Width + x;
            if (reserved[index] || grid.IsCliff(index) || map.TerrainAt(x, y) == "water") continue;
            string paint = map.VisualAt(x, y);
            bool turf = meadow.Contains(paint);
            bool shelf = rock.Contains(paint);
            bool natural = turf || shelf || scree.Contains(paint);
            if (!natural && (roads == null || paint is not ("path" or "worn"))) continue;
            var rise = grid.SurfaceRiseAt(index);
            var slope = new Vector2(rise.X, rise.Y) / grid.CellSize;
            if (slope.LengthSquared() > .25f * .25f) continue;
            var align = new Basis(new Quaternion(Vector3.Up, new Vector3(-slope.X, 1, -slope.Y).Normalized()));
            var center = new Vector2(x + .5f, y + .5f);
            float level = grid.SurfaceAt(index).Elevation / (float)WorldPosition.UnitsPerCell;
            var chunk = new Vector2I(x / ChunkSize, y / ChunkSize);

            if (roads != null) ScatterVerge(roads);
            if (!natural) continue;
            var habitat = regions?.Sample(center) ?? new Color(.5f, 0, 0, 0);
            float damp = habitat.R - .5f;
            float rocky = habitat.G, edge = habitat.B, silt = habitat.A;

            if (erosion != null)
            {
                // Follow the same fans as the material. The larger fragments collect
                // close to the source, with isolated chips further down the slope.
                var debris = new Variation(x, y, Seed + 317);
                for (int i = 0; i < 10; i++)
                {
                    var offset = new Vector2(debris.Range(-.44f, .44f), debris.Range(-.44f, .44f));
                    var mark = erosion.Sample(center + offset);
                    if (debris.Range(0, 1) >= stones * (mark.Talus * .93f + mark.Runoff * .28f)) continue;
                    float radius = debris.Range(.034f, .084f) * (1 + mark.Talus * 1.15f);
                    Add(Kind.Stone, offset, debris.Range(0, Mathf.Tau),
                        new(radius, radius * debris.Range(.34f, .79f), radius * debris.Range(.48f, .94f)));
                }
            }

            // A common dip across a hillside, with broken ends echoing the cliff beds.
            float vein = Field(center * .24f, Seed + 3);
            var bed = new Variation(x, y, Seed + 7);
            float chance = (shelf ? .22f : turf ? .021f : .07f) + .21f * rocky;
            float exposure = erosion?.Sample(center).Bedrock ?? 0;
            bool outcrop = rise == default && bed.Range(0, 1) < beds * (chance * Mathf.SmoothStep(.22f, .68f, vein) + exposure * .65f);
            if (outcrop)
            {
                float angle = (vein - .5f) * 2.8f - .4f + bed.Range(-.41f, .41f);
                if (erosion != null && exposure > .22f) angle = -erosion.Strike(center) + bed.Range(-.2f, .2f);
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
            bool hasStone = stone.Range(0, 1) < stones * ((shelf ? .21f : turf ? .052f : .12f) + .21f * rocky + .09f * silt);
            if (hasStone)
            {
                float r = stone.Range(.095f, .285f) * (1 - .5f * silt);
                float limit = .5f - r;
                var p = new Vector2(stone.Range(-limit, limit), stone.Range(-limit, limit));
                Add(Kind.Stone, p, stone.Range(0, Mathf.Tau), new(r, r * stone.Range(.53f, .96f), r * stone.Range(.56f, .92f)));
            }

            if (!turf) continue;
            if (!hasStone && slope.LengthSquared() <= .12f * .12f && trees.TryGetValue(new(x, y), out var site))
            {
                var tree = new Variation(x, y, Seed + 83);
                var point = center + site.Offset;
                float pine = Field(point * .19f, Seed + 89) + (.16f * Math.Min(level, 2)) - .47f * damp;
                var kind = tree.Range(.25f, .85f) < pine ? Kind.Pine : Kind.Oak;
                float scale = tree.Range(.72f, 1.13f);
                if (site.Roll > .4f) scale *= .84f;
                if (ClearCrown(point, scale))
                    Add(kind, site.Offset, tree.Range(0, Mathf.Tau), new(scale, scale * tree.Range(.84f, 1.13f), scale),
                        new(tree.Range(.15f, .97f), tree.Range(.81f, 1), tree.Range(0, 1)));
            }
            if (grass + stems + herbs + shrubs == 0) continue;
            float dryness = Field(center * .27f, Seed + 17);
            if (regions != null) dryness = Mathf.Lerp(dryness, 1 - habitat.R, .78f);
            float patch = Field(center * .32f, Seed + 31);
            // Sheltered pockets beside a cliff or talus, with occasional groups in open grass.
            if (shrubs > 0 && !hasStone && slope.LengthSquared() <= .12f * .12f)
            {
                bool nearRock = false;
                foreach (var side in Sides)
                {
                    int u = x + side.X, v = y + side.Y;
                    if (!bounds.HasPoint(new(u, v))) continue;
                    if (grid.IsCliff(v * grid.Width + u) || scree.Contains(map.VisualAt(u, v)))
                    {
                        nearRock = true;
                        break;
                    }
                }
                var bush = new Variation(x, y, Seed + 37);
                float grove = Mathf.SmoothStep(.49f, .84f, patch);
                float density = (nearRock ? .18f + .32f * grove : .012f + .19f * grove) + .34f * edge;
                if (bush.Range(0, 1) < shrubs * density * (1 + damp) * (1 - .65f * silt))
                {
                    var offset = new Vector2(bush.Range(-.15f, .15f), bush.Range(-.15f, .15f));
                    float scale = bush.Range(.78f, 1.28f);
                    Add(Kind.Shrub, offset, bush.Range(0, Mathf.Tau),
                        new Vector3(1.13f, bush.Range(.76f, 1.04f), bush.Range(.72f, 1.09f)) * scale,
                        new(dryness, bush.Range(.83f, 1), bush.Range(0, 1)));
                }
            }

            // Opposite ends of the same roll separate dry and flowering patches.
            if (stems > 0 || herbs > 0)
            {
                var flowers = new Variation(x, y, Seed + 41);
                float dry = Mathf.SmoothStep(.47f, .86f, dryness);
                float bloom = Mathf.SmoothStep(.49f, .8f, Field(center * .48f, Seed + 43) + .4f * damp) * (1 - dry);
                for (int i = 0; i < 3; i++)
                {
                    var p = new Vector2(flowers.Range(-.4f, .4f), flowers.Range(-.4f, .4f));
                    float roll = flowers.Range(0, 1);
                    float angle = flowers.Range(0, Mathf.Tau);
                    float scale = flowers.Range(.58f, 1.15f);
                    float shade = flowers.Range(.78f, 1);
                    var shape = new Vector3(.73f + .46f * shade, 1, .7f + .6f * roll) * scale;
                    if (roll < stems * .47f * dry)
                        Add(Kind.DryStems, p, angle, shape, new(dryness, shade, 0));
                    else if (1 - roll < herbs * .42f * bloom)
                        Add(Kind.Herbs, p, angle, shape, new(dryness, shade, patch));
                }
            }

            if (grass <= 0) continue;
            var random = new Variation(x, y, Seed);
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
                float lush = GrassCover(point);
                if (regions != null)
                {
                    var local = regions.Sample(point);
                    lush = Math.Clamp(lush + (local.R - .5f) * .68f + local.B * .08f - local.G * .26f - local.A * .36f, 0, 1);
                    height *= .77f + .46f * local.R;
                }
                if (roll < grass * (.018f + .66f * lush))
                    Add(patch + .27f * (height - 1) > .55f ? Kind.FineGrass : Kind.Grass,
                        p, angle, new Vector3(1, height, 1) * (scale * (.72f + .46f * lush)), tint);
            }

            bool ClearCrown(Vector2 point, float radius)
            {
                for (int i = 0; i < 8; i++)
                {
                    var sample = point + Vector2.FromAngle(i * Mathf.Tau / 8) * radius;
                    var cell = (Vector2I)sample.Floor();
                    if (!bounds.HasPoint(cell) || reserved[cell.Y * grid.Width + cell.X] ||
                        grid.IsCliff(cell.Y * grid.Width + cell.X)) return false;
                    if (roads != null)
                    {
                        var mark = roads.Sample(sample);
                        if (mark.Lane > 8 || mark.Yard > 8) return false;
                    }
                }
                return true;
            }

            void ScatterVerge(RoadMask mask)
            {
                // Seek one patch on the actual shoulder, including on old path paint.
                var scatter = new Variation(x, y, Seed + 53);
                Vector2 anchor;
                int attempts = 6;
                do
                {
                    if (attempts-- == 0) return;
                    anchor = new(scatter.Range(-.46f, .46f), scatter.Range(-.46f, .46f));
                } while (!FitsVerge(mask, center + anchor));
                var p = center + anchor;
                float moisture = Field(p * .51f, Seed + 61);
                if (regions != null) moisture = Mathf.Lerp(moisture, regions.Sample(p).R, .67f);
                bool grassy = moisture > .51f;
                if (rise == default && !grassy && scatter.Range(0, 1) < .45f * stones)
                {
                    // The lane gradient points inward even on curving or diagonal roads.
                    float Difference(Vector2 d) => mask.Sample(p + d).Lane - mask.Sample(p - d).Lane;
                    var normal = new Vector2(Difference(new(.2f, 0)), Difference(new(0, .2f)));
                    var axis = normal.Orthogonal().Normalized();
                    float length = scatter.Range(.72f, 1.21f) * mask.DetailScale;
                    if (normal.LengthSquared() > 900 && Level(p + axis * length) && Level(p - axis * length))
                        Add(Kind.Bank, anchor, -axis.Angle(), Vector3.One * length);
                }

                float density = grassy ? grass : stones;
                if (density == 0) return;
                int count = grassy ? 12 : 16;
                for (int i = 0; i < count; i++)
                {
                    var offset = anchor + new Vector2(scatter.Range(-.39f, .39f), scatter.Range(-.39f, .39f));
                    if (Math.Abs(offset.X) > .47f || Math.Abs(offset.Y) > .47f) continue;
                    if (scatter.Range(0, 1) > density * .76f || !FitsVerge(mask, center + offset)) continue;
                    float angle = scatter.Range(0, Mathf.Tau);
                    if (grassy)
                    {
                        float scale = scatter.Range(.53f, 1.04f) * mask.DetailScale;
                        Add(Kind.VergeGrass, offset, angle, new Vector3(1, .78f, 1) * scale,
                            new(1 - moisture + scatter.Range(.04f, .38f), scatter.Range(.8f, 1), 0));
                    }
                    else
                    {
                        float r = scatter.Range(.026f, .105f) * mask.DetailScale;
                        Add(Kind.Gravel, offset, angle, new(r, r * scatter.Range(.44f, .9f), r * scatter.Range(.55f, .9f)));
                    }
                }

                bool Level(Vector2 point)
                {
                    var cell = (Vector2I)point.Floor();
                    if (!bounds.HasPoint(cell) || !FitsVerge(mask, point)) return false;
                    int other = cell.Y * grid.Width + cell.X;
                    return !reserved[other] && !grid.IsCliff(other) && map.TerrainAt(cell.X, cell.Y) != "water" &&
                        grid.SurfaceRiseAt(other) == default && grid.SurfaceAt(other).Elevation == grid.SurfaceAt(index).Elevation;
                }
            }

            void Add(Kind kind, Vector2 offset, float angle, Vector3 scale, Color tint = default)
            {
                var position = new Vector3((center.X + offset.X) * size, level + slope.Dot(offset) * size,
                    (center.Y + offset.Y) * size);
                if (!IsRoadside(kind) && roads?.Occupied(position, IsTree(kind) || kind is Kind.Shrub or Kind.Outcrop) == true) return;
                if (erosion != null && kind is Kind.Grass or Kind.FineGrass or Kind.DryStems or Kind.Herbs)
                {
                    var mark = erosion.Sample(center + offset);
                    if (mark.Runoff > .34f || mark.Talus > .54f || mark.Bedrock > .38f) return;
                    tint.R *= 1 - .45f * mark.Hollow;
                    scale.Y *= 1 + .26f * mark.Hollow;
                }
                var basis = (IsTree(kind) ? Basis.Identity : align) * new Basis(Vector3.Up, angle) * Basis.FromScale(scale * size);
                var key = new Batch(kind, chunk);
                if (!layout.TryGetValue(key, out var items)) layout.Add(key, items = []);
                items.Add(new(new(basis, position), tint));
            }
        }
        if (LitterDensity > 0 || DeadwoodDensity > 0)
            ScatterForest(map, meadow, roads, layout, reserved);
        return layout;
    }

    // Keep local minima of a jittered lattice. Removing a tree cannot start a
    // chain of replacements through neighbouring chunks.
    private Dictionary<Vector2I, (Vector2 Offset, float Roll)> TreeSites(Rect2I bounds, IEnumerable<Rect2> groves)
    {
        var sites = new Dictionary<Vector2I, (Vector2 Offset, float Roll)>();
        float density = Math.Clamp(TreeDensity, 0, 2);
        if (density == 0) return sites;
        foreach (var rect in groves)
        {
            var grove = rect.Abs();
            if (!grove.HasArea()) continue;
            var start = ((Vector2I)grove.Position.Floor()).Max(bounds.Position);
            var end = ((Vector2I)grove.End.Ceil()).Min(bounds.End);
            for (int y = start.Y; y < end.Y; y++)
            for (int x = start.X; x < end.X; x++)
            {
                var cell = new Vector2I(x, y);
                var site = Candidate(cell);
                var p = (Vector2)cell + Vector2.One * .5f + site.Offset;
                float r = ((p - grove.GetCenter()) * 2 / grove.Size).LengthSquared();
                if (site.Roll >= density * .74f * (1 - Mathf.SmoothStep(.15f, 1, r))) continue;
                sites[cell] = site;
            }
        }
        var result = new Dictionary<Vector2I, (Vector2, float)>();
        foreach (var (cell, site) in sites)
        {
            bool crowded = false;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                var delta = new Vector2I(dx, dy);
                if (sites.TryGetValue(cell + delta, out var other) && other.Roll < site.Roll &&
                    (site.Offset - other.Offset - (Vector2)delta).LengthSquared() < 1.12f * 1.12f)
                    crowded = true;
            }
            if (!crowded) result.Add(cell, site);
        }
        return result;

        (Vector2 Offset, float Roll) Candidate(Vector2I cell)
        {
            var random = new Variation(cell.X, cell.Y, Seed + 79);
            return (new(random.Range(-.38f, .38f), random.Range(-.38f, .38f)), random.Range(0, 1));
        }
    }

    internal float GrassCover(Vector2 point) => Mathf.SmoothStep(.37f, .72f,
        .59f * Field(point * .56f, Seed + 23) + .41f * Field(point * 1.65f, Seed + 29));

    internal static float Field(Vector2 point, int seed)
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
