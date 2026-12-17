using System.Numerics;
using System.Runtime.InteropServices;
using OpenWarfareRTS.Godot.Rendering;

internal static class GroundTrackChecks
{
    internal static void Run()
    {
        var tracks = new GroundTracks(8, 8);
        GroundTracks.Path left = default, right = default;
        void Drive(double time, float x, uint viewer = 1)
        {
            tracks.Begin(viewer, time);
            tracks.Observe(ref left, new(x, .92f), .16f);
            tracks.Observe(ref right, new(x, 1.52f), -.14f);
        }

        Drive(0, .7f);
        Drive(.1, .7f);
        if (tracks.Count != 0 || tracks.Publish()) throw new Exception("Stationary hull created impressions.");
        Drive(.2, 1.2f);
        if (!tracks.Publish() || tracks.Count != 2 || tracks.Recent(0).Width != -.14f || tracks.Recent(1).Width != .16f)
            throw new Exception("Both contact widths and tread types must survive packing.");
        var pixels = MemoryMarshal.Cast<byte, float>(tracks.Pixels);
        int address = (int)pixels[0];
        if (address == 0 || pixels[8] != address || pixels[8 * tracks.Columns + 1] != address ||
            pixels[4 * address] != .7f || pixels[4 * address + 2] != 1.2f || pixels[4 * address + 4] != .16f)
            throw new Exception("Tread was clipped at a bin boundary.");
        Drive(.3, 1.7f);
        var second = tracks.Recent(1);
        if (second.Start != tracks.Recent(3).End || Math.Abs(second.Phase - .5f % (.16f * .64f)) > .00001f)
            throw new Exception("Track pattern restarted at a section boundary.");
        Drive(.4, 1.9f);
        Drive(.5, 1.8f);
        Drive(.6, 1.8f);
        if (tracks.Recent(3).End.X != 1.9f || tracks.Recent(1).Start.X != 1.9f || tracks.Recent(1).End.X != 1.8f)
            throw new Exception("Reversing should leave two strokes joined at the turn.");
        int count = tracks.Count;
        tracks.Begin(1, .7); // hidden, transported or afloat
        Drive(.8, 2.6f);
        Drive(.9, 6);
        Drive(1, 6);
        if (tracks.Count != count) throw new Exception("Impressions crossed hidden movement or a teleport.");
        Drive(1.1, 6.5f, 2);
        if (tracks.Count != 0 || tracks.Publish()) throw new Exception("Tracks leaked across observers.");
        Drive(1.2, 7, 2);
        Drive(1.1, 6, 2);
        if (tracks.Count != 0) throw new Exception("Rewinding retained future impressions.");
        Drive(1.2, 6.5f, 2);
        if (tracks.Count != 2) throw new Exception("Missing tracks after rewind.");
        Drive(2.1, 3.5f, 2);
        if (tracks.Count != 4 || tracks.Recent(1).Start.X != 6.5f)
            throw new Exception("A delayed frame interrupted continuous travel.");
        tracks.Begin(2, 2.2 + GroundTracks.Lifetime);
        if (tracks.Count != 0 || tracks.Publish()) throw new Exception("Expired impressions are still active.");
    }
}
