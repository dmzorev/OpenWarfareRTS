namespace OpenWarfareRTS.Core.Navigation;

/// <summary>
/// A player-built transit link. This is distinct from a topological zone/gate portal:
/// it is a gameplay edge with an owner/network and an explicit traversal cost.
/// </summary>
public sealed record TransitPortalLink(uint Owner, string Network, int EntryCell, int ExitCell, long Cost, bool Open = true);
