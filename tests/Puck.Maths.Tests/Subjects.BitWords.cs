namespace Puck.Maths.Tests;

internal static partial class Subjects {
    // A random 128-bit mask and a sparse one built from it: each is read through the UInt128 form and through the same
    // bits as two 64-bit words, against a bit-by-bit test of the raw words that calls no BitWords member.
    public static string? BitWordsMembersBitOracle(long[] left, long[] right) {
        var low = (ulong)left[1];
        var high = (ulong)left[0];
        var shift = (int)(((ulong)right[0]) % 64UL);

        return (BitWordsAgree(high: high, low: low) ?? BitWordsAgree(high: (high & (high >> shift)), low: (low & (low << shift))));
    }
    public static string? BitWordsSetAndRefusals() {
        Span<ulong> words = stackalloc ulong[3];

        for (var index = 0; (index < 192); index += 7) {
            BitWords.Add(words: words, index: index);
        }
        for (var index = 0; (index < 192); ++index) {
            var expected = ((index % 7) == 0);

            if (BitWords.Contains(words: words, index: index) != expected) { return $"after adding every seventh member, member {index} reads {!expected}"; }
        }
        BitWords.Remove(words: words, index: 63);
        if (BitWords.Contains(words: words, index: 63) || (BitWords.Count(words: words) != 27)) { return "removing member 63 left it set or miscounted the rest"; }
        if (BitWords.Contains(words: words, index: 192) || BitWords.Contains(words: words, index: -1)) { return "a member past the span or below zero reads as set"; }
        foreach (var (members, expected) in ((int, int)[])[(0, 0), (1, 1), (64, 1), (65, 2), (128, 2), (129, 3)]) {
            if (BitWords.WordsFor(members: members) != expected) { return $"WordsFor({members}) = {BitWords.WordsFor(members: members)}, expected {expected}"; }
        }
        foreach (var refused in (Action[])[() => BitWords.Bit(index: 128), () => BitWords.Bit(index: -1), () => BitWords.Word32(mask: UInt128.One, word: 4), () => BitWords.WordsFor(members: -1)]) {
            try {
                refused();

                return "an argument outside its range was accepted";
            } catch (ArgumentOutOfRangeException) { }
        }
        return null;
    }

    // Random words of one to seven 64-bit words shifted every signed distance up to two words past their width either
    // way, every run extracted from them and every set width complemented, against a bit-by-bit copy that calls no
    // BitWords member.
    public static string? BitWordsSpanMovesBitOracle() {
        var random = new Random(Seed: 20261128);

        static bool Raw(ReadOnlySpan<ulong> words, int index) => ((index >= 0) && (index < (words.Length * 64)) && (((words[index / 64] >> (index % 64)) & 1UL) != 0UL));

        for (var length = 1; (length <= 7); length++) {
            var source = new ulong[length];

            for (var word = 0; (word < length); word++) {
                source[word] = (ulong)random.NextInt64() ^ ((ulong)random.Next() << 40);
            }
            for (var destinationLength = 1; (destinationLength <= (length + 2)); destinationLength++) {
                var destination = new ulong[destinationLength];

                for (var distance = (-64 * (length + 2)); (distance <= (64 * (length + 2))); distance++) {
                    BitWords.Shift(destination: destination, distance: distance, source: source);
                    for (var bit = 0; (bit < (destinationLength * 64)); bit++) {
                        if (Raw(words: destination, index: bit) != Raw(words: source, index: (bit - distance))) {
                            return $"{length} words shifted {distance} into {destinationLength}: bit {bit} reads unlike source bit {bit - distance}";
                        }
                    }
                }
            }
            for (var start = 0; (start <= ((length * 64) + 3)); start += 5) {
                for (var count = 0; (count <= ((length * 64) + 70)); count += 7) {
                    var destination = new ulong[(BitWords.WordsFor(members: count) + 1)];

                    destination.AsSpan().Fill(value: ulong.MaxValue);
                    BitWords.Extract(count: count, destination: destination, start: start, words: source);
                    for (var bit = 0; (bit < (destination.Length * 64)); bit++) {
                        var expected = ((bit < count) && Raw(words: source, index: (start + bit)));

                        if (Raw(words: destination, index: bit) != expected) {
                            return $"run {start}+{count} of {length} words: bit {bit} reads {!expected}";
                        }
                    }
                }
            }
            for (var start = 0; (start <= (length * 64)); start += 3) {
                for (var count = 0; ((start + count) <= (length * 64)); count += 5) {
                    var words = (ulong[])source.Clone();

                    BitWords.AddRun(count: count, start: start, words: words);
                    for (var bit = 0; (bit < (length * 64)); bit++) {
                        var expected = (((bit >= start) && (bit < (start + count))) || Raw(words: source, index: bit));

                        if (Raw(words: words, index: bit) != expected) {
                            return $"set run {start}+{count} of {length} words: bit {bit} reads {!expected}";
                        }
                    }
                }
            }
        }
        for (var members = 0; (members <= 200); members++) {
            var words = new ulong[(BitWords.WordsFor(members: members) + 1)];

            for (var word = 0; (word < words.Length); word++) {
                words[word] = (ulong)random.NextInt64() ^ ((ulong)random.Next() << 40);
            }

            var before = (ulong[])words.Clone();

            BitWords.Complement(members: members, words: words);
            for (var bit = 0; (bit < (words.Length * 64)); bit++) {
                var expected = ((bit < members)
                    ? !Raw(words: before, index: bit)
                    : ((bit >= (BitWords.WordsFor(members: members) * 64)) && Raw(words: before, index: bit)));

                if (Raw(words: words, index: bit) != expected) {
                    return $"complement of {members} positions: bit {bit} reads {!expected}";
                }
            }
        }
        foreach (var refused in (Action[])[
            () => BitWords.Complement(members: -1, words: new ulong[1]),
            () => BitWords.Extract(count: 1, destination: new ulong[1], start: -1, words: new ulong[1]),
            () => BitWords.Extract(count: -1, destination: new ulong[1], start: 0, words: new ulong[1]),
            () => BitWords.AddRun(count: 1, start: -1, words: new ulong[1]),
            () => BitWords.AddRun(count: -1, start: 0, words: new ulong[1]),
        ]) {
            try {
                refused();

                return "a negative run start or length was accepted";
            } catch (ArgumentOutOfRangeException) { }
        }
        try {
            BitWords.Extract(count: 65, destination: new ulong[1], start: 0, words: new ulong[2]);

            return "a destination shorter than the run was accepted";
        } catch (ArgumentException) { }
        try {
            BitWords.Complement(members: 65, words: new ulong[1]);

            return "a complement over more positions than its words was accepted";
        } catch (ArgumentException) { }
        try {
            BitWords.AddRun(count: 2, start: 63, words: new ulong[1]);

            return "a run reaching past the span was accepted";
        } catch (ArgumentException) { }

        return null;
    }

