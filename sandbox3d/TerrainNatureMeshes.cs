using Godot;
using Variation = TerrainRocks.Variation;

internal static partial class TerrainNatureMeshes
{
    // UV gives growth and local brightness, UV2.x selects a pigment in tuft.gdshader.
    private enum Part { Blade, Straw, Grain, Leaf, Petal, Wood, Canopy, Bark, Needles, OakLeaf,
        FallenLeaf, FallenNeedle, Heartwood, Moss }

    public static ArrayMesh Plant(Material material, TerrainNature.Kind kind)
    {
        using var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetMaterial(material);
        var random = new Variation(1, 0, 781);
        switch (kind)
        {
            case TerrainNature.Kind.Grass: Grass(13, false); break;
            case TerrainNature.Kind.FineGrass: Grass(11, true); break;
            case TerrainNature.Kind.VergeGrass: Grass(8, false); break;
            case TerrainNature.Kind.DryStems: Stems(); break;
            case TerrainNature.Kind.Herbs: Herbs(); break;
            case TerrainNature.Kind.Shrub: Shrub(); break;
            case TerrainNature.Kind.Pine: Tree(tool, true); break;
            case TerrainNature.Kind.Oak: Tree(tool, false); break;
            case TerrainNature.Kind.Leaves: Litter(tool, false); break;
            case TerrainNature.Kind.Needles: Litter(tool, true); break;
            case TerrainNature.Kind.Log: Deadwood(tool, true); break;
            case TerrainNature.Kind.Stump: Deadwood(tool, false); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        tool.Index();
        return tool.Commit();

        static Vector3 Radial(float angle) => new(Mathf.Cos(angle), 0, Mathf.Sin(angle));

        void Vertex(Vector3 point, Part pigment, float light, float growth = .68f)
        {
            tool.SetUV(new(growth, light));
            tool.SetUV2(new((float)pigment, 0));
            tool.AddVertex(point);
        }

        void Grass(int count, bool fine)
        {
            for (int i = 0; i < count; i++)
            {
                var outward = Radial(i * 2.4f);
                var width = outward.Cross(Vector3.Up).Rotated(Vector3.Up, random.Range(-.9f, .9f)) * random.Range(.013f, .029f);
                float spread = i / (float)count;
                var root = outward * (.012f + .085f * spread) - Vector3.Up * .035f;
                var growth = Vector3.Up * (random.Range(.23f, .37f) * (1 - .55f * spread));
                var bend = outward * (.052f + .19f * spread) + Vector3.Right * .033f;
                if (fine)
                {
                    width *= .57f;
                    growth *= 1.33f;
                    bend = bend * .62f + Vector3.Right * .08f;
                }
                var mid = root + growth * .58f + bend * .26f;
                var tip = root + growth + bend - Vector3.Up * (.072f * spread * spread);
                float tint = random.Range(.63f, 1);
                Blade(root - width, 0); Blade(root + width, 0); Blade(mid - width * .67f, .54f);
                Blade(root + width, 0); Blade(mid + width * .67f, .54f); Blade(mid - width * .67f, .54f);
                Blade(mid - width * .67f, .54f); Blade(mid + width * .67f, .54f); Blade(tip, 1);

                void Blade(Vector3 point, float t) => Vertex(point, Part.Blade, tint, t);
            }
        }

        // Two intersecting tapered strips keep a stalk visible edge-on.
        void Stem(Vector3 root, Vector3 end, float radius, Part part)
        {
            for (int i = 0; i < 2; i++)
            {
                var axis = (i == 0 ? Vector3.Right : Vector3.Back) * radius;
                Vertex(root - axis, part, .39f); Vertex(root + axis, part, .39f); Vertex(end - axis * .47f, part, .88f);
                Vertex(root + axis, part, .39f); Vertex(end + axis * .47f, part, .88f); Vertex(end - axis * .47f, part, .88f);
            }
        }

        // Two ridged halves meeting along the midrib.
        void Leaf(Vector3 root, Vector3 tip, Vector3 width, float arch, Part part, float light)
        {
            var mid = root.Lerp(tip, .54f) + Vector3.Up * arch;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var edge = mid + sign * width - Vector3.Up * arch * .52f;
                Vertex(root, part, light * .51f); Vertex(edge, part, light * .8f); Vertex(mid, part, light);
                Vertex(mid, part, light); Vertex(edge, part, light * .8f); Vertex(tip, part, light * 1.16f);
            }
        }

        void Stems()
        {
            for (int i = 0; i < 5; i++)
            {
                var axis = Radial(i * 2.4f);
                var root = axis * .07f - Vector3.Up * .025f;
                var neck = root + axis * random.Range(.04f, .16f) + Vector3.Up * random.Range(.32f, .56f);
                Stem(root, neck, .009f, Part.Straw);
                var start = root.Lerp(neck, .39f);
                Leaf(start, start + axis * .18f + Vector3.Up * .08f, axis.Cross(Vector3.Up) * .017f, .046f, Part.Straw, .79f);
                var tip = neck + axis * .082f + Vector3.Up * .128f;
                Leaf(neck, tip, axis.Cross(Vector3.Up) * .023f, .016f, Part.Grain, 1);
                Leaf(neck, tip, axis * .018f, .02f, Part.Grain, .91f);
            }
        }

        void Herbs()
        {
            for (int i = 0; i < 9; i++)
            {
                var axis = Radial(i * 2.4f);
                var tip = axis * random.Range(.11f, .24f) + Vector3.Up * random.Range(.042f, .17f);
                Leaf(Vector3.Down * .02f, tip, axis.Cross(Vector3.Up) * .052f, .045f, Part.Leaf, random.Range(.62f, 1));
            }
            for (int i = 0; i < 3; i++)
            {
                var axis = Radial(i * 2.4f);
                var bloom = axis * .109f + Vector3.Up * random.Range(.19f, .32f);
                Stem(Vector3.Down * .01f, bloom, .009f, Part.Leaf);
                for (int j = 0; j < 5; j++)
                {
                    var dir = Radial(j * Mathf.Tau / 5 + i);
                    var rim = bloom + dir * .052f + Vector3.Up * (.008f + dir.X * .016f);
                    var w = dir.Cross(Vector3.Up) * .024f;
                    Vertex(bloom, Part.Grain, .96f); Vertex(rim - w, Part.Petal, .85f); Vertex(rim + w, Part.Petal, 1);
                }
            }
        }

        void Shrub()
        {
            // Different branch lengths give the crown a high centre and trailing side shoots.
            for (int i = 0; i < 9; i++)
            {
                var axis = Radial(i * 2.4f);
                float spread = i / 9f;
                var root = axis * .08f - Vector3.Up * .04f;
                var fork = axis * (.04f + .28f * spread) + Vector3.Up * (.34f - .23f * spread);
                Stem(root, fork, .026f, Part.Wood);
                Leaf(root, fork + axis * .1f, axis.Cross(Vector3.Up) * .112f, .054f, Part.Canopy, .29f);
                for (int j = 0; j < 4; j++)
                {
                    var dir = Radial(j * 2.4f + i);
                    var shoot = fork + dir * .086f + Vector3.Up * random.Range(.044f, .154f);
                    Leaf(fork - Vector3.Up * .09f, shoot, dir.Cross(Vector3.Up) * .103f, .03f, Part.Canopy, .51f);
                    for (int k = 0; k < 3; k++)
                    {
                        var face = Radial(k * 2.1f + j + i);
                        var tip = shoot + face * random.Range(.085f, .16f) + Vector3.Up * random.Range(-.03f, .074f);
                        Leaf(shoot - Vector3.Up * .045f, tip, face.Cross(Vector3.Up) * .058f, .044f,
                            Part.Canopy, random.Range(.59f, 1.42f) * (1 - .48f * spread));
                    }
                }
            }
        }
    }

