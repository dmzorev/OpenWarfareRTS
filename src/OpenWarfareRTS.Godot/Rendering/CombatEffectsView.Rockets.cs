using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Godot.Rendering;

public sealed partial class CombatEffectsView
{
    private const uint ProjectileLightingLayer = 1u << 19;

    private readonly bool _hasMountedRockets;
    private readonly RocketSmokeView _smoke = new();
    private long _lastSmokeTick = -1;

    private void ApplyMountedRockets(ReadOnlySpan<EntityPose> actors, ReadOnlySpan<WeaponPose> weapons, long tick, float alpha, Vector3 eye, bool relief, float surface)
    {
        foreach (var actor in actors)
        {
            var mounts = _units.Units[actor.UnitType].Weapons;
            foreach (var channel in weapons.Slice(actor.WeaponOffset, actor.WeaponCount))
            {
                if (channel.Reloading && !actor.Flight.Airborne) continue;
                var weapon = mounts[channel.Mount].Weapon;
                if (weapon.Effect == WeaponEffect.Designate) continue;
                var style = Style(actor.UnitType, channel.Mount);
                if (style.AirLaunchDelayTicks.HasValue)
                {
                    var centerPoint = Position(actor.Previous).Lerp(Position(actor.Current), alpha);
                    if (!relief && _units.Units[actor.UnitType].Flight?.Mode == FlightMode.Hover)
                        centerPoint.Z -= SpriteWorldView.HoverLift(centerPoint.Y - _overlayOffset.Y, surface);
                    var body = actor.Presentation;
                    float yaw = SpriteWorldView.Angle(body.PreviousBodyFacing, body.BodyFacing, alpha);
                    ProjectileMesh.AirStores(_projectileModels[style.ProjectileModel!], (float)style.Size,
                        new(new Basis(Vector3.Up, -yaw), centerPoint), actor.Flight, actor.Ammo, channel, mounts[channel.Mount]);
                    continue;
                }
                if (channel.Reloading || style.MountedRocket is not { } mount) continue;
                float phase = channel.WindupEndTick > 0 && weapon.WindupTicks > 0
                    ? Mathf.SmoothStep(0, 1, 1 - (channel.WindupEndTick - tick - alpha) / weapon.WindupTicks) : 0;
                var view = actor.Presentation;
                var (direction, center) = MountedRocket(actor.UnitType, channel.Mount, mount,
                    Position(actor.Previous).Lerp(Position(actor.Current), alpha),
                    SpriteWorldView.Angle(view.PreviousBodyFacing, view.BodyFacing, alpha),
                    SpriteWorldView.Angle(channel.PreviousFacing, channel.Facing, alpha), phase, (float)style.Size, actor.Id);
                ProjectileVisual(style, center, direction, eye);
            }
        }
    }

    private (Vector3 Direction, Vector3 Center) MountedRocket(int unit, int mountIndex, MountedRocketStyle style,
        Vector3 position, float body, float mount, float phase, float halfLength, EntityId actor)
    {
        float yaw = style.FollowsBody ? body : mount;
        // A mounted projectile pivots around its tail until departure.
        var socket = MountVisual(unit, mountIndex, body, yaw, spatialOnly: true);
        if (socket is { } local) yaw = local.Angle;
        var horizontal = new Vector3(MathF.Sin(yaw), 0, -MathF.Cos(yaw));
        var tailOffset = socket is { } anchor ? anchor.Point :
            new Vector3(MathF.Sin(body), 0, -MathF.Cos(body)) * (float)style.ChassisOffset +
            horizontal * (float)style.TailOffset + Vector3.Up * (float)style.Height;
        float pitch = Mathf.DegToRad((float)style.LaunchPitch * phase);
        var direction = horizontal * MathF.Cos(pitch) + Vector3.Up * MathF.Sin(pitch);
        return (direction, position + tailOffset * ModelScale(unit, actor) + direction * halfLength);
    }

    internal (Vector3 Direction, Vector3 Center)? LaunchVisual(int unit, int mount, ProjectileDeparture launch, EffectStyle style, Vector3 direction)
    {
        // A single shared outlet can stage a whole sprite sequence. Use its authored visual anchor.
        var armament = _units.Units[unit].Weapons[mount];
        if (armament.Outlets is { Count: > 0 } outlets &&
            (outlets.Count != 1 || armament.OutletCycle != OutletCycle.PerBurst ||
             LaunchAnimation(unit, mount)?.LaunchLocal is null)) return null;
        float body = SpriteWorldView.Angle(launch.BodyFacing, launch.BodyFacing, 1);
        float weapon = SpriteWorldView.Angle(launch.MountFacing, launch.MountFacing, 1);
        var origin = Position(launch.Origin);
        if (style.MountedRocket is { } rocket)
            return MountedRocket(unit, mount, rocket, origin, body, weapon, 1, (float)style.Size, launch.Source);
        if (LaunchAnimation(unit, mount) is { LaunchLocal: { } local } animation)
        {
            var model = _models[unit]!;
            var part = model.Parts.First(p => animation.Parts.Contains(p.Id));
            float angle = (animation.Facing ?? part.Facing) == ModelFacing.Body ? body : weapon;
            if (part.Facings > 1)
            {
                float step = MathF.Tau / part.Facings;
                angle = MathF.Floor(Mathf.PosMod(angle, MathF.Tau) / step + 0.5f) * step;
            }
            var offset = new Vector2((float)local.X, (float)local.Z).Rotated(angle);
            float height = (float)(local.Y + model.PartHeight(model.Parts.IndexOf(part)));
            return (direction, origin + new Vector3(offset.X, height, offset.Y) * ModelScale(unit, launch.Source));
        }
        var socket = MountVisual(unit, mount, body, weapon, spatialOnly: false);
        return socket is { } anchor ? (direction, origin + anchor.Point * ModelScale(unit, launch.Source)) : null;
    }

