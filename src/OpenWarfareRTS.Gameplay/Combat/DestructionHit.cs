namespace OpenWarfareRTS.Core.Combat;

/// <summary>Presentation of the largest damage contribution in the tick of destruction.</summary>
public readonly record struct DestructionHit(long Damage, ProjectileKind Projectile, bool Direct, FacingDirection Direction,
    WorldPosition? Contact);
