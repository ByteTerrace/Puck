using System.Runtime.CompilerServices;

namespace Puck.Maths;

/// <summary>Knuth's multiplicative hash of a 32-bit value: the value times <see cref="Golden"/>, wrapping. Consecutive
/// values land far apart across the 32-bit range, so an order taken by the hash scatters neighbours; the high bits mix
/// best, so a caller that wants fewer bits takes the top ones. Deterministic and exact on every machine.</summary>
public static class MultiplicativeHash {
    /// <summary>Two to the thirty-second over the golden ratio, rounded to the prime 0x9E3779B1 (2654435761).</summary>
    public const uint Golden = 0x9E3779B1u;

    /// <summary>Returns a value's hash.</summary>
    /// <param name="value">The value.</param>
    /// <returns><paramref name="value"/> times <see cref="Golden"/>, wrapping.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Of(uint value) => unchecked(value * Golden);
}
