using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;

namespace OpenWarfareRTS.Godot.Rendering;

internal static class ProjectileMesh
{
    // The local axes match the authored models, with -Z pointing out of the nose.
    internal static void AirStores((ColoredMeshBatch Batch, float HalfLength) model, float size,
        Transform3D carrier, FlightSnapshot flight, AmmoSnapshot ammo, WeaponPose channel, WeaponMountDefinition mount)
    {
        if (!flight.Airborne || mount.Outlets is not { Count: > 0 } outlets) return;
        int available = mount.AmmoPool is { } pool && ammo.Count > 0
            ? Math.Min(ammo.Remaining(pool) / mount.AmmoCost, outlets.Count) : outlets.Count;
        if (channel.Reloading) available = Math.Min(available, outlets.Count - 1);
        for (int i = 0; i < available; i++)
        {
            var outlet = outlets[(channel.NextOutlet + i) % outlets.Count];
            var socket = new Vector3(outlet.Right, outlet.Height, -outlet.Forward) / 1024f;
            model.Batch.Add(carrier * socket, Vector3.One * (size / model.HalfLength), carrier.Basis, Colors.White);
        }
    }

    // Hold the aircraft's pace during the unpowered frames. Fade the correction out on
    // the published path, including short flights where the target is already close.
    internal static void Separate(in ProjectilePose shot, int delay, int speed, FlightDefinition flight, long tick,
        ref Vector3 previous, ref Vector3 current)
    {
        if (shot.Departure.Tick <= 0 || shot.LaunchProjection is not { Origin: not null } anchor) return;
        bool diving = delay == 0 && flight.AttackAltitude.HasValue;
        if (!diving && delay == 0) return;
        int age = (int)(tick - shot.Departure.Tick);
        int hold = diving ? 3 : delay;
        if (age <= 0 || age > hold + 4) return;
        var body = shot.Departure.BodyFacing;
        var nose = new Vector3(body.X, 0, body.Y).Normalized();
        previous += Offset(age - 1, anchor.PreviousWeight);
        current += Offset(age, anchor.CurrentWeight);

        Vector3 Offset(int elapsed, float remaining)
        {
            float fade = (1 - Mathf.SmoothStep(hold, hold + 4, elapsed)) * Mathf.SmoothStep(0, 0.6f, remaining);
            // During a diving pass the initial horizontal tracking samples should follow the pitched wing.
            if (diving) return Vector3.Down * (Math.Min(elapsed, hold) * speed / 1024f * 0.25f * fade);
            float fall = Math.Min(1, (float)elapsed / delay);
            float lag = (speed - flight.Speed) * delay * fall / 1024f;
            return (Vector3.Down * (0.32f * fall * fall) - nose * lag) * fade;
        }
    }

    // Both renderers use the same release sample, even after the carrier turns or disappears.
    internal static Transform3D Drop(in ProjectilePose shot, Vector3 socket, Vector3 previous, Vector3 current,
        float alpha, double time, bool tumble)
    {
        var anchor = shot.LaunchProjection!.Value;
        var body = shot.Departure.BodyFacing;
        var nose = new Vector3(body.X, 0, body.Y).Normalized();
        if (nose == Vector3.Zero) nose = Vector3.Forward;
        var basis = Basis.LookingAt(nose, Vector3.Up);
        float age = Math.Max(0, (float)(time - shot.Departure.Tick - 1));
        float weight = Mathf.Lerp(anchor.PreviousWeight, anchor.CurrentWeight, alpha);
        var point = previous.Lerp(current, alpha);
        // The socket correction is already applied. Ease the descent while retaining the impact endpoint.
        point.Y = Mathf.Lerp(point.Y, socket.Y, weight * 0.78f);
        if (tumble)
            basis *= new Basis(new Vector3(1, 0.3f, 0.4f).Normalized(), age * 0.24f);
        else
        {
            var tangent = current - previous;
            tangent.Y *= 1.78f - 1.56f * weight;
            if (tangent.LengthSquared() > 0.000001f)
            {
                var forward = nose.Slerp(tangent.Normalized(), Mathf.SmoothStep(0, 3, age));
                basis = Basis.LookingAt(forward, basis.X.Cross(forward).Normalized());
            }
        }
        return new(basis, point);
    }

    internal static (ColoredMeshBatch Batch, float HalfLength) Load(string path)
    {
        var asset = GD.Load<PackedScene>(path) ?? throw new ArgumentException("Missing projectile model: " + path);
        var root = asset.Instantiate<Node3D>();
        try
        {
            var instances = root.FindChildren("*", "MeshInstance3D", recursive: true, owned: false);
            var instance = root as MeshInstance3D ?? (instances.Count == 1 ? (MeshInstance3D)instances[0] : null);
            if (instance?.Mesh is not { } mesh || instances.Count > 1 ||
                !instance.Transform.IsEqualApprox(Transform3D.Identity) || !root.Transform.IsEqualApprox(Transform3D.Identity))
                throw new ArgumentException("Projectile model requires one identity-transformed mesh: " + path);
            var bounds = mesh.GetAabb();
            float halfLength = -bounds.Position.Z;
            if (halfLength <= 0 || MathF.Abs(bounds.End.Z - halfLength) > 0.025f)
                throw new ArgumentException("Projectile model must be centered along its length: " + path);
            return (new ColoredMeshBatch(mesh, path.GetFile().GetBaseName(), preserveMaterials: true), halfLength);
        }
        finally { root.Free(); }
    }
}
