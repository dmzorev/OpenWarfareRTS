using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation.Ground;
using static OpenWarfareRTS.Core.Geometry.MovementMath;

internal static partial class LocalNavigationBenchmark
{
    private sealed partial class ChainPlan
    {
        private bool _row;

        private bool BeginRow()
        {
            if (!allowRow || _row || _requests.Count is < 2 or > 8) return false;
            // On a fresh traffic retry, keep unrelated moving bodies in the
            // index and revalidate the resulting corridors before starting.
            if (grid.CellSize != Cell || _members.Values.Any(m => m.At != m.Goal &&
                (_requests.Contains(m.Id) ? DistanceSquared(m.At, m.Goal) > (long)MaxDistance * MaxDistance :
                    trafficGroup is null))) return false;
            _row = true;
            _work = PlanRow().GetEnumerator();
            return true;
        }

        // A queue can share an aisle when several of its goals lie on the
        // same grid line. Work in (across, along) coordinates in either orientation.
        private readonly record struct Lane(bool Vertical, int Axis, int Mouth, int Direction)
        {
            public int Across(WorldPosition p) => Vertical ? p.X : p.Y;
            public int Along(WorldPosition p) => Vertical ? p.Y : p.X;
            public int Depth(WorldPosition p) => (Along(p) - Mouth) * Direction;
            public WorldPosition Point(int across, int depth)
            {
                int along = Mouth + depth * Direction;
                return Vertical ? new(across, along) : new(along, across);
            }
        }

        private IEnumerable<int> PlanRow()
        {
            var queue = _requests.OrderBy(id => id.Value).Select(id => _members[id]).ToArray();
            foreach (bool vertical in new[] { true, false })
            {
                var axes = new Lane(vertical, 0, 0, 1);
                var line = queue.GroupBy(m => axes.Across(m.Goal)).OrderByDescending(g => g.Count()).First();
                if (line.Count() < 2) continue;
                int axis = line.Key;
                var front = queue.MinBy(m => Math.Abs(axes.Across(m.At) - axis))!;
                int mouth = axes.Along(front.At) / Cell * Cell + Cell / 2;
                int direction = Math.Sign(axes.Along(line.First().Goal) - mouth);
                if (direction == 0) continue;
                var lane = new Lane(vertical, axis, mouth, direction);
                if (queue.Any(m => lane.Depth(m.Goal) < 0 || lane.Depth(m.Goal) > MaxDistance ||
                    Math.Abs(lane.Across(m.Goal) - axis) > MaxDistance || lane.Depth(m.Goal) % Cell != 0 || (lane.Across(m.Goal) - axis) % Cell != 0)) continue;
                yield return 1;
                foreach (var unit in FillLane(lane, queue)) yield return unit;
                if (queue.All(m => m.At == m.Goal) && _legs.All(l => l.Actor.At == l.Actor.Goal))
                {
                    foreach (var unit in Schedule()) yield return unit;
                    yield break;
                }
                Undo(0);
            }
        }

        private bool OnMap(WorldPosition p) =>
            (uint)p.X < grid.Width * grid.CellSize && (uint)p.Y < grid.Height * grid.CellSize;

        // Find an unbroken run of parked helpers and the empty space behind
        // them. Refuse to slide any other queue or an off-centre vehicle.
        private List<Member>? ParkedLine(Lane lane, int across, int depth, int stride)
        {
            var run = new List<Member>();
            for (int i = 0; i <= 8; i++, depth += stride)
            {
                var p = lane.Point(across, depth);
                if (!OnMap(p)) return null;
                if (_index.ClearPlacement(p, out var id)) return run;
                var m = _members[id];
                if (m.At != m.Goal || m.At.X != p.X || m.At.Y != p.Y ||
                    trafficGroup is not null && !trafficGroup.Members.Contains(id)) return null;
                run.Add(m);
            }
            return null;
        }

        private bool MoveAlong(Lane lane, Member m, int distance)
        {
            var point = lane.Point(lane.Across(m.At), lane.Depth(m.At) + distance);
            if (!OnMap(point)) return false;
            point = Ground(point);
            return CanStop(m, point) && Clear(m, point) && Append(m, [point], ActionKind.Retreat);
        }

