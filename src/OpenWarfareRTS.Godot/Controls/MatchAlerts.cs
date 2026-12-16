using System.Buffers.Binary;
using Godot;
using FileAccess = Godot.FileAccess;
using OpenWarfareRTS.Core;
using Kind = OpenWarfareRTS.Godot.Controls.MatchEventLog.Kind;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>One non-positional announcement channel and a bounded set of minimap pulses per match.</summary>
internal sealed class MatchAlerts
{
    private const ulong LifetimeMs = 5000;
    private readonly AudioStreamPlayer _player = new() { Name = "MatchAnnouncement", VolumeDb = -9 };
    private readonly Dictionary<Kind, AudioStreamWav> _clips = [];
    private readonly TerminalMinimap _minimap;
    private readonly Control _layer = new()
    {
        Name = "AttackAlerts", MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = true, Visible = false
    };
    private readonly List<(Vector2 Point, ulong Started)> _attacks = new(8);
    private (Kind Kind, ulong At)? _pending;
    private string? _voice;
    private ulong? _lastStart;
    private ulong _now;

    internal MatchAlerts(TerminalHud hud)
    {
        hud.Root.AddChild(_player);
        _player.TreeExiting += () =>
        {
            _player.Stop();
            _player.Stream = null;
            _clips.Clear();
        };
        _minimap = hud.Minimap;
        _minimap.AddChild(_layer);
        _layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _layer.Draw += Draw;
    }

    internal void Clear()
    {
        _player.Stop();
        _player.Stream = null;
        _lastStart = null;
        _pending = null;
        _attacks.Clear();
        _layer.Hide();
    }

    internal void Notify(Kind kind, WorldPosition point)
    {
        ulong now = Time.GetTicksMsec();
        if (kind is Kind.BaseAttack or Kind.Attack)
        {
            if (_attacks.Count == 8) _attacks.RemoveAt(0);
            _attacks.Add((new Vector2(point.X, point.Y) / WorldPosition.UnitsPerCell, now));
        }
        // Keep only one fresh announcement, even if a whole battle arrives in one frame.
        static int Priority(Kind k) => k switch
        {
            Kind.BaseAttack => 3, Kind.Ping => 2, Kind.Attack or Kind.BuildingLost => 1, _ => 0
        };
        if (_pending is not { } queued || now - queued.At >= LifetimeMs || Priority(kind) >= Priority(queued.Kind))
            _pending = (kind, now);
    }

    internal void Advance(ulong now, int interval)
    {
        _now = now;
        if (_attacks.Count != 0)
        {
            while (_attacks.Count != 0 && now - _attacks[0].Started >= LifetimeMs) _attacks.RemoveAt(0);
            _layer.Visible = _attacks.Count != 0;
            _layer.QueueRedraw();
        }
        if (_pending is not { } next) return;
        if (interval == 0 || now - next.At >= LifetimeMs) { _pending = null; return; }
        // Never replace Stream during playback, even if a long line outlasts the cooldown.
        if (_player.Playing || _lastStart is ulong last && now - last < (ulong)interval * 1000) return;
        _pending = null;
        if (_voice != Loc.Voice)
        {
            _clips.Clear();
            _voice = Loc.Voice;
        }
        if (!_clips.TryGetValue(next.Kind, out var clip))
        {
            clip = Load(next.Kind);
            clip.ResourceName = next.Kind.ToString();
            _clips.Add(next.Kind, clip);
        }
        _player.Stream = clip;
        _player.Play();
        _lastStart = now;
    }

    private void Draw()
    {
        foreach (var (point, started) in _attacks)
        {
            if (_minimap.ProjectPoint(point) is not { } at) continue;
            float age = (_now - started) / 1000f;
            float phase = age % 1, opacity = Math.Min(1, LifetimeMs / 1000f - age);
            float radius = 6 + 13 * phase;
            _layer.DrawArc(at, radius, 0, Mathf.Tau, 40, new Color(.22f, .02f, .01f, opacity * (1 - phase)), 5, true);
            _layer.DrawArc(at, radius, 0, Mathf.Tau, 40, new Color(1, .32f, .14f, opacity * (1 - phase)), 3, true);
            _layer.DrawCircle(at, 5, new Color(.75f, .04f, .02f, opacity));
            _layer.DrawCircle(at, 3, new Color(1, .92f, .7f, opacity));
        }
    }

    private static AudioStreamWav Load(Kind kind)
    {
        string? path = Loc.Clip(kind.ToString());
        AudioStreamWav? voice = null;
        if (path != null && path.StartsWith("res://", StringComparison.Ordinal) && ResourceLoader.Exists(path))
            voice = ResourceLoader.Load<AudioStreamWav>(path);
        else if (path != null && path.StartsWith("user://", StringComparison.Ordinal) && FileAccess.FileExists(path))
            voice = AudioStreamWav.LoadFromBuffer(FileAccess.GetFileAsBytes(path));
        if (voice != null && voice.GetLength() > 0)
        {
            voice.LoopMode = AudioStreamWav.LoopModeEnum.Disabled;
            return voice;
        }
        return kind switch
        {
            Kind.BaseAttack => Chime(1046, 698),
            Kind.Attack => Chime(880, 660),
            Kind.BuildingLost or Kind.Lost => Chime(587, 294),
            Kind.UnitLost => Chime(494, 370),
            Kind.Interception => Chime(740, 988),
            Kind.Ping => Chime(880, 1320),
            _ => Chime(523, 784)
        };
    }

    // A short, non-positional two-note cue. Keep it audible away from the camera.
    private static AudioStreamWav Chime(int first, int second)
    {
        const int rate = 24000;
        var pcm = new byte[rate * 2 / 3];
        static double Tone(double t, int hz) => t < 0 ? 0 :
            Math.Sin(Math.Tau * hz * t) * Math.Min(1, t * 250) * Math.Exp(-19 * t);
        for (int i = 0; i < pcm.Length / 2; i++)
        {
            double t = (double)i / rate;
            double sample = Tone(t, first) + Tone(t - 0.095, second);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), (short)(sample * 24000));
        }
        return new() { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = rate, Data = pcm };
    }
}
