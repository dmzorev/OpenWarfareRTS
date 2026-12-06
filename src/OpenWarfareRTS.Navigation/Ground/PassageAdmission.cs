namespace OpenWarfareRTS.Core.Navigation;

// shortcut: one marked straight ground passage; generalize after testing irregular mouths and alternative routes.
internal sealed class PassageAdmission(WorldBox bounds, int cellSize)
{
    private const int BatchSize = 32;
    private readonly int _westHold = bounds.MinX - HoldDistance(bounds, cellSize), _eastHold = bounds.MaxX + HoldDistance(bounds, cellSize);
    private readonly int _westExit = bounds.MinX - cellSize / 2, _eastExit = bounds.MaxX + cellSize / 2;
    private int _direction, _admitted;
    private bool _eastWaiting, _westWaiting, _occupied, _eastBlocked, _westBlocked;
    internal int ActiveDirection => _direction;
    internal int Waits { get; private set; }
    internal int ExitWaits { get; private set; }

    internal void BeginTick()
    {
        _eastWaiting = _westWaiting = _occupied = _eastBlocked = _westBlocked = false;
        Waits = ExitWaits = 0;
    }

    internal void Observe(WorldPosition position, WorldPosition target, BodyShape body, bool moving, bool progressing)
    {
        int left = position.X - body.HalfWidth, right = position.X + body.HalfWidth;
        int direction = moving ? Direction(target) : 0;
        if (direction > 0)
        {
            if (right <= _westHold && right >= _westHold - 4 * cellSize) _eastWaiting = true;
            if (right > _westHold && left < bounds.MaxX) _occupied = true;
        }
        else if (direction < 0)
        {
            if (left >= _eastHold && left <= _eastHold + 4 * cellSize) _westWaiting = true;
            if (left < _eastHold && right > bounds.MinX) _occupied = true;
        }

        if (position.Y + body.HalfHeight <= bounds.MinY || position.Y - body.HalfHeight >= bounds.MaxY) return;
        // Check the receiving half so that a queue forming at the entrance can keep advancing.
        int middle = bounds.MinX + (bounds.MaxX - bounds.MinX) / 2;
        if (right > middle && left < _eastExit && (direction == 0 || !progressing)) _eastBlocked = true;
        if (right > _westExit && left < middle && (direction == 0 || !progressing)) _westBlocked = true;
    }

    internal void SelectDirection()
    {
        if (_occupied) return;
        bool east = _eastWaiting && !_eastBlocked, west = _westWaiting && !_westBlocked;
        int next = _direction;
        if (_direction == 1 && (!east || west && _admitted == BatchSize)) next = west ? -1 : east ? 1 : 0;
        else if (_direction == -1 && (!west || east && _admitted == BatchSize)) next = east ? 1 : west ? -1 : 0;
        else if (_direction == 0) next = east ? 1 : west ? -1 : 0;
        if (next != _direction) _admitted = 0;
        _direction = next;
    }

    internal int Entry(WorldPosition from, WorldPosition next, WorldPosition target, BodyShape body)
    {
        int direction = Direction(target);
        if (direction > 0 && from.X + body.HalfWidth <= _westHold && next.X + body.HalfWidth > _westHold) return 1;
        if (direction < 0 && from.X - body.HalfWidth >= _eastHold && next.X - body.HalfWidth < _eastHold) return -1;
        return 0;
    }

    internal bool Hold(int entry)
    {
        if (entry == 0) return false;
        bool blocked = entry > 0 ? _eastBlocked : _westBlocked;
        bool oppositeReady = entry > 0 ? _westWaiting && !_westBlocked : _eastWaiting && !_eastBlocked;
        if (!blocked && entry == _direction && (_admitted < BatchSize || !oppositeReady)) return false;
        Waits++;
        if (blocked) ExitWaits++;
        return true;
    }

    internal void Entered()
    {
        if (_admitted < BatchSize) _admitted++;
    }

    internal bool BeyondSameExit(WorldPosition position, WorldPosition target, WorldPosition other, WorldPosition otherTarget)
    {
        if (bounds.MaxY - bounds.MinY > cellSize) return false;
        int direction = Direction(target);
        if (direction != Direction(otherTarget)) return false;
        return direction > 0 && position.X >= _eastExit && other.X >= _eastExit ||
            direction < 0 && position.X <= _westExit && other.X <= _westExit;
    }

    private static int HoldDistance(WorldBox bounds, int cellSize) =>
        bounds.MaxY - bounds.MinY <= cellSize ? cellSize : 3 * (bounds.MaxY - bounds.MinY);

    private int Direction(WorldPosition target) => target.X >= _eastExit ? 1 : target.X <= _westExit ? -1 : 0;

    internal void WriteState(BinaryWriter writer)
    {
        writer.Write(-46);
        writer.Write(bounds.MinX); writer.Write(bounds.MinY); writer.Write(bounds.MaxX); writer.Write(bounds.MaxY);
        writer.Write(cellSize); writer.Write(BatchSize); writer.Write(_direction); writer.Write(_admitted);
    }

    internal void Snapshot(RuntimeArchive archive)
    {
        _direction = archive.Value(_direction);
        _admitted = archive.Value(_admitted);
        if (_direction is < -1 or > 1 || _admitted is < 0 or > BatchSize || _direction == 0 && _admitted != 0)
            throw new InvalidDataException("Invalid passage admission state.");
    }
}
