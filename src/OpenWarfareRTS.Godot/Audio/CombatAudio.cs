using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Godot.Rendering;

namespace OpenWarfareRTS.Godot.Audio;

/// <summary>Local combat mix around the camera's focus, with a fixed budget of pooled voices.</summary>
internal sealed class CombatAudio
{
    private const int VoiceCount = 16;
    private const float GroupDistanceSquared = 3 * 3;
    private readonly record struct WeaponAudio(WeaponDefinition Weapon, CombatCue Shot, bool Plasma);
    private readonly record struct Request(CombatCue Cue, Vector3 Position, long Tick, long Seed, float Gain, float Score, long TailTick);

    private sealed class Voice
    {
        internal readonly AudioStreamPlayer2D Player = new() { Attenuation = 0, AreaMask = 0 };
        internal Request Request;
    }

    private readonly UnitCatalog _catalog;
    private readonly WeaponAudio[][] _weapons;
    private readonly int[] _gunnerMount;
    private readonly CombatSoundSamples.Sample[] _samples = Enum.GetValues<CombatCue>().Select(CombatSoundSamples.Build).ToArray();
    private readonly Voice[] _voices = new Voice[VoiceCount];
    private readonly List<Request> _pending = new(VoiceCount);
    private HashSet<long> _passed = [], _visiblePasses = [];
    private Vector2 _centerPixel;
    private float _screenWidth;
    private Vector3 _listener, _right;
    private long _tick = -1, _lastPassTick = -1;
    private int _tickRate;

    internal Node2D Node { get; } = new() { Name = "CombatAudio" };

    internal CombatAudio(UnitCatalog catalog, Func<int, int, EffectStyle?> styleOf)
    {
        _catalog = catalog;
        _weapons = catalog.Units.Select((unit, type) => unit.Weapons.Select((mount, index) =>
        {
            var style = styleOf(type, index);
            return new WeaponAudio(mount.Weapon, ShotCue(mount.Weapon, style), style?.ProjectileEffects?.Plasma == true);
        }).ToArray()).ToArray();
        _gunnerMount = _weapons.Select(mounts => Array.FindIndex(mounts, m => m.Shot == CombatCue.GunnerShot)).ToArray();
        if (!_gunnerMount.Any(index => index >= 0)) _gunnerMount = [];
        for (int i = 0; i < _voices.Length; i++)
        {
            _voices[i] = new();
            Node.AddChild(_voices[i].Player);
        }
    }

    internal void Clear()
    {
        foreach (var voice in _voices)
        {
            voice.Player.Stop();
            voice.Request = default;
        }
        _pending.Clear();
        _passed.Clear();
        _visiblePasses.Clear();
        _tick = _lastPassTick = -1;
    }

    internal void BeginFrame(Camera3D camera, Rect2 viewport, long tick, int tickRate)
    {
        if (tick < _tick) Clear();
        _tick = tick;
        _tickRate = tickRate;
        _centerPixel = viewport.GetCenter();
        _screenWidth = viewport.Size.X;
        _listener = PlanarCamera.GroundPoint(camera, _centerPixel) ?? camera.GlobalPosition;
        _right = camera.GlobalBasis.X;
        foreach (var voice in _voices)
            if (voice.Player.Playing) Place(voice, Gain(voice.Request.Cue, voice.Request.Position));
    }

    // Both hosts pass events filtered for the active viewer.
    internal void Accept(in WorldEvent value)
    {
        if (value.Kind is not (WorldEventKind.WeaponFired or WorldEventKind.ProjectileImpact) || _tick - value.Tick > _tickRate / 3)
            return;
        if ((uint)value.UnitType >= (uint)_weapons.Length || (uint)value.Mount >= (uint)_weapons[value.UnitType].Length)
        {
            if (value.Kind == WorldEventKind.ProjectileImpact)
                Queue(CombatCue.Impact, Position(value.Position), value.Tick, value.ProjectileId);
            return;
        }
        var (weapon, shot, plasma) = _weapons[value.UnitType][value.Mount];
        if (weapon.Effect != WeaponEffect.Damage) return;
        if (value.Kind == WorldEventKind.ProjectileImpact)
        {
            var cue = FiringEffectsView.SurfaceOf(_catalog, value.Impact) switch
            {
                _ when plasma => CombatCue.PlasmaImpact,
                ImpactSurface.Water => CombatCue.Water,
                _ when weapon.SplashRadius >= 512 || shot is CombatCue.Artillery or CombatCue.HeavyRocket => CombatCue.Blast,
                _ => CombatCue.Impact
            };
            Queue(cue, Position(value.Position), value.Tick, value.ProjectileId);
            return;
        }
        if (weapon.ConsumesSource) return;
        // Never replay a backlog of gunner shots after a skipped presentation frame.
        long tailTick = shot == CombatCue.GunnerShot ? value.Tick + weapon.BurstIntervalTicks : 0;
        if (tailTick == 0 || _tick < tailTick)
            Queue(shot, Position(value.SourcePosition), value.Tick, (long)value.Entity.Value + value.Outlet, tailTick);
        if (shot != CombatCue.Flame && weapon.Projectile == ProjectileKind.Hitscan && value.Impact is { } contact)
        {
            var cue = FiringEffectsView.SurfaceOf(_catalog, contact) switch
            {
                ImpactSurface.Metal => CombatCue.Metal,
                ImpactSurface.SoftTarget or ImpactSurface.Air => (CombatCue?)null,
                _ => CombatCue.Dirt
            };
            if (cue is { } hit) Queue(hit, Position(contact.Position), value.Tick, value.Entity.Value);
        }
    }

