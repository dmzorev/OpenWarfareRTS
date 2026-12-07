using Frent;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

internal struct SubmergenceState(int duration)
{
    public readonly int Duration = duration;
    public long StartTick;
    public int StartDepth;
    public bool Diving;
    public bool ActiveSonar;

    public readonly int DepthAt(long tick)
    {
        int elapsed = (int)Math.Clamp(tick - StartTick, 0, Duration);
        return Math.Clamp(StartDepth + (Diving ? elapsed : -elapsed), 0, Duration);
    }

    public readonly void Write(BinaryWriter writer)
    {
        writer.Write(StartTick);
        writer.Write(StartDepth);
        writer.Write(Diving);
    }
}

public sealed partial class SimulationWorld
{
    private bool IsSubmerged(Entity actor)
    {
        if (!actor.Has<SubmergenceState>()) return false;
        ref var submergence = ref actor.Get<SubmergenceState>();
        return 4 * submergence.DepthAt(Tick) >= 3 * submergence.Duration;
    }

    private SubmergencePose ProjectSubmergence(Entity actor)
    {
        if (!actor.Has<SubmergenceState>()) return default;
        ref var submergence = ref actor.Get<SubmergenceState>();
        return new((float)submergence.DepthAt(Tick - 1) / submergence.Duration,
            (float)submergence.DepthAt(Tick) / submergence.Duration, submergence.Diving);
    }

    private bool TryToggleSubmergence(Entity actor, byte terrain)
    {
        if (!IsOnMap(actor)) return false;
        ref var submergence = ref actor.Get<SubmergenceState>();
        if (!submergence.Diving && !OnWeaponTerrain(actor, terrain)) return false;
        // A reversed order starts from the depth already reached on the last completed tick.
        submergence.StartDepth = submergence.DepthAt(Tick - 1);
        submergence.StartTick = Tick - 1;
        submergence.Diving = !submergence.Diving;
        return true;
    }

    private bool OnWeaponTerrain(Entity actor, byte terrain) => !Airborne(actor) && _navigation is not null &&
        PointOnWeaponTerrain(actor.Get<SpatialState>().Position, terrain);

    private bool PointOnWeaponTerrain(WorldPosition point, byte terrain) =>
        _navigation is not null && (uint)point.X < Width && (uint)point.Y < Depth &&
        GroundGrid(point).TerrainAt(point) == terrain;
}
