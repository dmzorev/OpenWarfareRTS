using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation.Ground;
using static OpenWarfareRTS.Core.Geometry.MovementMath;

internal static partial class LocalNavigationBenchmark
{
    // In the regular matrix the other vehicles have mostly parked by tick 4000.
    // Send a vehicle on the free edge out of the formation and compare every tick.
    private sealed class SideTraffic
    {
        public EntityId Actor => new(17);
        private readonly List<WorldPosition> _control = [];
        private int _concurrentSteps;
        private WorldPosition _goal;

        public WorldCommand Command(NavigationGrid grid)
        {
            var point = Center(grid, 1, 20);
            _goal = point with { Elevation = grid.SurfaceElevationAt(point) };
            return new(ChainCheckpoint, 0, 2, CommandKind.Move, Actor, _goal);
        }

        public void ReplaceSlot(SimulationWorld world, HashSet<WorldPosition> slots, WorldPosition goal)
        {
            if (!world.TryReadNavigationProgress(Actor, out _, out var old, out _) ||
                !slots.Remove(old) || !slots.Add(goal)) throw new InvalidOperationException("Invalid side traffic order.");
        }

        public void Observe(EntityPose pose, int tick, GroundMovement.RecoveryMode mode, bool reserved, ChainPlan? chain)
        {
            if (mode == GroundMovement.RecoveryMode.Fine) _control.Add(pose.Current);
            else
            {
                if (pose.Current != _control[tick - ChainCheckpoint] || chain?.Contains(Actor) == true)
                    throw new InvalidOperationException($"Side traffic diverged at {tick}.");
                if (reserved && pose.Current != pose.Previous) _concurrentSteps++;
            }
        }

        public void Verify()
        {
            if (_concurrentSteps == 0 || _control[^1] != _goal)
                throw new InvalidOperationException("Independent movement during reservation was not exercised.");
            Console.WriteLine($"OPENRTS_STONE_SIDE actor={Actor.Value} concurrentSteps={_concurrentSteps} arrival={ChainCheckpoint + _control.IndexOf(_goal)}");
        }
    }

