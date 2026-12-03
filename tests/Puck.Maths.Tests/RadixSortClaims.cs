namespace Puck.Maths.Tests;

internal static class RadixSortClaims {
    public static string? StableMaskedOrder() {
        var random = new SplitMix64(seed: 0x713E_9014_22D7_15B5UL);

        for (var bits = 0; bits <= 64; bits++) {
            var mask = (bits == 64 ? ulong.MaxValue : ((1UL << bits) - 1UL));
            var top = (bits == 0 ? 0UL : (1UL << (bits - 1)));
            var mixed = new ulong[513];
            var equal = new ulong[17];

            for (var index = 0; index < mixed.Length; index++) {
                var word = random.NextUInt64();

                // Include distinct full words that tie on their low bits and keys with the highest compared bit set.
                mixed[index] = ((index % 4) == 0 ? ((word & ~mask) | top) : word);
            }
            mixed[0] = ulong.MaxValue;
            mixed[1] = 0UL;
            mixed[2] = top;
            for (var index = 0; index < equal.Length; index++) {
                equal[index] = ((random.NextUInt64() & ~mask) | top);
            }

            if (Compare(input: [], bits: bits, mask: mask) is { } empty) { return empty; }
            if (Compare(input: [ulong.MaxValue], bits: bits, mask: mask) is { } single) { return single; }
            if (Compare(input: equal, bits: bits, mask: mask) is { } tied) { return tied; }
            if (Compare(input: mixed, bits: bits, mask: mask) is { } shuffled) { return shuffled; }
        }

        var fullSpanBound = (10L * int.MaxValue) + (8L * 256L);
        return (RadixSort.Work(count: int.MaxValue, keyBits: 64) == fullSpanBound ? null : "The 64-bit work bound overflowed for a full-length span.");
    }

    private static string? Compare(ulong[] input, int bits, ulong mask) {
        var expected = new (ulong Key, int Index)[input.Length];

        for (var index = 0; index < input.Length; index++) {
            expected[index] = (input[index], index);
        }
        Array.Sort(array: expected, comparison: (left, right) => {
            var order = (left.Key & mask).CompareTo(right.Key & mask);
            return (order == 0 ? left.Index.CompareTo(right.Index) : order);
        });

        if (Sort(poison: 0) is { } serial) { return serial; }

        var failures = new string?[4];
        _ = Parallel.For(fromInclusive: 0, toExclusive: failures.Length, parallelOptions: new ParallelOptions { MaxDegreeOfParallelism = failures.Length },
            body: index => failures[index] = Sort(poison: index + 1));

        return failures.FirstOrDefault(predicate: failure => failure is not null);

        string? Sort(int poison) {
            var keys = (ulong[])input.Clone();
            var values = Enumerable.Range(start: 0, count: input.Length).ToArray();
            var keyScratch = new ulong[input.Length + 1];
            var valueScratch = new int[input.Length + 1];
            var marker = ulong.MaxValue - (uint)poison;

            Array.Fill(array: keyScratch, value: marker);
            Array.Fill(array: valueScratch, value: -poison - 1);
            var work = RadixSort.Sort(keys: keys, values: values, keyScratch: keyScratch, valueScratch: valueScratch, keyBits: bits);

            if ((work < 0L) || (work > RadixSort.Work(count: input.Length, keyBits: bits))) {
                return $"{bits} bits, {input.Length} keys: work {work} is outside its bound.";
            }
            if ((keyScratch[^1] != marker) || (valueScratch[^1] != -poison - 1)) {
                return $"{bits} bits, {input.Length} keys: the sort wrote past the live scratch prefix.";
            }
            for (var index = 0; index < expected.Length; index++) {
                if ((keys[index], values[index]) != expected[index]) {
                    return $"{bits} bits, {input.Length} keys, scratch pattern {poison}: position {index} held ({keys[index]:X16}, {values[index]}), expected {expected[index]}.";
                }
            }
            return null;
        }
    }
}