    // Seeded words of one to four 64-bit words, sparse and dense, scanned from every start below zero through past the
    // span and up to every end, against a bit-by-bit walk of the raw words that calls no BitWords member.
    public static string? BitWordsNextScanBitOracle() {
        var random = new Random(Seed: 20261201);

        static bool Raw(ReadOnlySpan<ulong> words, int index) => ((index >= 0) && (index < (words.Length * 64)) && (((words[index / 64] >> (index % 64)) & 1UL) != 0UL));

        for (var length = 1; (length <= 4); length++) {
            foreach (var density in (int[])[0, 1, 2, 3]) {
                var words = new ulong[length];

                for (var word = 0; (word < length); word++) {
                    var bits = (ulong)random.NextInt64() ^ ((ulong)random.Next() << 40);

                    words[word] = density switch {
                        0 => bits & (bits >> 7) & (bits >> 13),
                        1 => bits,
                        2 => bits | (bits << 3) | (bits >> 5),
                        _ => ((word == (length - 1)) ? 0UL : ulong.MaxValue),
                    };
                }

                var span = (length * 64);

                for (var from = -3; (from <= (span + 3)); from++) {
                    for (var end = (from - 1); (end <= (span + 70)); end += ((end < (span + 2)) ? 1 : 67)) {
                        var member = -1;
                        var absent = -1;

                        for (var bit = Math.Max(val1: 0, val2: from); (bit < Math.Min(val1: end, val2: span)); bit++) {
                            if ((member < 0) && Raw(words: words, index: bit)) { member = bit; }
                            if ((absent < 0) && !Raw(words: words, index: bit)) { absent = bit; }
                        }
                        if (BitWords.NextMember(end: end, from: from, words: words) != member) {
                            return $"{length} words, density {density}: NextMember from {from} to {end} answers {BitWords.NextMember(end: end, from: from, words: words)}, expected {member}";
                        }
                        if (BitWords.NextAbsent(end: end, from: from, words: words) != absent) {
                            return $"{length} words, density {density}: NextAbsent from {from} to {end} answers {BitWords.NextAbsent(end: end, from: from, words: words)}, expected {absent}";
                        }
                    }

                    var unbounded = -1;

                    for (var bit = Math.Max(val1: 0, val2: from); (bit < span); bit++) {
                        if (Raw(words: words, index: bit)) { unbounded = bit; break; }
                    }
                    if (BitWords.NextMember(from: from, words: words) != unbounded) {
                        return $"{length} words, density {density}: NextMember from {from} answers {BitWords.NextMember(from: from, words: words)}, expected {unbounded}";
                    }
                }
            }
        }
        if ((BitWords.NextMember(from: 0, words: []) != -1) || (BitWords.NextAbsent(end: 10, from: 0, words: []) != -1)) {
            return "an empty span answered a position";
        }

        return null;
    }