    // Both controls plan on an isolated index. The local variant yields at
    // deterministic work boundaries, never according to the wall clock.
    private sealed partial class ChainPlan(NavigationGrid grid, bool local, int? retryDeadline = null, bool allowRow = false,
        TrafficGroup? trafficGroup = null) : IDisposable
    {
        private const int Cell = WorldPosition.UnitsPerCell;
        // A second pass may be trying the same expensive dead end late in the fixture.
        private const int NodeLimit = 8192, RetryNodeLimit = 1024;
        private const int MaxProbes = 256, MaxDuration = 1600, MaxDistance = 8 * Cell;

        private sealed record Member(EntityId Id, UnitDefinition Type, WorldPosition Goal, WorldPosition Position, FacingDirection Initial)
        {
            public WorldPosition At = Position;
            public FacingDirection Facing = Initial;
            public BodyShape Body => Type.Body;
        }
        private enum ActionKind { Advance, Retreat, Return }
        private sealed record Leg(Member Actor, WorldPosition From, WorldPosition[] Path, ActionKind Kind, FacingDirection Facing, int Ticks)
        {
            public List<WorldPosition>? Samples;
            public int Start, Cursor;
        }

        private readonly Dictionary<EntityId, Member> _members = [];
        private readonly List<Leg> _legs = [];
        private readonly MotionIndex _index = new(0);
        private readonly LocalMotionSearch _search = new();
        private int _leg, _point, _edges, _duration, _elapsed;
        private bool _wide;
        private int _pointTicks;
        private readonly HashSet<EntityId> _held = [];

        private IEnumerator<int>? _work;
        private GroundMovement.ReservationScope? _scope;
        private readonly HashSet<EntityId> _requests = [];
        private long _cohort = trafficGroup?.Cohort ?? 0;
        private int _planningTicks;
        private bool _stale;
        public bool BudgetExhausted { get; private set; }
        public bool TooLate { get; private set; }
        public bool Stale => _stale;
        public bool Planning => _work is not null;
        public GroundMovement.ReservationScope? Scope => _scope;
        public GroundMovement.ReservationCancellation? Cancellation => _scope?.Cancellation;
        public bool Executing => !Planning && Cancellation is null && _leg < _legs.Count;
        public bool Contains(EntityId id) => Cancellation is null && (_scope?.Goals.ContainsKey(id) ?? !local);
        public void Dispose()
        {
            if (_work is null) return;
            _work.Dispose();
            _work = null;
            Undo(0); // A shortened benchmark must not report a tentative plan.
        }

        public void Start(SimulationWorld world, UnitDefinition[] types, EntityPose[] poses, Dictionary<EntityId, EntityId> blocked)
        {
            if (poses.Length > 64) throw new InvalidOperationException("Chain probe is limited to small fixtures.");
            _edges = blocked.Count;
            foreach (var pose in poses.OrderBy(p => p.Id.Value))
            {
                if (!world.TryReadNavigationProgress(pose.Id, out var from, out var goal, out _))
                    throw new InvalidOperationException("Missing convoy member.");
                if (_cohort == 0 && blocked.ContainsKey(pose.Id) && pose.Guide is { Cohort: > 0 } guide)
                    _cohort = guide.Cohort;
                _members.Add(pose.Id, new(pose.Id, types[pose.UnitType], goal, from, pose.Presentation.BodyFacing));
            }
            _work = Plan(blocked).GetEnumerator();
        }

        public void PlanTick(SimulationWorld world, EntityPose[] poses)
        {
            if (_work is null) return;
            _planningTicks++;
            int before = _search.ExpandedNodes;
            // Each yield follows at most one Travel or a bounded sequence of pushes.
            int budget = local ? 12 : int.MaxValue;
            // A late traffic retry gets at most three row operations (each
            // schedule operation compares at most eight intervals) per tick.
            int rowBudget = trafficGroup is null ? 1 : 3;
            while (budget-- > 0)
            {
                if (!_work.MoveNext())
                {
                    _work.Dispose();
                    _work = null;
                    if (_legs.Count == 0 && BeginRow()) return;
                    if (retryDeadline is int limit && world.Tick + _duration > limit)
                    {
                        // Never start a retreat whose return falls beyond the fixture.
                        TooLate = true;
                        Undo(0);
                    }
                    else if (_legs.Count != 0 && !TryReserve(world, poses))
                    {
                        _stale = true;
                        Undo(0);
                    }
                    return;
                }
                if (_row)
                {
                    if (--rowBudget == 0) return;
                    continue;
                }
                if (!local) continue;
                if (_search.ExpandedNodes >= (retryDeadline.HasValue ? RetryNodeLimit : NodeLimit))
                {
                    Dispose();
                    if (!BeginRow()) BudgetExhausted = true;
                    return;
                }
                if (_search.ExpandedNodes - before >= 64) return;
            }
        }

        private IEnumerable<int> Plan(Dictionary<EntityId, EntityId> blocked)
        {
            bool Near(Member m) => DistanceSquared(m.At, m.Goal) <= (long)MaxDistance * MaxDistance;
            if (!local && _members.Values.Any(m => !Near(m) || m.At != m.Goal && !blocked.ContainsKey(m.Id))) yield break;
            Rebuild();
            _search.BeginTick(grid, null);

            // Connected components include parked endpoints shared by multiple queues.
            // Ignore distant components and moving outsiders, but retain them as obstacles.
            var parent = _members.Keys.ToDictionary(id => id);
            EntityId Root(EntityId id)
            {
                while (id != parent[id]) id = parent[id];
                return id;
            }
            foreach (var (id, other) in blocked) parent[Root(id)] = Root(other);
            var chains = blocked.Keys.OrderBy(id => id.Value).GroupBy(id => local ? Root(id) : default);
            foreach (var component in chains)
            {
                _requests.Clear();
                _requests.UnionWith(component);
                if (_requests.Any(id => !Near(_members[id]) || !_requests.Contains(blocked[id]) &&
                    _members[blocked[id]].At != _members[blocked[id]].Goal)) continue;
                foreach (int unit in TryComponent(blocked)) yield return unit;
                if (_legs.Count != 0) yield break;
            }
        }

        private IEnumerable<int> TryComponent(Dictionary<EntityId, EntityId> blocked)
        {
            // Follow every wait edge to the head or a cycle. Visit the head first,
            // then drain its upstream branches, without duplicating a shared tail.
            var queue = new List<Member>();
            var seen = new HashSet<EntityId>();
            foreach (var id in _requests.OrderBy(id => id.Value))
            {
                var path = new List<EntityId>();
                var current = id;
                while (blocked.TryGetValue(current, out var next) && seen.Add(current))
                {
                    path.Add(current);
                    current = next;
                }
                for (int i = path.Count - 1; i >= 0; i--) queue.Add(_members[path[i]]);
            }

            // Accept only if every requester and every displaced helper gets home.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                _wide = attempt >= 2;
                foreach (int unit in TryQueue(queue)) yield return unit;
                if (queue.All(m => m.At == m.Goal) && _legs.All(l => l.Actor.At == l.Actor.Goal)) yield break;
                Undo(0);
                queue.Reverse();
            }
        }

