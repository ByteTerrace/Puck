using System.Numerics;

namespace Puck.Maths.Tests;

internal static partial class Subjects {
    public static string? ReciprocalDivisionBoundaries() {
        try {
            _ = new ReciprocalDivisor32(divisor: 0U);
            return "zero divisor was accepted";
        } catch (ArgumentOutOfRangeException) { }

        foreach (var value in new uint[] { 0U, 1U, int.MaxValue, (1U << 31), uint.MaxValue }) {
            if (default(ReciprocalDivisor32).Divide(value: value) != value) { return $"default divisor changed {value}"; }
        }
        // Every divisor the prime counter uses, then powers of two and their neighbours through the full uint range.
        for (var divisor = 1U; (divisor <= 65_535U); divisor++) {
            if (ReciprocalDivisionAt(divisor: divisor, value: uint.MaxValue) is { } failure) { return failure; }
        }
        for (var bit = 16; (bit < 32); bit++) {
            var power = (1U << bit);

            foreach (var divisor in new uint[] { (power - 1U), power, (power + 1U), (uint.MaxValue - (power - 1U)) }) {
                if (ReciprocalDivisionAt(divisor: divisor, value: uint.MaxValue) is { } failure) { return failure; }
            }
        }
        return ReciprocalDivisionAt(divisor: uint.MaxValue, value: uint.MaxValue);
    }
    public static string? ReciprocalDivisionSample(long[] left, long[] right) {
        var divisor = unchecked((uint)right[0]);

        return ReciprocalDivisionAt(divisor: ((divisor == 0U) ? 1U : divisor), value: unchecked((uint)left[0]));
    }

    private static string? ReciprocalDivisionAt(uint divisor, uint value) {
        var by = new ReciprocalDivisor32(divisor: divisor);
        var lastMultiple = ((uint.MaxValue / divisor) * divisor);
        // Probe both ends of the quotient interval, including the last representable multiple's lower neighbour.
        foreach (var dividend in new uint[] { 0U, 1U, value, (divisor - 1U), divisor,
            ((divisor == uint.MaxValue) ? divisor : (divisor + 1U)), (lastMultiple - 1U), lastMultiple, uint.MaxValue }) {
            var actual = by.Divide(value: dividend);
            var expected = Oracles.ReciprocalDivision(divisor: divisor, value: dividend);

            if (actual != expected) { return $"{dividend}/{divisor}: {actual} != {expected}"; }
        }
        return null;
    }

