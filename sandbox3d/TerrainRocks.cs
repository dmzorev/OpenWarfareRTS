using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

/// <summary>Static relief in display coordinates. Only the small loose chips are instanced.</summary>
internal sealed class TerrainRocks(NavigationGrid grid, TerrainAppearance style, TerrainRockContact? contact = null,
    TerrainHorizon? horizon = null)
{
    private readonly int _seed = style.RockSeed;
    private readonly string[] _scree = style.Scree;
    private readonly int _density = Math.Clamp(style.ScreeDensity, 0, 32);
    private readonly float _screeScale = Math.Clamp(style.ScreeScale, .5f, 1.5f);
    private readonly float _weathering = Math.Clamp(style.Weathering, 0, 1);
    private const float Unit = 1f / WorldPosition.UnitsPerCell;
    private readonly float _size = grid.CellSize * Unit;
    private static readonly Vector2I[] Corners = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
    private static readonly Vector2I[] Sides = [Vector2I.Up, Vector2I.Right, Vector2I.Down, Vector2I.Left];

    public void BuildCliff(int x, int y, Action<Vector3, Vector3, Vector3, Color> triangle)
    {
        if (horizon != null) triangle += horizon.Face;
        var cell = new Vector2I(x, y);
        float crest = Crest(cell);
        var random = new Variation(x, y, _seed);
        var center = new Vector3((x + random.Range(.43f, .57f)) * _size, crest, (y + random.Range(.43f, .57f)) * _size);
        Span<Vector3> first = stackalloc Vector3[4];
        Span<Vector3> last = stackalloc Vector3[4];
        float foot = crest;
        Vector3 downhill = default;
        Vector2I outward = default;
        for (int side = 0; side < 4; side++)
        {
            var adjacent = cell + Sides[side];
            if (!Inside(adjacent) || grid.IsCliff(Index(adjacent))) continue;
            float low = Math.Min(Height(adjacent, cell + Corners[side]), Height(adjacent, cell + Corners[(side + 1) % 4]));
            downhill += new Vector3(Sides[side].X, 0, Sides[side].Y) * Math.Max(0, crest - low);
            if (low >= foot) continue;
            foot = low;
            outward = Sides[side];
        }
        // Diagonal drops turn the rock at convex corners and along stepped edges.
        for (int i = 0; i < 4; i++)
        {
            var step = Sides[i] + Sides[(i + 1) % 4];
            var p = cell + step;
            if (Inside(p) && !IsRock(p))
                downhill += new Vector3(step.X, 0, step.Y) * (.36f * Math.Max(0, crest - grid.SurfaceAt(Index(p)).Elevation * Unit));
        }
        var normal = downhill.LengthSquared() > .0001f ? downhill.Normalized() : new Vector3(outward.X, 0, outward.Y);
        float relief = crest - foot;
        center -= normal * (.115f * _size);
        center.Y -= Math.Min(relief, _size) * .055f;
        // Prefer the surrounding ground at each corner so the plateau continues up to the lip.
        for (int side = 0; side < 4; side++)
        {
            var adjacent = cell + Sides[side];
            var a = cell + Corners[side];
            var b = cell + Corners[(side + 1) % 4];
            if (Inside(adjacent) && !grid.IsCliff(Index(adjacent)))
            {
                first[side] = Point(a, Height(adjacent, a));
                last[side] = Point(b, Height(adjacent, b));
                // Where two low sides meet, carry the valley floor around the toe
                // of the rock. Otherwise the fan makes a sharp square pyramid.
                Vector3 aFoot = Toe(side, first[side]);
                Vector3 bFoot = Toe((side + 1) % 4, last[side]);
                if (bFoot != last[side]) triangle(first[side], last[side], bFoot, Colors.White);
                if (aFoot != first[side]) triangle(first[side], bFoot, aFoot, Colors.White);
                triangle(aFoot, bFoot, center, Colors.White);
            }
            else
            {
                first[side] = Point(a, CornerHeight(a));
                last[side] = Point(b, CornerHeight(b));
                float level = Inside(adjacent) ? Math.Min(crest, Crest(adjacent)) : crest;
                var mid = (first[side] + last[side]) * .5f;
                mid.Y = EdgeHeight(first[side].Y, last[side].Y, level);
                triangle(first[side], mid, center, Colors.White);
                triangle(mid, last[side], center, Colors.White);
            }
        }
        for (int side = 0; side < 4; side++)
        {
            var previous = last[(side + 3) % 4];
            if (previous == first[side]) continue;
            triangle(previous, first[side], center, Colors.White);
        }

        Vector3 Toe(int corner, Vector3 point)
        {
            if (crest - point.Y < .25f * _size) return point;
            var before = cell + Sides[(corner + 3) % 4];
            var after = cell + Sides[corner];
            var vertex = cell + Corners[corner];
            if (!Inside(before) || !Inside(after) || IsRock(before) || IsRock(after) ||
                Height(before, vertex) != Height(after, vertex)) return point;
            var erosion = new Variation(vertex.X, vertex.Y, _seed);
            return point.Lerp(center, erosion.Range(.33f, .61f)) with { Y = point.Y };
        }

        int links = BuildBeds(cell, triangle);
        if (relief <= 0) return;
        // Outcrops close the ends of the beds and break up the talus at their feet.
        var origin = new Vector3((x + .5f) * _size, foot, (y + .5f) * _size);
        var across = new Vector3(normal.Z, 0, -normal.X);
        var bounds = new Rect2(origin.X - .67f * _size, origin.Z - .67f * _size, 1.34f * _size, 1.34f * _size);
        if (links != 2)
            Slab(origin, across, normal, .62f * _size, .52f * _size, relief + Math.Min(_size, relief) * .12f,
                ref random, triangle, bounds);
        // Broken spurs interrupt the ledges in clusters, especially on tall faces.
        float exposure = MathF.Sin(.97f * x - .61f * y + (_seed & 255));
        if (links == 2 && exposure + random.Range(-.65f, .65f) > .25f)
        {
            float reach = random.Range(.05f, .32f);
            float extra = Math.Min(relief, _size) * random.Range(-.32f, .25f);
            Slab(origin + normal * (reach * _size), across, normal, random.Range(.42f, .78f) * _size,
                .46f * _size, relief + extra, ref random, triangle, bounds);
        }
        int count = (int)random.Range(.7f, 3f);
        for (int i = 0; i < count; i++)
        {
            float shift = (2 * (i + random.Range(.12f, .88f)) / count - 1) * .5f;
            float reach = random.Range(.27f, .52f);
            Slab(origin + (across * shift + normal * reach) * _size, across, normal,
                random.Range(.23f, .55f) * _size, random.Range(.20f, .39f) * _size,
                relief * random.Range(.10f, .59f), ref random, triangle, bounds);
        }
    }

    // Both spans at a bend share the same section, even on a closed loop.
    // Center is in cells, Bottom and Top are in display units.
    private readonly record struct Section(Vector2 Center, Vector2 Normal, float Bottom, float Top);
    private const int Levels = 10;

    private int Links(Vector2I p, Span<Vector2I> steps)
    {
        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            var a = Sides[i];
            var b = Sides[(i + 1) % 4];
            // Avoid cutting diagonally across a bend or a block of solid rock.
            var step = IsRock(p + a) ? a : a + b;
            if (step != a && IsRock(p + b)) continue;
            var q = p + step;
            if (IsRock(q) && Math.Abs(Crest(p) - Crest(q)) < .95f * _size)
                steps[count++] = step;
        }
        return count;
    }

    private float Crest(Vector2I p) => grid.SurfaceAt(Index(p)).Elevation * Unit;

    private Section CrossSection(Vector2I cell, Vector2I towards, ReadOnlySpan<Vector2I> links)
    {
        var direction = ((Vector2)towards).Normalized();
        var center = (Vector2)cell + Vector2.One * .5f;
        float crest = Crest(cell);
        // Include the diagonally exposed foot, even at the tip of a tall spur.
        float foot = Foot(cell, crest);
        if (links.Length == 2)
        {
            var other = links[0] == towards ? links[1] : links[0];
            var back = ((Vector2)other).Normalized();
            center += (direction + back) * .16f;
            direction = (direction - back).Normalized();
            crest = .60f * crest + .20f * (Crest(cell + towards) + Crest(cell + other));
        }
        return new(center, new(-direction.Y, direction.X), foot, Math.Max(foot + .04f * _size, crest));
    }

    internal int BuildBeds(Vector2I cell, Action<Vector3, Vector3, Vector3, Color> triangle)
    {
        Span<Vector2I> steps = stackalloc Vector2I[4];
        Span<Vector2I> next = stackalloc Vector2I[4];
        int count = Links(cell, steps);
        Span<Vector3> first = stackalloc Vector3[2 * Levels];
        Span<Vector3> middle = stackalloc Vector3[2 * Levels];
        Span<Vector3> last = stackalloc Vector3[2 * Levels];
        for (int i = 0; i < count; i++)
        {
            var step = steps[i];
            var end = cell + step;
            if (Index(end) <= Index(cell)) continue;
            int endCount = Links(end, next);
            var a = CrossSection(cell, step, steps[..count]);
            var b = CrossSection(end, -step, next[..endCount]);
            b = b with { Normal = -b.Normal };
            var joint = new Variation(cell.X + end.X, cell.Y + end.Y, _seed);
            bool diagonal = step.X != 0 && step.Y != 0;
            float t = diagonal ? .5f : joint.Range(.32f, .68f);
            var m = new Section(a.Center.Lerp(b.Center, t), (a.Normal + b.Normal).Normalized(),
                Mathf.Lerp(a.Bottom, b.Bottom, t), Mathf.Lerp(a.Top, b.Top, t));
            // Both halves stay in the corresponding cliff cell plus a narrow rim.
            // At a diagonal joint the two allowed rectangles intersect in a square.
            var ca = (Vector2)cell + Vector2.One * .5f;
            var cb = (Vector2)end + Vector2.One * .5f;
            var radius = Vector2.One * .715f;
            Profile(a, ca - radius, ca + radius, first);
            Profile(b, cb - radius, cb + radius, last);
            Profile(m, ca.Max(cb) - radius, ca.Min(cb) + radius, middle);
            // Carve inside one half of a span. The untouched ends still match
            // the adjacent sections exactly, even on a diagonal bend.
            float relief = (m.Top - m.Bottom) / _size;
            bool fracture = joint.Range(0, 1) < _weathering * .54f * Mathf.SmoothStep(.35f, 1.5f, relief);
            bool left = fracture && joint.Range(0, 1) < .5f;
            if (left) Fracture(first, middle, ref joint, triangle);
            else Stitch(first, middle, triangle);
            if (fracture && !left) Fracture(middle, last, ref joint, triangle);
            else Stitch(middle, last, triangle);
            if (count != 2) Cap(first, triangle, false);
            if (endCount != 2) Cap(last, triangle, true);
        }
        return count;
    }

    // Narrow V-shaped fracture. The offset changes at bedding planes where
    // softer layers crumble away. Each new vertex stays inside the original span.
    private void Fracture(ReadOnlySpan<Vector3> a, ReadOnlySpan<Vector3> b, ref Variation random,
        Action<Vector3, Vector3, Vector3, Color> triangle)
    {
        Span<Vector3> left = stackalloc Vector3[2 * Levels];
        Span<Vector3> root = stackalloc Vector3[2 * Levels];
        Span<Vector3> right = stackalloc Vector3[2 * Levels];
        float lean = random.Range(-.78f, .78f);
        float opening = random.Range(.065f, .18f);
        float depth = random.Range(.48f, .86f) * _weathering;
        float start = random.Range(-.22f, .42f);
        float end = random.Range(.72f, 1.24f);
        float notch = Math.Min(_size, Math.Abs(a[Levels - 1].Y - a[0].Y)) * depth * .16f;
        for (int k = 0; k < Levels; k++)
        {
            float h = k / (Levels - 1f);
            float taper = Mathf.SmoothStep(start, start + .23f, h) * (1 - Mathf.SmoothStep(end - .23f, end, h));
            float width = opening * taper * random.Range(.45f, 1.1f);
            float t = Math.Clamp(.5f + lean * (h - .5f) + random.Range(-.13f, .13f), width, 1 - width);
            float recess = taper * depth * random.Range(.68f, 1);
            for (int j = k; j < 2 * Levels; j += Levels)
            {
                left[j] = a[j].Lerp(b[j], t - width);
                right[j] = a[j].Lerp(b[j], t + width);
                var lip = a[j].Lerp(b[j], t);
                int opposite = j == k ? k + Levels : k;
                var back = a[opposite].Lerp(b[opposite], t);
                root[j] = lip.Lerp(back, recess * .5f);
                root[j].Y -= notch * h * taper;
            }
        }
        Stitch(a, left, triangle);
        Stitch(left, root, triangle, .34f);
        Stitch(root, right, triangle, .50f);
        Stitch(right, b, triangle);
    }

    private (float Dip, float Fold, float Erosion, float Wear) Exposure(Vector2 c)
    {
        float phase = (_seed & 1023) * .17f;
        float dip = MathF.Sin(.54f * c.X + .37f * c.Y + phase);
        float fold = MathF.Cos(.32f * c.X - .65f * c.Y + phase);
        float erosion = MathF.Sin(1.47f * c.X + 1.05f * c.Y + phase);
        float wear = _weathering * Mathf.SmoothStep(-.6f, .85f, .65f * fold - .5f * erosion + .3f * dip);
        return (dip, fold, erosion, wear);
    }

    // Follow slowly dipping seams through the whole exposure. Recesses under
    // the lips make the beds readable even with directional shadows disabled.
    private void Profile(Section cut, Vector2 min, Vector2 max, Span<Vector3> vertices)
    {
        var c = cut.Center;
        var random = new Variation(Mathf.RoundToInt(c.X * 32), Mathf.RoundToInt(c.Y * 32), _seed);
        var (dip, fold, erosion, wear) = Exposure(c);
        float low = .31f + .115f * dip + random.Range(-.035f, .035f);
        float high = .68f + .10f * fold + random.Range(-.035f, .035f);
        float scale = Math.Min(_size, cut.Top - cut.Bottom);
        float top = cut.Top + scale * (-.025f + .135f * erosion + random.Range(-.095f, .12f) - .16f * wear);
        float bottom = cut.Bottom - .09f * _size;
        float width = .49f + .09f * fold + random.Range(-.09f, .08f);
        float lowerLip = .84f + .18f * dip;
        float upperLip = .78f - .22f * dip;
        var lean = new Vector2(.135f * dip, .135f * fold);
        var tilt = new Vector2(erosion, dip) * (.13f * scale);
        ReadOnlySpan<float> heights = [0, low - .06f, low, low + .025f, high - .06f, high,
            high + .035f, .86f, .945f, 1];
        ReadOnlySpan<float> widths = [1.24f, lowerLip, lowerLip - .29f - .22f * wear, lowerLip + .16f,
            upperLip, upperLip - .23f - .18f * wear, upperLip + .18f, .86f, .70f, .40f];
        for (int i = 0; i < Levels; i++)
        {
            var axis = c + lean * heights[i];
            float extent = Math.Max(.07f, width * widths[i] + random.Range(-.05f, .05f) * (1 + wear));
            float y = Mathf.Lerp(bottom, top, heights[i]);
            for (int side = 0; side < 2; side++)
            {
                var outwards = side == 0 ? cut.Normal : -cut.Normal;
                var point = (axis + outwards * extent).Clamp(min, max);
                vertices[side * Levels + i] = new(point.X * _size, y + tilt.Dot(outwards) * heights[i], point.Y * _size);
            }
        }
    }

    private void Stitch(ReadOnlySpan<Vector3> a, ReadOnlySpan<Vector3> b,
        Action<Vector3, Vector3, Vector3, Color> triangle, float light = 1)
    {
        ReadOnlySpan<float> shade = [.60f, .78f, .36f, .92f, .66f, .35f, .77f, .9f, 1];
        for (int k = 0; k < Levels - 1; k++)
        {
            int j = k + Levels;
            var tint = Tint(shade[k] * light, Shelter(a, b, k));
            triangle(a[k], a[k + 1], b[k], tint);
            triangle(b[k], a[k + 1], b[k + 1], tint);
            tint = Tint(shade[k] * light, Shelter(a, b, j));
            triangle(b[j], b[j + 1], a[j], tint);
            triangle(a[j], b[j + 1], a[j + 1], tint);
        }
        triangle(a[Levels - 1], a[^1], b[Levels - 1], Tint(.98f * light));
        triangle(b[Levels - 1], a[^1], b[^1], Tint(.98f * light));
        triangle(a[Levels], a[0], b[Levels], Tint(.42f));
        triangle(b[Levels], a[0], b[0], Tint(.42f));
        contact?.Edge(a[0], b[0]);
        contact?.Edge(a[Levels], b[Levels]);

        // A top-down height field cannot see into an undercut. Measure the
        // overhang on each side of the bed relative to the local outward axis.
        float Shelter(ReadOnlySpan<Vector3> first, ReadOnlySpan<Vector3> last, int i)
        {
            if (horizon == null || i % Levels >= Levels - 2) return 0;
            int back = i < Levels ? i + Levels : i - Levels;
            var mid = (first[i] + last[i] + first[i + 1] + last[i + 1]) * .25f;
            var normal = mid - (first[back] + last[back]) * .5f;
            normal.Y = 0;
            var lip = (first[i + 2] + last[i + 2]) * .5f - mid;
            float reach = normal.Normalized().Dot(lip);
            return Mathf.SmoothStep(0, .24f * _size + Math.Abs(lip.Y) * .55f, reach);
        }
    }

    private static void Cap(ReadOnlySpan<Vector3> cut, Action<Vector3, Vector3, Vector3, Color> triangle, bool reverse)
    {
        for (int i = 0; i < Levels - 1; i++)
        {
            int a = reverse ? i : Levels + i;
            int b = reverse ? Levels + i : i;
            triangle(cut[a], cut[a + 1], cut[b], Tint(.78f));
            triangle(cut[b], cut[a + 1], cut[b + 1], Tint(.78f));
        }
    }

    private bool IsRock(Vector2I cell) => Inside(cell) && grid.IsCliff(Index(cell));
    private bool Inside(Vector2I p) => (uint)p.X < grid.Width && (uint)p.Y < grid.Height;
    private int Index(Vector2I p) => p.Y * grid.Width + p.X;
    private Vector3 Point(Vector2I corner, float height) => new(corner.X * _size, height, corner.Y * _size);
    private float Height(Vector2I cell, Vector2I corner) =>
        grid.SurfaceElevationAt(Index(cell), corner.X * grid.CellSize, corner.Y * grid.CellSize) * Unit;

    private static float EdgeHeight(float a, float b, float crest) => Mathf.Lerp((a + b) * .5f, crest, .91f);

    // Sample the same two half-edges as the cliff fan on the outer perimeter.
    internal float BoundaryHeight(Vector2 point)
    {
        var a = (Vector2I)point.Floor();
        var b = (Vector2I)point.Ceil();
        float start = CornerHeight(a);
        if (a == b) return start;
        float end = CornerHeight(b);
        var cell = a.Min(new Vector2I(grid.Width - 1, grid.Height - 1));
        float t = point.X - a.X + (point.Y - a.Y);
        if (!IsRock(cell)) return Mathf.Lerp(start, end, t);
        float middle = EdgeHeight(start, end, Crest(cell));
        return t < .5f ? Mathf.Lerp(start, middle, t * 2) : Mathf.Lerp(middle, end, t * 2 - 1);
    }

    private float CornerHeight(Vector2I corner)
    {
        float floor = float.MaxValue, crest = float.MaxValue;
        foreach (var offset in Corners)
        {
            var cell = corner - offset;
            if (!Inside(cell)) continue;
            if (IsRock(cell)) crest = Math.Min(crest, Crest(cell));
            else floor = Math.Min(floor, Height(cell, corner));
        }
        return floor < float.MaxValue ? floor : crest;
    }

    private float Foot(Vector2I cell, float crest)
    {
        float foot = crest;
        foreach (var corner in Corners) foot = Math.Min(foot, CornerHeight(cell + corner));
        return foot;
    }

    // Keep floor and rim separate so a plateau at any elevation has a clean
    // upper edge, even when the same XZ projection also contains a valley floor.
    public void BindRelief(ShaderMaterial material, Vector3 sun)
    {
        var levels = new Vector2[grid.CellCount];
        for (int i = 0; i < grid.CellCount; i++)
        {
            var cell = new Vector2I(i % grid.Width, i / grid.Width);
            float crest = Crest(cell);
            levels[i] = new(grid.IsCliff(i) ? Foot(cell, crest) : crest, crest);
        }
        if (horizon != null)
        {
            var packed = horizon.Pack(levels, horizon.Bake(sun));
            using var relief = Image.CreateFromData(horizon.Width, horizon.Height, false, Image.Format.Rgbah, packed);
            material.SetShaderParameter("rock_heights", ImageTexture.CreateFromImage(relief));
            return;
        }
        var data = new byte[grid.CellCount * 4];
        var heights = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(data.AsSpan());
        for (int i = 0; i < levels.Length; i++)
        {
            heights[2 * i] = (Half)levels[i].X;
            heights[2 * i + 1] = (Half)levels[i].Y;
        }
        using var image = Image.CreateFromData(grid.Width, grid.Height, false, Image.Format.Rgh, data);
        material.SetShaderParameter("rock_heights", ImageTexture.CreateFromImage(image));
    }

    // Vertex alpha marks solid rock independently of the blended ground paint.
    private static Color Tint(float value, float shelter = 0) => new(value, 1 - shelter, 1, 0);

    private void Slab(Vector3 origin, Vector3 across, Vector3 outward, float width, float depth, float height,
        ref Variation random, Action<Vector3, Vector3, Vector3, Color> triangle, Rect2 bounds)
    {
        const int count = 8;
        Span<Vector2> rim = stackalloc Vector2[count];
        Span<Vector3> lower = stackalloc Vector3[count];
        Span<Vector3> upper = stackalloc Vector3[count];
        float tilt = random.Range(-.16f, .16f) * Math.Min(1, 1.5f / height);
        float brightness = random.Range(.74f, 1f);
        for (int i = 0; i < count; i++)
        {
            float angle = (i + random.Range(.12f, .82f)) * (Mathf.Tau / count);
            var p = Vector2.FromAngle(angle);
            rim[i] = p / Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) * random.Range(.82f, 1f);
        }
        float ledge = random.Range(.25f, .72f);
        float taper = random.Range(.48f, .92f);
        var lean = across * (width * random.Range(-.24f, .24f)) - outward * (depth * random.Range(.02f, .42f));
        for (int ring = 0; ring < 5; ring++)
        {
            float radius = ring switch { 0 => 1f, 1 => .82f, 2 => .96f, 3 => taper + .09f, _ => taper };
            float h = ring switch { 0 => -.04f, 1 => ledge, 2 => ledge + .055f, 3 => .9f, _ => 1f };
            for (int i = 0; i < count; i++)
            {
                var p = rim[i];
                float r = radius * random.Range(.86f, 1f);
                float rise = h + (ring == 0 ? 0 : tilt * p.X * h + random.Range(-.021f, .021f));
                var point = origin + across * (width * p.X * r) + outward * (depth * p.Y * r) + lean * h;
                var xz = new Vector2(point.X, point.Z).Clamp(bounds.Position, bounds.End);
                upper[i] = new(xz.X, point.Y + height * rise, xz.Y);
            }
            if (ring > 0)
            {
                var shade = Tint(brightness * (ring switch { 1 => .75f, 2 => .47f, 3 => .94f, _ => 1f }),
                    ring == 2 ? .72f : 0);
                for (int i = 0; i < count; i++)
                {
                    int j = (i + 1) % count;
                    if (ring == 1) contact?.Edge(lower[i], lower[j]);
                    triangle(lower[i], lower[j], upper[i], shade);
                    triangle(lower[j], upper[j], upper[i], shade);
                }
            }
            upper.CopyTo(lower);
        }
        for (int i = 1; i < count - 1; i++) triangle(upper[0], upper[i], upper[i + 1], Tint(brightness));
    }

    public void AddScree(GameMap map, ShaderMaterial material, Node parent, RoadMask? roads)
    {
        var chunks = BuildScree(map, roads);
        if (chunks.Count == 0) return;
        var mesh = ChipMesh(material);
        foreach (var (chunk, instances) in chunks)
        {
            if (instances.Count == 0) continue;
            var batch = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = instances.Count
            };
            for (int i = 0; i < instances.Count; i++)
            {
                batch.SetInstanceTransform(i, instances[i]);
                contact?.Stone(instances[i]);
            }
            parent.AddChild(new MultiMeshInstance3D
            {
                Name = $"Scree_{chunk.X}_{chunk.Y}", Multimesh = batch,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
    }

    internal Dictionary<Vector2I, List<Transform3D>> BuildScree(GameMap map, RoadMask? roads)
    {
        const int chunkSize = 16;
        var chunks = new Dictionary<Vector2I, List<Transform3D>>();
        if (_density == 0 || _scree.Length == 0) return chunks;
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                int cell = y * grid.Width + x;
                if (grid.IsCliff(cell) || !_scree.Contains(map.VisualAt(x, y))) continue;
                var rise = grid.SurfaceRiseAt(cell);
                var slope = new Vector2(rise.X, rise.Y) / grid.CellSize;
                if (slope.LengthSquared() > .25f * .25f) continue;
                var chunk = new Vector2I(x / chunkSize, y / chunkSize);
                if (!chunks.TryGetValue(chunk, out var instances)) chunks.Add(chunk, instances = []);
                Scatter(new(x, y), slope, instances);
            }
        if (roads != null)
        {
            foreach (var group in chunks.Values)
                group.RemoveAll(item => roads.Occupied(item.Origin));
        }
        return chunks;
    }

    private void Scatter(Vector2I cell, Vector2 slope, List<Transform3D> instances)
    {
        float level = Crest(cell);
        float drop = 0;
        var wall = Vector2.Zero;
        // A high plateau can have the same paint as the foot of the wall.
        // Only a higher neighbour can feed a fan.
        foreach (var side in Sides)
        {
            if (!IsRock(cell + side)) continue;
            float height = (Crest(cell + side) - level) / _size - .5f * slope.Dot(side);
            if (height <= drop) continue;
            drop = height;
            wall = side;
        }
        var center = (Vector2)cell + Vector2.One * .5f;
        var tangent = new Vector2(-wall.Y, wall.X);
        var random = new Variation(cell.X, cell.Y, _seed);
        float wear = Exposure(center + wall).Wear;
        float strength = Mathf.SmoothStep(.1f, 1.8f, drop) * (.48f + .52f * wear);
        float offset = random.Range(-.32f, .32f);
        int count = Math.Max(1, Mathf.RoundToInt(_density * (random.Range(.46f, .94f) + .72f * strength)));
        var align = new Basis(new Quaternion(Vector3.Up, new Vector3(-slope.X, 1, -slope.Y).Normalized()));
        bool boulder = random.Range(0, 1) < .75f * strength;
        for (int i = 0; i < count; i++)
        {
            float distance = i == 0 && boulder ? random.Range(.1f, .61f) : random.Range(0, 1);
            float roll = random.Range(0, 1);
            float radius = i == 0 && boulder ? .115f + (.075f + .14f * roll) * strength
                : .022f + roll * roll * (.064f + .17f * strength * (1 - distance));
            radius = Math.Min(.33f, radius * _screeScale);
            float limit = .5f - radius;
            Vector2 p;
            if (strength > 0)
            {
                float spread = .16f + .34f * distance;
                float across = (offset * (1 - distance) + random.Range(-spread, spread)) * (2 * limit);
                p = wall * Math.Clamp(.32f - .72f * distance, -limit, limit) + tangent * across;
            }
            else p = new(random.Range(-limit, limit), random.Range(-limit, limit));
            var position = new Vector3(center.X + p.X, slope.Dot(p), center.Y + p.Y) * _size + Vector3.Up * level;
            var size = new Vector3(1, random.Range(.31f, .84f), random.Range(.4f, .94f)) * (radius * _size);
            var basis = new Basis(Vector3.Up, random.Range(0, Mathf.Tau)) * Basis.FromScale(size);
            instances.Add(new(align * basis, position));
        }
    }

    internal static ArrayMesh ChipMesh(Material material)
    {
        Vector3[] baseRing = [new(-.95f, -.1f, -.22f), new(-.25f, -.1f, -.93f), new(.87f, -.1f, -.41f),
            new(.71f, -.1f, .59f), new(-.58f, -.1f, .73f)];
        using var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetSmoothGroup(uint.MaxValue);
        tool.SetMaterial(material);
        for (int i = 0; i < baseRing.Length; i++)
        {
            var a = baseRing[i];
            var b = baseRing[(i + 1) % baseRing.Length];
            var c = a * .63f + Vector3.Up * (.70f + .22f * a.X);
            var d = b * .63f + Vector3.Up * (.70f + .22f * b.X);
            tool.SetColor(ChipTint(.24f));
            tool.AddVertex(a); tool.AddVertex(b);
            tool.SetColor(ChipTint(.74f));
            tool.AddVertex(c);
            tool.SetColor(ChipTint(.24f));
            tool.AddVertex(b);
            tool.SetColor(ChipTint(.74f));
            tool.AddVertex(d); tool.AddVertex(c);
            tool.SetColor(ChipTint(.98f));
            tool.AddVertex(c); tool.AddVertex(d); tool.AddVertex(new(.2f, 1, -.15f));
        }
        tool.GenerateNormals();
        return tool.Commit();

        // Blue distinguishes loose pieces from the rock face in the same shader.
        static Color ChipTint(float shade) => new(shade, shade, 0, 0);
    }

    // Each cell has its own stream, so a brush stroke doesn't reshuffle distant rocks.
    internal struct Variation(int x, int y, int seed)
    {
        private uint _state = unchecked((uint)x * 0x9e3779b9u ^ (uint)y * 0x85ebca6bu ^ (uint)seed);

        public float Range(float min, float max)
        {
            uint z = unchecked(_state += 0x9e3779b9u);
            z = unchecked((z ^ (z >> 16)) * 0x21f0aaadu);
            z = unchecked((z ^ (z >> 15)) * 0x735a2d97u);
            return Mathf.Lerp(min, max, ((z ^ (z >> 15)) >> 8) * (1f / 16777216));
        }
    }
}
