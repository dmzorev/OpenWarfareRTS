using System.Runtime.InteropServices;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

namespace OpenWarfareRTS.Godot;

/// <summary>One scene-thread consumer of a match. Does not read the session queue or own the host's parents.</summary>
public sealed class GodotPresentation : IDisposable
{
    private sealed class Pool(GodotEffect effect, Node parent)
    {
        private readonly Queue<(Node Node, WorldEvent Event, double Start)> _active = [];
        private readonly Stack<Node> _free = [];

        internal void Start(WorldEvent e, double now)
        {
            Node node;
            if (_active.Count == effect.Capacity) node = _active.Dequeue().Node;
            else
            {
                node = _free.Count > 0 ? _free.Pop() : Fresh(effect.Create(), effect.Id);
                parent.AddChild(node);
            }
            _active.Enqueue((node, e, now));
            effect.Update(node, e, 0);
        }

        internal void Advance(double now)
        {
            while (_active.TryPeek(out var first) && now - first.Start >= effect.Duration)
            {
                _active.Dequeue();
                parent.RemoveChild(first.Node);
                _free.Push(first.Node);
            }
            foreach (var (node, e, start) in _active)
                effect.Update(node, e, (float)((now - start) / effect.Duration));
        }

        internal void Clear()
        {
            while (_active.TryDequeue(out var item)) Release(item.Node);
            while (_free.TryPop(out var node)) Release(node);
        }
    }

    private readonly List<(GodotWidget Widget, Control Parent)> _widgets = [];
    private readonly List<Control> _controls = [];
    private readonly List<Pool> _pools = [];
    private readonly Dictionary<(WorldEventKind Kind, string? Id), List<Pool>> _routes = [];
    private readonly List<WorldEvent> _visible = [];
    private uint _viewer;
    private long _tick = -1;
    private double _time;
    private bool _disposed;

    public GodotPresentation(PreparedMatch match, Control hud, Node effects,
        IReadOnlyDictionary<string, Control>? slots = null)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(hud);
        ArgumentNullException.ThrowIfNull(effects);
        foreach (var widget in match.Presentation.Widgets.OfType<GodotWidget>())
        {
            var parent = hud;
            if (widget.Slot is { } slot && (slots == null || !slots.TryGetValue(slot, out parent) || parent == null))
                throw new ArgumentException($"Widget '{widget.Id}' requires HUD slot '{slot}'.", nameof(slots));
            _widgets.Add((widget, parent));
        }
        foreach (var trigger in match.Presentation.Effects)
        {
            if (trigger.Binding is not GodotEffect effect) continue;
            var pool = new Pool(effect, effects);
            _pools.Add(pool);
            var key = (trigger.Kind, trigger.CustomId);
            if (!_routes.TryGetValue(key, out var pools)) _routes.Add(key, pools = []);
            pools.Add(pool);
        }
    }

    /// <summary>Pass this viewer’s selection and only new events. A change of viewer or rewind clears local state.</summary>
    public void Present(FrameExchange.FrameLease frame, ReadOnlySpan<EntityId> selection, EntityId primary,
        ReadOnlySpan<WorldEvent> events, double delta)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(delta) || delta < 0) throw new ArgumentOutOfRangeException(nameof(delta));
        if (_widgets.Count == 0 && _pools.Count == 0) return;
        uint viewer = frame.Viewer;
        if (_viewer != viewer || frame.Tick < _tick) Reset();
        _viewer = viewer;
        _tick = frame.Tick;
        _time += delta;

        if (viewer != 0 && !events.IsEmpty)
        {
            foreach (ref readonly var e in events)
                if (e.ForViewer(viewer) is { } visible) _visible.Add(visible);
            events = CollectionsMarshal.AsSpan(_visible);
        }

        try
        {
            var context = new WidgetFrame(frame, selection, primary, events, delta);
            for (int i = 0; i < _widgets.Count; i++)
            {
                var (widget, parent) = _widgets[i];
                if (i == _controls.Count)
                {
                    var control = Fresh(widget.Create(), widget.Id);
                    _controls.Add(control);
                    parent.AddChild(control);
                }
                widget.Update(_controls[i], context);
            }
            foreach (var pool in _pools) pool.Advance(_time);
            foreach (ref readonly var e in events)
                if (_routes.TryGetValue((e.Kind, e.CustomId), out var pools))
                    foreach (var pool in pools) pool.Start(e, _time);
        }
        finally { _visible.Clear(); }
    }

    private static T Fresh<T>(T node, string id) where T : Node
    {
        if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion() || node.GetParent() != null)
            throw new InvalidOperationException($"'{id}' must create a new unparented node.");
        return node;
    }

    private static void Release(Node node)
    {
        if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion()) return;
        // During scene teardown the parent may already be removing its children.
        if (node.IsInsideTree()) node.GetParent()?.RemoveChild(node);
        node.QueueFree();
    }

    /// <summary>Call on restart or explicit seek, including forward seeks.</summary>
    public void Reset()
    {
        foreach (var control in _controls) Release(control);
        _controls.Clear();
        foreach (var pool in _pools) pool.Clear();
        _tick = -1;
        _time = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Reset();
    }
}
