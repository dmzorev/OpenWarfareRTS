namespace OpenWarfareRTS.Core.Combat;

/// <summary>Actual contact captured at impact, before the victim can be removed or terrain can change.</summary>
public readonly record struct ImpactContact(WorldPosition Position, EntityId Entity = default, int? UnitType = null,
    byte? Terrain = null, bool Airborne = false);