    // Only the motor follows the pose. HeavyFire can outlive the last WeaponFired event.
    private void UpdateGunners(ReadOnlySpan<EntityPose> poses, ReadOnlySpan<WeaponPose> weapons)
    {
        foreach (ref readonly var pose in poses)
        {
            int index = _gunnerMount[pose.UnitType];
            if (index < 0 || index >= pose.WeaponCount || pose.Carrier != default) continue;
            ref readonly var channel = ref weapons[pose.WeaponOffset + index];
            var definition = _weapons[pose.UnitType][index].Weapon;
            if (channel.WindupEndTick > _tick)
                Queue(CombatCue.GunnerSpin, Position(pose.Current), channel.WindupEndTick - definition.WindupTicks, pose.Id.Value);
        }
        foreach (var voice in _voices)
        {
            var last = voice.Request;
            if (last.Cue == CombatCue.GunnerSpin && voice.Player.Playing && !Pending(last))
                voice.Player.Stop();

            // At the next shot slot, play just the room decay if this group went quiet.
            // A short sample can already have finished on the audio thread.
            if (last.TailTick == 0 || _tick < last.TailTick) continue;
            voice.Request = last with { TailTick = 0 };
            if (_tick - last.TailTick <= _tickRate / 3 && !Pending(last))
                Queue(CombatCue.GunnerTail, last.Position, last.TailTick, last.Seed);
        }
    }

    private bool Pending(in Request expected)
    {
        // After a frame skip the next audible shot may be several slots later.
        foreach (var request in _pending)
            if (SameGroup(expected, request, matchTick: expected.Cue == CombatCue.GunnerSpin)) return true;
        return false;
    }

    internal void FinishFrame(ReadOnlySpan<ProjectilePose> projectiles, ReadOnlySpan<EntityPose> poses = default,
        ReadOnlySpan<WeaponPose> weapons = default)
    {
        if (_lastPassTick != _tick)
        {
            _lastPassTick = _tick;
            if (_gunnerMount.Length != 0) UpdateGunners(poses, weapons);
            _visiblePasses.Clear();
            foreach (var shot in projectiles)
                if (_passed.Contains(shot.Id) || Pass(shot)) _visiblePasses.Add(shot.Id);
            (_passed, _visiblePasses) = (_visiblePasses, _passed);
        }
        _pending.Sort(static (left, right) => right.Score.CompareTo(left.Score));
        foreach (var request in _pending) Play(request);
        _pending.Clear();
    }

    private bool Pass(in ProjectilePose shot)
    {
        var (weapon, cue, _) = _weapons[shot.UnitType][shot.Mount];
        bool shell = cue == CombatCue.Artillery;
        if ((!shell && weapon.Projectile != ProjectileKind.Missile) || shot.Current == shot.Previous ||
            shot.LaunchProjection is { CurrentWeight: > 0.82f } ||
            (shell || weapon.Trajectory == ProjectileTrajectory.Ballistic) && shot.Current.Elevation >= shot.Previous.Elevation)
            return false;
        var current = Position(shot.Current);
        return DistanceSquared(current) <= 8 * 8 &&
            Queue(shell ? CombatCue.ShellPass : CombatCue.RocketPass, current, _tick, shot.Id);
    }