    // Seeded word spans of every length from zero to eleven words (both sides of the four- and two-word vector widths and
    // their scalar tails) combined into a separate destination and in place over either operand, read as a BitSpan too,
    // against a bit-by-bit combination of the raw words that calls no BitWords member.
    public static string? BitWordsCombineBitOracle() {
        var random = new Random(Seed: 20261202);

        static bool Raw(ReadOnlySpan<ulong> words, int index) => ((index >= 0) && (index < (words.Length * 64)) && (((words[index / 64] >> (index % 64)) & 1UL) != 0UL));
        static ulong Seeded(Random random, int density) {
            var bits = ((ulong)random.NextInt64() ^ ((ulong)random.Next() << 40));

            return density switch { 0 => (bits & (bits >> 9) & (bits >> 17)), 1 => bits, _ => (bits | (bits << 5)) };
        }

        for (var length = 0; (length <= 11); length++) {
            foreach (var density in (int[])[0, 1, 2]) {
                var left = new ulong[length];
                var right = new ulong[(length + 1)];

                for (var word = 0; (word < length); word++) { left[word] = Seeded(random: random, density: density); }
                for (var word = 0; (word < right.Length); word++) { right[word] = Seeded(random: random, density: (2 - density)); }
                foreach (var operation in (int[])[0, 1, 2, 3]) {
                    static bool Expected(int operation, bool l, bool r) => operation switch { 0 => (l & r), 1 => (l | r), 2 => (l & !r), _ => (l ^ r) };
                    void Apply(ReadOnlySpan<ulong> l, ReadOnlySpan<ulong> r, Span<ulong> destination) {
                        switch (operation) {
                            case 0: BitWords.And(destination: destination, left: l, right: r); break;
                            case 1: BitWords.Or(destination: destination, left: l, right: r); break;
                            case 2: BitWords.AndNot(destination: destination, left: l, right: r); break;
                            default: BitWords.Xor(destination: destination, left: l, right: r); break;
                        }
                    }

                    var separate = new ulong[length];
                    var overLeft = (ulong[])left.Clone();
                    var overRight = (ulong[])right.Clone();
                    var asSet = (ulong[])left.Clone();
                    var set = new BitSpan(words: asSet);

                    Apply(destination: separate, l: left, r: right);
                    Apply(destination: overLeft, l: overLeft, r: right);
                    Apply(destination: overRight.AsSpan(start: 0, length: length), l: left, r: overRight);
                    switch (operation) {
                        case 0: set.IntersectWith(other: right); break;
                        case 1: set.UnionWith(other: right); break;
                        case 2: set.ExceptWith(other: right); break;
                        default: set.SymmetricExceptWith(other: right); break;
                    }
                    for (var bit = 0; (bit < (length * 64)); bit++) {
                        var expected = Expected(operation: operation, l: Raw(words: left, index: bit), r: Raw(words: right, index: bit));

                        if ((Raw(words: separate, index: bit) != expected) || (Raw(words: overLeft, index: bit) != expected) ||
                            (Raw(words: overRight, index: bit) != expected) || (set.Contains(index: bit) != expected)) {
                            return $"operation {operation} over {length} words, density {density}: bit {bit} reads unlike {expected}";
                        }
                    }
                    if (overRight[^1] != right[^1]) { return $"operation {operation} over {length} words wrote past its destination"; }
                }

                var overlap = false;
                var count = 0;

                for (var bit = 0; (bit < (length * 64)); bit++) {
                    overlap |= (Raw(words: left, index: bit) && Raw(words: right, index: bit));
                    count += (Raw(words: left, index: bit) ? 1 : 0);
                }
                if ((BitWords.Intersects(left: left, right: right) != overlap) || (BitWords.Intersects(left: right, right: left) != overlap)) {
                    return $"{length} words, density {density}: Intersects reads {!overlap}";
                }
                // The same words read as twice as many 32-bit words: the mask of positions where they differ, against a
                // word-by-word comparison by index.
                var lowLeft = System.Runtime.InteropServices.MemoryMarshal.Cast<ulong, uint>(span: left.AsSpan());
                var lowRight = System.Runtime.InteropServices.MemoryMarshal.Cast<ulong, uint>(span: right.AsSpan());

                for (var prefix = 0; (prefix <= Math.Min(val1: 64, val2: lowLeft.Length)); prefix++) {
                    var expected = 0UL;

                    for (var at = 0; (at < prefix); at++) { if (lowLeft[at] != lowRight[at]) { expected |= (1UL << at); } }
                    if (BitWords.DifferenceMask(left: lowLeft[..prefix], right: lowRight) != expected) {
                        return $"{length} words, density {density}: DifferenceMask over {prefix} words reads unlike the word-by-word comparison";
                    }
                }

                var view = new BitSpan(words: (ulong[])left.Clone());
                var visited = 0;
                var previous = -1;

                if ((view.Capacity != (length * 64)) || (view.Count() != count)) { return $"{length} words: BitSpan capacity {view.Capacity} or count {view.Count()} misread"; }
                foreach (var member in view) {
                    if ((member <= previous) || !Raw(words: left, index: member) || (view.NextMember(from: (previous + 1)) != member)) {
                        return $"{length} words: BitSpan visits {member} after {previous} unlike the raw words";
                    }
                    previous = member;
                    visited++;
                }
                if ((visited != count) || (view.NextMember(from: (previous + 1)) != -1)) { return $"{length} words: BitSpan visits {visited} members, expected {count}"; }
                if (length > 0) {
                    view.Add(index: ((length * 64) - 1));
                    view.Remove(index: 0);
                    if (!view.Contains(index: ((length * 64) - 1)) || view.Contains(index: 0) || view.Overlaps(other: new ulong[length])) { return $"{length} words: BitSpan add, remove or overlap misread"; }
                    view.Clear();
                    if (view.Count() != 0) { return $"{length} words: a cleared BitSpan holds members"; }
                }
            }
        }
        foreach (var refused in (Action[])[
            () => BitWords.And(destination: new ulong[3], left: new ulong[2], right: new ulong[3]),
            () => BitWords.Or(destination: new ulong[3], left: new ulong[3], right: new ulong[2]),
            () => BitWords.AndNot(destination: new ulong[9], left: new ulong[8], right: new ulong[9]),
            () => BitWords.Xor(destination: new ulong[5], left: new ulong[5], right: new ulong[4]),
        ]) {
            try {
                refused();

                return "an operand shorter than the destination was accepted";
            } catch (ArgumentException) { }
        }

        return null;
    }

