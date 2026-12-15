using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Godot.Rendering;
using OpenWarfareRTS.Samples;

public partial class Sandbox
{
    private void VerifyDrive(UnitCatalog catalog)
    {
        string[] hulls = ["medium-tank-hull", "naval/escort-corvette", "naval/faceted-destroyer"];
        HashSet<Vector4>[] facingFrames = [[], [], []];
        bool reversed = false;
        var tankFrames = GD.Load<SpriteFrames>("res://resources/units/isometric/medium-tank-hull.tres");
        using var reverseSequence = new StringName("travel-0");
        var reverseFrames = Enumerable.Range(0, tankFrames.GetFrameCount(reverseSequence)).Select(i =>
        {
            var texture = (AtlasTexture)tankFrames.GetFrameTexture(reverseSequence, i);
            var size = texture.Atlas.GetSize();
            var region = texture.Region;
            return new Vector4(region.Position.X / size.X, region.Position.Y / size.Y, region.Size.X / size.X, region.Size.Y / size.Y);
        }).ToArray();
        var scenario = new DriveScenario(catalog);
        using var world = scenario.CreateWorld();
        var weapons = new WeaponPose[world.WeaponCount];
        var sprites = new SpriteWorldView(catalog, _manifest.LoadModels());
        AddChild(sprites.Node);
        sprites.SetFlightSurface(scenario.Grid);
        string result = scenario.Verify(world, (poses, tick) => Render(world, poses, tick));
        result += ", " + scenario.VerifyFleetTurns(Render);

        void Render(SimulationWorld simulation, EntityPose[] poses, long tick)
        {
            simulation.CopyWeaponPoses(weapons);
            sprites.Apply(poses, 1, tick, simulation.TickRate, weapons);
            for (int i = 0; i < hulls.Length; i++)
            {
                string path = $"res://assets/units/isometric/{hulls[i]}.png";
                var material = (from node in sprites.Node.GetChildren().OfType<MultiMeshInstance3D>()
                                where node.Multimesh.VisibleInstanceCount == 1
                                let shader = node.Multimesh.Mesh.SurfaceGetMaterial(0) as ShaderMaterial
                                where shader?.GetShaderParameter("sprite_texture").AsGodotObject() is Texture2D texture && texture.ResourcePath == path
                                select shader).Single();
                var frame = material!.GetShaderParameter("uv_rect").AsVector4();
                var pose = poses[i];
                if (i != 0 || pose.Current == pose.Previous && pose.Presentation.PreviousBodyFacing != pose.Presentation.BodyFacing)
                    facingFrames[i].Add(frame);
                if (i == 0 && pose.Current.Y > pose.Previous.Y && pose.Presentation.BodyFacing.Y < 0)
                {
                    if (!reverseFrames.Any(expected => expected.IsEqualApprox(frame)))
                        throw new InvalidOperationException("The isometric tank changed its hull sprite while backing straight.");
                    reversed = true;
                }
            }
        }
        if (!reversed || facingFrames.Any(frames => frames.Count < 2))
            throw new InvalidOperationException("The isometric hulls did not show the pivot and both arcs.");
        GD.Print("OPENRTS_DRIVE_ISOMETRIC:PASS " + result);
    }
}
