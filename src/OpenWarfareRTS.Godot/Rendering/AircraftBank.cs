using Godot;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Visual roll about the nose. Positive roll lowers the right wing.</summary>
internal struct AircraftBank
{
    private double _time;
    private float _roll;

    internal float Update(in EntityPose plane, double time, int tickRate)
    {
        float elapsed = (float)(time - _time);
        _time = time;
        if (!plane.Flight.Airborne || elapsed < 0 || elapsed > tickRate)
            return _roll = 0;
        var before = plane.Presentation.PreviousBodyFacing;
        var after = plane.Presentation.BodyFacing;
        float turn = before == default || after == default ? 0 :
            Mathf.AngleDifference(Mathf.Atan2(before.X, -before.Y), Mathf.Atan2(after.X, -after.Y));
        float desired = Mathf.Clamp(turn * tickRate * 0.39f, -0.78f, 0.78f);
        return _roll = Mathf.MoveToward(_roll, desired, elapsed * 2.45f / tickRate);
    }
}
