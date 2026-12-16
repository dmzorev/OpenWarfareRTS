using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Combat;

namespace OpenWarfareRTS.Godot.Rendering;

public enum FogDisplayStyle { Exact, Circles, Compare, Soft }

public enum ImpactSurface { Suppressed, Neutral, Air, Dust, Mud, Stone, Water, Metal, SoftTarget }

/// <summary>Shared material selection for effects and audio, independent of the renderer.</summary>
public static class ImpactMaterials
{
    public static ImpactSurface SurfaceOf(UnitCatalog catalog, ImpactContact? contact)
    {
        if (contact is not { } hit) return ImpactSurface.Neutral;
        if (hit.UnitType is { } unit && (uint)unit < (uint)catalog.Units.Count)
        {
            var target = catalog.Units[unit];
            return target.Armor switch
            {
                "Light" or "Mechanical" or "Missile" => ImpactSurface.Metal,
                "Building" => ImpactSurface.Stone,
                "Living" => ImpactSurface.SoftTarget,
                _ when target.Flight is not null || target.Locomotor.Id is "vehicle" or "wheeled" or "tracked" or "tracked-tank"
                    || target.Locomotor.Id.StartsWith("naval", StringComparison.Ordinal) => ImpactSurface.Metal,
                _ when target.Footprint is not null => ImpactSurface.Stone,
                _ => ImpactSurface.SoftTarget
            };
        }
        if (hit.Airborne) return ImpactSurface.Air;
        var names = catalog.Locomotion?.Terrains;
        var terrain = hit.Terrain is { } index && names is not null && index < names.Count ? names[index] : null;
        return terrain switch
        {
            "water" => ImpactSurface.Water,
            "mud" or "swamp" => ImpactSurface.Mud,
            "road" or "concrete" or "mountains" or "very-steep-slope" => ImpactSurface.Stone,
            _ => ImpactSurface.Dust
        };
    }
}
