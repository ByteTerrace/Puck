using System.Text;
using System.Text.Unicode;

namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="ShiftAutomaton"/>: packed stepping against a plain walk of the transition table it
/// was packed from, and a packed UTF-8 validator against the runtime's own validator.</summary>
internal static class ShiftAutomatonClaims {
    private const int Accept = 0;
    private const int Reject = 1;

    public static string? StepVsTable() {
        var random = new Random(Seed: 20261201);

        for (var trial = 0; (trial < 400); trial++) {
            var states = ((trial < 300) ? (1 + (trial % 10)) : (11 + random.Next(maxValue: 14)));
            var symbols = (((trial % 7) == 0) ? ShiftAutomaton.MaxSymbols : (1 + random.Next(maxValue: 40)));
            var table = new int[(states * symbols)];
            var accepting = 0UL;

            for (var entry = 0; (entry < table.Length); entry++) {
                table[entry] = random.Next(maxValue: states);
            }

            for (var state = 0; (state < states); state++) {
                if (random.Next(maxValue: 2) == 0) {
                    accepting |= (1UL << state);
                }
            }

            var start = random.Next(maxValue: states);

            // Past ten states a packing may not exist, so those trials search briefly and check only what they find.
            var budget = ((states <= 10) ? ShiftAutomaton.DefaultSearchBudget : (1L << 12));

            if (!ShiftAutomaton.TryPack(transitions: table, symbols: symbols, start: start, accepting: accepting, automaton: out var automaton, searchBudget: budget)) {
                if (states <= 10) {
                    return $"trial {trial}: {states} states over {symbols} symbols found no packing";
                }

                continue;
            }

            if ((states <= 6) && (automaton!.WordBits != 32)) {
                return $"trial {trial}: {states} states packed in {automaton.WordBits} bits, not 32";
            }

            if (Check(automaton: automaton!, table: table, states: states, symbols: symbols, start: start, accepting: accepting, random: random) is { } failure) {
                return $"trial {trial} ({states} states, {symbols} symbols, {automaton!.WordBits}-bit): {failure}";
            }
        }

        int[] two = [0, 1, 1, 0];

        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: two, symbols: 2, start: 2, accepting: 0UL, automaton: out _))) { return "a start past the states is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: two, symbols: 3, start: 0, accepting: 0UL, automaton: out _))) { return "a ragged table is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => ShiftAutomaton.TryPack(transitions: [0, 2], symbols: 1, start: 0, accepting: 0UL, automaton: out _))) { return "a transition past the states is not refused"; }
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

        if (!ShiftAutomaton.TryPack(transitions: table, symbols: 256, start: Accept, accepting: (1UL << Accept), automaton: out var automaton)) {
            return "the nine-state UTF-8 automaton found no packing";
        }

        if (Check(automaton: automaton!, table: table, states: 9, symbols: 256, start: Accept, accepting: (1UL << Accept), random: new Random(Seed: 3629)) is { } shape) {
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

                if (Disagrees(automaton: automaton!, input: bytes.AsSpan(start: 0, length: length)) is { } failure) {
                    return failure;
                }
            }
        }

        var random = new Random(Seed: 3629);
        var text = new List<byte>();
        var scalar = new byte[4];

        for (var trial = 0; (trial < 4000); trial++) {
            text.Clear();

            var runes = random.Next(maxValue: 40);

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

            if (Disagrees(automaton: automaton!, input: input) is { } failure) {
                return failure;
            }

            var split = ((input.Length == 0) ? 0 : random.Next(maxValue: (input.Length + 1)));
            var resumed = automaton!.Run(symbols: input.AsSpan(start: split), packed: automaton.Run(symbols: input.AsSpan(start: 0, length: split), packed: automaton.Start));

            if (automaton.Accepts(packed: resumed) != Utf8.IsValid(value: input)) {
                return $"split at {split} of {Convert.ToHexString(inArray: input)}: the resumed run disagrees with the whole";
            }
        }

        return null;
    }

    // The automaton against an independent walk of its own table: every state's step by every symbol, runs over
    // seeded strings (whole and resumed), acceptance, the offset round trip, and lane stepping at every length that
    // crosses a vector's width.
    private static string? Check(ShiftAutomaton automaton, int[] table, int states, int symbols, int start, ulong accepting, Random random) {
        if ((automaton.States != states) || (automaton.Symbols != symbols)) {
            return $"reports {automaton.States} states over {automaton.Symbols} symbols";
        }

        if (automaton.Decode(packed: automaton.Start) != start) {
            return $"starts at {automaton.Decode(packed: automaton.Start)}, not {start}";
        }

        for (var state = 0; (state < states); state++) {
            var packed = automaton.Encode(state: state);

            if (automaton.Decode(packed: packed) != state) {
                return $"state {state} decodes as {automaton.Decode(packed: packed)}";
            }

            if (automaton.Accepts(packed: packed) != (((accepting >> state) & 1UL) != 0UL)) {
                return $"state {state} accepts {automaton.Accepts(packed: packed)}";
            }

            for (var symbol = 0; (symbol < symbols); symbol++) {
                var next = automaton.Decode(packed: automaton.Step(packed: packed, symbol: symbol));

                if (next != table[((state * symbols) + symbol)]) {
                    return $"state {state} by {symbol} steps to {next}, not {table[((state * symbols) + symbol)]}";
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
                walked = table[((walked * symbols) + symbol)];
            }

            var run = automaton.Run(symbols: input, packed: automaton.Start);

            if (automaton.Decode(packed: run) != walked) {
                return $"a run of {input.Length} ends at {automaton.Decode(packed: run)}, not {walked}";
            }

            if (automaton.Accepts(packed: run) != (((accepting >> walked) & 1UL) != 0UL)) {
                return $"a run of {input.Length} ending at {walked} accepts {automaton.Accepts(packed: run)}";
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
                if ((offsets[lane] != automaton.Encode(state: expected[lane])) || (automaton.Decode(packed: offsets[lane]) != expected[lane])) {
                    return $"lane {lane} of {lanes} holds offset {offsets[lane]}, not state {expected[lane]}'s";
                }
            }
        }

        return null;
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
    // RFC 3629's well-formed byte sequences as a nine-state automaton: Accept between scalars, Reject absorbing, three
    // states owing one to three continuation bytes, and four lead states whose first continuation is narrowed (E0 to
    // A0..BF against overlong forms, ED to 80..9F against surrogates, F0 to 90..BF against overlong forms, F4 to
    // 80..8F against values past U+10FFFF).
    private static int[] Utf8Table() {
        const int OweOne = 2;
        const int OweTwo = 3;
        const int OweThree = 4;
        const int LeadE0 = 5;
        const int LeadED = 6;
        const int LeadF0 = 7;
        const int LeadF4 = 8;
        var table = new int[(9 * 256)];

        table.AsSpan().Fill(value: Reject);

        void Range(int state, int low, int high, int target) {
            for (var symbol = low; (symbol <= high); symbol++) {
                table[((state * 256) + symbol)] = target;
            }
        }

        Range(state: Accept, low: 0x00, high: 0x7F, target: Accept);
        Range(state: Accept, low: 0xC2, high: 0xDF, target: OweOne);
        Range(state: Accept, low: 0xE0, high: 0xE0, target: LeadE0);
        Range(state: Accept, low: 0xE1, high: 0xEC, target: OweTwo);
        Range(state: Accept, low: 0xED, high: 0xED, target: LeadED);
        Range(state: Accept, low: 0xEE, high: 0xEF, target: OweTwo);
        Range(state: Accept, low: 0xF0, high: 0xF0, target: LeadF0);
        Range(state: Accept, low: 0xF1, high: 0xF3, target: OweThree);
        Range(state: Accept, low: 0xF4, high: 0xF4, target: LeadF4);
        Range(state: OweOne, low: 0x80, high: 0xBF, target: Accept);
        Range(state: OweTwo, low: 0x80, high: 0xBF, target: OweOne);
        Range(state: OweThree, low: 0x80, high: 0xBF, target: OweTwo);
        Range(state: LeadE0, low: 0xA0, high: 0xBF, target: OweOne);
        Range(state: LeadED, low: 0x80, high: 0x9F, target: OweOne);
        Range(state: LeadF0, low: 0x90, high: 0xBF, target: OweTwo);
        Range(state: LeadF4, low: 0x80, high: 0x8F, target: OweTwo);

        return table;
    }
}
