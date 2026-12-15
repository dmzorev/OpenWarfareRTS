using OpenWarfareRTS.Core.Combat;

namespace OpenWarfareRTS.Core;

internal sealed class AmmoServiceState
{
    internal int ReloadWork;
    internal long RequestedAt;
    internal bool Requested => RequestedAt > 0;
    internal EntityId Supplier;
}

internal static class AmmoService
{
    // Do not leave in the middle of a paid burst. A remainder below every consumer's
    // minimum cost is exhausted too. Pools with no built-in consumer may be used by mods.
    internal static bool Depleted(UnitDefinition type, AmmoState ammo, WeaponState[] weapons)
    {
        var pools = type.Ammo!.Pools;
        for (int p = 0; p < pools.Count; p++)
        {
            var pool = pools[p];
            int remaining = ammo.Remaining(pool.Id);
            bool bound = false;
            for (int i = 0; i < type.Weapons.Count; i++)
            {
                var mount = type.Weapons[i];
                if (mount.AmmoPool != pool.Id) continue;
                if (remaining >= mount.AmmoCost || mount.AmmoConsumption == AmmoConsumption.PerBurst &&
                    weapons[i].BurstRemaining > 0) return false;
                bound = true;
            }
            for (int i = 0; i < type.Abilities.Count; i++)
            {
                var action = type.Abilities[i];
                if (action.AmmoPool != pool.Id) continue;
                if (remaining >= action.AmmoCost) return false;
                bound = true;
            }
            if (!bound && remaining > 0) return false;
        }
        return true;
    }

    internal static bool AdvanceReload(AmmoState ammo, AmmoServiceState service, int interval)
    {
        if (ammo.Full) return true;
        if (++service.ReloadWork < interval) return false;
        service.ReloadWork = 0;
        ammo.RefillAll(1);
        return ammo.Full;
    }
}
