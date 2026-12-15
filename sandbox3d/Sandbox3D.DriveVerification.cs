using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Samples;

public partial class Sandbox3D
{
    private void AddDriveWater() => AddWaterPlane(new(DriveScenario.Width, DriveScenario.Depth - DriveScenario.Shore),
        new(DriveScenario.Width / 2f, 0, (DriveScenario.Depth + DriveScenario.Shore) / 2f));

    private void AddWaterPlane(Vector2 size, Vector3 surface)
    {
        AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh
            {
                Size = size,
                Material = new StandardMaterial3D
                {
                    AlbedoColor = new("#315c75"), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
                }
            },
            Position = surface + Vector3.Up * 0.01f
        });
    }

    private void VerifyDrive(DriveScenario scenario)
    {
        using var world = scenario.CreateWorld();
        var weapons = new WeaponPose[world.WeaponCount];
        string result = scenario.Verify(world, (poses, tick) => Render(world, poses, tick));
        result += ", " + scenario.VerifyFleetTurns(Render);

        void Render(SimulationWorld simulation, EntityPose[] poses, long tick)
        {
            simulation.CopyWeaponPoses(weapons);
            UpdateActors(poses, weapons, 1, tick, simulation.TickRate);
            foreach (var pose in poses)
            {
                var node = _actors[pose.Id].Node;
                var facing = pose.Presentation.BodyFacing;
                var expected = new Vector3(facing.X, 0, facing.Y).Normalized();
                Check(node.Position.IsEqualApprox(Display(pose.Current)) && node.Basis.Z.Dot(expected) > 0.999f,
                    $"3D actor {pose.Id} lost its accepted position or heading at tick {tick}.");
                if (pose.Id.Value != 1)
                {
                    var bow = (Node3D)node.FindChild("TurretSocket", recursive: true, owned: false);
                    Check((bow.GlobalPosition - node.GlobalPosition).Dot(expected) > 0, "The ship model faces astern.");
                }
                else if (pose.Current != pose.Previous)
                {
                    var animation = (AnimationPlayer)node.FindChild("AnimationPlayer", recursive: true, owned: false);
                    float travel = (Display(pose.Current) - Display(pose.Previous)).Dot(expected);
                    Check(animation.SpeedScale * travel > 0, "Tank tracks animate against the direction of travel.");
                }
            }
        }
        GD.Print("Sandbox3D drive verified: " + result);
    }
}