    private static string? BitWordsAgree(ulong high, ulong low) {
        var mask = new UInt128(upper: high, lower: low);
        ReadOnlySpan<ulong> words = [low, high];
        var expected = new List<int>();

        for (var index = 0; (index < 128); ++index) {
            if ((((index < 64) ? (low >> index) : (high >> (index - 64))) & 1UL) != 0UL) { expected.Add(item: index); }
        }

        var fromMask = new List<int>();
        var fromWords = new List<int>();

        foreach (var member in BitWords.Members(mask: mask)) { fromMask.Add(item: member); }
        foreach (var member in BitWords.Members(words: words)) { fromWords.Add(item: member); }
        if (!fromMask.SequenceEqual(second: expected)) { return $"mask {high:X16}{low:X16}: members [{string.Join(separator: ",", values: fromMask)}], expected [{string.Join(separator: ",", values: expected)}]"; }
        if (!fromWords.SequenceEqual(second: expected)) { return $"words {high:X16}{low:X16}: members [{string.Join(separator: ",", values: fromWords)}], expected [{string.Join(separator: ",", values: expected)}]"; }
        if ((BitWords.Count(mask: mask) != expected.Count) || (BitWords.Count(words: words) != expected.Count)) { return $"mask {high:X16}{low:X16}: count {BitWords.Count(mask: mask)}/{BitWords.Count(words: words)}, expected {expected.Count}"; }

        var span = ((expected.Count == 0) ? 0 : (expected[^1] + 1));

        if (BitWords.Span(mask: mask) != span) { return $"mask {high:X16}{low:X16}: span {BitWords.Span(mask: mask)}, expected {span}"; }
        for (var index = -1; (index <= 128); ++index) {
            var set = expected.Contains(item: index);

            if ((BitWords.Contains(mask: mask, index: index) != set) || (BitWords.Contains(words: words, index: index) != set)) { return $"mask {high:X16}{low:X16}: member {index} reads unlike the raw bit"; }
            if ((index >= 0) && (index < 128) && (((mask & BitWords.Bit(index: index)) != UInt128.Zero) != set)) { return $"mask {high:X16}{low:X16}: Bit({index}) selects unlike the raw bit"; }
        }
        for (var word = 0; (word < 4); ++word) {
            var raw = (uint)(((word < 2) ? low : high) >> ((word % 2) * 32));

            if (BitWords.Word32(mask: mask, word: word) != raw) { return $"mask {high:X16}{low:X16}: word {word} reads {BitWords.Word32(mask: mask, word: word):X8}, expected {raw:X8}"; }
        }
        return null;
    }
}
