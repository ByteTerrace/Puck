namespace Puck.Maths;

/// <summary>Supplies, for each offset of a <see cref="WindowedWord"/> search, the values the window there may take.</summary>
public interface IWindowConstraint {
    /// <summary>Gets the values the window whose lowest bit is <paramref name="offset"/> may take.</summary>
    /// <param name="offset">The window's lowest bit, from zero through the word width less one.</param>
    /// <returns>A set over window values: bit <c>v</c> is set when the window may read <c>v</c>. Bits at or past
    /// <c>2^windowBits</c> are ignored.</returns>
    ulong Allowed(int offset);
}

/// <summary>Finds words of up to 64 bits in which the window of <c>windowBits</c> bits starting at every bit takes one of
/// the values allowed there; bits past the word's top read as zero, so the top windows are partly zero.</summary>
/// <remarks>Each window shares all but its lowest bit with the window one bit higher, so the satisfying words are walks in
/// a de Bruijn graph: they are settled one bit at a time from the top by carrying the set of values the upper
/// <c>windowBits − 1</c> bits can hold, in one interleave, mask and fold per bit. The answer is exact, takes time linear
/// in the word width, and is the same on every machine.</remarks>
public static class WindowedWord {
    /// <summary>The widest window: its set of allowed values fills a 64-bit word.</summary>
    public const int MaxWindowBits = 6;
    /// <summary>The widest word.</summary>
    public const int MaxWordBits = 64;

    /// <summary>Decides whether some word satisfies every window.</summary>
    /// <param name="allowed">The allowed values at each offset, one entry per bit of the word, lowest first; its length is
    /// the word width, 1 through <see cref="MaxWordBits"/>.</param>
    /// <param name="windowBits">The window width, 1 through <see cref="MaxWindowBits"/>.</param>
    /// <returns><see langword="true"/> when a word satisfies every window.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The word or window width is out of range.</exception>
    public static bool Exists(ReadOnlySpan<ulong> allowed, int windowBits) => Exists(
        constraint: new SpanConstraint(allowed: allowed),
        windowBits: windowBits,
        wordBits: allowed.Length
    );
    /// <summary>Decides whether some word satisfies every window, asking the constraint for each offset from the top
    /// down and stopping at the first offset no word reaches.</summary>
    /// <typeparam name="TConstraint">The constraint, usually a struct so its reads inline.</typeparam>
    /// <param name="wordBits">The word width, 1 through <see cref="MaxWordBits"/>.</param>
    /// <param name="windowBits">The window width, 1 through <see cref="MaxWindowBits"/>.</param>
    /// <param name="constraint">The allowed values at each offset.</param>
    /// <returns><see langword="true"/> when a word satisfies every window.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The word or window width is out of range.</exception>
    public static bool Exists<TConstraint>(int wordBits, int windowBits, TConstraint constraint) where TConstraint : IWindowConstraint, allows ref struct {
        var upperCount = Validate(wordBits: wordBits, windowBits: windowBits);
        var upperSet = (ulong.MaxValue >> (64 - upperCount));
        var reach = 1UL;

        for (var bit = (wordBits - 1); (bit >= 0); bit--) {
            var windows = (Interleave(upper: reach) & constraint.Allowed(offset: bit));

            reach = ((windows | (windows >> upperCount)) & upperSet);

            if (reach == 0UL) {
                return false;
            }
        }

        return true;
    }
    /// <summary>Finds the least word that satisfies every window.</summary>
    /// <param name="allowed">The allowed values at each offset, one entry per bit of the word, lowest first; its length is
    /// the word width, 1 through <see cref="MaxWordBits"/>.</param>
    /// <param name="windowBits">The window width, 1 through <see cref="MaxWindowBits"/>.</param>
    /// <param name="word">The least satisfying word, or zero when none exists.</param>
    /// <returns><see langword="true"/> when a word satisfies every window.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The word or window width is out of range.</exception>
    public static bool TryFindLeast(ReadOnlySpan<ulong> allowed, int windowBits, out ulong word) => TryFindLeast(
        constraint: new SpanConstraint(allowed: allowed),
        windowBits: windowBits,
        word: out word,
        wordBits: allowed.Length
    );
    /// <summary>Finds the least word that satisfies every window, asking the constraint once for each offset.</summary>
    /// <typeparam name="TConstraint">The constraint, usually a struct so its reads inline.</typeparam>
    /// <param name="wordBits">The word width, 1 through <see cref="MaxWordBits"/>.</param>
    /// <param name="windowBits">The window width, 1 through <see cref="MaxWindowBits"/>.</param>
    /// <param name="constraint">The allowed values at each offset.</param>
    /// <param name="word">The least satisfying word, or zero when none exists.</param>
    /// <returns><see langword="true"/> when a word satisfies every window.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The word or window width is out of range.</exception>
    public static bool TryFindLeast<TConstraint>(int wordBits, int windowBits, TConstraint constraint, out ulong word) where TConstraint : IWindowConstraint, allows ref struct {
        var upperCount = Validate(wordBits: wordBits, windowBits: windowBits);
        var upperSet = (ulong.MaxValue >> (64 - upperCount));
        var upperValue = (ulong)(upperCount - 1);
        Span<ulong> allowed = stackalloc ulong[MaxWordBits];
        // completes[b]: the values of bits b .. b + windowBits − 2 from which the bits below b can be completed.
        Span<ulong> completes = stackalloc ulong[(MaxWordBits + 1)];

        completes[0] = upperSet;

        for (var bit = 0; (bit < wordBits); bit++) {
            var below = completes[bit];
            var windows = ((allowed[bit] = constraint.Allowed(offset: bit)) & (below | (below << upperCount)));

            completes[(bit + 1)] = ((windows | (windows >> 1)) & EvenBits).ParallelBitExtract(mask: EvenBits);
        }

        word = 0UL;

        // The bits above the top are zero, so the top window's upper bits read zero.
        if ((completes[wordBits] & 1UL) == 0UL) {
            return false;
        }

        // From the top, each bit is zero unless only one leaves the bits below completable.
        var upper = 0UL;

        for (var bit = (wordBits - 1); (bit >= 0); bit--) {
            var window = (upper << 1);

            if (((((allowed[bit] >> (int)window) & 1UL) == 0UL) || (((completes[bit] >> (int)(window & upperValue)) & 1UL) == 0UL))) {
                window |= 1UL;
                word |= (1UL << bit);
            }

            upper = (window & upperValue);
        }

        return true;
    }

    private const ulong EvenBits = 0x5555_5555_5555_5555UL;

    // The windows a set of upper values reaches: value u reaches windows 2u and 2u + 1, so each bit is doubled in place.
    private static ulong Interleave(ulong upper) => ((uint)upper).BitwisePair<uint, ulong>(other: (uint)upper);
    // Returns how many values the upper windowBits − 1 bits can hold.
    private static int Validate(int wordBits, int windowBits) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: wordBits, other: 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: wordBits, other: MaxWordBits);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: windowBits, other: 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: windowBits, other: MaxWindowBits);

        return (1 << (windowBits - 1));
    }

    private readonly ref struct SpanConstraint(ReadOnlySpan<ulong> allowed) : IWindowConstraint {
        private readonly ReadOnlySpan<ulong> m_allowed = allowed;

        public ulong Allowed(int offset) => m_allowed[offset];
    }
}
