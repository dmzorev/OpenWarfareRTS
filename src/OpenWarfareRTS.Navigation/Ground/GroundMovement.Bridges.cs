using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private readonly SortedDictionary<uint, PassageAdmission> _bridgePassages = new();
    private readonly List<EntityId> _bridgeTraffic = new();
    private (PassageAdmission? Gate, int Direction, long Distance)[] _bridgeIntent = [];

    public bool HasBridgePassages => _bridgePassages.Count != 0;
    internal IEnumerable<PassageAdmission> BridgePassages => _bridgePassages.Values;

    public void AddBridgePassage(EntityId id, WorldBox deck, int cellSize, bool alongY)
    {
        var bounds = alongY ? new WorldBox(deck.MinY, deck.MinX, deck.MaxY, deck.MaxX) : deck;
        _bridgePassages.Add(id.Value, new(bounds, cellSize, clearApproaches: true, alongY: alongY));
    }

    public void SetBridgePassageOpen(EntityId id, bool open)
    {
        if (!_bridgePassages.TryGetValue(id.Value, out var gate)) return;
        if (open) gate.IsOpen = true;
        else gate.Close();
    }

    public void WriteBridgePassages(BinaryWriter writer)
    {
        foreach (var (id, gate) in _bridgePassages)
        {
            if (!gate.HasAdmission) continue;
            writer.Write(-48);
            writer.Write(id);
            gate.WriteState(writer);
        }
    }

    public void SnapshotBridgePassages(RuntimeArchive archive)
    {
        foreach (var gate in _bridgePassages.Values) gate.Snapshot(archive);
    }

    private readonly ref partial struct MovementTick
    {
        private void PrepareBridgePassages(CancellationToken token)
        {
            if (_state._bridgeIntent.Length < Count) Array.Resize(ref _state._bridgeIntent, _entityHandles.Length);
            Array.Clear(_state._bridgeIntent, 0, Count);
            foreach (var gate in _state._bridgePassages.Values)
            {
                if (!gate.IsOpen) continue;
                gate.BeginTick();
                var area = gate.ApproachBounds;
                _motion.Query(new(area.MinX, area.MinY), new(area.MaxX, area.MaxY), 0, _state._bridgeTraffic);
                foreach (var id in _state._bridgeTraffic)
                {
                    token.ThrowIfCancellationRequested();
                    int index = _indices[id];
                    var actor = _entityHandles[index];
                    var profile = _state._profiles[actor.Get<EntityIdentity>().Type];
                    if (profile.Aircraft || profile.Body.Kind == BodyKind.None || RoutePlanner(actor) == _lower) continue;
                    var position = actor.Get<SpatialState>().Position;
                    var motion = actor.Get<MotionState>();
                    ref var agent = ref actor.Get<NavigationAgentState>();
                    int direction = motion.Moving ? BridgeEntryIntent(index, position, motion.Target, profile.Body, gate) : 0;
                    var target = direction == 0 ? motion.Target : gate.BeyondMouth(motion.Target, direction);
                    gate.Observe(position, target, profile.Body, motion.Moving,
                        motion.Moving && Tick - agent.LastProgressTick <= ProgressWindowTicks, approaching: direction != 0);

                    if (direction == 0 && area.DistanceSquared(position) != 0) continue;
                    var distance = gate.Bounds.DistanceSquared(position);
                    ref var intent = ref _state._bridgeIntent[index];
                    if (intent.Gate is null || direction != 0 && intent.Direction == 0 ||
                        (direction != 0) == (intent.Direction != 0) && distance < intent.Distance)
                        intent = (gate, direction, distance);
                }
                gate.SelectDirection(initializeOccupied: true);
            }
        }

        private int BridgeEntryIntent(int index, WorldPosition position, WorldPosition target, BodyShape body, PassageAdmission gate)
        {
            ref var agent = ref _entityHandles[index].Get<NavigationAgentState>();
            if (agent.PathCursor < agent.PathLength)
            {
                var path = Path(index);
                for (int i = agent.PathCursor; i < agent.PathLength; i++)
                {
                    int entry = Entry(position, path[i]);
                    if (entry != 0) return entry;
                    position = path[i];
                }
            }
            if (agent.YieldFor != default) return Entry(position, agent.LocalTarget);
            if (agent.Route is not { } route || route.Revision != _navigation.Grid.Revision) return Entry(position, target);
            if (route.HasWaypoint)
            {
                int entry = Entry(position, route.Waypoint);
                if (entry != 0) return entry;
                position = route.Waypoint;
            }
            for (int i = route.Cursor; i < route.Points.Length; i++)
            {
                int entry = Entry(position, route.Points[i]);
                if (entry != 0) return entry;
                position = route.Points[i];
            }
            return 0;

            int Entry(WorldPosition from, WorldPosition to) =>
                BodyGeometry.SweptBox(from, to, gate.Bounds, body) ? gate.MouthEntry(from, to, body) : 0;
        }

        private bool CheckBridgeMouth(WorldPosition from, WorldPosition next, BodyShape body, bool commit = false)
        {
            foreach (var gate in _state._bridgePassages.Values)
            {
                if (!gate.IsOpen) continue;
                int entry = gate.MouthEntry(from, next, body);
                if (entry == 0 || !BodyGeometry.SweptBox(from, next, gate.Bounds, body)) continue;
                if (!commit)
                {
                    if (gate.HoldMouth(entry, gate.BeyondMouth(next, entry), draining: true)) return false;
                }
                else
                {
                    gate.EnteredMouth();
                }
            }
            return true;
        }
    }
}
