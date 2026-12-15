using Godot;
using Variation = TerrainRocks.Variation;

internal static class TerrainNatureMeshes
{
    // Bent, tapered blades fan out from a buried crown. UV stores growth and blade tint.
    public static ArrayMesh Tuft(Material material)
    {
        using var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetMaterial(material);
        var random = new Variation(1, 0, 781);
        for (int i = 0; i < 13; i++)
        {
            float angle = i * 2.4f;
            var outward = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
            var width = outward.Cross(Vector3.Up).Rotated(Vector3.Up, random.Range(-.9f, .9f)) * random.Range(.013f, .029f);
            float spread = i / 13f;
            var root = outward * (.012f + .085f * spread) - Vector3.Up * .035f;
            var growth = Vector3.Up * (random.Range(.23f, .37f) * (1 - .55f * spread));
            var bend = outward * (.052f + .19f * spread) + Vector3.Right * .033f;
            var mid = root + growth * .58f + bend * .26f;
            var tip = root + growth + bend - Vector3.Up * (.072f * spread * spread);
            float tint = random.Range(.63f, 1);
            Vertex(root - width, 0); Vertex(root + width, 0); Vertex(mid - width * .67f, .54f);
            Vertex(root + width, 0); Vertex(mid + width * .67f, .54f); Vertex(mid - width * .67f, .54f);
            Vertex(mid - width * .67f, .54f); Vertex(mid + width * .67f, .54f); Vertex(tip, 1);

            void Vertex(Vector3 point, float t)
            {
                tool.SetUV(new(t, tint));
                tool.AddVertex(point);
            }
        }
        tool.Index();
        return tool.Commit();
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
