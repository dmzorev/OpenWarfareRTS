using System.Numerics;
using OpenWarfareRTS.Godot.Rendering;

internal static class GrassContactChecks
{
    internal static void Run()
    {
        var grass = new GrassContacts();
        grass.Add(new(-.1f, 0, .2f), 21);
        grass.Add(new(.1f, 0, .2f), 93);
        grass.Add(new(0, 0, -.32f), 35);
        grass.Add(new(0, 1, .2f), 73);
        grass.Add(new(4, 0, 4), 16);
        grass.Seal();
        var pixels = grass.Pixels;
        var rest = pixels.ToArray();
        void Walk() => grass.Observe(default, Vector2.UnitY, new(.26f, .34f), true);
        void Drive() => grass.Observe(default, Vector2.UnitY, new(.45f, .65f), false);

        grass.Begin(1, 0);
        Walk();
        if (!grass.End() || grass.Active != 2 || pixels[0] >= 128 || pixels[4] <= 128 ||
            pixels[2] is 0 or > 46 || pixels[3] != 21 || pixels[7] != 93)
            throw new Exception("Stems ahead should part to opposite sides without recolouring.");
        grass.Begin(1, 0);
        if (grass.End()) throw new Exception("Paused contact should not upload an unchanged texture.");
        grass.Begin(1, .55);
        grass.End();
        if (pixels[0] < 120) throw new Exception("Stems should spring back after a step.");

        grass.Begin(1, .65);
        Drive();
        Walk();
        grass.End();
        int pressed = pixels[2];
        if (grass.Active != 3 || pressed < 210 || pixels[9] <= 128 || !pixels.AsSpan(12).SequenceEqual(rest.AsSpan(12)))
            throw new Exception("Only ground-level roots inside the vehicle should be flattened.");
        grass.Begin(1, 1.2);
        grass.End();
        if (pixels[2] < 60 || pixels[2] >= pressed)
            throw new Exception("Wheel tracks should recover gradually, more slowly than footsteps.");
        for (int step = 1; step <= 40; step++)
        {
            grass.Begin(1, 1.2 + step * .1);
            grass.End();
        }
        if (grass.Active != 0 || !pixels.SequenceEqual(rest))
            throw new Exception("Recovered stems should leave the active list and restore the original tint.");
        grass.Begin(1, 5.3);
        Drive();
        grass.End();
        grass.Begin(2, 5.4);
        if (!grass.End() || !pixels.SequenceEqual(rest)) throw new Exception("Tracks leaked across observers.");
        grass.Begin(2, 5.5);
        Drive();
        grass.End();
        grass.Begin(2, 0);
        if (!grass.End() || !pixels.SequenceEqual(rest)) throw new Exception("Tracks survived replay rewind.");
    }
}
