using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Navigation;
using Variation = TerrainRocks.Variation;

/// <summary>Static visual relief in map cells. Never modifies the navigation surface.</summary>
internal sealed class TerrainErosion
{
    private enum Layer { Hollow, Runoff, Talus, Bedrock }
    private static readonly Vector2I[] Sides = [Vector2I.Left, Vector2I.Right, Vector2I.Up, Vector2I.Down];
    private readonly NavigationGrid _grid;
    private readonly Vector2 _scale;
    private readonly int _width, _height, _seed;
    private readonly byte[] _pixels;
    private readonly float _strength;
    internal ReadOnlySpan<byte> Pixels => _pixels;

    internal TerrainErosion(GameMap map, int seed, float strength)
    {
        _grid = map.Grid;
        _seed = seed;
        _strength = Math.Clamp(strength, 0, 1);
        float resolution = Math.Min(12f, 2048f / Math.Max(_grid.Width, _grid.Height));
        _width = Mathf.CeilToInt(_grid.Width * resolution);
        _height = Mathf.CeilToInt(_grid.Height * resolution);
        _scale = new(_width / (float)_grid.Width, _height / (float)_grid.Height);
        _pixels = new byte[_width * _height * 4];
        for (int y = 0; y < _grid.Height; y++)
        for (int x = 0; x < _grid.Width; x++)
        {
            int cell = y * _grid.Width + x;
            if (_grid.IsCliff(cell) || map.TerrainAt(x, y) == "water") continue;
            var center = new Vector2(x + .5f, y + .5f);
            var random = new Variation(x, y, seed + 311);
            var downhill = Downhill(cell);
            var source = center + new Vector2(random.Range(-.34f, .34f), random.Range(-.34f, .34f));
            if (downhill.Length() > .105f && random.Range(0, 1) < .095f)
                Trace(source, downhill.Normalized(), random.Range(3.2f, 7.6f), true, ref random);
            else if (random.Range(0, 1) < .023f)
                Trace(source, Vector2.FromAngle(random.Range(0, Mathf.Tau)), random.Range(2.4f, 6), false, ref random);

            // A fan starts below the lip, not on the high side of the same cliff.
            var wall = Vector2.Zero;
            foreach (var side in Sides)
            {
                int u = x + side.X, v = y + side.Y;
                if ((uint)u >= _grid.Width || (uint)v >= _grid.Height) continue;
                int other = v * _grid.Width + u;
                if (!_grid.IsCliff(other)) continue;
                float drop = (_grid.SurfaceAt(other).Elevation - _grid.SurfaceAt(cell).Elevation) / (float)_grid.CellSize;
                wall += (Vector2)side * Math.Max(0, drop - .3f);
            }
            if (wall.LengthSquared() > .04f && random.Range(0, 1) < .57f)
            {
                var axis = -wall.Normalized().Rotated(random.Range(-.44f, .44f));
                var foot = center - axis * .45f + axis.Orthogonal() * random.Range(-.33f, .33f);
                float length = random.Range(1.1f, 2.4f) * Math.Min(1.25f, .6f + .29f * wall.Length());
                Fan(foot, axis, length, ref random);
                if (random.Range(0, 1) < .25f) Trace(foot, axis, length + 2.7f, true, ref random);
            }

            // Broken, nearly parallel seams run through the turf in small groups.
            if (downhill.LengthSquared() > .0225f || random.Range(0, 1) >= .029f) continue;
            var strike = Vector2.FromAngle(Strike(center));
            for (int i = 0; i < 5; i++)
            {
                var p = source + strike * random.Range(-1.3f, 1.3f) + strike.Orthogonal() * random.Range(-.55f, .55f);
                Stamp(Layer.Bedrock, p, strike.Rotated(random.Range(-.21f, .21f)),
                    random.Range(.46f, 1.34f), random.Range(.22f, .57f), random.Range(.56f, 1));
            }
        }
        foreach (var pos in map.ObjectPositions) ClearPad(new Vector2(pos.X, pos.Y) / _grid.CellSize, 1.65f);
        if (map.IsSkirmish)
            foreach (var slot in map.Slots)
            {
                var pos = map.StartPosition(slot);
                ClearPad(new Vector2(pos.X, pos.Y) / _grid.CellSize, 4);
            }
    }

    internal float Strike(Vector2 point) => .44f + (TerrainNature.Field(point * .12f, _seed + 43) - .5f) * 2;

    private void ClearPad(Vector2 center, float radius)
    {
        var extent = Vector2.One * (radius + 1.6f);
        var min = ((center - extent) * _scale).Floor().Max(Vector2.Zero);
        var max = ((center + extent) * _scale).Ceil().Min(new Vector2(_width, _height));
        for (int y = (int)min.Y; y < max.Y; y++)
        for (int x = (int)min.X; x < max.X; x++)
        {
            float distance = center.DistanceTo(new Vector2(x + .5f, y + .5f) / _scale);
            float weight = Mathf.SmoothStep(radius, radius + 1.6f, distance);
            int i = (y * _width + x) * 4;
            for (int k = i; k < i + 4; k++) _pixels[k] = (byte)(_pixels[k] * weight);
        }
    }

