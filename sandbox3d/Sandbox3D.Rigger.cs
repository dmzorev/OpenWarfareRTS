using OpenWarfareRTS.Core.Presentation;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private readonly List<ActorView> _riggers = [];
    private RiggerBeams _riggerBeams = null!;

    private void UpdateRiggers(ReadOnlySpan<WeaponPose> weapons, long tick, float alpha, int rate)
    {
        _riggerBeams.Clear();
        foreach (var actor in _riggers)
        {
            var pose = actor.Pose;
            var id = RiggerWork.Target(pose, weapons, tick);
            var view = actor.Rigger!;
            if (id != default && _displayed.Contains(id) && _actors.TryGetValue(id, out var target) &&
                RiggerWork.Sample(pose, target.Pose, tick + (double)alpha, rate) is { } work)
            {
                var delta = target.Node.Position - actor.Node.Position;
                actor.Node.Basis = new Basis(Vector3.Up, Mathf.Atan2(delta.X, delta.Z));
                view.Work(work, target.Node.Position, _riggerBeams);
            }
            else view.MoveOrFire(pose, actor.Model.ActiveChannel(pose, weapons), tick, alpha, rate);
        }
        _riggerBeams.Publish();
    }

    private sealed class RiggerView(Node3D visual, AnimationPlayer player, WeaponDefinition carbine)
    {
        private readonly Skeleton3D _skeleton = visual.GetNode<Skeleton3D>("Frame/Skeleton3D");
        private string? _clip;
        private int _socket;

        public void Work(RiggerWork work, Vector3 target, RiggerBeams beams)
        {
            if (_clip != work.Clip) _socket = _skeleton.FindBone(work.Socket);
            Sample(work.Clip, work.Phase);
            if (work.Emits)
                beams.Draw(work, _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(_socket).Origin), target, 1);
        }

        public void MoveOrFire(in EntityPose actor, WeaponPose channel, long tick, float alpha, int rate)
        {
            bool moving = actor.Current != actor.Previous;
            double now = tick + (double)alpha;
            const double release = 10.0 / 36;
            if (!moving && channel.WindupEndTick > tick)
                Sample("Fire", release * Math.Clamp(1 - (channel.WindupEndTick - now) / carbine.WindupTicks, 0, 1));
            else if (!moving && channel.Animation.DurationTicks > 0 && channel.Animation.IsActive(tick))
                Sample("Fire", release + (1 - release) * Math.Clamp((now - channel.Animation.StartTick) / channel.Animation.DurationTicks, 0, 1));
            else
                Sample(moving ? "MixRunLowReady" : "MixIdle",
                    Math.Max(0, now - actor.Presentation.Body.StartTick) / rate / (moving ? .6 : 3) % 1);
        }

        private void Sample(string clip, double phase)
        {
            if (_clip != clip)
            {
                _clip = clip;
                player.Play(clip, 0, 0);
            }
            player.Seek(phase * player.CurrentAnimationLength, update: true);
        }
    }
}