    // Keep the rise in the mesh so MultiMesh can scale the normals uniformly.
    // UV2.x blends the gravel crest back into the underlying road material.
    public static ArrayMesh Bank(Material terrain)
    {
        using var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetMaterial(terrain);
        tool.SetColor(Colors.White);
        float[] crown = [-.25f, .52f, 1, .73f, .86f, .37f, -.25f];
        float[] shift = [0, -.09f, .05f, .14f, -.13f, -.04f, 0];
        float[] profile = [-.25f, .56f, 1, .43f, -.25f];
        for (int i = 1; i < crown.Length; i++)
        for (int j = 1; j < profile.Length; j++)
        {
            Point(i - 1, j - 1); Point(i, j - 1); Point(i, j);
            Point(i - 1, j - 1); Point(i, j); Point(i - 1, j);
        }
        tool.Index();
        tool.GenerateNormals();
        return tool.Commit();

        void Point(int x, int z)
        {
            float height = crown[x] < 0 || profile[z] < 0 ? -.25f : crown[x] * profile[z];
            tool.SetUV2(new(Math.Max(0, height), 0));
            tool.AddVertex(new(x / 3f - 1, height * .123f,
                ((z * .5f - 1) * (.75f + .25f * crown[x]) + shift[x]) * .44f));
        }
    }