    private bool Queue(CombatCue cue, Vector3 position, long tick, long seed, long tailTick = 0)
    {
        float gain = Gain(cue, position);
        if (gain < 0.009f) return false;
        var request = new Request(cue, position, tick, seed, gain, Score(cue, gain), tailTick);
        int weakest = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            var other = _pending[i];
            if (SameGroup(other, request))
            {
                if (gain > other.Gain) _pending[i] = request;
                return true;
            }
            if (other.Score < _pending[weakest].Score) weakest = i;
        }
        if (_pending.Count < VoiceCount) _pending.Add(request);
        else if (request.Score > _pending[weakest].Score) _pending[weakest] = request;
        else return false;
        return true;
    }

    private void Play(in Request request)
    {
        Voice? free = null, weakest = null;
        float lowest = request.Score;
        foreach (var voice in _voices)
        {
            if (!voice.Player.Playing) { free ??= voice; continue; }
            if (SameGroup(voice.Request, request)) return;
            float score = Score(voice.Request.Cue, voice.Player.VolumeLinear);
            if (score < lowest) { lowest = score; weakest = voice; }
        }
        var selected = free ?? weakest;
        if (selected is null) return;
        selected.Player.Stop();
        selected.Request = request;
        var clips = _samples[(int)request.Cue].Clips;
        selected.Player.Stream = clips[(int)((ulong)(request.Seed + request.Tick) % (uint)clips.Length)];
        bool synced = request.Cue is CombatCue.GunnerSpin or CombatCue.GunnerShot;
        selected.Player.PitchScale = synced ? _tickRate / 25f : 1 + (((request.Seed + request.Tick) & 15) - 7) * 0.008f;
        Place(selected, request.Gain);
        selected.Player.Play(request.Cue == CombatCue.GunnerSpin ? Math.Max(0, _tick - request.Tick) / 25f : 0);
    }

    private bool SameGroup(in Request left, in Request right, bool matchTick = true) =>
        left.Cue == right.Cue && left.Position.DistanceSquaredTo(right.Position) <= GroupDistanceSquared &&
        (!matchTick || (left.Cue == CombatCue.GunnerShot
            ? left.Tick == right.Tick
            : Math.Abs(left.Tick - right.Tick) <= Math.Max(1, _tickRate / 25)));

    private void Place(Voice voice, float gain)
    {
        var offset = voice.Request.Position - _listener;
        float pan = offset.Dot(_right) / Math.Max(6, offset.Length());
        voice.Player.Position = _centerPixel + Vector2.Right * (pan * _screenWidth * 0.42f);
        voice.Player.MaxDistance = Math.Max(1, _screenWidth);
        voice.Player.VolumeLinear = Math.Max(0.0001f, gain);
    }

    private float Gain(CombatCue cue, Vector3 position)
    {
        var sample = _samples[(int)cue];
        float relativeDistance = MathF.Sqrt(DistanceSquared(position)) / sample.Range;
        float fade = Math.Max(0, 1 - relativeDistance);
        return sample.Gain * fade * fade;
    }

    private float DistanceSquared(Vector3 position)
    {
        var offset = position - _listener;
        offset.Y *= 0.45f;
        return offset.LengthSquared();
    }

    private float Score(CombatCue cue, float gain) => _samples[(int)cue].Priority + gain;

    private static Vector3 Position(WorldPosition value) => new Vector3(value.X, value.Elevation, value.Y) / WorldPosition.UnitsPerCell;

    private static CombatCue ShotCue(WeaponDefinition weapon, EffectStyle? style) => style?.ShotSound switch
    {
        WeaponShotSound.Rifle => CombatCue.Rifle,
        WeaponShotSound.MachineGun => CombatCue.MachineGun,
        WeaponShotSound.Flame => CombatCue.Flame,
        WeaponShotSound.HeavyGunner => CombatCue.GunnerShot,
        WeaponShotSound.RotaryCannon => CombatCue.RotaryCannon,
        WeaponShotSound.Cannon => CombatCue.Cannon,
        WeaponShotSound.Artillery => CombatCue.Artillery,
        WeaponShotSound.Rocket => CombatCue.Rocket,
        WeaponShotSound.HeavyRocket => CombatCue.HeavyRocket,
        WeaponShotSound.Throw => CombatCue.Throw,
        WeaponShotSound.Beam => CombatCue.Beam,
        _ => weapon.Projectile switch
        {
            ProjectileKind.Cannon => CombatCue.Cannon,
            ProjectileKind.Missile when style?.MountedRocket is not null => CombatCue.HeavyRocket,
            ProjectileKind.Missile => CombatCue.Rocket,
            ProjectileKind.Grenade => CombatCue.Throw,
            _ => style?.SmallArms is not null ? CombatCue.Rifle : CombatCue.Beam
        }
    };
}
