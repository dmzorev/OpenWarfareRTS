using Godot;
using Variation = TerrainRocks.Variation;

internal static partial class TerrainNatureMeshes
{
    // One opaque mesh per species. Shoot tips break the silhouette without
    // alpha cards, and the closed inner crowns stay legible from overhead.
    private static void Tree(SurfaceTool tool, bool pine)
    {
        var random = new Variation(3, 7, pine ? 389 : 991);
        var up = Vector3.Up;
        var fork = new Vector3(.048f, pine ? 1.07f : .63f, -.024f);
        var top = new Vector3(-.052f, pine ? 2.26f : 1.53f, .046f);
        Limb(-up * .09f, fork, pine ? .091f : .125f, .068f, 7);
        Limb(fork, top, .074f, .019f, 6);
        for (int i = 0; i < 5; i++)
            Limb(up * .23f, Direction(i * 2.4f) * random.Range(.16f, .26f) - up * .025f, .063f, .027f, 4);

        if (pine)
        {
            for (int tier = 0; tier < 7; tier++)
            {
                float t = tier / 7f;
                float height = .61f + t * 1.63f;
                var origin = height < fork.Y ? fork * (height / fork.Y) : fork.Lerp(top, (height - fork.Y) / (top.Y - fork.Y));
                int branches = 8 - tier / 2;
                for (int i = 0; i < branches; i++)
                {
                    var axis = Direction(i * Mathf.Tau / branches + tier * 2.4f + random.Range(-.15f, .15f));
                    float length = (.68f - .5f * t) * random.Range(.63f, 1.13f);
                    var tip = origin + axis * length + up * (random.Range(-.15f, .06f) + .21f * t);
                    Limb(origin, tip, .029f, .009f, 3);
                    float value = random.Range(.53f, 1.11f) * (.68f + t * .64f);
                    var side = axis.Cross(up);
                    // Overlapping fans, trailing at the base and upturned at the new growth.
                    for (int j = 0; j < 3; j++)
                    {
                        float spread = 1 - .18f * j;
                        var start = origin.Lerp(tip, .21f * j) + up * (.22f * spread);
                        for (int k = -2; k <= 2; k++)
                        {
                            var end = origin.Lerp(tip, .64f + .23f * j - Math.Abs(k) * .08f)
                                + side * (k * .22f * length * spread) + up * random.Range(-.086f, .075f);
                            Spray(start, end, side * (.18f * length * spread + .018f), Part.Needles, value);
                        }
                    }
                }
            }
            for (int i = 0; i < 9; i++)
            {
                var axis = Direction(i * 2.4f);
                Spray(top + up * .21f, top + axis * .17f - up * random.Range(.1f, .31f),
                    axis.Cross(up) * .088f, Part.Needles, 1.18f);
            }
        }
        else
        {
            for (int i = 0; i < 12; i++)
            {
                float t = i / 12f;
                var axis = Direction(i * 2.4f);
                var elbow = fork.Lerp(top, .62f * t) + axis * random.Range(.19f, .31f) + up * .17f;
                var center = fork + up * (.39f + .72f * t + random.Range(-.13f, .11f))
                    + axis * ((.65f - .39f * t) * random.Range(.62f, 1.15f));
                center.X += .24f * t - .09f;
                Limb(fork.Lerp(top, .52f * t), elbow, .05f, .035f, 4);
                Limb(elbow, center, .037f, .017f, 4);
                Crown(center, random.Range(.27f, .44f), random.Range(.61f, 1.06f) * (.58f + .64f * t));
            }
        }

        static Vector3 Direction(float angle) => new(Mathf.Cos(angle), 0, Mathf.Sin(angle));

        void Point(Vector3 p, Vector3 normal, Part part, float light)
        {
            tool.SetNormal(normal);
            tool.SetUV(new(.57f, light));
            tool.SetUV2(new((float)part, 0));
            tool.AddVertex(p);
        }

        void Limb(Vector3 a, Vector3 b, float r, float endRadius, int sides)
        {
            var axis = (b - a).Normalized();
            var x = axis.Cross(Math.Abs(axis.X) > .9f ? Vector3.Back : Vector3.Right).Normalized();
            var z = x.Cross(axis);
            Vector3 Face(int index)
            {
                float angle = index * Mathf.Tau / sides;
                return x * Mathf.Cos(angle) + z * Mathf.Sin(angle);
            }
            for (int i = 0; i < sides; i++)
            {
                var u = Face(i);
                var v = Face(i + 1);
                var n = (u + v).Normalized();
                float shade = random.Range(.69f, 1.09f);
                void Bark(Vector3 p) => Point(p, n, Part.Bark, shade);
                Bark(a + u * r); Bark(a + v * r); Bark(b + u * endRadius);
                Bark(a + v * r); Bark(b + v * endRadius); Bark(b + u * endRadius);
            }
        }

        void Spray(Vector3 start, Vector3 tip, Vector3 side, Part part, float value)
        {
            var mid = start.Lerp(tip, .61f) + up * .036f;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var edge = mid + side * sign - up * random.Range(.013f, .064f);
                var n = (up + (edge - start).Normalized() * .63f).Normalized();
                float light = value * random.Range(.64f, 1.44f);
                Point(start, n, part, value * .41f);
                Point(edge, n, part, light);
                Point(mid, n, part, value);
                Point(mid, n, part, value);
                Point(edge, n, part, light);
                Point(tip, n, part, light * 1.47f);
            }
        }

        void Crown(Vector3 center, float radius, float light)
        {
            const int count = 8;
            var rim = new Vector3[count];
            var upper = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                float angle = i * Mathf.Tau / count;
                rim[i] = center + (Direction(angle) * random.Range(.73f, 1.08f) - up * random.Range(.02f, .36f)) * radius;
                upper[i] = center + (Direction(angle + .29f) * random.Range(.47f, .76f) + up * random.Range(.34f, .69f)) * radius;
            }
            void Leaf(Vector3 p)
            {
                var direction = (p - center).Normalized();
                Point(p, (up + direction * .73f).Normalized(), Part.OakLeaf, light * (.58f + direction.Y * .43f));
            }
            for (int i = 0; i < count; i++)
            {
                int j = (i + 1) % count;
                Leaf(center - up * radius * .67f); Leaf(rim[j]); Leaf(rim[i]);
                Leaf(rim[i]); Leaf(rim[j]); Leaf(upper[i]);
                Leaf(rim[j]); Leaf(upper[j]); Leaf(upper[i]);
                Leaf(upper[i]); Leaf(upper[j]); Leaf(center + up * radius * .88f);
                for (int k = 0; k < 5; k++)
                {
                    var axis = Direction((i + random.Range(-.38f, .38f)) * Mathf.Tau / count);
                    var p = rim[i].Lerp(upper[i], k / 4f);
                    var tip = p + (axis * random.Range(.17f, .54f) + up * random.Range(-.26f, .42f)) * radius;
                    Spray(p.Lerp(center, .39f), tip, axis.Cross(up) * radius * .20f, Part.OakLeaf, light);
                }
            }
        }
    }
}
