using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using Variation = TerrainRocks.Variation;

public partial class TerrainNature
{
    // Scatter from actual trunks, after rock, slope and road exclusions have
    // removed impossible tree sites. Never change the existing random streams.
    private void ScatterForest(GameMap map, HashSet<string> meadow, RoadMask? roads,
        Dictionary<Batch, List<Instance>> layout, bool[] reserved)
    {
        var grid = map.Grid;
        float size = grid.CellSize / (float)WorldPosition.UnitsPerCell;
        var bounds = new Rect2I(0, 0, grid.Width, grid.Height);
        var occupied = new HashSet<Vector2I>();
        var trees = new List<(Vector2 Point, bool Pine)>();
        foreach (var (batch, items) in layout)
        {
            if (!IsTree(batch.Kind) && batch.Kind is not (Kind.Shrub or Kind.Stone or Kind.Outcrop)) continue;
            foreach (var item in items)
            {
                var origin = item.Transform.Origin;
                var point = new Vector2(origin.X, origin.Z) / size;
                occupied.Add((Vector2I)point.Floor());
                if (IsTree(batch.Kind)) trees.Add((point, batch.Kind == Kind.Pine));
            }
        }

        foreach (var (trunk, pine) in trees)
        {
            var cell = (Vector2I)trunk.Floor();
            var leaves = new Variation(cell.X, cell.Y, Seed + 101);
            int patches = Mathf.RoundToInt(leaves.Range(6, 11) * Math.Clamp(LitterDensity, 0, 2));
            for (int i = 0; i < patches; i++)
            {
                var p = trunk + Vector2.FromAngle(leaves.Range(0, Mathf.Tau)) * leaves.Range(.35f, pine ? 1.57f : 1.98f);
                if (!Ground(p, out var level, out var slope)) continue;
                Add(pine ? Kind.Needles : Kind.Leaves, p, level, slope, leaves.Range(0, Mathf.Tau),
                    leaves.Range(.68f, 1.15f), new(leaves.Range(0, 1), leaves.Range(.71f, 1), 0));
            }

            var wood = new Variation(cell.X, cell.Y, Seed + 103);
            if (wood.Range(0, 1) >= .39f * Math.Clamp(DeadwoodDensity, 0, 2)) continue;
            bool log = wood.Range(0, 1) < .57f;
            for (int i = 0; i < 7; i++)
            {
                var p = trunk + Vector2.FromAngle(wood.Range(0, Mathf.Tau)) * wood.Range(.87f, 2.05f);
                float angle = wood.Range(0, Mathf.Tau);
                float scale = wood.Range(.78f, 1.23f);
                if (!Ground(p, out var level, out var slope) || occupied.Contains((Vector2I)p.Floor())) continue;
                var axis = Vector2.FromAngle(-angle) * (.8f * scale);
                // Don't bridge a change of grade or hang either end over a drop.
                if (log && (!Supported(p - axis) || !Supported(p + axis))) continue;
                Add(log ? Kind.Log : Kind.Stump, p, level, slope, angle, scale,
                    new(wood.Range(0, 1), wood.Range(.79f, 1), wood.Range(0, 1)));
                occupied.Add((Vector2I)p.Floor());
                if (log)
                {
                    occupied.Add((Vector2I)(p - axis).Floor());
                    occupied.Add((Vector2I)(p + axis).Floor());
                }
                break;

                bool Supported(Vector2 end) => !occupied.Contains((Vector2I)end.Floor()) &&
                    Ground(end, out float h, out _) && Math.Abs(h - level - slope.Dot(end - p) * size) < .045f * size;
            }
        }

        bool Ground(Vector2 point, out float level, out Vector2 slope)
        {
            level = 0;
            slope = default;
            var cell = (Vector2I)point.Floor();
            if (!bounds.HasPoint(cell) || !meadow.Contains(map.VisualAt(cell.X, cell.Y))) return false;
            int index = cell.Y * grid.Width + cell.X;
            if (reserved[index] || grid.IsCliff(index) || map.TerrainAt(cell.X, cell.Y) == "water") return false;
            var rise = grid.SurfaceRiseAt(index);
            slope = new Vector2(rise.X, rise.Y) / grid.CellSize;
            if (slope.LengthSquared() > .12f * .12f) return false;
            level = grid.SurfaceAt(index).Elevation / (float)WorldPosition.UnitsPerCell +
                slope.Dot(point - (Vector2)cell - Vector2.One * .5f) * size;
            return roads?.Occupied(new(point.X * size, level, point.Y * size), wide: true) != true;
        }

        void Add(Kind kind, Vector2 p, float level, Vector2 slope, float angle, float scale, Color tint)
        {
            var align = new Basis(new Quaternion(Vector3.Up, new Vector3(-slope.X, 1, -slope.Y).Normalized()));
            var basis = align * new Basis(Vector3.Up, angle) * Basis.FromScale(Vector3.One * (size * scale));
            var key = new Batch(kind, (Vector2I)p / ChunkSize);
            if (!layout.TryGetValue(key, out var items)) layout.Add(key, items = []);
            items.Add(new(new(basis, new(p.X * size, level, p.Y * size)), tint));
        }
    }
}
