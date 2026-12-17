namespace OpenWarfareRTS.Core.Combat;

/// <summary>One conditional contribution. Null filters are unconstrained, percentages are relative to the base.</summary>
public sealed record WeaponBonus(string Id, TargetCategories? Targets = null, bool? RadarTracked = null,
    bool? SourceJammed = null, bool? TargetJammed = null, bool? SourceMoving = null, bool? TargetMoving = null,
    ConditionRequirement? SourceCondition = null, ConditionRequirement? TargetCondition = null,
    int RangePercent = 100, int ScatterPercent = 100, int DamagePercent = 100, int ReloadPercent = 100)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 128 ||
            RangePercent is < 1 or > 1000 || ScatterPercent is < 0 or > 1000 ||
            DamagePercent is < 0 or > 1000 || ReloadPercent is < 1 or > 1000)
            throw new ArgumentException("Weapon bonuses require an ID and percentages in 0..1000 (range and reload at least 1).");
        if (RangePercent == 100 && ScatterPercent == 100 && DamagePercent == 100 && ReloadPercent == 100)
            throw new ArgumentException($"Weapon bonus {Id} has no effect.");
    }

    internal void Write(BinaryWriter writer)
    {
        writer.Write(Id);
        writer.Write(Targets != null); Targets?.Write(writer);
        WriteFilter(RadarTracked); WriteFilter(SourceJammed); WriteFilter(TargetJammed);
        WriteFilter(SourceMoving); WriteFilter(TargetMoving);
        writer.Write(SourceCondition != null); SourceCondition?.Write(writer);
        writer.Write(TargetCondition != null); TargetCondition?.Write(writer);
        writer.Write(RangePercent); writer.Write(ScatterPercent); writer.Write(DamagePercent); writer.Write(ReloadPercent);

        void WriteFilter(bool? value) => writer.Write((byte)(value == null ? 0 : value.Value ? 1 : 2));
    }
}

// Combine offsets from 100% before rounding. The default struct is the identity.
internal struct WeaponModifiers
{
    private int _range, _scatter, _damage, _reload;

    internal void Add(WeaponBonus bonus)
    {
        _range += bonus.RangePercent - 100;
        _scatter += bonus.ScatterPercent - 100;
        _damage += bonus.DamagePercent - 100;
        _reload += bonus.ReloadPercent - 100;
    }

    internal static int Scale(int value, int delta, int maximum, int minimum = 0) =>
        (int)Math.Clamp((long)value * Math.Clamp(100 + delta, 0, 1000) / 100, minimum, maximum);

    internal readonly int Range(int value) => value == 0 ? 0 : Scale(value, _range, WeaponDefinition.MaximumRange, 1);
    internal readonly int Scatter(int value) => Scale(value, _scatter, 8192);
    internal readonly int Damage(int value) => Scale(value, _damage, 10_000_000);
    internal readonly int Reload(int value) => Scale(value, _reload, 10_000_000, 1);
}
