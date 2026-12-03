using System.Runtime.CompilerServices;

namespace Puck.Maths;

/// <summary>
/// A stable least-significant-digit radix sort of unsigned keys that carry an <see cref="int"/> payload each (an
/// ordinal, a slot): linear in the count for a fixed key width, where a comparison sort is <c>n log n</c>. One read of the
/// keys histograms every digit at once, a digit every key shares is skipped, and each remaining digit is one stable scatter
/// between the caller's buffers, so a key whose high digits are all zero (a field offset from its least value) pays only
/// for the digits it uses. Integer work throughout, so the order is the same on every machine (AGENTS.md rule 4): keys
/// ascending by their low <c>keyBits</c> bits, and equal keys in their input order.
/// </summary>
/// <remarks>A key wider than one word sorts as several: sort by the least significant word first, then by each more
/// significant word in turn, re-reading each word through the order the previous passes left. Each pass is stable, so
/// the result is ordered by the whole key.</remarks>
public static class RadixSort {
    /// <summary>The bits one digit covers.</summary>
    public const int DigitBits = 8;
    /// <summary>The buckets one digit's histogram holds, <c>2^</c><see cref="DigitBits"/>.</summary>
    public const int Buckets = (1 << DigitBits);
    /// <summary>The most digits a key takes: a whole 64-bit word.</summary>
    public const int MaxDigits = (64 / DigitBits);

    /// <summary>Returns the digits a key of <paramref name="keyBits"/> bits takes.</summary>
    /// <param name="keyBits">The key's width, from 0 to 64.</param>
    /// <returns>The digits, <c>ceil(keyBits / </c><see cref="DigitBits"/><c>)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="keyBits"/> is outside 0 to 64.</exception>
    public static int Digits(int keyBits) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: keyBits);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: keyBits, other: 64);

        return keyBits.CeilingDivide(divisor: DigitBits);
    }
    /// <summary>Returns the most work <see cref="Sort"/> reports for <paramref name="count"/> keys of
    /// <paramref name="keyBits"/> bits, the bound a price reads before anything runs: one read of every key for the
    /// histograms, a scatter of every key and a prefix sum of the buckets for each digit, and one copy of every key back
    /// into the caller's buffers.</summary>
    /// <param name="count">The keys.</param>
    /// <param name="keyBits">The key's width, from 0 to 64.</param>
    /// <returns>The work units: zero for fewer than two keys or an empty key, else
    /// <c>2 count + digits (count + </c><see cref="Buckets"/><c>)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or <paramref name="keyBits"/> is
    /// outside 0 to 64.</exception>
    /// <exception cref="OverflowException">The work bound exceeds <see cref="long.MaxValue"/>.</exception>
    public static long Work(long count, int keyBits) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: count);
        var digits = Digits(keyBits: keyBits);

        return (((count < 2L) || (digits == 0))
            ? 0L
            : checked((2L * count) + (digits * (count + Buckets))));
    }
    /// <summary>Sorts <paramref name="keys"/> ascending by their low <paramref name="keyBits"/> bits, moving each
    /// <paramref name="values"/> entry with its key, stably: equal keys keep their input order.</summary>
    /// <param name="keys">The keys; sorted in place. Bits above <paramref name="keyBits"/> are carried, never compared.</param>
    /// <param name="values">The payloads, one per key; permuted with the keys.</param>
    /// <param name="keyScratch">Scratch for the keys, at least as long as <paramref name="keys"/>; its contents on return
    /// are unspecified.</param>
    /// <param name="valueScratch">Scratch for the payloads, at least as long as <paramref name="keys"/>; its contents on
    /// return are unspecified.</param>
    /// <param name="keyBits">The key's width, from 0 to 64.</param>
    /// <remarks>The four working spans must occupy separate storage. Each scratch contributes only as many elements
    /// as there are keys.</remarks>
    /// <returns>The work units done, at most <see cref="Work"/>: the histogram read, each digit scattered (a digit every
    /// key shares is skipped) with its prefix sum, and the copy back when the order ended in the scratch.</returns>
    /// <exception cref="ArgumentException"><paramref name="values"/> differs in length from <paramref name="keys"/>, or a
    /// scratch is shorter, or either scratch overlaps its matching input.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="keyBits"/> is outside 0 to 64.</exception>
    [MethodImpl(methodImplOptions: MethodImplOptions.AggressiveOptimization)]
    public static long Sort(Span<ulong> keys, Span<int> values, Span<ulong> keyScratch, Span<int> valueScratch, int keyBits) {
        var digits = Digits(keyBits: keyBits);
        var count = keys.Length;

        if (values.Length != count) {
            throw new ArgumentException(message: "Each key carries exactly one value.", paramName: nameof(values));
        }
        if ((keyScratch.Length < count) || (valueScratch.Length < count)) {
            throw new ArgumentException(message: "The scratch must hold every key and value.", paramName: nameof(keyScratch));
        }
        if ((count < 2) || (digits == 0)) { return 0L; }

        keyScratch = keyScratch[..count];
        valueScratch = valueScratch[..count];
        if (keys.Overlaps(keyScratch) || values.Overlaps(valueScratch)) {
            throw new ArgumentException(message: "The sort's scratch must be separate from its input.");
        }

        Span<ulong> masks = stackalloc ulong[MaxDigits];
        Span<int> histogram = stackalloc int[(MaxDigits * Buckets)];

        for (var digit = 0; (digit < digits); digit++) {
            masks[digit] = (Math.Min(val1: DigitBits, val2: (keyBits - (digit * DigitBits)))).LowMask<ulong>();
        }
        histogram = histogram[..(digits * Buckets)];
        histogram.Clear();
        foreach (var key in keys) {
            for (var digit = 0; (digit < digits); digit++) {
                histogram[((digit * Buckets) + (int)((key >> (digit * DigitBits)) & masks[digit]))]++;
            }
        }

        var work = (long)count;
        var inScratch = false;

        for (var digit = 0; (digit < digits); digit++) {
            var offsets = histogram.Slice(length: Buckets, start: (digit * Buckets));
            var shift = (digit * DigitBits);
            var mask = masks[digit];
            var sourceKeys = (inScratch ? keyScratch : keys);
            var sourceValues = (inScratch ? valueScratch : values);

            // A digit every key shares moves nothing.
            if (offsets[(int)((sourceKeys[0] >> shift) & mask)] == count) { continue; }

            var targetKeys = (inScratch ? keys : keyScratch);
            var targetValues = (inScratch ? values : valueScratch);

            _ = PrefixSum.Exclusive(counts: offsets, offsets: offsets);
            for (var index = 0; (index < count); index++) {
                var key = sourceKeys[index];
                var position = offsets[(int)((key >> shift) & mask)]++;

                targetKeys[position] = key;
                targetValues[position] = sourceValues[index];
            }
            inScratch = !inScratch;
            work += ((long)count + Buckets);
        }
        if (inScratch) {
            keyScratch.CopyTo(destination: keys);
            valueScratch.CopyTo(destination: values);
            work += count;
        }

        return work;
    }
}
