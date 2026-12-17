using OpenWarfareRTS.Core;

internal static partial class LocalNavigationBenchmark
{
    // One fixed convoy and one destination. Measure the final uninterrupted
    // stay in the disk, so a drive-through cannot count as arrival.
    private sealed class ArrivalZone(WorldPosition goal, int cellSize, int members)
    {
        private int _radiusCells = 2;
        private readonly int[] _since = new int[members];
        private long _farthest, _slotRadius;

        public void Read(ReadOnlySpan<EntityPose> poses, int tick)
        {
            // Freeze the smallest whole-cell disk that fits all assigned slots.
            if (tick == 1)
            {
                foreach (var pose in poses) _slotRadius = Math.Max(_slotRadius, Squared(pose.Order.Destination));
                while ((long)_radiusCells * cellSize * _radiusCells * cellSize < _slotRadius) _radiusCells++;
            }
            long radius = (long)_radiusCells * cellSize;
            _farthest = 0;
            for (int i = 0; i < poses.Length; i++)
            {
                long distance = Squared(poses[i].Current);
                _farthest = Math.Max(_farthest, distance);
                if (distance > radius * radius) _since[i] = 0;
                else if (_since[i] == 0) _since[i] = tick;
            }
        }

        private long Squared(WorldPosition p)
        {
            long x = (long)p.X - goal.X, y = (long)p.Y - goal.Y;
            return x * x + y * y;
        }

        public object Result() => new
        {
            RadiusCells = _radiusCells, Inside = _since.Count(t => t != 0),
            AllSince = _since.Contains(0) ? (int?)null : _since.Max(),
            Farthest = Math.Sqrt(_farthest) / cellSize, SlotRadius = Math.Sqrt(_slotRadius) / cellSize
        };
    }
}