    // A fractured, slanted cap for bedrock and a rounder bevel for loose stones.
    public static ArrayMesh Rock(Material terrain, bool slab)
    {
        using var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetSmoothGroup(uint.MaxValue);
        tool.SetMaterial(terrain);
        Vector2[] rim = [new(-.98f, -.31f), new(-.55f, -.89f), new(.38f, -.97f), new(.91f, -.56f),
            new(.98f, .28f), new(.4f, .92f), new(-.51f, .74f), new(-.93f, .43f)];
        var random = new Variation(4, 8, slab ? 83 : 126);
        var lower = new Vector3[rim.Length];
        var upper = new Vector3[rim.Length];
        for (int ring = 0; ring < 4; ring++)
        {
            float radius = ring switch { 0 => 1, 1 => .91f, 2 => slab ? .94f : .76f, _ => slab ? .78f : .43f };
            float level = ring switch { 0 => -.21f, 1 => .35f, 2 => slab ? .46f : .68f, _ => .89f };
            for (int i = 0; i < rim.Length; i++)
            {
                var p = rim[i] * radius * random.Range(.87f, 1);
                float tilt = slab ? .16f * p.X - .36f * p.Y : .23f * p.X - .16f * p.Y;
                float y = level + (ring == 0 ? 0 : tilt * level + random.Range(-.055f, .055f));
                upper[i] = new(p.X - .09f * level, y, p.Y);
            }
            if (ring > 0)
            {
                for (int i = 0; i < rim.Length; i++)
                {
                    int j = (i + 1) % rim.Length;
                    float shade = ring switch { 1 => .53f, 2 when slab => .38f, _ => .86f };
                    Tint(shade * random.Range(.84f, 1.08f));
                    tool.AddVertex(lower[i]); tool.AddVertex(lower[j]); tool.AddVertex(upper[i]);
                    tool.AddVertex(lower[j]); tool.AddVertex(upper[j]); tool.AddVertex(upper[i]);
                }
            }
            (lower, upper) = (upper, lower);
        }
        Tint(1);
        for (int i = 0; i < rim.Length; i++)
        {
            tool.AddVertex(lower[i]); tool.AddVertex(lower[(i + 1) % rim.Length]); tool.AddVertex(new(-.08f, .96f, 0));
        }
        tool.GenerateNormals();
        return tool.Commit();

        void Tint(float value) => tool.SetColor(new(value, value, slab ? 1 : 0, 0));
    }
}
