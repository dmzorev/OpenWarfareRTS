using OpenWarfareRTS.Core.Presentation;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Combat;

namespace OpenWarfareRTS.Godot.Rendering;

// Both views use the same tool for the duration of a task.
internal readonly record struct RiggerWork(string Clip, double Phase)
{
    internal string Sequence => Clip switch { "Build" => "build", "Weld" => "weld", _ => "scan" };
    internal string Socket => Clip switch { "Build" => "BuildBeam", "Weld" => "WelderTip", _ => "ScannerEye" };
    internal bool Emits => Phase is >= 0.25 and < 0.76;

    internal static EntityId Target(in EntityPose actor, ReadOnlySpan<WeaponPose> weapons, long tick)
    {
        if (actor.Carrier != default || actor.Previous != actor.Current) return default;
        if (actor.Order is { Phase: OrderPhase.Engaging, Kind: UnitActionKind.Build or UnitActionKind.UpgradeSupport or UnitActionKind.Capture })
            return actor.Order.Target;
        // The repair channel can be auto-cast without a repair order.
        if (actor.WeaponCount < 2 || actor.WeaponOffset + actor.WeaponCount > weapons.Length) return default;
        var main = weapons[actor.WeaponOffset];
        if (main.WindupEndTick > tick || main.Animation.DurationTicks > 0 && main.Animation.IsActive(tick)) return default;
        return weapons[actor.WeaponOffset + 1].Target;
    }

    internal static RiggerWork? Sample(in EntityPose actor, in EntityPose target, double time, int rate)
    {
        if (actor.Order is { Phase: OrderPhase.Engaging, Kind: UnitActionKind.Build or UnitActionKind.UpgradeSupport })
        {
            // A builder contributes two work units per tick to foundations and one to upgrades.
            var (work, required, perTick) = actor.Order.Kind == UnitActionKind.Build
                ? (target.Construction.Work, target.Construction.Required, 2)
                : (target.Upgrade.Work, target.Upgrade.Required, 1);
            if (required <= 0) return null; // The order can outlive the project by one tick.
            int cycles = Math.Max(1, (int)Math.Round(required / (perTick * rate * 2.4)));
            return new("Build", (double)work / required * cycles % 1);
        }
        double seconds = Math.Max(0, time - Math.Max(actor.Presentation.Body.StartTick, actor.Guide?.StartedTick ?? 0)) / rate;
        return actor.Order is { Phase: OrderPhase.Engaging, Kind: UnitActionKind.Capture }
            ? new("Scan", seconds % 2 / 2) : new("Weld", seconds % 2.2 / 2.2);
    }
}

// One shared batch per view, independent of the number of builders.
internal sealed class RiggerBeams(Node3D root, bool sprites = false)
{
    private ColoredMeshBatch? _batch;

    internal void Clear() => _batch?.Clear();
    internal void Publish() => _batch?.Publish();

    internal void Draw(RiggerWork work, Vector3 start, Vector3 target, float scale, bool exactTarget = false)
    {
        if (_batch is null)
        {
            _batch = new(new BoxMesh { Size = Vector3.One }, "RiggerBeams", new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                NoDepthTest = sprites, RenderPriority = 4
            });
            root.AddChild(_batch.Node);
        }
        bool scan = work.Clip == "Scan";
        Color color = work.Clip == "Weld" ? new(1, .53f, .14f) : new(.15f, .91f, 1);
        var side = (target - start).Cross(Vector3.Up).Normalized() * scale;
        var end = exactTarget ? target :
            target + Vector3.Up * (.47f * scale) + side * (.24f * MathF.Sin((float)work.Phase * MathF.Tau * 2));
        Segment(start, end, scan ? .013f : .033f);
        if (scan)
        {
            Segment(start, end - side * .22f, .012f);
            Segment(start, end + side * .22f, .012f);
            Segment(end - side * .22f, end + side * .22f, .02f);
        }
        else _batch.Add(end, Vector3.One * (.085f * scale), Basis.Identity, color.Lightened(.5f));

        void Segment(Vector3 from, Vector3 to, float width)
        {
            var vector = to - from;
            if (vector.LengthSquared() < 1e-6f) return;
            _batch.Add((from + to) * .5f, new Vector3(width * scale, width * scale, vector.Length()),
                new Basis(new Quaternion(Vector3.Back, vector.Normalized())), color);
        }
    }
}
