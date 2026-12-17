using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private const int TurnRadius = 4;
    private const int DepotQueue = 8, EntranceQueue = 12;
    // Headless A/B control. Keep the existing exit reservations and shared routes.
    internal enum TurnClearingMode { Both, ReservationsOnly, DepotOnly, EntranceOnly }
    internal TurnClearingMode TurnClearing { get; set; }
    internal int DepotBypassSteps { get; private set; }
    internal int EarlyTurnSteps { get; private set; }

    // One claim per direction and owner. Collinear vehicles share the protected turn.
    private struct ExitClaims(SupplyPassage gate, int source)
    {
        internal readonly SupplyPassage Gate = gate;
        internal readonly int Source = source;
        internal WorldPosition Depot;
        internal bool BusyDepot;
        internal int BusyEntrance;
        private bool _positive, _negative;

        internal readonly bool Reserved(int direction) => direction > 0 ? _positive : _negative;
        internal void Reserve(int direction)
        {
            if (direction > 0) _positive = true;
            if (direction < 0) _negative = true;
        }
    }

    private readonly ExitClaims[] _exits = new ExitClaims[RegularRoutes.MaxPairsPerTick];
    private readonly HashSet<(ServiceLine, int Type)> _checkedLines = [];
    private int _exitCount;
    internal int ExitGuards { get; private set; }
    internal int ExitHolds { get; private set; }

    private readonly ref partial struct MovementTick
    {
        private void PrepareExits(CancellationToken token)
        {
            _state._exitCount = 0;
            if (_state._scheduled.Count == 0 || _lower is not null || _state.HasBridgePassages) return;
            _state._checkedLines.Clear();
            foreach (int i in _state._scheduled)
            {
                if (_state._checkedLines.Count >= _state._exits.Length) break;
                if (!_state._sharedLine[i] || _state._traffic[i] == RegularTraffic.Patrol) continue;
                var actor = _entityHandles[i];
                var line = _state._rules.Line(actor);
                int type = actor.Get<EntityIdentity>().Type;
                if (line.Mine == default || line.Depot == default || !_state._checkedLines.Add((line, type))) continue;
                if (_state._rules.ScheduledLeg(actor) is not { } leg) continue;
                var pair = _state._regularRoutes.Get(_navigation.Grid, type, _state._profiles[type].Locomotor, leg, token);
                if (pair?.Passage is { } gate) ObservePassage(gate, i, leg.Second);
            }
        }

        private void ObservePassage(SupplyPassage gate, int source, WorldPosition depot)
        {
            var owner = _entityHandles[source];
            foreach (ref var existing in _state._exits.AsSpan(0, _state._exitCount))
                if (existing.Gate == gate && _state._rules.SameOwner(owner, _entityHandles[existing.Source])) return;

            // Rebuild from positions and current targets, including on the first tick after restore.
            ref var claims = ref _state._exits[_state._exitCount++];
            claims = new(gate, source);
            int direction = gate.Direction(depot);
            if (_state.TurnClearing != TurnClearingMode.ReservationsOnly && _state._movingConvoy &&
                direction != 0 && _state._scheduled.Count >= DepotQueue)
            {
                int size = _navigation.Grid.CellSize;
                var entrance = gate.Point(gate.Exit(-direction) - direction * (size / 2), gate.Lane(direction, size));
                claims.Depot = depot;
                claims.BusyDepot = _state.TurnClearing != TurnClearingMode.EntranceOnly && TruckQueue(source, depot, DepotQueue);
                if (_state.TurnClearing != TurnClearingMode.DepotOnly && _state._scheduled.Count >= EntranceQueue &&
                    TruckQueue(source, entrance, EntranceQueue))
                    claims.BusyEntrance = -direction;
            }
            _motion.Query(gate.Point(gate.Start, gate.Low), gate.Point(gate.End, gate.High), 0, _state._nearTraffic);
            foreach (var id in _state._nearTraffic)
            {
                var actor = _entityHandles[_indices[id]];
                var motion = actor.Get<MotionState>();
                if (!motion.Moving || !gate.Contains(actor.Get<SpatialState>().Position) ||
                    !_state._rules.SameOwner(owner, actor) || _state._profiles[actor.Get<EntityIdentity>().Type].Aircraft) continue;
                claims.Reserve(gate.Direction(motion.Target));
            }
        }

        // Sample actual moving trucks once per shared turn before any movement is committed.
        private bool TruckQueue(int source, WorldPosition center, int threshold)
        {
            int radius = TurnRadius * _navigation.Grid.CellSize;
            _motion.Query(center, center, radius, _state._nearTraffic);
            foreach (var id in _state._nearTraffic)
            {
                int i = _indices[id];
                if (_state._traffic[i] is not (RegularTraffic.EmptyTruck or RegularTraffic.LoadedTruck)) continue;
                var truck = _entityHandles[i];
                if (DistanceSquared(truck.Get<SpatialState>().Position, center) <= (long)radius * radius &&
                    _state._rules.SameOwner(_entityHandles[source], truck) && --threshold == 0) return true;
            }
            return false;
        }

        private bool AtCrowdedEntrance(int index, WorldPosition p)
        {
            int margin = 2 * _navigation.Grid.CellSize;
            foreach (ref var claims in _state._exits.AsSpan(0, _state._exitCount))
                if (claims.BusyEntrance != 0 && claims.Gate.Contains(p, margin) &&
                    Math.Abs(claims.Gate.Along(p) - claims.Gate.Exit(claims.BusyEntrance)) < margin &&
                    _state._rules.SameOwner(_entityHandles[index], _entityHandles[claims.Source])) return true;
            return false;
        }

        private bool TryDepotBypass(int index, WorldPosition p, WorldPosition target, out WorldPosition step)
        {
            step = default;
            var grid = _navigation.Grid;
            int size = grid.CellSize;
            foreach (ref var claims in _state._exits.AsSpan(0, _state._exitCount))
            {
                if (!claims.BusyDepot || !_state._rules.SameOwner(_entityHandles[index], _entityHandles[claims.Source])) continue;
                var gate = claims.Gate;
                var depot = claims.Depot;
                int side = gate.Direction(depot);
                int exit = gate.Exit(side);
                int span = side * (gate.Along(depot) - exit);
                int fromExit = side * (gate.Along(p) - exit);
                int radius = TurnRadius * size;
                // Both corners need room. Leave the mouth itself to the exit reservation.
                if (span < radius + size || fromExit < size / 2 || Math.Abs(fromExit - span) > radius + 2 * size) continue;
                int bend = gate.Across(depot) - (gate.Low + (gate.High - gate.Low) / 2);
                if (Math.Abs(bend) < radius + (gate.High - gate.Low) / 2) continue;
                int turn = Math.Sign(bend);
                int progress = turn * (gate.Across(p) - gate.Across(depot));
                if (Math.Abs(progress) > 2 * radius + size) continue;

                // Exiting traffic stays between the depot and the passage. Returning traffic
                // rounds the opposite corner. Stop guiding as soon as the corner is passed.
                int heading = gate.Direction(target);
                if (heading == side)
                {
                    if (progress >= radius || turn * (gate.Across(target) - gate.Across(depot)) <= radius ||
                        DistanceSquared(p, target) <= (long)radius * radius) continue;
                }
                else if (heading != -side || progress <= -radius) continue;
                var via = gate.Point(gate.Along(depot) - heading * radius,
                    gate.Across(depot) + (heading == side ? turn : -turn) * radius);
                if (!ClearTerrain(index, p, via) || !StopAllowed(_entityHandles[index], via)) continue;
                step = via;
                return true;
            }
            return false;
        }

        private bool NearPassage(int index, WorldPosition p)
        {
            foreach (ref var claims in _state._exits.AsSpan(0, _state._exitCount))
                if (claims.Gate.Contains(p, 4 * _navigation.Grid.CellSize) &&
                    _state._rules.SameOwner(_entityHandles[index], _entityHandles[claims.Source])) return true;
            return false;
        }

        private bool HoldForExit(int index, WorldPosition p, ref WorldPosition next, WorldPosition target, BodyShape body)
        {
            var grid = _navigation.Grid;
            int size = grid.CellSize;
            var actor = _entityHandles[index];
            foreach (ref var claims in _state._exits.AsSpan(0, _state._exitCount))
            {
                var gate = claims.Gate;
                int direction = gate.Direction(target);
                if (direction == 0) continue;
                int half = gate.Vertical ? body.HalfHeight : body.HalfWidth;
                int entry = gate.Exit(-direction);
                int ahead = direction * (entry - gate.Along(p));
                if (ahead < half || ahead > 3 * size && direction * (gate.Along(next) - entry) + half <= 0 ||
                    !_state._rules.SameOwner(actor, _entityHandles[claims.Source])) continue;

                // Divert an approaching body around the reserved turn before it cuts across the outlet.
                if (ahead <= 3 * size && claims.Reserved(-direction) &&
                    gate.Across(p) >= gate.Low - 3 * size && gate.Across(p) <= gate.High + 3 * size)
                {
                    var probe = MovementMath.StepTowards(p, new(p.X + (next.X - p.X) * 5, p.Y + (next.Y - p.Y) * 5), size);
                    if (BodyGeometry.SweptBox(p, probe, gate.Outlet(-direction, size), body))
                    {
                        int gap = Math.Max(ahead, 2 * size);
                        var around = gate.Point(entry - direction * gap, gate.Lane(direction, size));
                        int stride = (int)IntegerMath.SquareRoot((ulong)DistanceSquared(p, next));
                        var steer = MovementMath.StepTowards(p, around, stride);
                        if (steer != p && ClearTerrain(index, p, steer))
                        {
                            _state.ExitGuards++;
                            next = GroundPosition(steer, p.Elevation, grid);
                            return false;
                        }
                    }
                }

                // Only the leading edge entering the passage can wait. Never hold a vehicle inside.
                if (gate.Across(next) < gate.Low || gate.Across(next) >= gate.High ||
                    direction * (gate.Along(next) - entry) + half <= 0) continue;
                int exit = gate.Exit(direction);
                int lane = gate.Lane(direction, size);
                var a = GroundPosition(gate.Point(exit, lane), p.Elevation, grid);
                var b = GroundPosition(gate.Point(exit + direction * size, lane), p.Elevation, grid);
                if (!StopAllowed(actor, b) || !ClearTerrain(index, a, b)) continue;
                if (!_motion.ClearSegment(_motion.Resolve(actor.Get<EntityIdentity>().Id), a, b) &&
                    Tick - actor.Get<NavigationAgentState>().LastProgressTick <= ProgressWindowTicks) return true;
                // After one stalled window keep protecting the turn, but let normal avoidance try another lane.
                claims.Reserve(direction);
            }
            return false;
        }
    }
}
