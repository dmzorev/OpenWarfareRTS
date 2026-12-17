using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Godot.Rendering;

internal sealed class BridgeArtwork(Texture2D atlas, FogWorldView? fog)
{
    // Source deck pixels from the repeatable module in each of the first two atlas rows.
    private static readonly Vector2[] RoadPixels = [new(658, 79), new(882, 196), new(834, 227), new(610, 110)];
    private static readonly (Vector2 Start, Vector2 End, Vector2 Across)[] RubbleJoins =
    [
        (new(106, 759), new(420, 911), new(-106, 70)),
        (new(606, 770), new(883, 915), new(-103, 68)),
        (new(1081, 767), new(1441, 957), new(-108, 70))
    ];
    private static readonly int[] Triangles = [0, 1, 2, 0, 2, 3];

    private readonly Material _concrete = Material(fog);
    private readonly Material _road = Material(fog, atlas);
    private readonly Material _rubble = Material(fog, atlas, cutout: true);
    private readonly Vector2 _atlasSize = atlas.GetSize();

    public Node3D[] Build(MapBridgeDeck deck, float level, bool underpass = false, WaterEffects? water = null)
    {
        Node3D[] states =
        [
            new() { Name = "BridgeIntact" },
            new() { Name = "BridgeDamaged", Visible = false },
            new() { Name = "BridgeRuins", Visible = false }
        ];
        float top = level + 0.022f;
        int count = Mathf.CeilToInt(deck.Length / (float)Math.Clamp(deck.Width, 2, 4));
        float span = deck.Length / (float)count;
        float rail = Math.Clamp(deck.Width * 0.085f, 0.14f, 0.3f);
        for (int i = 0; i < count; i++)
        {
            float start = i * span, end = i == count - 1 ? deck.Length : (i + 1) * span;
            for (int row = 0; row < 2; row++)
            {
                var section = DeckSection(start, end, row, i % 2 != 0);
                states[row].AddChild(section);
            }
            int column = i == 0 ? 0 : i == count - 1 ? 2 : 1;
            states[2].AddChild(RuinedSection(start, end, column));
        }
        if (deck.Suspension)
        {
            var suspension = Suspension();
            states[0].AddChild(Instance(suspension));
            states[1].AddChild(Instance(suspension));
        }
        if (underpass && water?.Reflections is { } mirror)
        {
            mirror.Span(states[0]);
            mirror.Span(states[1]);
        }
        return states;

        Mesh Suspension()
        {
            using var surface = Begin(_concrete);
            var steel = new Color("#657776");
            var wire = new Color("#b5b8a0");
            float first = Math.Min(1.2f, deck.Length * 0.18f);
            float last = deck.Length - first;
            float tower = top + Math.Clamp(deck.Length * 0.22f, 1.4f, 4.6f);
            float saddle = top + 0.42f;
            float inset = rail * 0.5f;
            if (underpass && water != null)
            {
                Vector3[] feet = [Point(first, inset, 0), Point(first, deck.Width - inset, 0),
                    Point(last, inset, 0), Point(last, deck.Width - inset, 0)];
                water.AddPiers(states[0], feet, rail * .8f);
                water.AddPiers(states[1], feet, rail * .8f);
            }
            foreach (float along in new[] { first, last })
            {
                Beam(Point(along, inset, -0.3f), Point(along, inset, tower + 0.24f), rail * 0.8f, steel);
                Beam(Point(along, deck.Width - inset, -0.3f), Point(along, deck.Width - inset, tower + 0.24f), rail * 0.8f, steel);
                Beam(Point(along, inset, tower - 0.48f), Point(along, deck.Width - inset, tower - 0.48f), rail * 0.70f, steel);
            }
            int segments = Math.Max(4, Mathf.CeilToInt(last - first));
            foreach (float across in new[] { inset, deck.Width - inset })
            {
                var previous = Point(first, across, tower);
                Beam(Point(0, across, saddle), previous, 0.055f, wire);
                for (int i = 1; i <= segments; i++)
                {
                    float fraction = i / (float)segments;
                    float along = Mathf.Lerp(first, last, fraction);
                    float offset = 2 * fraction - 1;
                    var point = Point(along, across, Mathf.Lerp(saddle, tower, offset * offset));
                    Beam(previous, point, 0.055f, wire);
                    if (i < segments)
                        Beam(Point(along, across, top + 0.14f), point, 0.022f, wire.Darkened(0.18f));
                    previous = point;
                }
                Beam(previous, Point(deck.Length, across, saddle), 0.055f, wire);
            }
            return surface.Commit();

            void Beam(Vector3 start, Vector3 end, float halfWidth, Color color)
            {
                var direction = (end - start).Normalized();
                var axis = Math.Abs(direction.Y) > 0.99f ? Vector3.Right : Vector3.Up;
                var side = direction.Cross(axis).Normalized() * halfWidth;
                var depth = direction.Cross(side).Normalized() * halfWidth;
                Quad(surface, color, start + side + depth, end + side + depth, end - side + depth, start - side + depth);
                Quad(surface, color.Darkened(0.22f), start - side - depth, end - side - depth, end + side - depth, start + side - depth);
                Quad(surface, color.Darkened(0.12f), start + side - depth, end + side - depth, end + side + depth, start + side + depth);
                Quad(surface, color.Darkened(0.3f), start - side + depth, end - side + depth, end - side - depth, start - side - depth);
                Quad(surface, color, end + side + depth, end + side - depth, end - side - depth, end - side + depth);
            }
        }

        MeshInstance3D DeckSection(float start, float end, int row, bool reverseTexture)
        {
            var mesh = new ArrayMesh();
            using (var road = Begin(_road))
            {
                Vector2 UV(int corner)
                {
                    int index = reverseTexture ? (corner + 2) % RoadPixels.Length : corner;
                    return (RoadPixels[index] + new Vector2(0, row * 342)) / _atlasSize;
                }
                Top(road, start, end, rail, deck.Width - rail, top, Colors.White, UV);
                road.Commit(mesh);
            }
            using (var concrete = Begin(_concrete))
            {
                var cement = new Color("#a39f91");
                var parapet = row == 0 ? new Color("#c1baaa") : new Color("#afa598");
                const float slab = 0.22f;
                bool first = start == 0, last = end == deck.Length;
                Sides(concrete, start, end, 0, deck.Width, top - slab, top, cement, first, last);
                Sides(concrete, start, end, 0, rail, top, top + 0.16f, parapet, first, last);
                Sides(concrete, start, end, deck.Width - rail, deck.Width, top, top + 0.16f, parapet, first, last);
                Top(concrete, start, end, 0, rail, top + 0.16f, parapet);
                Top(concrete, start, end, deck.Width - rail, deck.Width, top + 0.16f, parapet);
                const float pierBase = -0.4f;
                float pierStart = first ? start : start - 0.22f;
                float pierEnd = first ? start + 0.72f : start + 0.22f;
                float inset = first ? rail : deck.Width * 0.19f;
                if (!underpass && !deck.Suspension)
                {
                    Sides(concrete, pierStart, pierEnd, inset, deck.Width - inset, pierBase, top - slab, cement.Darkened(0.16f));
                    if (last) Sides(concrete, end - 0.72f, end, rail, deck.Width - rail, pierBase, top - slab, cement.Darkened(0.16f));
                }
                concrete.Commit(mesh);
            }
            return Instance(mesh);
        }

        MeshInstance3D RuinedSection(float start, float end, int column)
        {
            var (sourceStart, sourceEnd, across) = RubbleJoins[column];
            var along = sourceEnd - sourceStart;
            float determinant = along.Cross(across);
            float left = column * 512, right = left + 512;
            Vector2[] pixels = [new(left, 682), new(right, 682), new(right, 1024), new(left, 1024)];
            using var surface = Begin(_rubble);
            foreach (int index in Triangles)
            {
                var pixel = pixels[index];
                var relative = pixel - sourceStart;
                float u = relative.Cross(across) / determinant;
                float v = along.Cross(relative) / determinant;
                surface.SetUV(pixel / _atlasSize);
                surface.AddVertex(Point(start + u * (end - start), (v + 0.5f) * deck.Width, top + 0.004f * (1 + start)));
            }
            return Instance(surface.Commit());
        }

        Vector3 Point(float along, float across, float height) => deck.AlongY
            ? new(deck.X + across, height, deck.Y + along)
            : new(deck.X + along, height, deck.Y + across);

        void Top(SurfaceTool surface, float start, float end, float near, float far, float height, Color color, Func<int, Vector2>? uv = null) =>
            Quad(surface, color, Point(start, near, height), Point(end, near, height),
                Point(end, far, height), Point(start, far, height), uv);

        void Sides(SurfaceTool surface, float start, float end, float near, float far, float bottom, float height,
            Color color, bool startFace = true, bool endFace = true)
        {
            Wall(start, near, end, near, color.Darkened(deck.AlongY ? 0.23f : 0.13f));
            Wall(end, far, start, far, color.Darkened(deck.AlongY ? 0.13f : 0.23f));
            if (startFace) Wall(start, far, start, near, color.Darkened(0.25f));
            if (endFace) Wall(end, near, end, far, color.Darkened(0.15f));

            void Wall(float ax, float ay, float bx, float by, Color shade) =>
                Quad(surface, shade, Point(ax, ay, height), Point(bx, by, height),
                    Point(bx, by, bottom), Point(ax, ay, bottom));
        }
    }

    private static Material Material(FogWorldView? fog, Texture2D? texture = null, bool cutout = false)
    {
        if (fog is not null) return fog.CreateSurfaceMaterial(texture, cutout);
        return new StandardMaterial3D
        {
            AlbedoTexture = texture,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Transparency = cutout ? BaseMaterial3D.TransparencyEnum.AlphaScissor : BaseMaterial3D.TransparencyEnum.Disabled,
            AlphaScissorThreshold = 0.35f,
            TextureRepeat = false
        };
    }

    private static SurfaceTool Begin(Material material)
    {
        var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        surface.SetMaterial(material);
        return surface;
    }

    private static void Quad(SurfaceTool surface, Color color, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
        Func<int, Vector2>? uv = null)
    {
        Vector3[] corners = [a, b, c, d];
        surface.SetColor(color);
        foreach (int index in Triangles)
        {
            if (uv is not null) surface.SetUV(uv(index));
            surface.AddVertex(corners[index]);
        }
    }

    private static MeshInstance3D Instance(Mesh mesh) =>
        new() { Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
}
