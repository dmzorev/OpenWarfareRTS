using System.Runtime.InteropServices;

namespace OpenWarfareRTS.Core;

/// <summary>Owned by one pinned frame slot. A channel never contains trait instances or world references.</summary>
internal sealed class TraitFrame
{
    private interface IChannel
    {
        void Clear();
        void Filter(TraitFrame result, string id, uint viewer, HashSet<EntityId>? states);
    }

    private sealed class Channel<T>(OutputAudience audience) : IChannel where T : unmanaged
    {
        internal readonly OutputAudience Audience = audience;
        internal readonly List<TraitSample<T>> Samples = [];
        internal readonly Dictionary<EntityId, int> Index = [];

        public void Clear()
        {
            Samples.Clear();
            Index.Clear();
        }

        public void Filter(TraitFrame result, string id, uint viewer, HashSet<EntityId>? states)
        {
            foreach (var sample in Samples)
                if ((Audience == OutputAudience.Visible || sample.Owner == viewer) &&
                    (states == null || states.Contains(sample.Entity)))
                    result.Add(id, Audience, sample);
        }
    }

    private readonly Dictionary<string, IChannel> _channels = new(StringComparer.Ordinal);
    private Dictionary<uint, TraitFrame>? _players;
    private Stack<TraitFrame>? _spare;

    internal void Clear()
    {
        foreach (var channel in _channels.Values) channel.Clear();
        // The producer only reuses this slot once all leases, including filtered ones, have expired.
        if (_players is not { Count: > 0 }) return;
        _spare ??= new();
        foreach (var frame in _players.Values)
        {
            frame.Clear();
            _spare.Push(frame);
        }
        _players.Clear();
    }

    internal void Add<T>(string id, OutputAudience audience, TraitSample<T> sample) where T : unmanaged
    {
        if (!_channels.TryGetValue(id, out var existing) || existing is not Channel<T> channel || channel.Audience != audience)
            _channels[id] = channel = new(audience);
        channel.Index.Add(sample.Entity, channel.Samples.Count);
        channel.Samples.Add(sample);
    }

    internal TraitFrame ForViewer(uint viewer, HashSet<EntityId>? states)
    {
        _players ??= [];
        if (_players.TryGetValue(viewer, out var cached)) return cached;
        var result = _spare is { Count: > 0 } ? _spare.Pop() : new TraitFrame();
        foreach (var pair in _channels) pair.Value.Filter(result, pair.Key, viewer, states);
        _players.Add(viewer, result);
        return result;
    }

    internal ReadOnlySpan<TraitSample<T>> Samples<T>(TraitView<T> view) where T : unmanaged =>
        _channels.TryGetValue(view.Id, out var data) && data is Channel<T> channel ? CollectionsMarshal.AsSpan(channel.Samples) : [];

    internal bool TryGet<T>(TraitView<T> view, EntityId actor, out T value) where T : unmanaged
    {
        if (_channels.TryGetValue(view.Id, out var data) && data is Channel<T> channel &&
            channel.Index.TryGetValue(actor, out int index))
        {
            value = channel.Samples[index].Value;
            return true;
        }
        value = default;
        return false;
    }
}
