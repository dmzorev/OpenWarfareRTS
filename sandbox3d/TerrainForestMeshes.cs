using Godot;
using Variation = TerrainRocks.Variation;

internal static partial class TerrainNatureMeshes
{
    private static void Litter(SurfaceTool tool, bool pine)
    {
        var random = new Variation(4, 5, pine ? 711 : 43);
        tool.SetNormal(Vector3.Up);
        tool.SetUV2(new((float)(pine ? Part.FallenNeedle : Part.FallenLeaf), 0));
        for (int i = 0; i < (pine ? 28 : 13); i++)
        {
            float angle = random.Range(0, Mathf.Tau);
            var axis = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
            var side = axis.Cross(Vector3.Up);
            var p = new Vector3(random.Range(-.34f, .34f), random.Range(.009f, .022f), random.Range(-.23f, .23f));
            var length = axis * random.Range(.048f, .106f);
            float light = random.Range(.57f, 1.42f);
            if (pine)
            {
                var width = side * .009f;
                Point(p - length - width, .74f); Point(p - length + width, 1); Point(p + length, .94f);
            }
            else
            {
                var mid = p + Vector3.Up * .016f;
                var width = side * random.Range(.027f, .058f);
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    var edge = p + width * sign;
                    Point(p - length, .62f); Point(edge, .86f); Point(mid, 1.19f);
                    Point(mid, 1.19f); Point(edge, .86f); Point(p + length, .91f);
                }
            }

            void Point(Vector3 v, float shade)
            {
                tool.SetUV(new(.56f, light * shade));
                tool.AddVertex(v);
            }
        }
    }

    private static void Deadwood(SurfaceTool tool, bool log)
    {
        var random = new Variation(6, 8, log ? 301 : 705);
        var up = Vector3.Up;
        if (log)
        {
            var root = new Vector3(-.77f, .133f, 0);
            Timber(root, new(.76f, .085f, 0), .154f, .099f, 11);
            Timber(new(-.35f, .16f, 0), new(-.46f, .36f, .19f), .069f, .036f, 6);
            Timber(new(.28f, .11f, 0), new(.45f, .14f, -.26f), .06f, .027f, 6);
        }
        else
        {
            Timber(-up * .052f, new(.026f, .36f, -.024f), .229f, .16f, 12);
            for (int i = 0; i < 6; i++)
            {
                var direction = new Vector3(Mathf.Cos(i * 2.4f), 0, Mathf.Sin(i * 2.4f));
                Timber(up * .17f + direction * .09f, direction * random.Range(.29f, .44f) - up * .03f, .097f, .04f, 5);
            }
        }

        void Timber(Vector3 a, Vector3 b, float bottom, float top, int sides)
        {
            var axis = (b - a).Normalized();
            var x = axis.Cross(Math.Abs(axis.Y) < .9f ? up : Vector3.Right).Normalized();
            var z = x.Cross(axis);
            var start = new Vector3[sides];
            var end = new Vector3[sides];
            for (int i = 0; i < sides; i++)
            {
                float angle = Mathf.Tau * i / sides;
                var ray = (x * Mathf.Cos(angle) + z * Mathf.Sin(angle)) * random.Range(.89f, 1.12f);
                start[i] = a + ray * bottom;
                end[i] = b + ray * top + axis * random.Range(-.21f, .23f) * top;
            }
            for (int i = 0; i < sides; i++)
            {
                int j = (i + 1) % sides;
                var normal = ((start[i] + start[j]) * .5f - a).Normalized();
                var part = normal.Y > .12f ? Part.Moss : Part.Bark;
                tool.SetNormal(normal);
                tool.SetUV2(new((float)part, 0));
                float light = random.Range(.55f, 1.24f);
                Point(start[i], .67f * light); Point(start[j], light); Point(end[i], light);
                Point(start[j], light); Point(end[j], .79f * light); Point(end[i], light);
                Cap(b, axis, end[i], end[j]);
                if (log) Cap(a, -axis, start[j], start[i]);
            }
        }

        void Cap(Vector3 center, Vector3 normal, Vector3 p, Vector3 q)
        {
            tool.SetNormal(normal);
            tool.SetUV2(new((float)Part.Bark, 0));
            var u = p.Lerp(center, .21f);
            var v = q.Lerp(center, .21f);
            Point(p, .85f); Point(q, .69f); Point(u, 1);
            Point(q, .69f); Point(v, 1); Point(u, 1);
            tool.SetUV2(new((float)Part.Heartwood, 0));
            Point(u, 1.14f); Point(v, .97f); Point(center, .48f);
        }

        void Point(Vector3 point, float light)
        {
            tool.SetUV(new(.57f, light));
            tool.AddVertex(point);
        }
    }
}
