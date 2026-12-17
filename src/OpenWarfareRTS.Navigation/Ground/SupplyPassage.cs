namespace OpenWarfareRTS.Core.Navigation;

// A straight section shared by both legs. Work in along/across coordinates on either axis.
internal readonly record struct SupplyPassage(bool Vertical, int Start, int End, int Low, int High)
{
    internal int Along(WorldPosition p) => Vertical ? p.Y : p.X;
    internal int Across(WorldPosition p) => Vertical ? p.X : p.Y;
    internal WorldPosition Point(int x, int y) => Vertical ? new(y, x) : new(x, y);
    internal int Lane(int direction, int size) =>
        (direction > 0) != Vertical ? High - size / 2 : Low + size / 2;

    internal int Direction(WorldPosition target) => Along(target) > End ? 1 : Along(target) < Start ? -1 : 0;
    internal int Exit(int direction) => direction > 0 ? End : Start;
    internal bool Contains(WorldPosition p, int margin = 0) =>
        Along(p) >= Start - margin && Along(p) < End + margin &&
        Across(p) >= Low - margin && Across(p) < High + margin;

    internal WorldBox Outlet(int direction, int size)
    {
        int x = Exit(direction), y = Lane(direction, size);
        var min = Point(Math.Min(x, x + direction * size), y - size / 2);
        var max = Point(Math.Max(x, x + direction * size), y + size / 2);
        return new(min.X, min.Y, max.X, max.Y);
    }

    internal static SupplyPassage? Find(NavigationGrid grid, WorldPosition[] forward, WorldPosition[] back)
    {
        const int maxWidth = 4;
        int size = grid.CellSize;
        for (int i = 1; i < forward.Length; i++)
        {
            var a = forward[i - 1];
            var b = forward[i];
            bool vertical = a.X == b.X;
            if (!vertical && a.Y != b.Y) continue;
            int x = (vertical ? b.Y : b.X) / size, y = (vertical ? b.X : b.Y) / size;
            int low = y, high = y + 1;
            while (y - low < maxWidth && Free(x, low - 1, vertical)) low--;
            while (high - low <= maxWidth && Free(x, high, vertical)) high++;
            if (high - low is < 2 or > maxWidth) continue;
            bool SameSection(int column)
            {
                if (Free(column, low - 1, vertical) || Free(column, high, vertical)) return false;
                for (int row = low; row < high; row++)
                    if (!Free(column, row, vertical)) return false;
                return true;
            }
            int left = x, right = x + 1;
            while (left > x - 64 && SameSection(left - 1)) left--;
            while (right < left + 64 && SameSection(right)) right++;
            if (right - left is < 4 or >= 64) continue;
            var gate = new SupplyPassage(vertical, left * size, right * size, low * size, high * size);
            if (gate.Crosses(forward) && gate.Crosses(back)) return gate;
        }
        return null;

        bool Free(int x, int y, bool vertical)
        {
            if (vertical) (x, y) = (y, x);
            return (uint)x < grid.Width && (uint)y < grid.Height && !grid.IsBlocked(y * grid.Width + x);
        }
    }

    private bool Crosses(WorldPosition[] path)
    {
        // Both dense cell paths must run through this strip, even if a different passage is nearby.
        int side = 0;
        foreach (var p in path)
        {
            if (Across(p) < Low || Across(p) >= High) { side = 0; continue; }
            int here = Along(p) < Start ? -1 : Along(p) >= End ? 1 : 0;
            if (here == 0) continue;
            if (here == -side) return true;
            side = here;
        }
        return false;
    }
}