    public static string? MultisetDigestBoundaries() {
        if (MultisetDigest.Empty.Value != 0UL) { return "the empty digest is not zero"; }
        if (MultisetDigest.Empty.Add(element: 0UL) == MultisetDigest.Empty) { return "a multiset holding zero digests as the empty one"; }
        ulong[] elements = [0UL, 1UL, 1UL, ulong.MaxValue, 0x9E3779B97F4A7C15UL, 42UL];
        var forward = MultisetDigest.Empty;
        var backward = MultisetDigest.Empty;

        for (var index = 0; (index < elements.Length); index++) {
            forward = forward.Add(element: elements[index]);
            backward = backward.Add(element: elements[elements.Length - 1 - index]);
        }
        if (forward != backward) { return "two orders of one multiset digest differently"; }
        if (forward.Remove(element: 42UL).Add(element: 42UL) != forward) { return "Remove does not undo Add"; }
        var first = MultisetDigest.Empty.Add(element: elements[0]).Add(element: elements[1]);
        var second = MultisetDigest.Empty.Add(element: elements[2]).Add(element: elements[3]).Add(element: elements[4]).Add(element: elements[5]);

        return ((first.Union(other: second) == forward) ? null : "Union differs from adding both multisets");
    }
    public static string? MultisetDigestSample(long[] left, long[] right) {
        var digest = MultisetDigest.Empty;

        foreach (var element in left) { digest = digest.Add(element: unchecked((ulong)element)); }
        foreach (var element in right) { digest = digest.Add(element: unchecked((ulong)element)); }
        foreach (var element in left) { digest = digest.Add(element: unchecked((ulong)element)); }
        var expected = Oracles.MultisetDigest(elements: [.. left, .. right, .. left]);

        if (digest.Value != expected) { return $"digest {digest.Value:x16} != {expected:x16}"; }
        foreach (var element in right) { digest = digest.Remove(element: unchecked((ulong)element)); }
        expected = Oracles.MultisetDigest(elements: [.. left, .. left]);
        return ((digest.Value == expected) ? null : $"after removal {digest.Value:x16} != {expected:x16}");
    }
    public static string? SplitMix64ReferenceStream() {
        ulong[] expected = [6457827717110365317UL, 3203168211198807973UL, 9817491932198370423UL, 4593380528125082431UL, 16408922859458223821UL];
        var stream = new SplitMix64(seed: 1234567UL);

        for (var index = 0; (index < expected.Length); index++) {
            var actual = stream.NextUInt64();

            if (actual != expected[index]) { return $"word {index}: {actual} != {expected[index]}"; }
        }

        var restored = new SplitMix64(seed: stream.State);
        var next = stream.NextUInt64();

        return ((restored.NextUInt64() == next) ? null : "a stream built from State drew a different next word");
    }
    public static string? PartitionPointVsScan() {
        int[][] runs = [[], [3], [1, 1, 1], [1, 2, 2, 2, 5, 5, 9], [-4, -4, 0, 7, 7, 7, 7, 8]];

        foreach (var run in runs) {
            for (var key = -6; (key <= 10); key++) {
                var below = 0;
                var notAbove = 0;

                foreach (var value in run) {
                    if (value < key) { below++; }
                    if (value <= key) { notAbove++; }
                }

                var lower = PartitionPoint.Of(span: run, state: key, isBefore: static (limit, value) => (value < limit));
                var upper = PartitionPoint.Of(span: run, state: key, isBefore: static (limit, value) => (value <= limit));

                if (lower != below) { return $"[{string.Join(",", run)}] key {key}: lower bound {lower} != {below}"; }
                if (upper != notAbove) { return $"[{string.Join(",", run)}] key {key}: upper bound {upper} != {notAbove}"; }
            }
        }

        return null;
    }
    public static string? ExponentialBackoffSchedule() {
        // Written out by hand: 250, 500, 1000 then capped at 1000; a first wait above the ceiling is capped; a
        // doubling that would pass the carrier's top stays at the ceiling.
        int[] expected = [250, 500, 1000, 1000, 1000];
        var wait = 0;

        for (var index = 0; (index < expected.Length); index++) {
            wait = ExponentialBackoff.Next(ceiling: 1000, current: wait, first: 250);

            if (wait != expected[index]) { return $"step {index}: Next gave {wait}, but the schedule holds {expected[index]}"; }
            if (ExponentialBackoff.After(ceiling: 1000, failures: index, first: 250) != expected[index]) { return $"After {index} failures gave {ExponentialBackoff.After(ceiling: 1000, failures: index, first: 250)}, but the schedule holds {expected[index]}"; }
        }

        if (ExponentialBackoff.After(ceiling: 1000, failures: int.MaxValue, first: 250) != 1000) { return "a huge failure count leaves the ceiling"; }
        if (ExponentialBackoff.Next(ceiling: 100, current: 0, first: 400) != 100) { return "a first wait above the ceiling is not capped"; }
        if (ExponentialBackoff.Next(ceiling: int.MaxValue, current: (int.MaxValue - 1), first: 1) != int.MaxValue) { return "a doubling past the carrier overflowed"; }
        if (ExponentialBackoff.Next(ceiling: 32, current: 20, first: 1) != 32) { return "a doubling past the ceiling is not capped"; }
        if (ExponentialBackoff.Next(ceiling: 32, current: 16, first: 1) != 32) { return "a doubling onto the ceiling is not the ceiling"; }

        return null;
    }
    public static string? SequenceEqualityKeys() {
        var comparer = SequenceEqualityComparer<string>.Instance;
        string[] array = ["a", "b"];
        IReadOnlyList<string> list = new List<string> { "a", "b" };
        IReadOnlyList<string> other = new List<string> { "a", "c" };

        if (!comparer.Equals(x: array, y: ["a", "b"])) { return "equal arrays compared unequal"; }
        if (!comparer.Equals(x: list, y: array)) { return "an equal list and array compared unequal"; }
        if (comparer.Equals(x: list, y: other) || comparer.Equals(x: array, y: ["a"]) || comparer.Equals(x: array, y: ["b", "a"])) { return "a differing sequence compared equal"; }
        if (comparer.Equals(x: array, y: null) || comparer.Equals(x: null, y: array) || !comparer.Equals(x: (string[]?)null, y: null)) { return "null compared wrongly"; }
        if ((comparer.GetHashCode(obj: array) != comparer.GetHashCode(obj: list)) || (comparer.GetHashCode(obj: array) != comparer.GetHashCode(alternate: array.AsSpan()))) { return "equal sequences hashed differently"; }
        if (!comparer.Equals(alternate: array.AsSpan(), other: comparer.Create(alternate: array.AsSpan()))) { return "a created key differs from its span"; }

        var table = new Dictionary<string[], int>(comparer: comparer) { [array] = 7 };

        return (table.GetAlternateLookup<ReadOnlySpan<string>>().TryGetValue(key: ["a", "b"], value: out var found) && (found == 7)) ? null : "an alternate lookup missed an equal key";
    }
    public static string? Leb128RoundTrip() {
        var spelling = new byte[Leb128.MaxByteCount];

        for (var bits = 0; (bits <= 64); bits++) {
            var edge = ((bits == 0) ? 0UL : ((bits == 64) ? ulong.MaxValue : ((1UL << bits) - 1UL)));

            foreach (var value in new ulong[] { edge, (edge >> 1), (edge - 1UL) }) {
                var length = Leb128.Write(destination: spelling, value: value);
                var needed = Math.Max(1, ((((64 - BitOperations.LeadingZeroCount(value: value)) + 6) / 7)));

                if (length != needed) { return $"{value}: wrote {length} bytes, minimal is {needed}"; }

                var offset = 0;

                if (!Leb128.TryRead(data: spelling.AsSpan(start: 0, length: length), maxBits: 64, offset: ref offset, requireMinimal: true, value: out var read) || (read != value) || (offset != length)) {
                    return $"{value}: read back {read} at {offset}";
                }

                var valueBits = (64 - BitOperations.LeadingZeroCount(value: value));
                var narrow = Math.Max(1, valueBits);

                offset = 0;
                if (!Leb128.TryRead(data: spelling.AsSpan(start: 0, length: length), maxBits: narrow, offset: ref offset, requireMinimal: true, value: out _)) { return $"{value}: refused at its own {narrow} bits"; }
                if (narrow > 1) {
                    offset = 0;
                    if (Leb128.TryRead(data: spelling.AsSpan(start: 0, length: length), maxBits: (narrow - 1), offset: ref offset, requireMinimal: false, value: out _)) { return $"{value}: accepted past {narrow - 1} bits"; }
                }
                if (length > 1) {
                    offset = 0;
                    if (Leb128.TryRead(data: spelling.AsSpan(start: 0, length: (length - 1)), maxBits: 64, offset: ref offset, requireMinimal: false, value: out _)) { return $"{value}: truncated spelling accepted"; }
                }
            }
        }

        var padded = new byte[] { 0x81, 0x00 };
        var at = 0;

        if (Leb128.TryRead(data: padded, maxBits: 32, offset: ref at, requireMinimal: true, value: out _)) { return "a padded spelling was accepted when minimal was required"; }
        at = 0;
        if (!Leb128.TryRead(data: padded, maxBits: 32, offset: ref at, requireMinimal: false, value: out var one) || (one != 1UL)) { return "a padded spelling was refused when padding is allowed"; }
        at = 0;

        return (Leb128.TryRead(data: new byte[] { 0x80, 0x80, 0x80, 0x80, 0x80 }, maxBits: 32, offset: ref at, requireMinimal: false, value: out _) ? "an over-long spelling was accepted" : null);
    }
    public static string? PackedPairHash(long[] left, long[] right) {
        var comparer = PackedIntPairComparer.Instance;
        var x = left[0];
        var y = right[0];

        if (!comparer.Equals(x: x, y: x) || (comparer.Equals(x: x, y: y) != (x == y))) { return "packed equality changed"; }
        var actual = comparer.GetHashCode(obj: x);
        var expected = Oracles.PackedPairHash(value: x);

        return ((actual == expected) ? null : $"pair={x}: hash {actual} != {expected}");
    }
    public static string? PrefixSumExclusive() {
        int[][] runs = [[], [0], [7], [0, 3, 0, 5, 2], [4, 1, 9, 0, 6, 2]];

        foreach (var run in runs) {
            var offsets = new int[run.Length];
            var withSentinel = new int[run.Length + 2];
            withSentinel[^1] = -99;
            var inPlace = (int[])run.Clone();
            var total = PrefixSum.Exclusive(counts: run, offsets: offsets);
            var totalSentinel = PrefixSum.Exclusive(counts: run, offsets: withSentinel);
            var totalInPlace = PrefixSum.Exclusive(counts: inPlace, offsets: inPlace);
            var expectedSum = System.Numerics.BigInteger.Zero;

            for (var i = 0; (i < run.Length); i++) {
                if ((offsets[i] != (int)expectedSum) || (withSentinel[i] != (int)expectedSum) || (inPlace[i] != (int)expectedSum)) {
                    return $"bucket {i}: got ({offsets[i]}, {withSentinel[i]}, {inPlace[i]}), expected {expectedSum}";
                }
                expectedSum += run[i];
            }
            if ((total != (int)expectedSum) || (totalSentinel != (int)expectedSum) || (totalInPlace != (int)expectedSum)) {
                return $"total ({total}, {totalSentinel}, {totalInPlace}) != {expectedSum}";
            }
            if ((withSentinel[run.Length] != (int)expectedSum) || (withSentinel[^1] != -99)) {
                return "sentinel write missed total or overwrote past sentinel";
            }
        }
        try {
            _ = PrefixSum.Exclusive(counts: [1, 2], offsets: new int[1]);
            return "accepted destination shorter than counts";
        } catch (ArgumentException) { }
        try {
            _ = PrefixSum.Exclusive(counts: [1, -1], offsets: new int[2]);
            return "accepted negative bucket count";
        } catch (ArgumentOutOfRangeException) { }
        try {
            _ = PrefixSum.Exclusive(counts: [int.MaxValue, 1], offsets: new int[2]);
            return "overflow wrapped instead of throwing";
        } catch (OverflowException) { }

        return null;
    }
    public static string? BoxCells3Deduplication() {
        var dims = (X: 3, Y: 3, Z: 3);
        var seen = new bool[27];
        var cursor = 0;

        for (var z = 0; (z < dims.Z); z++) {
            for (var y = 0; (y < dims.Y); y++) {
                for (var x = 0; (x < dims.X); x++) {
                    var idx = BoxCells3.IndexOf(dims: dims, cell: (x, y, z));

                    if ((idx != cursor) || seen[idx]) { return $"cell ({x},{y},{z}) mapped to {idx}, expected {cursor}"; }
                    if (BoxCells3.Flatten(x: x, y: y, z: z, width: dims.X, height: dims.Y) != cursor) { return $"Flatten mapped cell ({x},{y},{z}) off {cursor}"; }
                    seen[idx] = true;
                    cursor++;
                }
            }
        }
        if (BoxCells3.Clamp(dims: dims, cell: (-4, 1, 9)) != (0, 1, 2)) { return "Clamp did not clamp per axis"; }

        var boxes = new List<((int X, int Y, int Z) Low, (int X, int Y, int Z) High)>();

        for (var x0 = 0; (x0 < 3); x0++) {
            for (var x1 = x0; (x1 < 3); x1++) {
                for (var y0 = 0; (y0 < 2); y0++) {
                    for (var z0 = 0; (z0 < 3); z0 += 2) {
                        boxes.Add(((x0, y0, z0), (x1, y0 + 1, Math.Min(2, z0 + 1))));
                    }
                }
            }
        }
        foreach (var (qLow, qHigh) in boxes) {
            foreach (var (iLow, iHigh) in boxes) {
                var overlaps = ((qLow.X <= iHigh.X) && (iLow.X <= qHigh.X) &&
                    (qLow.Y <= iHigh.Y) && (iLow.Y <= qHigh.Y) &&
                    (qLow.Z <= iHigh.Z) && (iLow.Z <= qHigh.Z));
                var visits = 0;

                for (var z = qLow.Z; (z <= qHigh.Z); z++) {
                    for (var y = qLow.Y; (y <= qHigh.Y); y++) {
                        for (var x = qLow.X; (x <= qHigh.X); x++) {
                            var inItem = ((x >= iLow.X) && (x <= iHigh.X) && (y >= iLow.Y) && (y <= iHigh.Y) && (z >= iLow.Z) && (z <= iHigh.Z));

                            if (inItem && BoxCells3.IsFirstVisit(cell: (x, y, z), queryLow: qLow, itemLow: iLow)) {
                                visits++;
                            }
                        }
                    }
                }
                if (visits != (overlaps ? 1 : 0)) {
                    return $"query {qLow}..{qHigh} vs item {iLow}..{iHigh}: visits={visits}, expected {(overlaps ? 1 : 0)}";
                }
            }
        }
        foreach (var refused in (Action[])[
            () => BoxCells3.Clamp(dims: (0, 1, 1), cell: (0, 0, 0)),
            () => BoxCells3.Clamp(dims: (1, -1, 1), cell: (0, 0, 0)),
            () => BoxCells3.Clamp(dims: (1, 1, 0), cell: (0, 0, 0)),
            () => BoxCells3.IndexOf(dims: dims, cell: (-1, 0, 0)),
            () => BoxCells3.IndexOf(dims: dims, cell: (3, 0, 0)),
            () => BoxCells3.IndexOf(dims: dims, cell: (0, 3, 0)),
            () => BoxCells3.IndexOf(dims: dims, cell: (0, 0, 3)),
        ]) {
            try { refused(); return "accepted out-of-range dims or cell"; } catch (ArgumentOutOfRangeException) { }
        }
        try {
            _ = BoxCells3.IndexOf(dims: (65536, 65536, 2), cell: (0, 0, 0));
            return "accepted overflowing grid product";
        } catch (OverflowException) { }

        return null;
    }
}
