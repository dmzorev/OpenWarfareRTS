using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace OpenWarfareRTS.Core;

public interface ISessionCommand<TCommand> : ISimulationCommand
{
    TCommand WithStamp(long tick, uint issuer, long sequence);
}

/// <summary>Applied orders of a completed session, including human and bot inputs.</summary>
public sealed class SessionRecording<TCommand>
{
    internal SessionRecording(TCommand[] commands, SimulationReport result) => (Commands, Result) = (commands, result);
    internal TCommand[] Commands { get; }
    public SimulationReport Result { get; }
}

/// <summary>Detached input state at a completed tick. Pending commands have not been assigned a tick yet.</summary>
public sealed record SessionBoundary<TCommand>(long Tick, long InputSequence, TCommand[] Applied, TCommand[] Pending);

/// <summary>Dedicated world owner. Wall-clock scheduling never enters authoritative state.</summary>
public class SimulationSession<TWorld, TCommand, TEvent> : IDisposable
    where TWorld : Simulation<TCommand, TEvent>
    where TCommand : struct, ISessionCommand<TCommand>
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private readonly Func<TWorld, bool>? _tryPublish;
    private readonly Func<TWorld, TCommand[]>? _collectCommands;
    private readonly Action<TWorld, IReadOnlyList<TCommand>>? _validateTurn;
    private readonly Queue<TCommand> _input = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action<TWorld?>? _capture;
    private bool _closing;
    /// <summary>Completes after the first frame, or faults if the world cannot be initialized.</summary>
    public Task Ready => _ready.Task;
    private readonly ConcurrentQueue<TEvent> _events = new();
    private readonly List<TCommand> _journal = [];
    private readonly object _journalGate = new();
    private readonly TaskCompletionSource<SimulationReport> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long? _endTick;
    private readonly int _maximumEventBacklog;
    private int _eventCount;
    private long _inputSequence;
    private bool _disposed;
    private readonly object _clockGate = new();
    private readonly bool _realtime;
    private double _playbackSpeed, _accumulated, _visualElapsed, _period;
    private bool _paused;
    private int _steps;
    private long _clockTimestamp = Stopwatch.GetTimestamp(), _displayTick;

    public double PlaybackSpeed { get { lock (_clockGate) return _playbackSpeed; } }
    public bool IsPaused { get { lock (_clockGate) return _paused; } }

    public void SetPlayback(double speed, bool paused)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(speed) || speed < 0.125 || speed > 8) throw new ArgumentOutOfRangeException(nameof(speed));
        if (!_realtime) throw new InvalidOperationException("Unpaced sessions have no playback controls.");
        lock (_clockGate)
        {
            UpdateClock();
            if (_paused || paused) _visualElapsed = _period;
            _playbackSpeed = speed; _paused = paused; _steps = 0;
            Monitor.PulseAll(_clockGate);
        }
    }

    public void StepOnce()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_clockGate)
        {
            if (!_realtime || !_paused) throw new InvalidOperationException("Single stepping requires a paused realtime session.");
            if (_steps >= 1024) throw new InvalidOperationException("Step backlog exceeded.");
            _steps++;
            Monitor.PulseAll(_clockGate);
        }
    }

    public float GetInterpolationAlpha(long frameTick)
    {
        lock (_clockGate)
        {
            UpdateClock();
            return !_realtime || _paused || frameTick != _displayTick || _period == 0
                ? 1 : (float)Math.Clamp(_visualElapsed / _period, 0, 1);
        }
    }

    private void UpdateClock()
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = (now - _clockTimestamp) / (double)Stopwatch.Frequency;
        _clockTimestamp = now;
        if (!_paused) { _accumulated += elapsed * _playbackSpeed; _visualElapsed += elapsed * _playbackSpeed; }
    }

    // Also serviced on pause. Snapshot work must not hold either the clock or input lock.
    protected Task<TResult> CaptureBoundaryAsync<TResult>(Func<TWorld, SessionBoundary<TCommand>, TResult> capture)
    {
        var request = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_clockGate)
        {
            if (_closing || _finished || _stop.IsCancellationRequested || _endTick.HasValue)
                throw new InvalidOperationException("Only a running local match can be saved.");
            if (_capture != null) throw new InvalidOperationException("A save is already pending.");
            _capture = world =>
            {
                if (world == null)
                {
                    request.TrySetException(new InvalidOperationException("Match stopped before the save boundary."));
                    return;
                }
                try
                {
                    long sequence;
                    TCommand[] pending;
                    lock (_input) { sequence = _inputSequence; pending = _input.ToArray(); }
                    request.TrySetResult(capture(world, new(world.Tick, sequence, GetCommandLog(), pending)));
                }
                catch (Exception error) { request.TrySetException(error); }
            };
            Monitor.PulseAll(_clockGate);
        }
        return request.Task;
    }

    private bool AwaitTick(TWorld world)
    {
        while (!_stop.IsCancellationRequested)
        {
            Action<TWorld?>? request;
            lock (_clockGate)
            {
                request = _capture;
                _capture = null;
                if (request == null)
                {
                    UpdateClock();
                    if (!_realtime) return true;
                    if (_paused)
                    {
                        if (_steps > 0) { _steps--; return true; }
                        Monitor.Wait(_clockGate);
                    }
                    else if (_accumulated >= _period) { _accumulated -= _period; return true; }
                    else Monitor.Wait(_clockGate, (int)Math.Clamp(Math.Ceiling((_period - _accumulated) / _playbackSpeed * 1000), 1, int.MaxValue));
                    continue;
                }
            }
            request(world);
            lock (_clockGate) _clockTimestamp = Stopwatch.GetTimestamp();
        }
        return false;
    }

    private void Publish(TWorld world)
    {
        lock (_clockGate)
        {
            UpdateClock();
            if (_tryPublish?.Invoke(world) == true) { _displayTick = world.Tick; _visualElapsed = 0; }
        }
    }

    private volatile bool _finished;
    public bool IsFinished => _finished;
    public Task<SimulationReport> Completion => _completion.Task;

    public SimulationSession(Func<TWorld> createWorld, IEnumerable<TCommand>? scriptedCommands = null,
        long? endTick = null, bool realtime = true, int maximumEventBacklog = 65536, double playbackSpeed = 1, bool startPaused = false,
        Func<TWorld, bool>? tryPublish = null, Func<TWorld, TCommand[]>? collectCommands = null,
        Action<TWorld, IReadOnlyList<TCommand>>? validateTurn = null, SessionRecording<TCommand>? playback = null,
        SessionBoundary<TCommand>? resume = null)
    {
        ArgumentNullException.ThrowIfNull(createWorld);
        if (resume != null)
        {
            if (scriptedCommands != null || playback != null || resume.Tick < 0 || resume.Pending.Length > 1024 ||
                endTick <= resume.Tick || resume.InputSequence < 0)
                throw new ArgumentException("Invalid resume boundary.", nameof(resume));
            _inputSequence = resume.InputSequence;
            _journal.AddRange(resume.Applied);
            foreach (var command in resume.Pending) _input.Enqueue(command);
        }
        if (playback != null)
        {
            if (scriptedCommands != null || collectCommands != null || endTick.HasValue)
                throw new ArgumentException("Playback supplies the entire command stream and end tick.", nameof(playback));
            endTick = playback.Result.Tick;
        }
        if (endTick is <= 0) throw new ArgumentOutOfRangeException(nameof(endTick));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumEventBacklog);
        var script = playback?.Commands ?? (scriptedCommands ?? []).OrderBy(c => c.Tick).ToArray();
        if (playback == null && script.Any(c => c.Tick <= 0 || c.Issuer != 0 || endTick.HasValue && c.Tick > endTick.Value))
            throw new ArgumentException("Scripted commands use issuer zero and must fit the run's tick range.", nameof(scriptedCommands));
        if (!double.IsFinite(playbackSpeed) || playbackSpeed < 0.125 || playbackSpeed > 8) throw new ArgumentOutOfRangeException(nameof(playbackSpeed));
        if (!realtime && (startPaused || playbackSpeed != 1)) throw new ArgumentException("Playback controls require a realtime session.");
        _realtime = realtime; _playbackSpeed = playbackSpeed; _paused = startPaused;
        _endTick = endTick;
        _tryPublish = tryPublish;
        _collectCommands = collectCommands;
        _validateTurn = validateTurn;
        _maximumEventBacklog = maximumEventBacklog;
        _thread = new Thread(() => Run(createWorld, script, playback?.Result, resume?.Tick ?? 0)) { IsBackground = true, Name = "OpenWarfare RTS simulation" };
        _thread.Start();
    }

    /// <summary>Enqueues live input. The session assigns issuer, sequence and authoritative tick.</summary>
    public long Submit(TCommand command) => SubmitForPlayer(1, command);

    /// <summary>Enqueues live input for the player chosen by the trusted local host.</summary>
    /// <remarks>Reserve separate issuers for generated commands when providing a command collector.</remarks>
    public long SubmitForPlayer(uint player, TCommand command)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfZero(player);
        if (_finished || _endTick.HasValue || Completion.IsCompleted) throw new InvalidOperationException("This session no longer accepts live input.");
        ValidateInput(command);
        lock (_input)
        {
            if (_input.Count >= 1024) throw new InvalidOperationException("Input backlog exceeded.");
            long sequence = checked(_inputSequence + 1);
            _input.Enqueue(command.WithStamp(0, player, sequence));
            return _inputSequence = sequence;
        }
    }

    protected virtual void ValidateInput(TCommand command) { }

    public bool TryReadEvent([MaybeNullWhen(false)] out TEvent value)
    {
        if (!_events.TryDequeue(out value)) return false;
        Interlocked.Decrement(ref _eventCount);
        return true;
    }

    public TCommand[] GetCommandLog()
    {
        lock (_journalGate) return _journal.ToArray();
    }

    public SessionRecording<TCommand> RecordCompletedMatch()
    {
        if (!Completion.IsCompletedSuccessfully || Completion.Result.Outcome == null)
            throw new InvalidOperationException("A completed match with an outcome is required.");
        return new(GetCommandLog(), Completion.Result);
    }

    private void Run(Func<TWorld> createWorld, TCommand[] script, SimulationReport? expected, long initialTick)
    {
        try
        {
            SimulationReport report;
            using (var world = createWorld() ?? throw new InvalidOperationException("World factory returned null."))
            {
                if (world.Tick != initialTick || world.IsFinished) throw new InvalidOperationException("Wrong session start boundary.");
                lock (_clockGate) { _period = 1.0 / world.TickRate; _clockTimestamp = Stopwatch.GetTimestamp(); _accumulated = 0; }
                Publish(world);
                _ready.TrySetResult();
                int cursor = 0;
                var batch = new List<TCommand>();
                while (!_finished && !_stop.IsCancellationRequested && (!_endTick.HasValue || world.Tick < _endTick.Value))
                {
                    if (!AwaitTick(world)) break;
                    batch.Clear();
                    while (cursor < script.Length && script[cursor].Tick == world.Tick + 1) batch.Add(script[cursor++]);
                    lock (_input)
                        while (_input.TryDequeue(out var command))
                            batch.Add(command.WithStamp(world.Tick + 1, command.Issuer, command.Sequence));
                    // Run on the world owner after a tick is authorized, independently of frame publication.
                    if (_collectCommands is not null)
                        foreach (var command in _collectCommands(world))
                        {
                            if (command.Issuer < 2) throw new InvalidOperationException("Generated commands must use an issuer other than script or live input.");
                            batch.Add(command);
                        }
                    _validateTurn?.Invoke(world, batch);
                    world.Step(CollectionsMarshal.AsSpan(batch), _stop.Token);
                    _finished = world.IsFinished;
                    if (expected != null && (_finished || world.Tick == expected.Tick) && world.Report() != expected)
                        throw new InvalidDataException("Local replay diverged from the recorded match.");
                    if (world.AppliedCommands.Length > 0)
                        lock (_journalGate)
                            foreach (var command in world.AppliedCommands) _journal.Add(command);
                    foreach (var value in world.Events)
                    {
                        if (Interlocked.Increment(ref _eventCount) > _maximumEventBacklog)
                        {
                            Interlocked.Decrement(ref _eventCount);
                            throw new InvalidOperationException("Event backlog exceeded; simulation stopped instead of losing events.");
                        }
                        _events.Enqueue(value);
                    }
                    Publish(world);
                }
                // A finite verification run must publish its final tick even if readers pin all slots temporarily.
                while (_tryPublish?.Invoke(world) == false && !_stop.IsCancellationRequested) _stop.Token.WaitHandle.WaitOne(1);
                report = world.Report();
            }
            _completion.TrySetResult(report);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { _completion.TrySetCanceled(); }
        catch (Exception error) { _ready.TrySetException(error); _completion.TrySetException(error); }
        finally
        {
            _ready.TrySetCanceled();
            lock (_clockGate)
            {
                _closing = true;
                _capture?.Invoke(null);
                _capture = null;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _stop.Cancel();
        lock (_clockGate) Monitor.PulseAll(_clockGate);
        if (!_thread.Join(TimeSpan.FromSeconds(5))) throw new TimeoutException("Simulation worker did not stop within five seconds.");
        _stop.Dispose();
        _disposed = true;
    }
}
