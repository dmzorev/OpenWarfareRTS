using System.Collections.ObjectModel;
using OpenWarfareRTS.Core.Combat;

namespace OpenWarfareRTS.Core;

public enum AmmoConsumption { PerShoot, PerBurst }
public enum AmmoDepletion { None, RequestSupply, ReturnAndStay, ReturnAndResume }

public sealed record AmmoSupplierDefinition(int Radius, int IntervalTicks, int Amount = 1, int ResponseRadius = 0);
public sealed record AmmoPoolDefinition(string Id, int Capacity);

public sealed class AmmoDefinition
{
    public ReadOnlyCollection<AmmoPoolDefinition> Pools { get; }

    public AmmoDefinition(params AmmoPoolDefinition[] pools)
    {
        if (pools.Length is < 1 or > 64 || pools.Any(p => string.IsNullOrWhiteSpace(p.Id) ||
            p.Id.Length > 128 || p.Capacity is < 1 or > 100000) ||
            pools.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != pools.Length)
            throw new ArgumentException("Expected 1–64 unique, named ammo pools with positive capacities.");
        Pools = Array.AsReadOnly(pools.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray());
    }

    internal int Index(string id)
    {
        for (int i = 0; i < Pools.Count; i++) if (Pools[i].Id == id) return i;
        throw new ArgumentException($"Unknown ammo pool '{id}'.");
    }

    internal static void Validate(AmmoDefinition? ammo, AmmoDepletion action, AmmoSupplierDefinition? supplier,
        ArmamentDefinition? armament, bool movable)
    {
        if (!Enum.IsDefined(action) || action != AmmoDepletion.None && ammo is null ||
            !movable && action is AmmoDepletion.ReturnAndResume or AmmoDepletion.ReturnAndStay)
            throw new ArgumentException("Invalid ammo depletion action or missing return service.");
        if (supplier is not null && (supplier.Radius is < 1 or > WorldPosition.MaximumExtent ||
            supplier.IntervalTicks < 1 || supplier.Amount is < 1 or > 100000 ||
            supplier.ResponseRadius is < 0 or > WorldPosition.MaximumExtent ||
            supplier.ResponseRadius > 0 && (supplier.ResponseRadius < supplier.Radius || supplier.Radius < 512)))
            throw new ArgumentException("Invalid ammo supply range, interval or amount.");
        void Check(string? pool, int cost)
        {
            if (pool is null ? cost != 1 : ammo is null || cost < 1 || cost > ammo.Pools[ammo.Index(pool)].Capacity)
                throw new ArgumentException($"Invalid ammo cost or missing pool '{pool}'.");
        }
        if (armament is null) return;
        foreach (var m in armament.Weapons)
        {
            Check(m.AmmoPool, m.AmmoCost);
            if (!Enum.IsDefined(m.AmmoConsumption) || m.AmmoPool is null && m.AmmoConsumption != AmmoConsumption.PerShoot ||
                m.AmmoPool is not null && m.Weapon.Effect == WeaponEffect.Designate)
                throw new ArgumentException("Invalid ammo consumption for mount " + m.Id);
        }
        foreach (var a in armament.Abilities)
        {
            Check(a.AmmoPool, a.AmmoCost);
            if (a.AmmoPool is not null && a.Kind is not (AbilityKind.Recon or AbilityKind.ActiveSonar or AbilityKind.Submerge))
                throw new ArgumentException("Only instant actions can consume ammo directly. Bind weapon abilities on the mount.");
        }
    }
}