        private IEnumerable<int> FillLane(Lane lane, Member[] queue)
        {
            int depth = queue.Max(m => lane.Depth(m.Goal));
            while (depth >= 0 && _index.ClearPlacement(lane.Point(lane.Axis, depth), out _)) depth -= Cell;
            if (depth >= 0)
            {
                var column = ParkedLine(lane, lane.Axis, depth, -Cell);
                if (column is null) yield break;
                for (int i = column.Count - 1; i >= 0; i--)
                {
                    if (!MoveAlong(lane, column[i], -depth - Cell)) yield break;
                    yield return 1;
                }
            }
            int helpers = _legs.Count;
            var waiting = queue.ToList();
            // Park the side branches before filling the aisle itself from
            // the deep end back to the entrance. Leave its mouth open until last.
            var order = queue.OrderBy(m => lane.Depth(m.Goal) == 0)
                .ThenBy(m => lane.Across(m.Goal) == lane.Axis).ThenByDescending(m => lane.Depth(m.Goal));
            foreach (var m in order)
            {
                waiting.Remove(m);
                int start = _legs.Count;
                int x = lane.Across(m.Goal);
                int d = lane.Depth(m.Goal);
                int side = Math.Sign(x - lane.Axis);
                // Open a temporary cross aisle by shifting the shorter line
                // of neighbours one slot towards its first vacancy.
                for (int a = lane.Axis + side * Cell; d > 0 && a != x; a += side * Cell)
                {
                    var back = ParkedLine(lane, a, d, -Cell);
                    var ahead = ParkedLine(lane, a, d, Cell);
                    bool forward = back is null || ahead is not null && ahead.Count < back.Count;
                    var row = forward ? ahead : back;
                    if (row is null) yield break;
                    for (int i = row.Count - 1; i >= 0; i--)
                    {
                        if (!MoveAlong(lane, row[i], forward ? Cell : -Cell)) yield break;
                        yield return 1;
                    }
                }
                int end = _legs.Count;
                yield return 1;
                if (!Approach(lane, m, waiting)) yield break;
                yield return 1;
                for (int i = end - 1; i >= start; i--)
                {
                    var helper = _legs[i].Actor;
                    if (!Append(helper, [helper.Goal], ActionKind.Return)) yield break;
                    yield return 1;
                }
            }
            for (int i = helpers - 1; i >= 0; i--)
            {
                var helper = _legs[i].Actor;
                if (!Append(helper, [helper.Goal], ActionKind.Return)) yield break;
                yield return 1;
            }
        }

        private bool Approach(Lane lane, Member m, List<Member> waiting)
        {
            var kind = m.At == m.Position ? ActionKind.Advance : ActionKind.Return;
            if (lane.Depth(m.Goal) == 0)
                return Clear(m, m.Goal) && Append(m, [m.Goal], kind);

            var entry = Ground(lane.Point(lane.Axis, 0));
            var bend = Ground(lane.Point(lane.Axis, lane.Depth(m.Goal)));
            int side = Math.Sign(lane.Across(m.At) - lane.Axis);
            var corner = lane.Point(lane.Axis + side * 2 * Cell, -Cell);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var path = new List<WorldPosition>();
                if (attempt != 0)
                {
                    if (!OnMap(corner)) break;
                    path.Add(Ground(corner));
                }
                path.Add(entry);
                path.Add(bend);
                if (bend != m.Goal) path.Add(m.Goal);
                int start = _legs.Count;
                if (path.All(p => CanStop(m, p)) && ClearApproach(lane, m, path, side, waiting) &&
                    Append(m, path.ToArray(), kind)) return true;
                Undo(start);
            }
            return false;
        }