    private float ModelScale(int unit, EntityId actor) =>
        (float)((_models[unit]?.Scale ?? 1) * (ObjectScales?.GetValueOrDefault(actor, 1) ?? 1));

    private ModelAnimation? LaunchAnimation(int unit, int mount) =>
        _models[unit]?.Animations.GetValueOrDefault(_units.Units[unit].Weapons[mount].Animation);

    private (Vector3 Point, float Angle)? MountVisual(int unit, int mount, float body, float weapon, bool spatialOnly)
    {
        if (_models[unit] is not { } model) return null;
        var mountId = _units.Units[unit].Weapons[mount].Id;
        Span<Vector2> pivots = stackalloc Vector2[model.Parts.Count];
        Span<float> angles = stackalloc float[model.Parts.Count];
        for (int i = 0; i < model.Parts.Count; i++)
        {
            var part = model.Parts[i];
            var facing = part.Mount == mountId && !spatialOnly ? LaunchAnimation(unit, mount)?.Facing ?? part.Facing : part.Facing;
            float angle = facing == ModelFacing.Body ? body : weapon;
            if (part.Facings > 1)
            {
                float step = MathF.Tau / part.Facings;
                angle = MathF.Floor(Mathf.PosMod(angle, MathF.Tau) / step + 0.5f) * step;
            }
            angles[i] = angle;
            var offset = new Vector2((float)part.OffsetX, (float)part.OffsetY);
            pivots[i] = part.Parent < 0 ? offset.Rotated(body) : pivots[part.Parent] + offset.Rotated(angles[part.Parent]);
            if (part.Mount != mountId) continue;
            float height = (float)model.PartHeight(i);
            if (part.MuzzleLocal is { } localMuzzle)
            {
                var tip = pivots[i] + new Vector2((float)localMuzzle.X, (float)localMuzzle.Z).Rotated(angle);
                return (new Vector3(tip.X, height + (float)localMuzzle.Y, tip.Y), angle);
            }
            if (spatialOnly || part.Muzzle is not { } point) continue;
            var local = new Vector2((float)((point.X - part.PivotX) * part.Width), (float)((point.Y - part.PivotY) * part.Height));
            float drawAngle = (part.Facings == 0 ? angle : 0) + Mathf.DegToRad((float)part.SpriteRotation);
            var muzzle = pivots[i] + local.Rotated(drawAngle);
            return (new Vector3(muzzle.X, height, muzzle.Y), angle);
        }
        return null;
    }

    private void AddProjectileModel(string path)
    {
        var model = ProjectileMesh.Load(path);
        model.Batch.Node.Layers = ProjectileLightingLayer;
        _projectileModels.Add(path, model);
        Node.AddChild(model.Batch.Node);
    }

    private void AddProjectileLight(Vector3 rotation, float energy) => Node.AddChild(new DirectionalLight3D
    {
        RotationDegrees = rotation, LightEnergy = energy, LightCullMask = ProjectileLightingLayer
    });

    private void ProjectileVisual(EffectStyle style, Vector3 point, Vector3 direction, Vector3 eye)
    {
        if (style.ProjectileModel is { } model)
        {
            var (mesh, halfLength) = _projectileModels[model];
            mesh.Add(point, Vector3.One * ((float)style.Size / halfLength), PitchBasis(direction, Vector3.Up), Colors.White);
            return;
        }
        var (batch, aspect, radial) = _projectileSprites[style.ProjectileTexture!];
        float length = 2 * (float)style.Size;
        if (radial) batch.Add(point, Vector3.One * length, Basis.Identity, Colors.White);
        else batch.Add(point, new(length * aspect, 1, length), PitchBasis(direction, eye), Colors.White);
    }

    private static Basis PitchBasis(Vector3 flight, Vector3 eye)
    {
        if (flight == Vector3.Zero) flight = Vector3.Forward;
        var right = flight.Cross(Vector3.Up);
        if (MathF.Abs(flight.Y) > 0.001f)
        {
            var screenRight = flight.Cross(eye);
            if (screenRight.LengthSquared() > 0.0001f) right = screenRight;
        }
        right = right.LengthSquared() > 0.0001f ? right.Normalized() : Vector3.Right;
        return new(right, right.Cross(flight), -flight);
    }
}
