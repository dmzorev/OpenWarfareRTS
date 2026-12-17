using System.Numerics;
using OpenWarfareRTS.Godot.Rendering;
using static OpenWarfareRTS.Godot.Rendering.GroundSpray;

internal static class GroundSprayChecks
{
    internal static void Run()
    {
        var dry = Soil(2, .15f, 0, 1);
        if (dry.Material != Kind.Dust || dry.Strength <= Soil(2, .5f, 0, 1).Strength ||
            Soil(0, .8f, 0, 1).Material != Kind.Mud || Soil(0, .14f, .86f, 1).Material != Kind.Sand ||
            Soil(0, .48f, 0, 1, -1.5f, 2.15f).Material != Kind.Sand ||
            Soil(0, .48f, 0, 1, -.28f, 2.15f).Material != Kind.Mud ||
            Soil(0, .48f, 0, 1, .2f, 2.15f).Strength != 0 || Soil(0, .8f, 0, 0).Strength != 0)
            throw new Exception("Dry road, wet meadow, sand, silt, submerged or paved contact mismatch.");

        GroundSpray Drive(int frames, float distance, bool wheels = false)
        {
            var spray = new GroundSpray(_ => dry);
            spray.Begin(1, 0);
            var tracks = new GroundTracks(10, 10);
            GroundTracks.Path path = default;
            tracks.Begin(1, 0);
            tracks.Observe(ref path, new(5, 4), .15f);
            for (int i = 1; i <= frames; i++)
            {
                spray.Begin(1, .4 * i / frames);
                tracks.Begin(1, spray.Time);
                var step = tracks.Observe(ref path, new(5 + distance * i / frames, 4), .15f);
                spray.Observe(ref path.SprayTravel, 2, path.Last, step, Vector2.UnitY, .15f, wheels);
            }
            return spray;
        }

        var fast = Drive(24, 1.2f);
        var slowFrames = Drive(4, 1.2f);
        if (fast.Active.Length < 4 || fast.Active.Length != slowFrames.Active.Length ||
            Drive(24, 1.2f, true).Active.Length >= fast.Active.Length || Drive(24, 0).Active.Length != 0 ||
            Drive(24, .45f).Active[0].Power >= fast.Active[0].Power)
            throw new Exception("Ground effects should follow speed and distance per side, independently of frame rate.");
        for (int i = 0; i < fast.Active.Length; i++)
        {
            var b = fast.Active[i];
            if (Vector3.Distance(b.Origin, slowFrames.Active[i].Origin) > .0001f ||
                Math.Abs(b.Start - slowFrames.Active[i].Start) > .0001 || b.Origin.Y != 2.025f ||
                b.Origin.X >= 5 + 3 * b.Start || b.Direction.X <= 0)
                throw new Exception("Burst detached from the trailing contact or emitted at the wrong height.");
        }
        var reverse = Drive(10, -1.2f);
        if (reverse.Active[0].Direction.X >= 0 || reverse.Active[0].Origin.X <= 5)
            throw new Exception("Reversing should kick soil out in front of the vehicle.");
        float remainder = 0;
        int before = fast.Active.Length;
        fast.Begin(1, fast.Time);
        fast.Observe(ref remainder, 0, Vector2.One, Vector2.UnitX, Vector2.UnitY, .15f, false);
        if (fast.Active.Length != before) throw new Exception("Paused vehicles emitted dust.");
        fast.Begin(1, 1.4);
        slowFrames.Begin(2, .45);
        reverse.Begin(1, .1);
        if (!fast.Active.IsEmpty || !slowFrames.Active.IsEmpty || !reverse.Active.IsEmpty)
            throw new Exception("Expired or unobserved bursts leaked after stop, observer switch or rewind.");
    }
}
