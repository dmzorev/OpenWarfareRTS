namespace OpenWarfareRTS.Core.Navigation;

// shortcut: a marked flat alley with one eastbound cohort and an open receiving yard.
internal sealed class AlleyRecovery(WorldBox alley, WorldBox? bypass, int cellSize)
{
    internal enum Stage { Idle, Watching, Detour, Yielding }
    internal const int BlockedTicks = 32;
    internal const int YieldTicks = 1024;
    internal WorldBox Alley => alley;
    internal WorldBox? Bypass => bypass;
    internal int CellSize => cellSize;
    internal Stage Phase;
    internal long Cohort, RetryAt, Deadline;
    internal uint Requester;
    internal uint[] Yielders = [];
    internal bool Holding;

    internal bool Overlaps(WorldPosition point, BodyShape body) =>
        point.X + body.HalfWidth > alley.MinX && point.X - body.HalfWidth < alley.MaxX &&
        point.Y + body.HalfHeight > alley.MinY && point.Y - body.HalfHeight < alley.MaxY;

    internal WorldPosition Mouth(WorldBox passage, bool east) =>
        new(east ? passage.MaxX + cellSize / 2 : passage.MinX - cellSize / 2,
            passage.MinY + (passage.MaxY - passage.MinY) / 2);

    internal bool HoldsEntry(WorldPosition from, WorldPosition next, BodyShape body)
    {
        int line = alley.MinX - cellSize;
        return Holding && from.X + body.HalfWidth <= line && next.X + body.HalfWidth > line;
    }

    internal void Reset()
    {
        Phase = Stage.Idle;
        Cohort = RetryAt = Deadline = 0;
        Requester = 0;
        Yielders = [];
        Holding = false;
    }

    internal void WriteState(BinaryWriter writer)
    {
        writer.Write(-48);
        WriteBox(writer, alley);
        writer.Write(bypass.HasValue);
        if (bypass is { } alternative) WriteBox(writer, alternative);
        writer.Write(cellSize);
        writer.Write((int)Phase); writer.Write(Cohort); writer.Write(Requester);
        writer.Write(RetryAt); writer.Write(Deadline); writer.Write(Yielders.Length);
        foreach (uint id in Yielders) writer.Write(id);
    }

    internal void Snapshot(RuntimeArchive archive)
    {
        archive.Fields(this, nameof(Phase), nameof(Cohort), nameof(RetryAt), nameof(Deadline), nameof(Requester), nameof(Yielders));
        if (!archive.Reading) return;
        if (Phase is < Stage.Idle or > Stage.Yielding || (Phase == Stage.Idle) != (Cohort == 0) || Yielders is null ||
            (Phase == Stage.Yielding ? Requester == 0 || Deadline <= 0 || Yielders.Length == 0 : Yielders.Length != 0))
            throw new InvalidDataException("Invalid alley recovery state.");
        uint previous = 0;
        foreach (uint id in Yielders)
        {
            if (id <= previous) throw new InvalidDataException("Invalid alley yielder order.");
            previous = id;
        }
    }

    private static void WriteBox(BinaryWriter writer, WorldBox box)
    {
        writer.Write(box.MinX); writer.Write(box.MinY); writer.Write(box.MaxX); writer.Write(box.MaxY);
    }
}
