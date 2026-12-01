using System.Text;
using System.Text.Unicode;

namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="ShiftAutomaton"/>: packed stepping against a plain walk of the transition table it
/// was packed from, and a packed UTF-8 validator and decoder against the runtime's own.</summary>
internal static class ShiftAutomatonClaims {
    private const int Reject = ShiftAutomaton.Reject;
    // The UTF-8 automaton's states: between scalars, resynchronizing mid-stream, the partial sequences by bytes
    // consumed of bytes owed, and the four lead bytes whose first continuation is narrowed.
    private const int Between = 0;
    private const int Resume = 1;
    private const int OneOfTwo = 2;
    private const int OneOfThree = 3;
    private const int TwoOfThree = 4;
    private const int OneOfFour = 5;
    private const int TwoOfFour = 6;
    private const int ThreeOfFour = 7;
    private const int LeadE0 = 8;
    private const int LeadED = 9;
    private const int LeadF0 = 10;
    private const int LeadF4 = 11;
    private const int Utf8States = 12;
    // How many bytes of a partial sequence each state has consumed, the back-up a decoder makes when the next byte
    // rejects.
    private static readonly int[] Consumed = [0, 0, 1, 1, 2, 1, 2, 3, 1, 1, 1, 1];

    public static string? StepVsTable() {
        var random = new Random(Seed: 20261201);
        var rejections = 0;
        var overlaps = 0;

        // Trials 0..299 are dense tables of 1..10 states, 300..399 dense tables of 11..24, and 400..499 sparse tables
        // of 7..16 states, most transitions falling to state 0, which pack by overlapping fields. A third of the
        // trials reject on a third of their transitions.
        for (var trial = 0; (trial < 500); trial++) {
            var sparse = (trial >= 400);
            var states = ((trial < 300) ? (1 + (trial % 10)) : (sparse ? (7 + random.Next(maxValue: 10)) : (11 + random.Next(maxValue: 14))));
            var symbols = (sparse ? (2 + random.Next(maxValue: 11)) : (((trial % 7) == 0) ? ShiftAutomaton.MaxSymbols : (1 + random.Next(maxValue: 40))));
            var rejecting = ((trial % 3) == 1);
            var table = new int[(states * symbols)];
            var accepting = 0UL;

            for (var entry = 0; (entry < table.Length); entry++) {
                table[entry] = ((rejecting && (random.Next(maxValue: 3) == 0)) ? Reject : ((sparse && (random.Next(maxValue: 4) != 0)) ? 0 : random.Next(maxValue: states)));
            }

            for (var state = 0; (state < states); state++) {
                if (random.Next(maxValue: 2) == 0) {
                    accepting |= (1UL << state);
                }
            }

            var start = random.Next(maxValue: states);
            var guaranteed = (!rejecting && (states <= 10));

            // Only complete tables of ten states or fewer are sure to pack, side by side and so whatever the budget;
            // every trial searches briefly and checks what it finds.
            if (!ShiftAutomaton.TryPack(transitions: table, symbols: symbols, start: start, accepting: accepting, automaton: out var automaton, searchBudget: (sparse ? 200_000L : 20_000L))) {
                if (guaranteed) {
                    return $"trial {trial}: {states} states over {symbols} symbols found no packing";
                }

                continue;
            }

            if (!rejecting && (states <= 6) && (automaton!.WordBits != 32)) {
                return $"trial {trial}: {states} states packed in {automaton.WordBits} bits, not 32";
            }

            if (Check(automaton: automaton!, table: table, states: states, symbols: symbols, start: start, accepting: accepting, random: random) is { } failure) {
                return $"trial {trial} ({states} states, {symbols} symbols, {automaton!.WordBits}-bit): {failure}";
            }

            if (rejecting) {
                rejections++;
            }
            else if ((states * ((automaton!.WordBits == 64) ? 6 : 5)) > automaton.WordBits) {
                overlaps++;
            }
        }

        // The trials must reach the search, not only the side-by-side layout; the floors sit just under what the
        // seeded trials pack.
        if ((rejections < 80) || (overlaps < 40)) {
            return $"only {rejections} rejecting and {overlaps} overlapping automata packed";
        }

        int[] two = [0, 1, 1, 0];

        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: two, symbols: 2, start: 2, accepting: 0UL, automaton: out _))) { return "a start past the states is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: two, symbols: 3, start: 0, accepting: 0UL, automaton: out _))) { return "a ragged table is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: [0, 2], symbols: 1, start: 0, accepting: 0UL, automaton: out _))) { return "a transition past the states is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: [0, -2], symbols: 1, start: 0, accepting: 0UL, automaton: out _))) { return "a transition below Reject is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: two, symbols: 2, start: 0, accepting: 4UL, automaton: out _))) { return "an accepting bit past the states is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: new int[(65 * 1)], symbols: 1, start: 0, accepting: 0UL, automaton: out _))) { return "a state past MaxStates is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: new int[257], symbols: 257, start: 0, accepting: 0UL, automaton: out _))) { return "a symbol past MaxSymbols is not refused"; }
        if (!ShiftAutomaton.TryPack(transitions: two, symbols: 2, start: 0, accepting: 1UL, automaton: out var small)) { return "a two-state toggle found no packing"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => small!.Run(symbols: [0, 2], packed: small.Start))) { return "Run takes a symbol past Symbols"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => small!.StepLanes(offsets: new uint[1], symbols: [2]))) { return "StepLanes takes a symbol past Symbols"; }
        if (!Throws<ArgumentException>(action: () => small!.StepLanes(offsets: new uint[2], symbols: [0]))) { return "StepLanes takes unequal spans"; }
        if (ShiftAutomaton.TryPack(transitions: Dense(states: 24, symbols: 64, seed: 7), symbols: 64, start: 0, accepting: 0UL, automaton: out _, searchBudget: 0L)) { return "a zero search budget still packed"; }

        return null;
    }
    public static string? Utf8VsRuntime() {
        var table = Utf8Table();

        if (!ShiftAutomaton.TryPack(transitions: table, symbols: 256, start: Between, accepting: (1UL << Between), automaton: out var automaton)) {
            return "the twelve-state UTF-8 automaton found no packing";
        }

        if (automaton!.WordBits != 32) {
            return $"the twelve-state UTF-8 automaton packed in {automaton.WordBits} bits, not 32";
        }

        if (Check(automaton: automaton, table: table, states: Utf8States, symbols: 256, start: Between, accepting: (1UL << Between), random: new Random(Seed: 3629)) is { } shape) {
            return $"against its table: {shape}";
        }

        var bytes = new byte[4];

        for (var length = 1; (length <= 3); length++) {
            var count = (1 << (8 * length));

            for (var value = 0; (value < count); value++) {
                for (var at = 0; (at < length); at++) {
                    bytes[at] = (byte)(value >> (8 * ((length - 1) - at)));
                }

                if ((length == 3) && (bytes[0] < 0xE0)) {
                    continue;
                }

                if (Disagrees(automaton: automaton, input: bytes.AsSpan(start: 0, length: length)) is { } failure) {
                    return failure;
                }
            }
        }

        var random = new Random(Seed: 3629);
        var text = new List<byte>();
        var scalar = new byte[4];

        for (var trial = 0; (trial < 4000); trial++) {
            text.Clear();

            var runes = random.Next(maxValue: 60);

            for (var rune = 0; (rune < runes); rune++) {
                var code = (random.Next(maxValue: 4) switch {
                    0 => random.Next(maxValue: 0x80),
                    1 => random.Next(minValue: 0x80, maxValue: 0x800),
                    2 => random.Next(minValue: 0x800, maxValue: 0x10000),
                    _ => random.Next(minValue: 0x10000, maxValue: 0x110000),
                });

                if (!Rune.IsValid(value: code)) {
                    continue;
                }

                var written = new Rune(value: code).EncodeToUtf8(destination: scalar);

                text.AddRange(collection: scalar.AsSpan(start: 0, length: written).ToArray());
            }

            var input = text.ToArray();

            for (var mutation = random.Next(maxValue: 3); ((mutation > 0) && (input.Length > 0)); mutation--) {
                input[random.Next(maxValue: input.Length)] = (byte)random.Next(maxValue: 256);
            }

            if (Disagrees(automaton: automaton, input: input) is { } failure) {
                return failure;
            }

            var split = ((input.Length == 0) ? 0 : random.Next(maxValue: (input.Length + 1)));
            var resumed = automaton.Run(symbols: input.AsSpan(start: split), packed: automaton.Run(symbols: input.AsSpan(start: 0, length: split), packed: automaton.Start));

            if (automaton.Accepts(packed: resumed) != Utf8.IsValid(value: input)) {
                return $"split at {split} of {Convert.ToHexString(inArray: input)}: the resumed run disagrees with the whole";
            }

            var chunk = (1 + random.Next(maxValue: 24));

            if (ValidInLanes(automaton: automaton, input: input, chunk: chunk) != Utf8.IsValid(value: input)) {
                return $"{Convert.ToHexString(inArray: input)} in lanes of {chunk}: the lanes say {!Utf8.IsValid(value: input)}";
            }

            var decoded = Decode(automaton: automaton, input: input);
            var runtime = Encoding.UTF8.GetString(bytes: input);

            if (!string.Equals(a: decoded, b: runtime, comparisonType: StringComparison.Ordinal)) {
                return $"{Convert.ToHexString(inArray: input)} decodes as {Convert.ToHexString(inArray: Encoding.Unicode.GetBytes(s: decoded))}, the runtime {Convert.ToHexString(inArray: Encoding.Unicode.GetBytes(s: runtime))}";
            }
        }

        return null;
    }

    // The automaton against an independent walk of its own table, where a rejecting transition is a sink: every
    // state's step by every symbol, runs over seeded strings, acceptance, the offset round trip, and lane stepping at
    // every length that crosses a vector's width.
    private static string? Check(ShiftAutomaton automaton, int[] table, int states, int symbols, int start, ulong accepting, Random random) {
        if ((automaton.States != states) || (automaton.Symbols != symbols)) {
            return $"reports {automaton.States} states over {automaton.Symbols} symbols";
        }

        if (automaton.Decode(packed: automaton.Start) != start) {
            return $"starts at {automaton.Decode(packed: automaton.Start)}, not {start}";
        }

        string? Against(ulong packed, int expected, string what) {
            if (expected == Reject) {
                return (automaton.IsRejected(packed: packed) ? (automaton.Accepts(packed: packed) ? $"{what} rejects but accepts" : null) : $"{what} holds state {automaton.Decode(packed: packed)}, not a rejection");
            }

            if (automaton.IsRejected(packed: packed)) {
                return $"{what} rejects, not state {expected}";
            }

            if (automaton.Decode(packed: packed) != expected) {
                return $"{what} holds state {automaton.Decode(packed: packed)}, not {expected}";
            }

            return ((automaton.Accepts(packed: packed) != (((accepting >> expected) & 1UL) != 0UL)) ? $"{what} at state {expected} accepts {automaton.Accepts(packed: packed)}" : null);
        }

        for (var state = 0; (state < states); state++) {
            if (Against(packed: automaton.Encode(state: state), expected: state, what: $"state {state}'s offset") is { } own) {
                return own;
            }

            for (var symbol = 0; (symbol < symbols); symbol++) {
                if (Against(packed: automaton.Step(packed: automaton.Encode(state: state), symbol: symbol), expected: table[((state * symbols) + symbol)], what: $"state {state} by {symbol}") is { } step) {
                    return step;
                }
            }
        }

        for (var trial = 0; (trial < 50); trial++) {
            var input = new byte[random.Next(maxValue: 64)];

            for (var at = 0; (at < input.Length); at++) {
                input[at] = (byte)random.Next(maxValue: symbols);
            }

            var walked = start;

            foreach (var symbol in input) {
                walked = ((walked == Reject) ? Reject : table[((walked * symbols) + symbol)]);
            }

            if (Against(packed: automaton.Run(symbols: input, packed: automaton.Start), expected: walked, what: $"a run of {input.Length}") is { } run) {
                return run;
            }
        }

        for (var lanes = 0; (lanes <= 19); lanes++) {
            var offsets = new uint[lanes];
            var expected = new int[lanes];
            var symbolsOf = new byte[lanes];

            for (var lane = 0; (lane < lanes); lane++) {
                var state = random.Next(maxValue: states);

                offsets[lane] = (uint)automaton.Encode(state: state);
                symbolsOf[lane] = (byte)random.Next(maxValue: symbols);
                expected[lane] = table[((state * symbols) + symbolsOf[lane])];
            }

            automaton.StepLanes(offsets: offsets, symbols: symbolsOf);

            for (var lane = 0; (lane < lanes); lane++) {
                if (Against(packed: offsets[lane], expected: expected[lane], what: $"lane {lane} of {lanes}") is { } stepped) {
                    return stepped;
                }
            }
        }

        return null;
    }
    // A decoder that replaces each maximal ill-formed subpart with U+FFFD, the Unicode practice the runtime follows:
    // when a byte rejects, the bytes the state had consumed are one subpart and the byte is read again between
    // scalars; a byte that rejects between scalars is a subpart of its own.
    private static string Decode(ShiftAutomaton automaton, byte[] input) {
        var output = new StringBuilder();
        var state = automaton.Start;
        var first = 0;

        for (var at = 0; (at < input.Length); at++) {
            var next = automaton.Step(packed: state, symbol: input[at]);

            if (automaton.IsRejected(packed: next)) {
                _ = output.Append(value: '�');

                if (Consumed[automaton.Decode(packed: state)] > 0) {
                    at--;
                }

                state = automaton.Start;
                first = (at + 1);

                continue;
            }

            state = next;

            if (automaton.Decode(packed: state) == Between) {
                _ = output.Append(value: Encoding.UTF8.GetString(bytes: input, index: first, count: ((at + 1) - first)));
                first = (at + 1);
            }
        }

        if (Consumed[automaton.Decode(packed: state)] > 0) {
            _ = output.Append(value: '�');
        }

        return output.ToString();
    }
    private static int[] Dense(int states, int symbols, int seed) {
        var random = new Random(Seed: seed);
        var table = new int[(states * symbols)];

        for (var entry = 0; (entry < table.Length); entry++) {
            table[entry] = random.Next(maxValue: states);
        }

        return table;
    }
    private static string? Disagrees(ShiftAutomaton automaton, ReadOnlySpan<byte> input) {
        var accepted = automaton.Accepts(packed: automaton.Run(symbols: input, packed: automaton.Start));

        return ((accepted == Utf8.IsValid(value: input))
            ? null
            : $"{Convert.ToHexString(bytes: input)}: the automaton says {accepted}, the runtime {!accepted}");
    }
    // RFC 3629's well-formed byte sequences, keeping apart partial sequences that consumed different counts so a
    // decoder knows how far to back up. The lead bytes narrow their first continuation (E0 to A0..BF against overlong
    // forms, ED to 80..9F against surrogates, F0 to 90..BF against overlong forms, F4 to 80..8F against values past
    // U+10FFFF). Resume is a mid-stream start: it passes continuation bytes until a scalar begins. Every other
    // transition rejects.
    private static int[] Utf8Table() {
        var table = new int[(Utf8States * 256)];

        table.AsSpan().Fill(value: Reject);

        void Range(int state, int low, int high, int target) {
            for (var symbol = low; (symbol <= high); symbol++) {
                table[((state * 256) + symbol)] = target;
            }
        }

        foreach (var state in (ReadOnlySpan<int>)[Between, Resume]) {
            Range(state: state, low: 0x00, high: 0x7F, target: Between);
            Range(state: state, low: 0xC2, high: 0xDF, target: OneOfTwo);
            Range(state: state, low: 0xE0, high: 0xE0, target: LeadE0);
            Range(state: state, low: 0xE1, high: 0xEC, target: OneOfThree);
            Range(state: state, low: 0xED, high: 0xED, target: LeadED);
            Range(state: state, low: 0xEE, high: 0xEF, target: OneOfThree);
            Range(state: state, low: 0xF0, high: 0xF0, target: LeadF0);
            Range(state: state, low: 0xF1, high: 0xF3, target: OneOfFour);
            Range(state: state, low: 0xF4, high: 0xF4, target: LeadF4);
        }

        Range(state: Resume, low: 0x80, high: 0xBF, target: Resume);
        Range(state: OneOfTwo, low: 0x80, high: 0xBF, target: Between);
        Range(state: OneOfThree, low: 0x80, high: 0xBF, target: TwoOfThree);
        Range(state: TwoOfThree, low: 0x80, high: 0xBF, target: Between);
        Range(state: OneOfFour, low: 0x80, high: 0xBF, target: TwoOfFour);
        Range(state: TwoOfFour, low: 0x80, high: 0xBF, target: ThreeOfFour);
        Range(state: ThreeOfFour, low: 0x80, high: 0xBF, target: Between);
        Range(state: LeadE0, low: 0xA0, high: 0xBF, target: TwoOfThree);
        Range(state: LeadED, low: 0x80, high: 0x9F, target: TwoOfThree);
        Range(state: LeadF0, low: 0x90, high: 0xBF, target: TwoOfFour);
        Range(state: LeadF4, low: 0x80, high: 0x8F, target: TwoOfFour);

        return table;
    }
    // Validation split across lanes stepped together: lane 0 runs its chunk from the start, and every later lane
    // starts four bytes before its chunk in the resynchronizing state. Well-formed text holds a scalar's first byte
    // in any four in a row, where the lane falls into step, and the resynchronizing state never rejects well-formed
    // text; so the first ill-formed byte is caught by the lane that owns it, every byte before it being well formed.
    // The text is valid when no lane rejects and the last ends between scalars.
    private static bool ValidInLanes(ShiftAutomaton automaton, byte[] input, int chunk) {
        const int Overlap = 4;
        var lanes = Math.Max(val1: 1, val2: ((input.Length + (chunk - 1)) / chunk));
        var offsets = new uint[lanes];
        var from = new int[lanes];
        var symbols = new byte[lanes];
        var longest = 0;

        for (var lane = 0; (lane < lanes); lane++) {
            from[lane] = ((lane == 0) ? 0 : Math.Max(val1: 0, val2: ((lane * chunk) - Overlap)));
            offsets[lane] = (uint)automaton.Encode(state: ((lane == 0) ? Between : Resume));
            longest = Math.Max(val1: longest, val2: (Math.Min(val1: input.Length, val2: ((lane + 1) * chunk)) - from[lane]));
        }

        var active = new uint[lanes];
        var indices = new List<int>(capacity: lanes);

        for (var step = 0; (step < longest); step++) {
            indices.Clear();

            for (var lane = 0; (lane < lanes); lane++) {
                if ((from[lane] + step) < Math.Min(val1: input.Length, val2: ((lane + 1) * chunk))) {
                    indices.Add(item: lane);
                }
            }

            for (var at = 0; (at < indices.Count); at++) {
                active[at] = offsets[indices[at]];
                symbols[at] = input[(from[indices[at]] + step)];
            }

            automaton.StepLanes(offsets: active.AsSpan(start: 0, length: indices.Count), symbols: symbols.AsSpan(start: 0, length: indices.Count));

            for (var at = 0; (at < indices.Count); at++) {
                offsets[indices[at]] = active[at];
            }
        }

        for (var lane = 0; (lane < lanes); lane++) {
            if (automaton.IsRejected(packed: offsets[lane])) {
                return false;
            }
        }

        return automaton.Accepts(packed: offsets[(lanes - 1)]);
    }
}
