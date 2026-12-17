namespace OpenWarfareRTS.Core.Navigation;

// shortcut: a straight rectangular passage with two mouths.
internal sealed class PassageAdmission(WorldBox bounds, int cellSize, int batchSize = PassageAdmission.DefaultBatchSize,
    bool clearApproaches = false, bool alongY = false)
{
    internal const int DefaultBatchSize = 32;
    private readonly int _batchSize = batchSize > 0 ? batchSize : throw new ArgumentOutOfRangeException(nameof(batchSize));
    private readonly int _westHold = bounds.MinX - HoldDistance(bounds, cellSize, clearApproaches), _eastHold = bounds.MaxX + HoldDistance(bounds, cellSize, clearApproaches);
    private readonly int _westExit = bounds.MinX - cellSize / 2, _eastExit = bounds.MaxX + cellSize / 2;
    private int WestApproach => _westHold - 4 * cellSize;
    private int EastApproach => _eastHold + 4 * cellSize;
    private int _direction, _admitted;
    private int _occupantDirections;
    private bool _eastWaiting, _westWaiting, _occupied, _draining, _eastBlocked, _westBlocked;
    internal int ActiveDirection => _direction;
    internal bool IsOpen { get; set; } = true;
    internal bool HasAdmission => _direction != 0;
    internal WorldBox Bounds => alongY ? new(bounds.MinY, bounds.MinX, bounds.MaxY, bounds.MaxX) : bounds;
    internal WorldBox ApproachBounds
    {
        get
        {
            int margin = HoldDistance(bounds, cellSize, clearApproaches) + 4 * cellSize;
            return new(Bounds.MinX - margin, Bounds.MinY - margin, Bounds.MaxX + margin, Bounds.MaxY + margin);
        }
    }
    internal bool IsOneCellWide => bounds.MaxY - bounds.MinY <= cellSize;
    internal bool IsWideBridge => clearApproaches && bounds.MaxY - bounds.MinY == 4 * cellSize;
    internal bool ClearsApproaches => clearApproaches && IsOneCellWide || IsWideBridge;
    internal int Waits { get; private set; }
    internal int ExitWaits { get; private set; }
    internal Action<EntityId, bool>? ObserveEntry { get; set; }

    internal void BeginTick()
    {
        _eastWaiting = _westWaiting = _occupied = _draining = _eastBlocked = _westBlocked = false;
        _occupantDirections = 0;
        Waits = ExitWaits = 0;
    }

    internal void Observe(WorldPosition position, WorldPosition target, BodyShape body, bool moving, bool progressing,
        bool approaching = true)
    {
        position = Orient(position);
        target = Orient(target);
        body = Orient(body);
        int left = position.X - body.HalfWidth, right = position.X + body.HalfWidth;
        int direction = moving ? Direction(target) : 0;
        if (approaching && direction > 0)
        {
            if (right <= bounds.MinX && right >= WestApproach) _eastWaiting = true;
            if (_direction == direction && right > _westHold && right <= bounds.MinX && progressing) _draining = true;
        }
        else if (approaching && direction < 0)
        {
            if (left >= bounds.MaxX && left <= EastApproach) _westWaiting = true;
            if (_direction == direction && left < _eastHold && left >= bounds.MaxX && progressing) _draining = true;
        }

        if (position.Y + body.HalfHeight <= bounds.MinY || position.Y - body.HalfHeight >= bounds.MaxY) return;
        if (right > bounds.MinX && left < bounds.MaxX)
        {
            _occupied = true;
            _occupantDirections |= direction > 0 ? 1 : direction < 0 ? 2 : 0;
        }
        // A queue held outside a mouth does not close the opposite exit.
        int middle = bounds.MinX + (bounds.MaxX - bounds.MinX) / 2;
        if (right > middle && left < _eastExit &&
            (direction == 0 || !progressing && (direction > 0 || left < bounds.MaxX))) _eastBlocked = true;
        if (right > _westExit && left < middle &&
            (direction == 0 || !progressing && (direction < 0 || right > bounds.MinX))) _westBlocked = true;
    }

    internal void SelectDirection(bool initializeOccupied = false)
    {
        // Let admitted traffic on the approach finish while it is still making progress.
        if (initializeOccupied && _occupied && _direction == 0)
            _direction = _occupantDirections == 1 ? 1 : _occupantDirections == 2 ? -1 : 0;
        if (_occupied || _draining) return;
        bool east = _eastWaiting && !_eastBlocked, west = _westWaiting && !_westBlocked;
        int next = _direction;
        if (_direction == 1 && (!east || west && _admitted == _batchSize)) next = west ? -1 : east ? 1 : 0;
        else if (_direction == -1 && (!west || east && _admitted == _batchSize)) next = east ? 1 : west ? -1 : 0;
        else if (_direction == 0) next = east ? 1 : west ? -1 : 0;
        if (next != _direction) _admitted = 0;
        _direction = next;
    }

    internal bool TryApproachWaypoint(WorldPosition position, WorldPosition target, BodyShape body, out WorldPosition waypoint)
    {
        waypoint = default;
        if (!ClearsApproaches) return false;
        position = Orient(position);
        target = Orient(target);
        body = Orient(body);
        int direction = Direction(target);
        if (direction == 0) return false;

        // Incoming traffic waits on its own side of the apron, leaving the other side for departures.
        int left = position.X - body.HalfWidth, right = position.X + body.HalfWidth;
        int offset = IsOneCellWide ? 2 * cellSize : bounds.MaxY - bounds.MinY;
        int sideY = direction > 0 ? Math.Max(position.Y, bounds.MaxY + offset) :
            Math.Min(position.Y, bounds.MinY - offset);
        bool approaching = direction > 0 ? right >= WestApproach && right <= bounds.MinX :
            left <= EastApproach && left >= bounds.MaxX;
        if (approaching && _direction != 0 && _direction != direction)
        {
            waypoint = Orient(position with { Y = sideY });
            return true;
        }

        // On wide decks the ordinary exit is sufficient unless the far bank has an opposing queue.
        if (!IsOneCellWide && !(direction > 0 ? _westWaiting : _eastWaiting)) return false;
        // Guide a departure past the waiting area, without carrying it past its destination.
        int exitEast = Math.Min(target.X, EastApproach + 2 * cellSize);
        int exitWest = Math.Max(target.X, WestApproach - 2 * cellSize);
        if (direction > 0 && left >= bounds.MaxX && position.X < exitEast && target.X > EastApproach)
        {
            waypoint = Orient(position with { X = exitEast, Y = sideY });
            return true;
        }
        if (direction < 0 && right <= bounds.MinX && position.X > exitWest && target.X < WestApproach)
        {
            waypoint = Orient(position with { X = exitWest, Y = sideY });
            return true;
        }
        return false;
    }

    internal int Entry(WorldPosition from, WorldPosition next, WorldPosition target, BodyShape body)
    {
        from = Orient(from);
        next = Orient(next);
        target = Orient(target);
        body = Orient(body);
        int direction = Direction(target);
        int frontEast = from.X + body.HalfWidth, frontWest = from.X - body.HalfWidth;
        // Leave the receiving bank room while the other direction owns the passage.
        if (_direction != 0 && _direction != direction)
        {
            if (direction > 0 && next.X > from.X && frontEast <= bounds.MinX && frontEast >= WestApproach) return 1;
            if (direction < 0 && next.X < from.X && frontWest >= bounds.MaxX && frontWest <= EastApproach) return -1;
        }
        if (direction > 0 && frontEast <= _westHold && next.X + body.HalfWidth > _westHold) return 1;
        if (direction < 0 && frontWest >= _eastHold && next.X - body.HalfWidth < _eastHold) return -1;
        return 0;
    }

    internal bool Hold(int entry, EntityId actor)
    {
        if (entry == 0) return false;
        bool blocked = entry > 0 ? _eastBlocked : _westBlocked;
        bool oppositeReady = entry > 0 ? _westWaiting && !_westBlocked : _eastWaiting && !_eastBlocked;
        if (!blocked && entry == _direction && (_admitted < _batchSize || !oppositeReady)) return false;
        Waits++;
        if (blocked) ExitWaits++;
        ObserveEntry?.Invoke(actor, false);
        return true;
    }

    internal int MouthEntry(WorldPosition from, WorldPosition next, BodyShape body)
    {
        from = Orient(from);
        next = Orient(next);
        body = Orient(body);
        if (Math.Max(from.Y, next.Y) + body.HalfHeight <= bounds.MinY ||
            Math.Min(from.Y, next.Y) - body.HalfHeight >= bounds.MaxY) return 0;
        if (from.X + body.HalfWidth <= bounds.MinX && next.X + body.HalfWidth > bounds.MinX) return 1;
        if (from.X - body.HalfWidth >= bounds.MaxX && next.X - body.HalfWidth < bounds.MaxX) return -1;
        return 0;
    }

    internal bool HoldMouth(int entry, WorldPosition target, bool draining = false)
    {
        if (_direction == 0 && Direction(Orient(target)) == 0 && !_occupied) return false;
        bool blocked = entry > 0 ? _eastBlocked : _westBlocked;
        if (entry == _direction && !blocked && (!draining || _occupantDirections != 3)) return false;
        Waits++;
        if (blocked) ExitWaits++;
        return true;
    }

    internal void Entered(EntityId actor)
    {
        if (_admitted < _batchSize) _admitted++;
        ObserveEntry?.Invoke(actor, true);
    }

    internal void EnteredMouth() => _occupied = true;

    internal bool OpposedAtExit(WorldPosition position, WorldPosition target, WorldPosition other, WorldPosition otherTarget) =>
        LeavingTowardQueue(position, target, other, otherTarget) || LeavingTowardQueue(other, otherTarget, position, target);

    internal bool LeavingTowardQueue(WorldPosition position, WorldPosition target, WorldPosition other, WorldPosition otherTarget)
    {
        position = Orient(position);
        target = Orient(target);
        other = Orient(other);
        otherTarget = Orient(otherTarget);
        int direction = Direction(target);
        if (direction == 0 || direction != -Direction(otherTarget)) return false;
        int extension = ClearsApproaches ? 4 * cellSize : 0;
        return direction > 0 && position.X >= bounds.MaxX - cellSize && position.X <= EastApproach + extension && other.X >= bounds.MaxX ||
            direction < 0 && position.X <= bounds.MinX + cellSize && position.X >= WestApproach - extension && other.X <= bounds.MinX;
    }

    internal bool BeyondSameExit(WorldPosition position, WorldPosition target, WorldPosition other, WorldPosition otherTarget)
    {
        if (bounds.MaxY - bounds.MinY > cellSize) return false;
        position = Orient(position);
        target = Orient(target);
        other = Orient(other);
        otherTarget = Orient(otherTarget);
        int direction = Direction(target);
        if (direction != Direction(otherTarget)) return false;
        return direction > 0 && position.X >= _eastExit && other.X >= _eastExit ||
            direction < 0 && position.X <= _westExit && other.X <= _westExit;
    }

    private static int HoldDistance(WorldBox bounds, int cellSize, bool clearApproaches)
    {
        int width = bounds.MaxY - bounds.MinY;
        // A queue that moves aside only needs one deck width of longitudinal clearance.
        if (width <= cellSize) return cellSize;
        return clearApproaches && width == 4 * cellSize ? width : 3 * width;
    }

    private int Direction(WorldPosition target) => target.X >= _eastExit ? 1 : target.X <= _westExit ? -1 : 0;

    internal WorldPosition Orient(WorldPosition point) => alongY ? new(point.Y, point.X, point.Elevation) : point;
    private BodyShape Orient(BodyShape body) => alongY && body.Kind == BodyKind.Box ? BodyShape.Box(body.HalfHeight, body.HalfWidth) : body;
    internal WorldPosition BeyondMouth(WorldPosition target, int direction)
    {
        var point = Orient(target);
        return Orient(point with { X = direction > 0 ? Math.Max(point.X, _eastExit) : Math.Min(point.X, _westExit) });
    }

    internal bool TryDrainReversingBody(WorldPosition position, WorldPosition target, BodyShape body, out WorldPosition waypoint)
    {
        waypoint = default;
        if (!_occupied || _direction == 0 || Direction(Orient(target)) != -_direction) return false;
        position = Orient(position);
        body = Orient(body);
        if (position.Y + body.HalfHeight <= bounds.MinY || position.Y - body.HalfHeight >= bounds.MaxY) return false;
        int left = position.X - body.HalfWidth, right = position.X + body.HalfWidth;
        bool reversingInside = _occupantDirections == 3 && right > bounds.MinX && left < bounds.MaxX;
        bool receivingEdge = _direction > 0 ? left >= bounds.MaxX && left < _eastExit :
            right <= bounds.MinX && right > _westExit;
        if (!reversingInside && !receivingEdge) return false;

        int exit = _direction > 0 ? _eastExit + body.HalfWidth : _westExit - body.HalfWidth;
        waypoint = Orient(position with { X = exit });
        return true;
    }

    internal bool NearMouth(WorldPosition position, BodyShape body)
    {
        long distance = cellSize + Math.Max(body.HalfWidth, body.HalfHeight);
        return Bounds.DistanceSquared(position) <= distance * distance;
    }

    internal int ClearedMouth(WorldPosition from, WorldPosition to, BodyShape body)
    {
        from = Orient(from);
        to = Orient(to);
        body = Orient(body);
        if (from.Y + body.HalfHeight <= bounds.MinY || from.Y - body.HalfHeight >= bounds.MaxY) return 0;
        if (from.X - body.HalfWidth < bounds.MaxX && to.X - body.HalfWidth >= bounds.MaxX) return 1;
        if (from.X + body.HalfWidth > bounds.MinX && to.X + body.HalfWidth <= bounds.MinX) return -1;
        return 0;
    }

    internal bool IsPastMouth(WorldPosition position, BodyShape body, int direction)
    {
        position = Orient(position);
        body = Orient(body);
        return direction > 0 ? position.X - body.HalfWidth >= bounds.MaxX :
            position.X + body.HalfWidth <= bounds.MinX;
    }
    internal void Close()
    {
        IsOpen = false;
        _direction = _admitted = 0;
    }

    internal void WriteState(BinaryWriter writer)
    {
        writer.Write(ClearsApproaches ? -47 : -46);
        writer.Write(bounds.MinX); writer.Write(bounds.MinY); writer.Write(bounds.MaxX); writer.Write(bounds.MaxY);
        writer.Write(cellSize); writer.Write(_batchSize); writer.Write(_direction); writer.Write(_admitted);
    }

    internal void Snapshot(RuntimeArchive archive)
    {
        _direction = archive.Value(_direction);
        _admitted = archive.Value(_admitted);
        if (_direction is < -1 or > 1 || _admitted < 0 || _admitted > _batchSize ||
            _direction == 0 && _admitted != 0 || !IsOpen && _direction != 0)
            throw new InvalidDataException("Invalid passage admission state.");
    }
}
