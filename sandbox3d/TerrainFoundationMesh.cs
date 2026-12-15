using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

internal static class TerrainFoundationMesh
{
    internal readonly record struct Debris(int Model, Vector2 Offset, float Angle, float Scale);
    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, Color Color);

    // Share the local geometry. Each occupied cell contributes one rotated model to its chunk.
    private static readonly Triangle[][] Models = BuildModels();
    internal static int ModelCount => Models.Length;

    internal static Debris? Scatter(Vector2I cell, int seed, CellOverride navigation)
    {
        // The destroyed building's stamp carries the old rules. The live grid is already cleared.
        float chance = navigation.Traverse == false ? .90f : navigation.CanStop == false ? .25f : 0;
        var random = new TerrainRocks.Variation(cell.X, cell.Y, seed);
        if (random.Range(0, 1) >= chance) return null;
        int model = (int)random.Range(0, Models.Length);
        float scale = random.Range(.83f, 1.08f);
        float margin = .36f * scale;
        var offset = new Vector2(random.Range(margin, 1 - margin), random.Range(margin, 1 - margin));
        return new(model, offset, random.Range(0, Mathf.Tau), scale);
    }

    internal static void Add(SurfaceTool tool, NavigationGrid grid, Vector2I cell, Debris debris, float lift = 0)
    {
        const float unit = 1f / WorldPosition.UnitsPerCell;
        int index = cell.Y * grid.Width + cell.X;
        float size = grid.CellSize * unit;
        var center = ((Vector2)cell + debris.Offset) * size;
        var rotation = new Basis(Vector3.Up, debris.Angle);
        Vector3 Point(Vector3 local)
        {
            var v = rotation * local * (debris.Scale * size);
            v.X += center.X;
            v.Z += center.Y;
            v.Y += grid.SurfaceElevationAt(index, Mathf.RoundToInt(v.X / unit), Mathf.RoundToInt(v.Z / unit)) * unit + lift + .002f;
            return v;
        }

        tool.SetUV(Vector2.Zero);
        foreach (var face in Models[debris.Model])
        {
            var a = Point(face.A);
            var b = Point(face.B);
            var c = Point(face.C);
            tool.SetColor(face.Color);
            tool.SetNormal((c - a).Cross(b - a).Normalized());
            tool.AddVertex(a);
            tool.AddVertex(b);
            tool.AddVertex(c);
        }
    }

    private static Triangle[][] BuildModels()
    {
        var models = new List<Triangle[]>();
        var faces = new List<Triangle>();
        var stone = new Color("#958c7c");
        var concrete = new Color("#b5aea0");
        var rust = new Color("#984d2e");
        var iron = new Color("#554942");

        // A fractured rock and a separate scatter of smaller, darker stones.
        Rock(-.045f, .015f, .24f, stone);
        Rock(.19f, -.13f, .095f, stone * .76f);
        Rock(.145f, .19f, .065f, concrete);
        Finish();
        Rock(.05f, -.13f, .15f, stone * .63f);
        Rock(-.15f, .015f, .13f, stone * .82f);
        Rock(.135f, .105f, .115f, stone);
        Rock(-.07f, .22f, .085f, stone * .66f);
        Rock(.265f, -.065f, .055f, concrete);
        Finish();

        // Fired bricks, one broken end and three exposed cores.
        Box(-.105f, -.08f, .26f, .13f, .105f, -.31f, new("#be6741"));
        Box(.10f, .105f, .265f, .14f, .11f, .22f, new("#d18051"));
        for (int i = -1; i <= 1; i++)
            Box(.10f + i * .071f, .105f + i * .016f, .043f, .067f, .003f, .22f, new("#603928"), .11f);
        Prism([new(.08f, -.2f), new(.19f, -.24f), new(.25f, -.14f), new(.13f, -.09f)], .083f, new("#99533b"));
        Finish();

        // Three separated pieces of a glazed paving tile with a chipped corner.
        Prism([new(-.24f, -.105f), new(-.14f, -.21f), new(.16f, -.17f), new(.045f, -.03f), new(-.24f, .043f)],
            .048f, new("#d3c4a4"));
        Prism([new(.23f, -.14f), new(.245f, .12f), new(.17f, .19f), new(.084f, -.012f)], .045f, new("#b8ac92"));
        Prism([new(-.17f, .095f), new(.026f, .011f), new(.085f, .21f), new(-.17f, .22f)], .038f, new("#cebda1"));
        Prism([new(-.24f, -.21f), new(-.19f, -.205f), new(-.249f, -.17f)], .031f, concrete);
        Finish();

        // Snapped concrete with two exposed lengths of bent reinforcing steel.
        Prism([new(-.26f, -.14f), new(-.04f, -.16f), new(.065f, -.055f), new(-.025f, .17f), new(-.225f, .115f)],
            .17f, concrete, taper: .83f);
        Rod(new(-.05f, .085f, -.085f), new(.19f, .08f, -.085f), rust);
        Rod(new(.19f, .08f, -.085f), new(.28f, .19f, -.115f), rust);
        Rod(new(-.055f, .095f, .06f), new(.32f, .022f, .125f), iron);
        Rock(.13f, -.01f, .085f, stone);
        Finish();

        // A torn section of welded mesh, curled upward at one end.
        for (int i = -1; i <= 1; i++)
        {
            float z = i * .14f;
            Rod(new(-.26f, .018f,z), new(.12f, .018f,z), iron);
            Rod(new(.12f, .018f,z), new(.26f, .13f + z * .47f,z), rust);
            Rod(new(i * .15f - .04f, .05f, -.21f), new(i * .15f - .04f, .05f, .21f), rust);
        }
        Finish();

        // A short rusted I-section, with one flange resting on the ground.
        Box(0, 0, .59f, .18f, .03f, 0, iron);
        Box(0, 0, .58f, .034f, .118f, 0, rust, .03f);
        Prism([new(-.29f, -.075f), new(.20f, -.075f), new(.29f, .015f), new(.25f, .075f), new(-.29f, .075f)],
            .029f, new("#ac6139"), .148f);
        Rod(new(.19f, .16f, -.06f), new(.27f, .23f, -.11f), rust);
        Rock(-.14f, .17f, .074f, stone);
        Finish();

        // A chipped precast slab, ridged on one face.
        Prism([new(-.255f, -.145f), new(.175f, -.145f), new(.27f, .005f), new(.15f, .155f), new(-.255f, .155f)],
            .117f, concrete);
        for (int i = -1; i <= 1; i++)
            Box(-.045f, i * .08f, .35f, .022f, .014f, 0, stone, .117f);
        Rock(.15f, -.215f, .071f, stone);
        Finish();
        // Individual fragments of the old concrete footing, never joined along a perimeter.
        Prism([new(-.30f, -.10f), new(.15f, -.11f), new(.27f, -.02f), new(.21f, .10f), new(-.30f, .10f)],
            .18f, new("#978e7e"), taper: .87f, tilt: -.14f);
        Rock(.20f, .17f, .07f, concrete);
        Finish();

        Prism([new(-.24f, -.16f), new(.12f, -.16f), new(.06f, .035f), new(-.18f, .065f)],
            .14f, concrete, taper: .8f, tilt: .21f);
        Prism([new(.16f, -.125f), new(.29f, -.065f), new(.27f, .08f), new(.094f, .06f)],
            .11f, stone, taper: .88f, tilt: -.24f);
        Rock(-.11f, .18f, .10f, stone);
        Finish();
        return models.ToArray();

        void Finish()
        {
            // Small chips belong to the same model and stay inside its cell at every angle.
            var random = new TerrainRocks.Variation(models.Count, 0, 779);
            for (int i = 0; i < 6; i++)
            {
                var p = Vector2.Right.Rotated(random.Range(0, Mathf.Tau)) * random.Range(.235f, .308f);
                Rock(p.X, p.Y, random.Range(.021f, .048f), stone * random.Range(.55f, 1.15f));
            }
            models.Add(faces.ToArray());
            faces.Clear();
        }

        void Rock(float x, float z, float radius, Color tint)
        {
            Vector2[] outline = [new(-.92f, -.22f), new(-.28f, -.85f), new(.66f, -.63f),
                new(.92f, .12f), new(.39f, .87f), new(-.64f, .65f)];
            for (int i = 0; i < outline.Length; i++) outline[i] = new Vector2(x, z) + outline[i] * radius;
            Prism(outline, radius * .95f, tint, taper: .51f, tilt: .32f);
        }

        void Box(float x, float z, float length, float width, float height, float angle, Color tint, float bottom = 0)
        {
            var origin = new Vector2(x, z);
            var a = Vector2.Right.Rotated(angle) * length * .5f;
            var b = Vector2.Down.Rotated(angle) * width * .5f;
            Prism([origin - a - b, origin + a - b, origin + a + b, origin - a + b], height, tint, bottom);
        }

        // Convex outline in clockwise map order. The underside is buried.
        void Prism(Vector2[] outline, float height, Color tint, float bottom = 0, float taper = .96f, float tilt = 0)
        {
            var center = Vector2.Zero;
            foreach (var p in outline) center += p;
            center /= outline.Length;
            Vector3 Base(int i) => new(outline[i].X, bottom, outline[i].Y);
            Vector3 Top(int i)
            {
                var p = center.Lerp(outline[i], taper);
                return new(p.X, bottom + height + (p.X - center.X) * tilt, p.Y);
            }
            for (int i = 1; i < outline.Length - 1; i++) faces.Add(new(Top(0), Top(i), Top(i + 1), tint));
            for (int i = 0; i < outline.Length; i++)
            {
                int j = (i + 1) % outline.Length;
                Quad(Base(i), Base(j), Top(j), Top(i), tint * .71f);
            }
        }

        void Rod(Vector3 from, Vector3 to, Color tint)
        {
            var axis = (to - from).Normalized();
            var across = axis.Cross(Vector3.Up).Normalized() * .017f;
            var up = across.Cross(axis);
            Vector3[] ring = [-across - up, across - up, across + up, -across + up];
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                Quad(from + ring[i], from + ring[j], to + ring[j], to + ring[i], tint);
            }
            Quad(to + ring[0], to + ring[1], to + ring[2], to + ring[3], tint * 1.18f);
            Quad(from + ring[3], from + ring[2], from + ring[1], from + ring[0], tint * .69f);
        }

        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color tint)
        {
            faces.Add(new(a, b, c, tint));
            faces.Add(new(a, c, d, tint));
        }
    }
}
