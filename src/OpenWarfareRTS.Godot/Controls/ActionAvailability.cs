using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal readonly record struct ActionRecipient(EntityPose Pose, WeaponPose? Mount, WeaponDefinition? Weapon,
    long CooldownUntil = 0, int CooldownTicks = 0, bool AutoAction = false)
{
    public bool Automatic => Mount?.AutoCast ?? AutoAction;
    public long ReadyTick => Mount?.ReadyTick ?? CooldownUntil;
    public int Recovery => Weapon?.CooldownTicks ?? CooldownTicks;
    // Order.Kind can retain a finished ability. Only an active guide with an ability slot blocks another cast.
    public bool Ready(long tick) => ReadyTick <= tick && (Mount is not { } mount ||
        !mount.Busy && !Pose.TerrainStranded && Pose.Guide is not { Kind: UnitActionKind.Ability, Ability: >= 0 });
}

/// <summary>Copy related offsets and cooldown data together. The host refreshes this with its current viewer's poses.</summary>
internal sealed class ActionAvailability
{
    private WeaponPose[] _weapons = [];
    private int _count;
    private readonly Dictionary<(EntityId, int), long> _cooldowns = [];
    private readonly HashSet<uint> _unpowered = [];
    internal long Tick { get; private set; } = -1;
    internal uint Viewer { get; private set; }
    internal int TickRate { get; private set; } = 25;

    internal void Update(FrameExchange.FrameLease frame)
    {
        Tick = frame.Tick;
        Viewer = frame.Viewer;
        TickRate = frame.TickRate;
        _count = frame.Weapons.Length;
        if (_weapons.Length < _count) Array.Resize(ref _weapons, _count);
        frame.Weapons.CopyTo(_weapons);
        _cooldowns.Clear();
        foreach (var cooldown in frame.AbilityCooldowns)
            _cooldowns.Add((cooldown.Actor, cooldown.Ability), cooldown.ReadyTick);
        _unpowered.Clear();
        foreach (var player in frame.Players)
            if (player.LowPower) _unpowered.Add(player.Id);
    }

    internal bool LowPower(uint player) => _unpowered.Contains(player);

    internal WeaponPose? Mounted(UnitDefinition type, EntityPose actor, AbilityDefinition ability) =>
        ActionCard.MountedPose(type, actor, ability, _weapons.AsSpan(0, _count));

    internal ActionRecipient? Recipient(UnitDefinition type, EntityPose actor, string id)
    {
        if (actor.Construction.Active || actor.Carrier != default || actor.Upgrade.Active && type.Movable) return null;
        for (int i = 0; i < type.Abilities.Count; i++)
        {
            var ability = type.Abilities[i];
            if (ability.Id != id) continue;
            if (ability.Kind != AbilityKind.Weapon)
                return new(actor, null, null, _cooldowns.GetValueOrDefault((actor.Id, i)), ability.CooldownTicks,
                    ability.Kind switch
                    {
                        AbilityKind.Build => actor.AutoBuild,
                        AbilityKind.Harvest => actor.Supply.Automatic,
                        _ => false
                    });
            if (actor.TerrainStranded || type.Economy?.DisableWeapons == true && LowPower(actor.Presentation.Owner) ||
                Mounted(type, actor, ability) is not { } mount ||
                !type.MountEnabled(mount.Mount, actor.Upgrade, actor.Submergence.Depth >= 0.75f)) return null;
            return new(actor, mount, type.Weapons[mount.Mount].Weapon);
        }
        return null;
    }

    internal (int Ready, long Remaining, int Duration) Status(IEnumerable<ActionRecipient> actors)
    {
        int count = 0, duration = 0;
        long remaining = 0;
        foreach (var actor in actors)
        {
            if (actor.Ready(Tick)) count++;
            long time = actor.ReadyTick - Tick;
            if (time > 0 && (remaining == 0 || time < remaining))
            {
                remaining = time;
                duration = actor.Recovery;
            }
        }
        return count == 0 ? (count, remaining, duration) : (count, 0, 0);
    }
}
