namespace OpenWarfareRTS.Core.Navigation;

public readonly record struct NavigationGroupMember(EntityId Id, WorldPosition Position, int Index, int UnitType);
