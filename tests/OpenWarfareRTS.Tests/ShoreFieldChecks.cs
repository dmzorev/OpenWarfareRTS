using System.Numerics;
using OpenWarfareRTS.Godot.Rendering;

internal static class ShoreFieldChecks
{
    internal static void Run()
    {
        CheckRiverbed();
        CheckPlantMotion();
        const int width = 25;
        var grid = new NavigationGrid(width, 5,
            terrain: Enumerable.Range(0, width * 5).Select(i => (byte)(i % width is > 0 and < 24 ? 1 : 0)),
            surface: Enumerable.Range(0, width * 5).Select(i => new SurfaceSample(i == width * 2 ? 2048 : 0)),
            cliffs: [new(0, 2)]);
        var current = Vector2.Normalize(new Vector2(1, 1));
        var pixels = ShoreField.Bake(grid, 1, current);
        var shore = new ShoreField(grid, 1, current * .46f, 0);
        var plain = new ShoreField(new NavigationGrid(width, 5,
            terrain: Enumerable.Range(0, width * 5).Select(i => (byte)(i % width is > 0 and < 24 ? 1 : 0))), 1, current, 0);
        float Draft(float x, float limit = .23f) => plain.DraftAt(new(x, 2.5f), 7.6f, limit);
        if (Draft(.5f) != 0 || Draft(1.05f) >= .001f || Draft(2) <= 0 ||
            Draft(2) != Draft(2, .4f) || Draft(2.5f, .08f) != .08f ||
            Draft(6) != .23f || Draft(12) != .23f || Draft(12, 0) != 0 || Draft(24.5f) != 0)
            throw new Exception("Draft must follow available depth until the hull floats.");
        for (int step = 1; step <= 400; step++)
        {
            float x = 1 + step * .01f;
            if (Draft(x) < Draft(x - .01f) || Draft(x) - Draft(x - .01f) > .004f ||
                Math.Abs(Draft(x) - Draft(width - x)) > .00001f)
                throw new Exception("Draft stepped or differed between entry and exit.");
        }
        if (shore.BankNormal(1).X < .99f || shore.BankNormal(23).X > -.99f ||
            shore.Rockiness(1) <= shore.Rockiness(23) || shore.CurrentAt(1).Length() >= shore.CurrentAt(12).Length() ||
            Math.Abs(shore.CurrentAt(12).Length() - .46f) > .005f ||
            new ShoreField(grid, 1, Vector2.Zero, 0).CurrentAt(1) != Vector2.Zero)
            throw new Exception("Shore placement must follow the bank normal and the displayed current.");
        int At(int x, int y, int channel = 0) => pixels[4 * (y * width + x) + channel];
        if (At(0, 2) >= 64 || At(1, 2) <= 64 || At(2, 2) <= At(1, 2) ||
            At(12, 0) != At(12, 4) || At(12, 0) < 240 || At(1, 2, 1) <= At(23, 2, 1))
            throw new Exception("Dry, wet, open or rocky edges are not preserved.");
        if (At(1, 2, 2) >= At(1, 2, 3) || At(1, 2, 3) >= At(12, 2, 3) ||
            !pixels.SequenceEqual(ShoreField.Bake(grid, 1, current)))
            throw new Exception("Expected repeatable, slower flow along the bank.");
        foreach (byte value in new byte[] { 0, 1 })
        {
            var cells = Enumerable.Repeat(value, 9).ToArray();
            cells[4] = (byte)(1 - value);
            var tiny = ShoreField.Bake(new NavigationGrid(3, 3, terrain: cells), 1, Vector2.Zero);
            if ((tiny[16] > 64) != (value == 0) || (tiny[0] > 64) != (value == 1))
                throw new Exception("Smoothing erased an isolated cell.");
        }
    }

    private static void CheckPlantMotion()
    {
        var wake = new ShoreWake();
        wake.Add(new(1, 2), 190);
        wake.Add(new(3, 2), 25);
        wake.Add(new(4, 2), 30);
        wake.Add(new(3, 3), 0);
        for (int i = 0; i < 256; i++) wake.Add(new(90, 90), 40);
        wake.Seal();
        var still = wake.Pixels.ToArray();
        void Advance(float front)
        {
            wake.Clear();
            wake.Section(new(2, 2), Vector2.UnitY, 1, (front - .63f) / .87f, .4f, 1);
            wake.Finish();
        }
        Advance(1);
        var p = wake.Pixels;
        if (wake.Height != 2 || wake.Active != 2 || p[0] >= 128 || p[4] <= 128 ||
            p[2] <= 128 || p[6] != p[2] || p[8] != 128 || p[3] != 190)
            throw new Exception("The swell must lift and part both banks locally without changing tint.");
        Advance(1.62f);
        if (p[0] <= 128 || p[4] >= 128 || p[6] >= 128 || p[8] <= 128)
            throw new Exception("The trough must return leaves as the crest reaches the next row.");
        wake.Clear();
        wake.Finish();
        if (wake.Active != 0 || !p.SequenceEqual(still))
            throw new Exception("Plant motion survived the end of a wake.");
    }

    private static void CheckRiverbed()
    {
        var pixels = RiverbedPattern.Bake(347);
        if (pixels.Length != RiverbedPattern.Size * RiverbedPattern.Size * 4 ||
            !pixels.SequenceEqual(RiverbedPattern.Bake(347)) || pixels.SequenceEqual(RiverbedPattern.Bake(348)))
            throw new Exception("Riverbed pattern must depend only on the visual seed.");
        foreach (int channel in new[] { 0, 2 })
        {
            int painted = 0;
            for (int i = channel; i < pixels.Length; i += 4)
            {
                if (pixels[i] > pixels[i + 1]) throw new Exception("Light outside the riverbed coverage mask.");
                if (pixels[i] > 0) painted++;
            }
            if (painted == 0 || painted == pixels.Length / 4) throw new Exception("Missing gaps or detail on the bed.");
        }
    }
}