    private Vector2 Downhill(int cell)
    {
        var rise = _grid.SurfaceRiseAt(cell);
        return new Vector2(-rise.X, -rise.Y) / _grid.CellSize;
    }

    private void Trace(Vector2 p, Vector2 axis, float length, bool cut, ref Variation random)
    {
        float width = random.Range(.73f, 1.46f);
        float bend = random.Range(0, Mathf.Tau);
        float previous = float.PositiveInfinity;
        // Walk before stamping so that tributaries can join an existing cut
        // without ever finding their own previous sample.
        const float spacing = .17f;
        Span<Vector2> path = stackalloc Vector2[48];
        int count = 0;
        bool joined = false;
        for (int step = 0; step < path.Length && step * spacing < length; step++)
        {
            float distance = step * spacing;
            if (p.X < 0 || p.Y < 0 || p.X >= _grid.Width || p.Y >= _grid.Height) break;
            int cell = (int)p.Y * _grid.Width + (int)p.X;
            if (_grid.IsCliff(cell)) break;
            var slope = Downhill(cell);
            float level = _grid.SurfaceAt(cell).Elevation / (float)_grid.CellSize -
                slope.Dot(p - p.Floor() - Vector2.One * .5f);
            if (level > previous + .002f) break;
            previous = level;
            if (slope.LengthSquared() > .0004f) axis = axis.Lerp(slope.Normalized(), .25f).Normalized();
            path[count++] = p;
            if (cut && Sample(p).Runoff > .28f * _strength)
            {
                joined = true;
                break;
            }
            float curl = TerrainNature.Field(p * .61f, _seed + 47) - .5f;
            p += axis.Rotated(1.47f * curl + .32f * MathF.Sin(distance * 3.3f + bend)) * spacing;
        }
        if (count < 7) return;
        for (int step = 1; step < count; step++)
        {
            p = path[step];
            var direction = (p - path[step - 1]).Normalized();
            float t = step / (float)(count - 1);
            float fade = Mathf.SmoothStep(0, .29f, t) * (joined ? 1 : 1 - Mathf.SmoothStep(.56f, 1, t));
            float spread = TerrainNature.Field(p * .83f, _seed + 67);
            if (step % 3 == 0)
                Stamp(Layer.Hollow, p, direction, 1.85f, width * (1.04f + .72f * spread), fade * .89f);
            if (cut)
            {
                Stamp(Layer.Runoff, p, direction, .39f, width * (.09f + .17f * t + .25f * spread), fade);
                if (!joined && t > .57f) Stamp(Layer.Talus, p, direction, .91f, width * .64f, fade * .55f);
            }
        }
    }

    private void Fan(Vector2 p, Vector2 axis, float length, ref Variation random)
    {
        for (int i = 0; i < 6; i++)
        {
            float t = i / 5f;
            var center = p + length * t * axis + axis.Orthogonal() * random.Range(-.2f, .2f);
            Stamp(Layer.Talus, center, axis, .65f, (.38f + .62f * t) * random.Range(.78f, 1.23f), 1 - .63f * t);
        }
    }

    private void Stamp(Layer layer, Vector2 center, Vector2 axis, float length, float width, float strength)
    {
        var extent = axis.Abs() * length + axis.Orthogonal().Abs() * width;
        var min = ((center - extent) * _scale).Floor().Max(Vector2.Zero);
        var max = ((center + extent) * _scale).Ceil().Min(new Vector2(_width, _height));
        for (int y = (int)min.Y; y < max.Y; y++)
        for (int x = (int)min.X; x < max.X; x++)
        {
            var delta = new Vector2(x + .5f, y + .5f) / _scale - center;
            float u = delta.Dot(axis) / length, v = delta.Cross(axis) / width;
            float r = u * u + v * v;
            if (r >= 1) continue;
            int offset = (y * _width + x) * 4 + (int)layer;
            byte value = (byte)(255 * _strength * strength * (1 - r) * (1 - r));
            _pixels[offset] = Math.Max(_pixels[offset], value);
        }
    }

    internal (float Hollow, float Runoff, float Talus, float Bedrock) Sample(Vector2 point)
    {
        var p = (Vector2I)(point * _scale).Floor();
        int i = (p.Y * _width + p.X) * 4;
        return (_pixels[i] / 255f, _pixels[i + 1] / 255f, _pixels[i + 2] / 255f, _pixels[i + 3] / 255f);
    }

    internal void Bind(ShaderMaterial terrain)
    {
        using var image = Image.CreateFromData(_width, _height, false, Image.Format.Rgba8, _pixels);
        image.GenerateMipmaps();
        terrain.SetShaderParameter("erosion_mask", ImageTexture.CreateFromImage(image));
        terrain.SetShaderParameter("has_erosion", true);
    }
}
