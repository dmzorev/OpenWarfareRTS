namespace OpenWarfareRTS.Core;

/// <summary>Deterministic integer arithmetic shared by simulation and navigation.</summary>
public static class IntegerMath
{
    public static ulong SquareRoot(ulong value)
    {
        ulong result = 0, bit = 1UL << 62;
        while (bit > value) bit >>= 2;
        while (bit != 0)
        {
            if (value >= result + bit) { value -= result + bit; result = (result >> 1) + bit; }
            else result >>= 1;
            bit >>= 2;
        }
        return result;
    }
}
