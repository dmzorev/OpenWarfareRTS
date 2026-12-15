using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;

public partial class Sandbox3D
{
    private sealed record PackModel(UnitDefinition Unit, WeaponMountDefinition Mount, PackedScene Scene, RecoilStyle Recoil)
    {
        public static PackModel Load(UnitDefinition type, WeaponMountDefinition mount, EffectCatalog effects, ActorScenes scenes, float units)
        {
            string path = mount.Weapon.Id switch
            {
                "exo-lance" => "res://assets/infantry/lance.glb",
                "exo-plasma" => "res://assets/infantry/bastion.glb",
                _ => throw new InvalidOperationException($"Unknown backpack for {mount.Weapon.Id}.")
            };
            return new(type, mount, scenes.Load(path, units),
                effects.Weapons[mount.Weapon.Id].Recoil ?? throw new InvalidOperationException($"Missing recoil for {path}."));
        }
    }

    // Only the pack is replaced when the operator upgrades. Both kits share the chest socket.
    private sealed class PackView
    {
        public PackModel Model { get; }
        public Node3D Root { get; }
        public long ReleaseTick { get; private set; } = -1;
        public Vector3 ReleaseOffset { get; private set; }

        private readonly Skeleton3D _skeleton;
        private readonly int _chest;
        private readonly Node3D _swivel, _shell, _flash;
        private long _start;
        private string? _clip;

        public PackView(Node3D visual, PackModel model)
        {
            Model = model;
            _skeleton = visual.GetNode<Skeleton3D>("Frame/Skeleton3D");
            _chest = _skeleton.FindBone("Chest");
            Root = model.Scene.Instantiate<Node3D>();
            _skeleton.AddChild(Root);
            _swivel = (Node3D)Root.FindChild("Swivel", true, false);
            _shell = _swivel.GetNode<Node3D>("Shell");
            _flash = _shell.GetNode<Node3D>("Flash");
        }

        public void Apply(AnimationPlayer player, WeaponPose channel, bool moving, bool firing,
            long tick, float alpha, int tickRate, float bodyHeading)
        {
            const double tap = 18.0 / 30;
            bool preparing = channel.WindupEndTick > tick;
            string clip = moving ? "MixRunLowReady" : preparing || firing ? "ConsoleFire" : "MixIdle";
            if (_clip != clip)
            {
                _clip = clip;
                _start = tick;
                player.Play(clip, 0, 0);
            }
            double now = tick + (double)alpha;
            double age = now - channel.Animation.StartTick;
            double seconds = clip != "ConsoleFire"
                ? (now - _start) / tickRate * (moving ? 0.95 : 1) % player.CurrentAnimationLength
                : preparing ? tap * Math.Clamp(1 - (channel.WindupEndTick - now) / Model.Mount.Weapon.WindupTicks, 0, 1)
                : tap + (player.CurrentAnimationLength - tap) * Math.Clamp(age / channel.Animation.DurationTicks, 0, 1);
            player.Seek(seconds, update: true);
            Root.Transform = _skeleton.GetBoneGlobalPose(_chest);
            var facing = channel.Facing;
            var previous = channel.PreviousFacing == default ? facing : channel.PreviousFacing;
            float heading = facing == default || moving ? bodyHeading :
                Mathf.LerpAngle(Mathf.Atan2(previous.X, previous.Y), Mathf.Atan2(facing.X, facing.Y), alpha);
            var local = Root.Basis.Inverse() * Vector3.Back.Rotated(Vector3.Up, heading - bodyHeading);
            _swivel.Rotation = new(0, Mathf.Atan2(local.X, local.Z), 0);
            _shell.Position = firing ? Vector3.Forward * Model.Recoil.Displacement(age / tickRate) : Vector3.Zero;
            if (firing && channel.Animation.StartTick != ReleaseTick)
            {
                // Both the flash and projectile projection use the same pre-recoil socket.
                ReleaseTick = channel.Animation.StartTick;
                ReleaseOffset = (Root.Transform * _swivel.Transform * _flash.Position)
                    .Rotated(Vector3.Up, bodyHeading);
            }
        }
    }
}