        private bool ClearApproach(Lane lane, Member m, List<WorldPosition> path, int side, List<Member> waiting)
        {
            bool Blocks(Member other, WorldPosition at)
            {
                var from = m.At;
                foreach (var to in path)
                {
                    if (BodyGeometry.Overlap(from, to, m.Body, at, at, other.Body)) return true;
                    from = to;
                }
                return false;
            }

            // After a crossing the queue can be tight against the entrance.
            // Make room for the inner waiter by moving the outside one first.
            var order = trafficGroup is null
                ? waiting.OrderBy(n => Math.Abs(lane.Across(n.At) - lane.Axis))
                : waiting.OrderByDescending(n => Math.Abs(lane.Across(n.At) - lane.Axis));
            foreach (var other in order.ThenBy(n => n.Id.Value))
            {
                if (!Blocks(other, other.At)) continue;
                if (other.At != other.Position) return false;
                int reach = trafficGroup is null ? 1 : 3;
                for (int d = 1; d <= reach && other.At == other.Position; d++)
                foreach (int dx in new[] { 0, -side, side })
                {
                    var p = lane.Point(lane.Across(other.At) + dx * Cell, lane.Depth(other.At) - d * Cell);
                    if (!OnMap(p) || Blocks(other, p)) continue;
                    p = Ground(p);
                    if (CanStop(other, p) && Clear(other, p) && Append(other, [p], ActionKind.Retreat)) break;
                }
                if (other.At == other.Position) return false;
            }
            return true;
        }

        // Keep start times in the serial preview order. For intersecting paths
        // also check both movement orders (the second actor sees the first end).
        private IEnumerable<int> Schedule()
        {
            int start = 0, end = 0, probes = 0;
            for (int i = 0; i < _legs.Count; i++)
            {
                var leg = _legs[i];
                // A later start can introduce a new crossing with an earlier
                // leg. Recheck all overlapping intervals after each delay.
                for (int j = 0; j < i;)
                {
                    var prior = _legs[j++];
                    int finish = prior.Start + prior.Ticks;
                    if (finish <= start) continue;
                    if (++probes == 8)
                    {
                        probes = 0;
                        yield return 1;
                    }
                    if (prior.Actor == leg.Actor) start = finish;
                    else if (Conflict(prior, leg, start)) start = Math.Min(start + 2, finish);
                    else continue;
                    j = 0;
                }
                leg.Start = start;
                end = Math.Max(end, start + leg.Ticks);
                yield return 1;
            }
            _duration = end;
        }

        private static bool Conflict(Leg a, Leg b, int start)
        {
            var first = a.Samples!;
            var second = b.Samples!;
            for (int i = start - a.Start, j = 0; i < a.Ticks; i++, j++)
            {
                var x = first[i];
                var y = first[i + 1];
                var u = second[Math.Min(j, b.Ticks)];
                var v = second[Math.Min(j + 1, b.Ticks)];
                var p = a.Actor.Body;
                var q = b.Actor.Body;
                if (BodyGeometry.Overlap(x, y, p, u, v, q) || BodyGeometry.Overlap(x, y, p, u, u, q) ||
                    BodyGeometry.Overlap(x, x, p, u, v, q)) return true;
            }
            return false;
        }

        private void IssueRow(SimulationWorld world)
        {
            GroundMovement.ReservedStep? step = null;
            foreach (var leg in _legs)
                if (_elapsed >= leg.Start && _elapsed < leg.Start + leg.Ticks)
                    step = new(leg.Actor.Id, leg.Actor.Goal, leg.Path[leg.Cursor], _scope!, step);
            world.NavigationMovementDiagnostics.Reservation = step ?? throw new InvalidOperationException("Empty row schedule.");
        }

        private void CheckRow(SimulationWorld world)
        {
            _elapsed++;
            foreach (var leg in _legs)
            {
                int t = _elapsed - leg.Start;
                if (t <= 0 || t > leg.Ticks) continue;
                if (!world.TryReadNavigationProgress(leg.Actor.Id, out var position, out var goal, out _) ||
                    position != leg.Samples![t] || goal != leg.Actor.Goal)
                    throw new InvalidOperationException($"Row movement diverged at {world.Tick} for {leg.Actor.Id}.");
                if (position == leg.Path[leg.Cursor]) leg.Cursor++;
                if (t == leg.Ticks) _leg++;
            }
            if (_leg == _legs.Count) CheckFinish(world);
        }
    }
}
