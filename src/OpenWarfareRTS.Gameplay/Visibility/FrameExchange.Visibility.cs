using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class FrameExchange
{
    private static void CaptureFog(Slot slot, SimulationWorld world)
    {
        var players = world.ObservationPlayers;
        slot.RestrictLiveFields = world.UsesSensors;
        slot.Horizons = world.Horizons;
        slot.FogPlayers = players.ToArray();
        if (world.Fog is not { } fog)
        {
            slot.FogCellSize = slot.FogHoldTicks = slot.FogColumns = slot.FogRows = 0;
            slot.FogStates = []; slot.FogStrength = []; slot.VisionSourceCount = 0;
        }
        else
        {
            slot.VisionSourceCount = world.VisionSources.Length;
            if (slot.VisionSources.Length < slot.VisionSourceCount) Array.Resize(ref slot.VisionSources, slot.VisionSourceCount);
            world.VisionSources.CopyTo(slot.VisionSources);
            slot.FogHoldTicks = fog.HoldTicks;
            slot.FogCellSize = fog.CellSize; slot.FogColumns = fog.Columns; slot.FogRows = fog.Rows;
            slot.FogWidth = fog.Width; slot.FogDepth = fog.Depth;
            if (slot.FogStates.Length != fog.CellCount * players.Count) slot.FogStates = new CellVisibility[fog.CellCount * players.Count];
            fog.CopyStates(slot.FogStates);
            if (fog.HoldTicks > 0)
            {
                if (slot.FogStrength.Length != slot.FogStates.Length) slot.FogStrength = new byte[slot.FogStates.Length];
                fog.CopyStrength(slot.FogStrength);
            }
            else slot.FogStrength = [];
        }
        if (players.Count == 0) return;
        if (world.UsesSensors)
        {
            if (slot.PlayerContacts.Length != players.Count)
                slot.PlayerContacts = Enumerable.Range(0, players.Count).Select(_ => new List<ContactPose>()).ToArray();
            for (int p = 0; p < players.Count; p++) world.CopyContactPoses(p, slot.Poses.AsSpan(0, slot.Count), slot.PlayerContacts[p]);
            if (slot.HealthObservers.Length < slot.Count)
            {
                slot.HealthObservers = new ulong[slot.Count];
                slot.StateObservers = new ulong[slot.Count];
            }
        }
        if (slot.Observers.Length < slot.Count) { slot.Observers = new ulong[slot.Count]; slot.PreviousObservers = new ulong[slot.Count]; }
        for (int i = 0; i < slot.Count; i++)
        {
            var pose = slot.Poses[i];
            ulong mask = 0, previous = 0, health = 0, states = 0;
            for (int p = 0; p < players.Count; p++)
            {
                ulong bit = 1ul << p;
                var fields = world.ModelObservation(players[p], pose.Id);
                if (pose.ExternalCargo && fields is null && world.ModelObservation(players[p], pose.Carrier) is { } carrierFields)
                    fields = carrierFields & LiveObservationFields.States;
                if (fields is { } observed)
                {
                    mask |= bit;
                    if ((observed & LiveObservationFields.Health) != 0) health |= bit;
                    if ((observed & LiveObservationFields.States) != 0) states |= bit;
                }
                if (world.WasVisible(players[p], pose.ExternalCargo ? pose.Carrier : pose.Id)) previous |= bit;
            }
            slot.Observers[i] = mask; slot.PreviousObservers[i] = previous;
            if (world.UsesSensors) { slot.HealthObservers[i] = health; slot.StateObservers[i] = states; }
        }
    }
    // shortcut: viewer arrays are rebuilt per publication; reuse buffers after multi-view frame profiling.
    private static Slot Filter(Slot source, uint viewer)
    {
        int player = Array.IndexOf(source.FogPlayers, viewer), cells = source.FogColumns * source.FogRows;
        ulong bit = player < 0 ? 0 : 1ul << player;
        var circles = source.VisionSources.Take(source.VisionSourceCount).Where(s => s.Owner == viewer).ToArray();
        var result = new Slot { Match = source.Match, VisionSources = circles, VisionSourceCount = circles.Length, Tick = source.Tick, Timestamp = source.Timestamp, TickRate = source.TickRate,
            Contacts = player >= 0 && source.RestrictLiveFields ? source.PlayerContacts[player] : null,
            Grid = source.Grid, BaseGrid = source.BaseGrid, FogColumns = source.FogColumns, FogRows = source.FogRows,
            FogCellSize = source.FogCellSize, FogHoldTicks = source.FogHoldTicks, FogWidth = source.FogWidth, FogDepth = source.FogDepth,
            FogStrength = source.FogStrength.Length == 0 ? [] : player < 0 ? new byte[cells] : source.FogStrength.AsSpan(player*cells,cells).ToArray(),
            FogStates = player < 0 ? new CellVisibility[cells] : source.FogStates.AsSpan(player * cells, cells).ToArray() };
        var exposed = source.Traits != null && source.RestrictLiveFields ? new HashSet<EntityId>() : null;
        var visible = new HashSet<EntityId>();
        for (int i = 0; i < source.Count; i++) if ((source.Observers[i] & bit) != 0) visible.Add(source.Poses[i].Id);
        var ownProjects = new HashSet<EntityId>();
        for (int i = 0; i < source.ProjectCount; i++) if (source.Projects[i].Owner == viewer) ownProjects.Add(source.Projects[i].Id);
        var contactIds = result.Contacts is { Count: > 0 } contacts ?
            contacts.Select(contact => contact.Knowledge.OrderId).ToHashSet() : null;
        bool VisibleGoal(OrderGuide guide) =>
            (guide.Target == default || visible.Contains(guide.Target) || ownProjects.Contains(guide.Target)) &&
            (guide.ContactId == 0 || contactIds?.Contains(guide.ContactId) == true);
        var own = new HashSet<EntityId>(); var poses = new List<EntityPose>(); var weapons = new List<WeaponPose>();
        for (int i = 0; i < source.Count; i++)
        {
            var p = source.Poses[i]; if (!visible.Contains(p.Id)) continue;
            bool mine = p.Presentation.Owner == viewer;
            bool health = !source.RestrictLiveFields || (source.HealthObservers[i] & bit) != 0;
            bool states = !source.RestrictLiveFields || (source.StateObservers[i] & bit) != 0;
            if (states) exposed?.Add(p.Id);
            bool visibleGuide = mine && p.Guide is { } guide && VisibleGoal(guide);
            if (mine)
            {
                own.Add(p.Id);
                var pending = source.PendingOrderGuides.For(p.Id);
                if (!pending.IsEmpty)
                {
                    int first = result.PendingOrderGuides.Count;
                    if (p.Guide.HasValue && !visibleGuide) result.PendingOrderGuides.Add(null);
                    foreach (var queued in pending)
                        result.PendingOrderGuides.Add(queued is { } step && VisibleGoal(step) ? step : null);
                    result.PendingOrderGuides.Finish(p.Id, first);
                }
            }
            int start = weapons.Count;
            for (int m = 0; m < p.WeaponCount; m++)
            {
                var w = source.Weapons[p.WeaponOffset + m];
                weapons.Add(w with { Target = visible.Contains(w.Target) ? w.Target : default,
                    ReadyTick = mine ? w.ReadyTick : 0, BurstRemaining = mine ? w.BurstRemaining : 0, AutoCast = mine && w.AutoCast,
                    Busy = states && w.Busy, Reloading = !states || w.Reloading, WindupEndTick = states ? w.WindupEndTick : 0,
                    LaunchAim = states && (w.Target == default ? mine : visible.Contains(w.Target)) ? w.LaunchAim : null });
            }
            if ((source.PreviousObservers[i] & bit) == 0) p = p with { Previous = p.Current,
                Submergence = p.Submergence with { PreviousDepth = p.Submergence.Depth },
                Presentation = p.Presentation with { PreviousBodyFacing = p.Presentation.BodyFacing, PreviousWeaponFacing = p.Presentation.WeaponFacing } };
            var supply = mine || states && source.ResourceIds.Contains(p.Id) ? p.Supply : default;
            // The handoff stays visible on the plant even if its truck has left sight.
            if ((mine || states) && p.Supply.Delivery is { Started: > 0 } delivery)
                supply = supply with { Delivery = visible.Contains(delivery.Truck) ? delivery : delivery with { Truck = default } };
            if (supply.Container.Loader != default && !visible.Contains(supply.Container.Loader))
                supply = supply with { Container = supply.Container with { Loader = default, Loading = 0 } };
            p = p with { Emitter = mine ? p.Emitter : p.Emitter with { JamRange = 0, StealthRange = 0 }, WeaponOffset = start,
                ReadyActions = mine ? p.ReadyActions : 0,
                Stance = mine ? p.Stance : default,
                Order = mine ? p.Order with { Target = visible.Contains(p.Order.Target) || ownProjects.Contains(p.Order.Target) ? p.Order.Target : default } : default,
                Guide = visibleGuide ? p.Guide : null,
                Experience = mine ? p.Experience : 0,
                Health = health ? p.Health : 0, Presentation = states ? p.Presentation : p.Presentation with { States = 0 },
                Submergence = states ? p.Submergence : default,
                TerrainStranded = states && p.TerrainStranded, Construction = states ? p.Construction : default,
                Transit = mine ? p.Transit with { Exit = visible.Contains(p.Transit.Exit) ? p.Transit.Exit : default } : default,
                TransitEndpoint = mine || states && p.Presentation.Owner == 0 ? p.TransitEndpoint : default,
                Carrier = p.ExternalCargo || visible.Contains(p.Carrier) ? p.Carrier : default,
                DroneController = mine ? p.DroneController : default, EscortArmed = mine && p.EscortArmed,
                HasRally = mine && p.HasRally, Rally = mine ? p.Rally : default,
                RallyTarget = mine && visible.Contains(p.RallyTarget) ? p.RallyTarget : default,
                Supply = supply,
                Capture = mine || states ? p.Capture : default, AutoBuild = mine && p.AutoBuild,
                Transformation = mine ? p.Transformation : default,
                Upgrade = mine || p.Upgrade.Payer == viewer ? p.Upgrade : states ? p.Upgrade with { Project = null, Work = 0, Required = 0, Payer = 0 } : default,
                Ammo = mine ? p.Ammo : default,
                Flight = p.Flight with { Airbase = visible.Contains(p.Flight.Airbase) ? p.Flight.Airbase : default } };
            poses.Add(p);
        }
        foreach (var cooldown in source.AbilityCooldowns)
            if (own.Contains(cooldown.Actor)) result.AbilityCooldowns.Add(cooldown);
        bool At(WorldPosition p) => player >= 0 && (source.FogCellSize == 0 ||
            (source.Horizons?.Observed(viewer,p,circles) ?? (p.X >= 0 && p.X < source.FogWidth && p.Y >= 0 && p.Y < source.FogDepth &&
            result.FogStates[p.Y / source.FogCellSize * source.FogColumns + p.X / source.FogCellSize] == CellVisibility.Visible)));
        result.Poses = poses.ToArray(); result.Count = poses.Count; result.Weapons = weapons.ToArray(); result.WeaponCount = weapons.Count;
        result.Projectiles = source.Projectiles.Take(source.ProjectileCount).Where(p => At(p.Current)).Select(p =>
        {
            bool previousVisible = At(p.Previous);
            var launch = p.LaunchProjection;
            bool departureVisible = launch.HasValue
                ? (p.LaunchObservers & bit) != 0
                : visible.Contains(p.Departure.Source) && At(p.Departure.Origin);
            if (launch is { } projection)
                launch = projection with
                {
                    Origin = departureVisible ? projection.Origin : null,
                    LaunchTangent = departureVisible ? projection.LaunchTangent : null,
                    PreviousWeight = previousVisible ? projection.PreviousWeight : projection.CurrentWeight
                };
            return p with
            {
                Previous = previousVisible ? p.Previous : p.Current, Projection = default, Facing = Direction(p.Facing),
                Departure = departureVisible ? p.Departure : default, LaunchProjection = launch, LaunchObservers = 0
            };
        }).ToArray();
        result.ProjectileCount = result.Projectiles.Length;
        result.Tasks = source.Tasks.Take(source.TaskCount).Where(t => own.Contains(t.Producer)).ToArray(); result.TaskCount = result.Tasks.Length;
        result.Projects = source.Projects.Take(source.ProjectCount).Where(p => p.Owner == viewer).ToArray(); result.ProjectCount = result.Projects.Length;
        result.Players = source.Players.Take(source.PlayerCount).Select(p => p.Id == viewer ? p : p with { Credits = 0, EnergyProduced = 0, EnergyConsumed = 0, Production = default }).ToArray(); result.PlayerCount = result.Players.Length;
        result.Traits = source.Traits?.ForViewer(viewer, exposed ?? visible);
        return result;
        static FacingDirection Direction(FacingDirection d)
        {
            long size = Math.Max(Math.Abs((long)d.X), Math.Abs((long)d.Y));
            return size == 0 ? default : new((int)(d.X * 1024L / size), (int)(d.Y * 1024L / size));
        }
    }
}
