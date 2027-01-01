using System.Runtime.CompilerServices;

namespace DreamSpiral.Core;

public readonly record struct RngState(uint X, uint Y, uint Z, uint W)
{
    private const uint Step10000 = (0xFFFFFFFEu / 10000u) + 1u;
    private const uint Step23 = (0xFFFFFFFEu / 23u) + 1u;
    private const uint Step32 = (0xFFFFFFFEu / 32u) + 1u;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public RngState Fwd()
    {
        uint t = X ^ (X << 11);
        uint nw = W ^ (W >> 19) ^ t ^ (t >> 8);
        return new RngState(Y, Z, W, nw);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Range(uint wi, int min, int max)
    {
        uint r = unchecked((uint)(max - min));
        if (r <= 1) return min;
        uint step = (0xFFFFFFFEu / r) + 1u;
        return min + Math.Min((int)(unchecked(wi - 1u) / step), (int)r - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Range10000(uint wi) => (int)(unchecked(wi - 1u) / Step10000);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Range23(uint wi) => (int)(unchecked(wi - 1u) / Step23);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Range32(uint wi) => (int)(unchecked(wi - 1u) / Step32);

    public override string ToString() => $"({X}, {Y}, {Z}, {W})";
}