        private IEnumerable<int> TryQueue(List<Member> queue)
        {
            // Re-evaluate approach lanes after each successful transaction.
            for (int pass = 0; pass <= queue.Count && _search.Attempts < MaxProbes; pass++)
            {
                int before = _legs.Count;
                foreach (var member in queue)
                {
                    if (member.At == member.Goal || _search.Attempts >= MaxProbes) continue;
                    if (!CanStop(member, member.Goal)) continue;
                    foreach (int unit in TryOpen(member, member.Goal)) yield return unit;
                }
                if (_legs.Count == before) break;
            }
        }

        private void Rebuild()
        {
            _index.Clear(_members.Count);
            foreach (var m in _members.Values) _index.Add(m.Id, m.At, m.Body);
        }

        private WorldPosition Ground(WorldPosition p) => p with { Elevation = grid.SurfaceElevationAt(p) };
        private bool CanStop(Member m, WorldPosition p) => TerrainGeometry.CanStop(grid, p, m.Body, m.Type.Locomotor);
        private bool Clear(Member m, WorldPosition p) =>
            TerrainGeometry.Clear(grid, m.At, p, m.Body, m.Type.Locomotor) && _index.ClearSegment(_index.Resolve(m.Id), m.At, p);

        private bool Append(Member m, WorldPosition[] path, ActionKind kind)
        {
            // Other orders still occupy space in the preview, but cannot be enlisted.
            if (trafficGroup is not null && !trafficGroup.Members.Contains(m.Id)) return false;
            var facing = m.Facing;
            var from = m.At;
            List<WorldPosition>? samples = _row ? [from] : null;
            int duration = 0;
            foreach (var target in path)
            {
                if (!GroundMovement.PreviewReservedStep(grid, _index, m.Id, m.Type.Locomotor, from, target,
                    target == m.Goal, ref facing, out int ticks, samples)) return false;
                duration += ticks;
                from = target;
            }
            if (duration + _duration > MaxDuration) return false;
            _duration += duration;
            _legs.Add(new(m, m.At, path, kind, m.Facing, duration) { Samples = samples });
            m.Facing = facing;
            m.At = path[^1];
            Rebuild();
            return true;
        }

        private void Undo(int start)
        {
            if (_legs.Count == start) return;
            for (int i = _legs.Count - 1; i >= start; i--)
            {
                _duration -= _legs[i].Ticks;
                _legs[i].Actor.At = _legs[i].From;
                _legs[i].Actor.Facing = _legs[i].Facing;
            }
            _legs.RemoveRange(start, _legs.Count - start);
            if (start == 0) _duration = 0; // A rejected parallel schedule may already overlap legs.
            Rebuild();
        }

        private bool Travel(Member m, WorldPosition end, ActionKind kind)
        {
            if (m.At == end) return true;
            if (Clear(m, end)) return Append(m, [end], kind);
            if (_search.Attempts >= MaxProbes) return false;
            Span<WorldPosition> path = stackalloc WorldPosition[LocalMotionSearch.PathCapacity];
            int length = _search.Find(grid, _index, m.Id, m.At, end, path, locomotor: m.Type.Locomotor);
            if (length == 0) return false;
            for (int i = 0; i < length; i++)
            {
                path[i] = Ground(path[i]);
                if (!CanStop(m, path[i])) return false;
            }
            return Append(m, path[..length].ToArray(), kind);
        }

