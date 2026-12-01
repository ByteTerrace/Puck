namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="WindowedWord"/>: existence and the least word against every word of up to 16 bits,
/// planted words at full width, and the refusals.</summary>
internal static class WindowedWordClaims {
    public static string? VsBruteForce() {
        var random = new Random(Seed: 6464);

        // Small words: every word is tried, so existence and the least word are known exactly. Sparse allowed sets
        // make about half the trials unsatisfiable.
        var found = 0;
        var refused = 0;

        for (var trial = 0; (trial < 4000); trial++) {
            var wordBits = (1 + random.Next(maxValue: 16));
            var windowBits = (1 + random.Next(maxValue: WindowedWord.MaxWindowBits));
            var allowed = new ulong[wordBits];
            var density = (1 + random.Next(maxValue: 4));

            for (var offset = 0; (offset < wordBits); offset++) {
                for (var value = 0; (value < (1 << windowBits)); value++) {
                    if (random.Next(maxValue: 5) < density) {
                        allowed[offset] |= (1UL << value);
                    }
                }

                // Bits past the window's values must be ignored.
                allowed[offset] |= (((ulong)random.NextInt64()) << (1 << windowBits)) & ((windowBits == 6) ? 0UL : ulong.MaxValue);
            }

            ulong? least = null;

            for (var word = 0UL; (word < (1UL << wordBits)); word++) {
                if (Satisfies(allowed: allowed, windowBits: windowBits, word: word)) {
                    least = word;

                    break;
                }
            }

            var exists = WindowedWord.Exists(allowed: allowed, windowBits: windowBits);
            var lazy = WindowedWord.Exists(constraint: new ArrayConstraint(allowed: allowed), windowBits: windowBits, wordBits: wordBits);
            var hit = WindowedWord.TryFindLeast(allowed: allowed, windowBits: windowBits, word: out var result);

            if ((exists != least.HasValue) || (lazy != exists) || (hit != exists)) {
                return $"trial {trial} ({wordBits} bits, windows of {windowBits}): exists {exists}, lazy {lazy}, found {hit}, brute force {least.HasValue}";
            }

            if (hit ? (result != least) : (result != 0UL)) {
                return $"trial {trial} ({wordBits} bits, windows of {windowBits}): least word {result:x}, brute force {least:x}";
            }

            if (hit) { found++; } else { refused++; }
        }

        if ((found < 1000) || (refused < 1000)) {
            return $"only {found} satisfiable and {refused} unsatisfiable trials";
        }

        // Full width: a planted word guarantees a solution, and the least found must satisfy every window and sit at or
        // below the planted one.
        for (var trial = 0; (trial < 2000); trial++) {
            var wordBits = (48 + random.Next(maxValue: 17));
            var windowBits = (1 + random.Next(maxValue: WindowedWord.MaxWindowBits));
            var planted = ((ulong)random.NextInt64() ^ ((ulong)random.Next() << 63)) & (ulong.MaxValue >> (64 - wordBits));
            var allowed = new ulong[wordBits];

            for (var offset = 0; (offset < wordBits); offset++) {
                allowed[offset] = (((ulong)random.NextInt64() & (ulong)random.NextInt64()) | (1UL << (int)Window(word: planted, offset: offset, windowBits: windowBits)));
            }

            if (!WindowedWord.TryFindLeast(allowed: allowed, windowBits: windowBits, word: out var result)) {
                return $"planted trial {trial} ({wordBits} bits): no word found";
            }

            if (!Satisfies(allowed: allowed, windowBits: windowBits, word: result) || (result > planted) || ((wordBits < 64) && ((result >> wordBits) != 0UL))) {
                return $"planted trial {trial} ({wordBits} bits): word {result:x} against planted {planted:x}";
            }
        }

        ulong[] one = [1UL];

        if (!Refusals.Throws<ArgumentOutOfRangeException>(action: () => WindowedWord.Exists(allowed: [], windowBits: 1))) { return "an empty word is not refused"; }
        if (!Refusals.Throws<ArgumentOutOfRangeException>(action: () => WindowedWord.Exists(allowed: new ulong[65], windowBits: 1))) { return "a word past 64 bits is not refused"; }
        if (!Refusals.Throws<ArgumentOutOfRangeException>(action: () => WindowedWord.TryFindLeast(allowed: one, windowBits: 0, word: out _))) { return "a window of no bits is not refused"; }
        if (!Refusals.Throws<ArgumentOutOfRangeException>(action: () => WindowedWord.TryFindLeast(allowed: one, windowBits: 7, word: out _))) { return "a window past six bits is not refused"; }

        return null;
    }

    private static bool Satisfies(ulong[] allowed, int windowBits, ulong word) {
        for (var offset = 0; (offset < allowed.Length); offset++) {
            if (((allowed[offset] >> (int)Window(word: word, offset: offset, windowBits: windowBits)) & 1UL) == 0UL) {
                return false;
            }
        }

        return true;
    }
    private static ulong Window(ulong word, int offset, int windowBits) => ((word >> offset) & ((1UL << windowBits) - 1UL));

    private readonly struct ArrayConstraint(ulong[] allowed) : IWindowConstraint {
        public ulong Allowed(int offset) => allowed[offset];
    }
}
