using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Samples;

internal static class RiggerVerification
{
    internal static void Check(UnitCatalog catalog, string id, string recipe, Node root,
        Func<EntityPose[], WeaponPose[], long, int, string> draw)
    {
        const int cell = WorldPosition.UnitsPerCell;
        using var world = new SimulationWorld(catalog.Units, 24 * cell, 16 * cell, navigationGrid: new(24, 16),
            players: [new(1, "Blue", 5000)]);
        int type = catalog.Units.ToList().FindIndex(u => u.Id == id);
        var actor = world.AddInitialUnit(type, new(3 * cell, 8 * cell), 1);
        world.Step([new(1, 1, 1, CommandKind.PlanConstruction, actor, new(6 * cell, 8 * cell), Action: recipe)]);
        bool sawBuildBeam = false;
        var poses = new EntityPose[2];
        var weapons = new WeaponPose[2];
        int Beams() => root.GetNodeOrNull<MultiMeshInstance3D>("RiggerBeams")?.Multimesh.VisibleInstanceCount ?? 0;
        for (; world.Tick <= 700; world.Step())
        {
            if (world.Count != 2) continue;
            world.CopyPoses(poses);
            world.CopyWeaponPoses(weapons);
            string clip = draw(poses, weapons, world.Tick, world.TickRate);
            int beams = Beams();
            if (!poses.Any(p => p.Construction.Active))
            {
                if (!sawBuildBeam || beams != 0)
                    throw new InvalidOperationException($"{id} build beam missing or still active after completion.");
                CheckToolChanges();
                GD.Print($"{id} verified: build and upgrade manipulator, capture scanner, repair welder, beam cleanup.");
                return;
            }
            if (clip is "Scan" or "Weld" || beams != 0 && (clip != "Build" || beams != 2))
                throw new InvalidOperationException($"{id} construction at {world.Tick}: {clip}, {beams} beam instances.");
            sawBuildBeam |= beams == 2;
        }
        throw new InvalidOperationException($"{id} construction timed out.");

        void CheckToolChanges()
        {
            // Reuse the completed site's poses to test the renderers independently of available upgrade recipes.
            int i = poses[0].Id == actor ? 0 : 1;
            var worker = poses[i];
            var site = poses[1 - i];
            int repair = worker.WeaponOffset + 1;
            CheckTool(UnitActionKind.Capture, "Scan", 4);
            CheckTool(UnitActionKind.UpgradeSupport, "Build", 2);
            CheckTool(UnitActionKind.Repair, "Weld", 2);
            CheckTool(UnitActionKind.Stop, null, 0);

            void CheckTool(UnitActionKind kind, string? expected, int count)
            {
                var target = kind == UnitActionKind.Stop ? default : site.Id;
                poses[i] = worker with
                {
                    Previous = worker.Current,
                    Order = new(kind, OrderPhase.Engaging, default, target, 0, 0),
                    Guide = new(kind, world.Tick, site.Current, target)
                };
                poses[1 - i] = site with { Upgrade = kind == UnitActionKind.UpgradeSupport
                    ? new(null, "test", 1, world.TickRate, 2 * world.TickRate) : default };
                weapons[repair] = weapons[repair] with { Target = kind == UnitActionKind.Repair ? target : default };
                string clip = draw(poses, weapons, world.Tick + world.TickRate, world.TickRate);
                if (expected != null && clip != expected || Beams() != count)
                    throw new InvalidOperationException($"{id} {kind}: {clip}, {Beams()} beam instances.");
            }
        }
    }
}