        private static readonly (int X, int Y)[] Directions =
            [(0, -1), (-1, 0), (1, 0), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1)];
        private static readonly int[] Shifts = [Cell, 2 * Cell, Cell / 2, 3 * Cell];

        private IEnumerable<int> TryOpen(Member m, WorldPosition goal)
        {
            bool direct = Travel(m, goal, ActionKind.Advance);
            yield return 1;
            if (direct) yield break;
            for (int j = 0; j < (_wide ? Shifts.Length : 1); j++)
            foreach (var (dx, dy) in Directions)
            {
                if (_search.Attempts >= MaxProbes) yield break;
                int shift = Shifts[j];
                int start = _legs.Count;
                _held.Clear();
                _held.Add(m.Id);
                while (!_index.ClearMove(m.Id, goal, out var obstacle))
                {
                    var yielding = _members[obstacle];
                    // On the wider pass, move each obstruction towards its own side of the lane.
                    long x = goal.X - m.At.X, y = goal.Y - m.At.Y;
                    long side = x * (yielding.At.Y - m.At.Y) - y * (yielding.At.X - m.At.X);
                    int sign = _wide && side * (x * dy - y * dx) < 0 ? -1 : 1;
                    if (!Push(yielding, dx * sign, dy * sign, shift, m, goal)) break;
                }
                yield return 1;
                int end = _legs.Count;
                if (end == start) continue;
                bool ok = Travel(m, goal, ActionKind.Advance);
                yield return 1;
                for (int i = end - 1; i >= start && ok; i--)
                {
                    var leg = _legs[i];
                    ok = Travel(leg.Actor, leg.Actor.Goal, ActionKind.Return);
                    yield return 1;
                    if (!ok && leg.From != leg.Actor.Goal)
                    {
                        ok = Travel(leg.Actor, leg.From, ActionKind.Return);
                        yield return 1;
                    }
                }
                if (ok) yield break;
                Undo(start);
            }
        }

        // Move the outermost obstructing body first. Every accepted displacement
        // leaves room for the original requester's corridor.
        private bool Push(Member m, int dx, int dy, int shift, Member requester, WorldPosition goal)
        {
            if (local && m.Position != m.Goal && !_requests.Contains(m.Id)) return false;
            if (_held.Count > (_wide ? 16 : 8) || !_held.Add(m.Id)) return false;
            for (int d = shift; d <= 5 * Cell; d += Cell / 2)
            {
                var p = m.At with { X = m.At.X + d * dx, Y = m.At.Y + d * dy };
                if ((uint)p.X >= grid.Width * grid.CellSize || (uint)p.Y >= grid.Height * grid.CellSize) return false;
                if (BodyGeometry.Overlap(requester.At, goal, requester.Body, p, p, m.Body)) continue;
                p = Ground(p);
                if (p == m.Goal || !CanStop(m, p)) continue;
                while (!_index.ClearMove(m.Id, p, out var next))
                    if (!Push(_members[next], dx, dy, _wide ? d : shift, requester, goal)) return false;
                return Clear(m, p) && Append(m, [p], ActionKind.Retreat);
            }
            return false;
        }

        private bool TryReserve(SimulationWorld world, EntityPose[] poses)
        {
            var ids = local ? _legs.Select(l => l.Actor.Id).ToHashSet() : _members.Keys.ToHashSet();
            // The live world continued while the plan was built. Never execute
            // a preview whose origins, headings or assignments are obsolete.
            foreach (var pose in poses)
            {
                if (!_members.TryGetValue(pose.Id, out var m)) return false;
                if (!ids.Contains(m.Id)) continue;
                if (pose.Current != m.Position || pose.Presentation.BodyFacing != m.Initial ||
                    !world.TryReadNavigationProgress(m.Id, out _, out var goal, out _) || goal != m.Goal) return false;
            }
            var corridors = new List<GroundMovement.ReservedSegment>();
            foreach (var leg in _legs)
            {
                var from = leg.From;
                foreach (var to in leg.Path)
                {
                    corridors.Add(new(from, to, leg.Actor.Body));
                    from = to;
                }
            }
            var goals = ids.OrderBy(id => id.Value).ToDictionary(id => id, id => _members[id].Goal);
            var scope = new GroundMovement.ReservationScope(goals, corridors.ToArray(), _cohort);
            foreach (var pose in poses)
            {
                var m = _members[pose.Id];
                if (!ids.Contains(m.Id) && pose.Current != m.Position && scope.Blocks(pose.Current, m.Body))
                    return false;
            }
            _scope = scope;
            return true;
        }

        public void Issue(SimulationWorld world)
        {
            if (!Executing) return;
            if (_row)
            {
                IssueRow(world);
                return;
            }
            var leg = _legs[_leg];
            world.NavigationMovementDiagnostics.Reservation = new(leg.Actor.Id, leg.Actor.Goal, leg.Path[_point], _scope!);
        }

        public void CheckStep(SimulationWorld world)
        {
            if (!Executing) return;
            if (_row)
            {
                CheckRow(world);
                return;
            }
            var leg = _legs[_leg];
            if (!world.TryReadNavigationProgress(leg.Actor.Id, out var pos, out var goal, out _) || goal != leg.Actor.Goal)
                throw new InvalidOperationException("Reserved goal changed.");
            _elapsed++;
            if (++_pointTicks > 128 || _elapsed > _duration)
                throw new InvalidOperationException($"Reserved step timed out for {leg.Actor.Id}.");
            if (pos != leg.Path[_point]) return;
            _pointTicks = 0;
            if (++_point < leg.Path.Length) return;
            _point = 0;
            if (++_leg != _legs.Count) return;
            CheckFinish(world);
        }

        private void CheckFinish(SimulationWorld world)
        {
            if (_elapsed != _duration) throw new InvalidOperationException("Reservation timing diverged from the drive preview.");
            foreach (var actor in _members.Values)
                if (Contains(actor.Id) && (!world.TryReadNavigationProgress(actor.Id, out var pos, out var goal, out bool moving) ||
                    moving || pos != actor.Goal || goal != actor.Goal))
                    throw new InvalidOperationException($"Vehicle {actor.Id} failed to reclaim its assigned slot.");
        }

        public object Result()
        {
            var finished = _row ? _legs.Where(l => l.Start + l.Ticks <= _elapsed) : _legs.Take(_leg);
            var result = new
            {
                Edges = _edges, Ticks = _duration, Attempts = _search.Attempts, Searches = _search.Searches, Planned = _legs.Count, Completed = _leg,
                Retreats = finished.Count(l => l.Kind == ActionKind.Retreat),
                Returns = finished.Count(l => l.Kind == ActionKind.Return),
                Sequence = _legs.Select(l => new { Actor = l.Actor.Id.Value, Kind = l.Kind.ToString(), l.From, End = l.Path[^1], l.Ticks })
            };
            if (!local) return result;
            if (_row) return new
            {
                result.Edges, result.Ticks, result.Attempts, result.Searches, result.Planned, result.Completed,
                SerialTicks = _legs.Sum(l => l.Ticks), result.Retreats, result.Returns, PlanningTicks = _planningTicks, Stale = _stale,
                Nodes = _search.ExpandedNodes, Participants = _scope?.Goals.Keys.Select(id => id.Value).Order().ToArray() ?? [],
                Sequence = _legs.Select(l => new { Actor = l.Actor.Id.Value, Kind = l.Kind.ToString(), l.From, End = l.Path[^1], l.Ticks, l.Start, l.Path })
            };
            return new
            {
                result.Edges, result.Ticks, result.Attempts, result.Searches, result.Planned, result.Completed,
                result.Retreats, result.Returns, result.Sequence, PlanningTicks = _planningTicks, Stale = _stale,
                Nodes = _search.ExpandedNodes, Participants = _scope?.Goals.Keys.Select(id => id.Value).Order().ToArray() ?? []
            };
        }
    }
}
