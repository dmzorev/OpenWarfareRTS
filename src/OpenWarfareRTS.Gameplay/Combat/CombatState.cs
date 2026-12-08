namespace OpenWarfareRTS.Core.Combat;

internal struct WeaponState
{
    public EntityId Target, ChargingTarget;
    public long ReadyTick, FireAtTick;
    public int BurstRemaining, NextOutlet;
    public bool AutoCast;
    public bool Aiming; // Derived during the combat phase for the published pose.
    public FacingDirection PreviousFacing, Facing;
    public AnimationPlayback Animation;
}

internal struct CombatState(UnitDefinition definition)
{
    public WeaponState[] Weapons = definition.Weapons.Select(_ => new WeaponState
    {
        Facing = FacingDirection.North, PreviousFacing = FacingDirection.North,
        Animation = AnimationPlayback.None
    }).ToArray();
    public long WeaponReadyTick;
}
