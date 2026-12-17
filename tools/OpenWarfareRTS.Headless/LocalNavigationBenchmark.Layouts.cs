using OpenWarfareRTS.Core;
using TurnClearingMode = OpenWarfareRTS.Core.Navigation.GroundMovement.TurnClearingMode;

internal static partial class LocalNavigationBenchmark
{
    private static readonly Dictionary<string, TurnClearingMode> LayoutModes = new()
    {
        ["supply-layouts"] = TurnClearingMode.Both,
        ["supply-layouts-control"] = TurnClearingMode.ReservationsOnly,
        ["supply-layouts-depot"] = TurnClearingMode.DepotOnly,
        ["supply-layouts-entrance"] = TurnClearingMode.EntranceOnly
    };

    private sealed record Road(string Name, int End = 37, int Low = 30, int High = 34,
        bool Rotate = false, bool MainOpen = false);

    private sealed record SupplyLayout(Road Road, GridCell Depot, int Trucks, int Shift, string Mode)
    {
        public string Name => $"supply-{Road.Name}-d{Depot.X}-{Depot.Y}-n{Trucks}-s{Shift}";

        public static IEnumerable<SupplyLayout> Cases(string mode)
        {
            Road[] roads = [new("lower"), new("short", End: 30), new("narrow", High: 32),
                new("upper", Low: 6, High: 10), new("rotated", Rotate: true), new("split", MainOpen: true)];
            GridCell[] depots = [new(15, 20), new(19, 20), new(13, 25)];
            foreach (var road in roads)
            foreach (var depot in depots)
            foreach (int trucks in new[] { 8, 16, 24, 32 })
            foreach (int shift in new[] { 0, 16 })
                yield return new(road, depot, trucks, shift, mode);
        }
    }

    // Keep the 2400-tick observation window identical even when the economy runs longer.
    // Leaving the yard cancels an earlier arrival. Unfinished members use the full window.
    private sealed class YardProgress(Leg leg, Dictionary<EntityId, int> indices, int cellSize)
    {
        private readonly int[] _members = leg.Members.Select(id => indices[id]).ToArray();
        private readonly int[] _since = new int[leg.Members.Length];
        private readonly long _radiusSquared = 9L * cellSize * cellSize;
        private int _elapsed;

        public void Read(EntityPose[] poses, int tick)
        {
            if (tick < leg.Tick || tick > leg.Until || tick > StandardSupplyTicks) return;
            _elapsed = tick - leg.Tick + 1;
            for (int i = 0; i < _members.Length; i++)
            {
                var p = poses[_members[i]].Current;
                long dx = p.X - leg.Goal.X, dy = p.Y - leg.Goal.Y;
                if (dx * dx + dy * dy > _radiusSquared) _since[i] = 0;
                else if (_since[i] == 0) _since[i] = _elapsed;
            }
        }

        public object Result() => new
        {
            leg.Name, Window = _elapsed, Members = _members.Length,
            Arrived = _since.Count(t => t != 0),
            Last = _since.Contains(0) ? (int?)null : _since.Max(),
            CappedTicks = _since.Sum(t => t == 0 ? _elapsed : t)
        };
    }
}
