using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Puck.Maths;

/// <summary>A deterministic finite automaton of at most <see cref="MaxStates"/> states packed so one transition is one
/// table load and one shift: each state is a bit offset into a word, and each symbol's word holds, in the field at a
/// state's offset, the offset of the state it moves to. Stepping is <c>state = word[symbol] &gt;&gt; state</c>, the
/// shift count masked to the word's width as the machine shift masks it, so the low bits of the running value always
/// name the current state and the higher bits are never read. Fields of neighbouring states may overlap, which is what
/// lets more states share one word than whole fields would fit; a search finds offsets that satisfy every transition.
/// </summary>
/// <remarks>
/// <para>A packed value is any word whose low 5 bits (32-bit words) or 6 bits (64-bit words) are a state's offset
/// (<see cref="Encode"/>); <see cref="Step"/> and <see cref="Run"/> return such words with arbitrary high bits, and
/// every member reads only the offset. The word is 32 bits (5-bit fields) when the search finds 32-bit offsets and 64
/// bits (6-bit fields) otherwise; any automaton of at most 6 states packs in 32 bits and any of at most 10 in 64,
/// because fields laid side by side satisfy every transition, and the search reaches larger ones by overlapping
/// them.</para>
/// <para>The table load does not depend on the state, so a run's loads issue ahead of its shifts, and many
/// automata sharing one table step together a vector at a time (<see cref="StepLanes"/>). The packing is derived
/// from the transitions alone by a deterministic search: equal transitions give equal words on every machine.</para>
/// </remarks>
public sealed class ShiftAutomaton {
    /// <summary>The default bound on the offsets <see cref="TryPack"/> tries at each word width.</summary>
    public const long DefaultSearchBudget = (1L << 18);
    /// <summary>The most states one automaton holds: one offset of a 64-bit word each.</summary>
    public const int MaxStates = 64;
    /// <summary>The most symbols one automaton reads: a byte's values.</summary>
    public const int MaxSymbols = 256;

    private readonly ulong m_accepting;
    private readonly byte[] m_offsets;
    private readonly byte[] m_stateAt;
    private readonly uint[]? m_words32;
    private readonly ulong[] m_words;

    private ShiftAutomaton(int wordBits, int symbols, int classes, byte[] offsets, ulong[] words, ulong accepting, int start) {
        WordBits = wordBits;
        Symbols = symbols;
        Classes = classes;
        m_offsets = offsets;
        m_words = words;
        m_accepting = accepting;
        Start = offsets[start];
        m_stateAt = new byte[wordBits];
        m_stateAt.AsSpan().Fill(value: byte.MaxValue);

        for (var state = 0; (state < offsets.Length); state++) {
            m_stateAt[offsets[state]] = (byte)state;
        }

        if (wordBits == 32) {
            m_words32 = new uint[MaxSymbols];

            for (var symbol = 0; (symbol < MaxSymbols); symbol++) {
                m_words32[symbol] = (uint)words[symbol];
            }
        }
    }

    /// <summary>Gets how many distinct transition columns the symbols fall into; symbols with equal columns share one
    /// word's constraints.</summary>
    public int Classes { get; }
    /// <summary>Gets the start state's packed value.</summary>
    public ulong Start { get; }
    /// <summary>Gets how many states the automaton holds.</summary>
    public int States => m_offsets.Length;
    /// <summary>Gets how many symbols the automaton reads, 0..<see cref="Symbols"/> − 1.</summary>
    public int Symbols { get; }
    /// <summary>Gets the packed word's width in bits: 32 with 5-bit fields, or 64 with 6-bit fields.</summary>
    public int WordBits { get; }
    /// <summary>Gets each symbol's packed word, <see cref="MaxSymbols"/> entries; a symbol past
    /// <see cref="Symbols"/> holds zero.</summary>
    public ReadOnlySpan<ulong> Words => m_words;

    /// <summary>Returns whether a packed value names an accepting state.</summary>
    /// <param name="packed">The packed value; only its offset bits are read.</param>
    /// <returns><see langword="true"/> when the state is one of the accepting states.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Accepts(ulong packed) => (((m_accepting >> (int)(packed & (ulong)(WordBits - 1))) & 1UL) != 0UL);
    /// <summary>Returns the state a packed value names.</summary>
    /// <param name="packed">The packed value; only its offset bits are read.</param>
    /// <returns>The state, 0..<see cref="States"/> − 1.</returns>
    /// <exception cref="ArgumentException">The offset names no state.</exception>
    public int Decode(ulong packed) {
        var state = m_stateAt[(int)(packed & (ulong)(WordBits - 1))];

        if (state == byte.MaxValue) {
            throw new ArgumentException(message: $"Offset {(packed & (ulong)(WordBits - 1))} names no state.", paramName: nameof(packed));
        }

        return state;
    }
    /// <summary>Returns a state's packed value: its offset.</summary>
    /// <param name="state">The state, 0..<see cref="States"/> − 1.</param>
    /// <returns>The packed value.</returns>
    public ulong Encode(int state) => m_offsets[state];
    /// <summary>Runs the automaton over a run of symbols from a packed value.</summary>
    /// <param name="symbols">The symbols, each 0..<see cref="Symbols"/> − 1.</param>
    /// <param name="packed">The packed value the run starts from.</param>
    /// <returns>The packed value after the last symbol.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A symbol is <see cref="Symbols"/> or more.</exception>
    public ulong Run(ReadOnlySpan<byte> symbols, ulong packed) {
        RequireSymbols(symbols: symbols);

        if (m_words32 is { } narrow) {
            ref var words = ref MemoryMarshal.GetArrayDataReference(array: narrow);
            var state = (uint)packed;

            foreach (var symbol in symbols) {
                state = (Unsafe.Add(source: ref words, elementOffset: symbol) >> (int)state);
            }

            return state;
        }
        else {
            ref var words = ref MemoryMarshal.GetArrayDataReference(array: m_words);
            var state = packed;

            foreach (var symbol in symbols) {
                state = (Unsafe.Add(source: ref words, elementOffset: symbol) >> (int)state);
            }

            return state;
        }
    }
    /// <summary>Returns the packed value one symbol moves a packed value to.</summary>
    /// <param name="packed">The packed value; only its offset bits are read.</param>
    /// <param name="symbol">The symbol, 0..<see cref="Symbols"/> − 1.</param>
    /// <returns>The next packed value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong Step(ulong packed, int symbol) => ((m_words32 is { } narrow)
        ? (narrow[symbol] >> (int)packed)
        : (m_words[symbol] >> (int)packed));
    /// <summary>Steps many automata sharing this table one symbol each: lane <c>i</c> moves from the state whose
    /// offset <paramref name="offsets"/>[i] holds by symbol <paramref name="symbols"/>[i], and holds the next state's
    /// offset. On hardware with gathers a 32-bit table steps eight lanes per instruction; every lane's answer is the
    /// one <see cref="Step"/> gives.</summary>
    /// <param name="offsets">The lanes' states as offsets (<see cref="Encode"/>), overwritten with the next states'
    /// offsets.</param>
    /// <param name="symbols">One symbol per lane, each 0..<see cref="Symbols"/> − 1.</param>
    /// <exception cref="ArgumentException">The spans differ in length.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A symbol is <see cref="Symbols"/> or more.</exception>
    public void StepLanes(Span<uint> offsets, ReadOnlySpan<byte> symbols) {
        if (offsets.Length != symbols.Length) {
            throw new ArgumentException(message: "One symbol is owed per lane.", paramName: nameof(symbols));
        }

        RequireSymbols(symbols: symbols);

        var mask = (uint)(WordBits - 1);
        var lane = 0;

        if ((m_words32 is { } narrow) && Avx2.IsSupported) {
            lane = StepLanesGathered(offsets: offsets, symbols: symbols, words: narrow);
        }

        for (; (lane < offsets.Length); lane++) {
            offsets[lane] = ((uint)Step(packed: (offsets[lane] & mask), symbol: symbols[lane]) & mask);
        }
    }
    /// <summary>Packs a complete automaton: finds an offset for every state such that one word per symbol holds every
    /// transition, trying 32-bit words first and 64-bit words after.</summary>
    /// <param name="transitions">The transition table, row-major: entry <c>state * symbols + symbol</c> is the state
    /// that symbol moves that state to. Its length is a multiple of <paramref name="symbols"/>, giving the state
    /// count, 1..<see cref="MaxStates"/>.</param>
    /// <param name="symbols">How many symbols the automaton reads, 1..<see cref="MaxSymbols"/>.</param>
    /// <param name="start">The start state.</param>
    /// <param name="accepting">The accepting states, bit <c>state</c> set for each.</param>
    /// <param name="automaton">The packed automaton, or <see langword="null"/> when no packing was found.</param>
    /// <param name="searchBudget">The most offsets the search tries at each word width before it moves to the next
    /// width or gives up.</param>
    /// <returns><see langword="true"/> when a packing was found.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A count, the start state, an accepting bit or a transition is
    /// out of range.</exception>
    public static bool TryPack(ReadOnlySpan<int> transitions, int symbols, int start, ulong accepting, out ShiftAutomaton? automaton, long searchBudget = DefaultSearchBudget) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: symbols, other: 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: symbols, other: MaxSymbols);
        ArgumentOutOfRangeException.ThrowIfZero(value: transitions.Length);

        if ((transitions.Length % symbols) != 0) {
            throw new ArgumentOutOfRangeException(paramName: nameof(transitions), message: "The table's length is not a whole number of rows.");
        }

        var states = (transitions.Length / symbols);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: states, other: MaxStates);
        ArgumentOutOfRangeException.ThrowIfNegative(value: start);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: start, other: states);

        if ((states < 64) && ((accepting >> states) != 0UL)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(accepting), message: "An accepting bit names no state.");
        }

        foreach (var target in transitions) {
            ArgumentOutOfRangeException.ThrowIfNegative(value: target, paramName: nameof(transitions));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: target, other: states, paramName: nameof(transitions));
        }

        var (classOf, columns) = ClassesOf(transitions: transitions, states: states, symbols: symbols);
        var order = AssignmentOrder(columns: columns, states: states, start: start);
        foreach (var wordBits in (ReadOnlySpan<int>)[32, 64]) {
            var remaining = searchBudget;

            if (OffsetSearch.TryFind(columns: columns, order: order, states: states, wordBits: wordBits, budget: ref remaining, offsets: out var offsets, words: out var classWords)) {
                var words = new ulong[MaxSymbols];
                var acceptingOffsets = 0UL;

                for (var symbol = 0; (symbol < symbols); symbol++) {
                    words[symbol] = classWords[classOf[symbol]];
                }

                for (var state = 0; (state < states); state++) {
                    if (((accepting >> state) & 1UL) != 0UL) {
                        acceptingOffsets |= (1UL << offsets[state]);
                    }
                }

                automaton = new ShiftAutomaton(
                    accepting: acceptingOffsets,
                    classes: columns.Length,
                    offsets: offsets,
                    start: start,
                    symbols: symbols,
                    wordBits: wordBits,
                    words: words
                );

                return true;
            }
        }

        automaton = null;

        return false;
    }

    // The order states take offsets in: states every symbol leaves in place first (an absorbing state takes offset 0,
    // whose all-zero field holds itself for free), then the rest breadth-first from the start, so a state's targets
    // receive offsets soon after it and their constraints prune early, then any the start cannot reach.
    private static int[] AssignmentOrder(int[][] columns, int states, int start) {
        var order = new List<int>(capacity: states);
        var placed = new bool[states];

        for (var state = 0; (state < states); state++) {
            if (columns.All(predicate: column => (column[state] == state))) {
                order.Add(item: state);
                placed[state] = true;
            }
        }

        var queue = new Queue<int>();

        for (var root = start; (order.Count < states); root = Array.IndexOf(array: placed, value: false)) {
            if (!placed[root]) {
                placed[root] = true;
                order.Add(item: root);
            }

            queue.Enqueue(item: root);

            while (queue.TryDequeue(result: out var state)) {
                foreach (var column in columns) {
                    var target = column[state];

                    if (!placed[target]) {
                        placed[target] = true;
                        order.Add(item: target);
                        queue.Enqueue(item: target);
                    }
                }
            }
        }

        return [.. order];
    }
    // Symbols whose transition columns are equal need one word between them; classes are numbered in first-seen
    // symbol order so the packing is a function of the table alone.
    private static (int[] ClassOf, int[][] Columns) ClassesOf(ReadOnlySpan<int> transitions, int states, int symbols) {
        var classOf = new int[symbols];
        var columns = new List<int[]>();
        var known = new Dictionary<int[], int>(comparer: SequenceEqualityComparer<int>.Instance);

        for (var symbol = 0; (symbol < symbols); symbol++) {
            var column = new int[states];

            for (var state = 0; (state < states); state++) {
                column[state] = transitions[((state * symbols) + symbol)];
            }

            if (!known.TryGetValue(key: column, value: out var @class)) {
                @class = columns.Count;
                known.Add(key: column, value: @class);
                columns.Add(item: column);
            }

            classOf[symbol] = @class;
        }

        return (classOf, [.. columns]);
    }
    private void RequireSymbols(ReadOnlySpan<byte> symbols) {
        if ((Symbols < MaxSymbols) && (symbols.IndexOfAnyInRange(lowInclusive: (byte)Symbols, highInclusive: byte.MaxValue) is >= 0 and var at)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(symbols), message: $"Symbol {symbols[at]} at {at} is past the automaton's {Symbols} symbols.");
        }
    }
    // Eight lanes at a time: gather each lane's symbol word, shift it by the lane's offset, keep the field. Returns
    // the first lane it left for the scalar tail.
    private static unsafe int StepLanesGathered(Span<uint> offsets, ReadOnlySpan<byte> symbols, uint[] words) {
        var lane = 0;
        var fieldMask = Vector256.Create(value: 31U);

        fixed (uint* table = words)
        fixed (uint* states = offsets)
        fixed (byte* read = symbols) {
            for (; ((lane + Vector256<uint>.Count) <= offsets.Length); lane += Vector256<uint>.Count) {
                var indices = Avx2.ConvertToVector256Int32(address: (read + lane));
                var gathered = Avx2.GatherVector256(baseAddress: (int*)table, index: indices, scale: 4).AsUInt32();
                var current = (Avx.LoadVector256(address: (states + lane)) & fieldMask);

                Avx.Store(address: (states + lane), source: (Avx2.ShiftRightLogicalVariable(value: gathered, count: current) & fieldMask));
            }
        }

        return lane;
    }

    // A depth-first search for distinct offsets under which every class's word can hold every field: each class
    // keeps the bits its fields have fixed so far, and an offset is refused the moment a field it completes disagrees
    // with a fixed bit, or a target's offset needs bits past the word's top (the shift brings in zeros there). Bits no
    // field fixes stay zero.
    private static class OffsetSearch {
        public static bool TryFind(int[][] columns, int[] order, int states, int wordBits, ref long budget, out byte[] offsets, out ulong[] words) {
            var search = new Search(columns: columns, order: order, states: states, wordBits: wordBits);
            var found = search.Assign(depth: 0, budget: ref budget);

            offsets = [.. search.Offsets.Select(selector: offset => (byte)offset)];
            words = search.Values;

            return found;
        }

        private sealed class Search {
            private readonly int[][] m_columns;
            private readonly ulong m_fieldMask;
            private readonly ulong[] m_known;
            private readonly int[] m_order;
            private readonly (int Source, int Class)[][] m_into;
            private readonly Stack<(int Class, ulong Known, ulong Value)> m_undo = new();
            private readonly ulong m_wordMask;
            private readonly int m_wordBits;
            private ulong m_fields;
            private ulong m_used;

            public Search(int[][] columns, int[] order, int states, int wordBits) {
                m_columns = columns;
                m_order = order;
                m_wordBits = wordBits;
                m_wordMask = ((wordBits == 64) ? ulong.MaxValue : ((1UL << wordBits) - 1UL));
                m_fieldMask = ((wordBits == 64) ? 63UL : 31UL);
                m_known = new ulong[columns.Length];
                Values = new ulong[columns.Length];
                Offsets = new int[states];
                Offsets.AsSpan().Fill(value: -1);

                var into = new List<(int, int)>[states];

                for (var state = 0; (state < states); state++) {
                    into[state] = [];
                }

                for (var @class = 0; (@class < columns.Length); @class++) {
                    for (var state = 0; (state < states); state++) {
                        into[columns[@class][state]].Add(item: (state, @class));
                    }
                }

                m_into = [.. into.Select(selector: sources => sources.ToArray())];
            }

            public int[] Offsets { get; }
            public ulong[] Values { get; }

            public bool Assign(int depth, ref long budget) {
                if (depth == m_order.Length) {
                    return true;
                }

                var state = m_order[depth];

                // Offsets whose whole field clears every placed field come first, so automata small enough to lay
                // their fields side by side pack on the first descent; overlapping offsets follow.
                for (var pass = 0; (pass < 2); pass++) {
                    for (var offset = 0; (offset < m_wordBits); offset++) {
                        var field = (m_fieldMask << offset);
                        var clear = (((field & m_wordMask) == field) && ((field & m_fields) == 0UL));

                        if ((((m_used >> offset) & 1UL) != 0UL) || (clear != (pass == 0))) {
                            continue;
                        }

                        if (--budget < 0L) {
                            return false;
                        }

                        var mark = m_undo.Count;
                        var fields = m_fields;

                        Offsets[state] = offset;
                        m_used |= (1UL << offset);
                        m_fields |= (field & m_wordMask);

                        if (Constrain(state: state) && Assign(depth: (depth + 1), budget: ref budget)) {
                            return true;
                        }

                        while (m_undo.Count > mark) {
                            var (@class, known, value) = m_undo.Pop();

                            m_known[@class] = known;
                            Values[@class] = value;
                        }

                        m_fields = fields;
                        m_used &= ~(1UL << offset);
                        Offsets[state] = -1;

                        if (budget < 0L) {
                            return false;
                        }
                    }
                }

                return false;
            }

            // Fixes every field the new offset completes: the state's own fields toward targets that hold offsets,
            // and the fields of placed states whose transitions land on it.
            private bool Constrain(int state) {
                for (var @class = 0; (@class < m_columns.Length); @class++) {
                    var target = m_columns[@class][state];

                    if ((Offsets[target] >= 0) && !Fix(@class: @class, at: Offsets[state], target: Offsets[target])) {
                        return false;
                    }
                }

                foreach (var (source, @class) in m_into[state]) {
                    if ((source != state) && (Offsets[source] >= 0) && !Fix(@class: @class, at: Offsets[source], target: Offsets[state])) {
                        return false;
                    }
                }

                return true;
            }
            private bool Fix(int @class, int at, int target) {
                var room = (m_wordBits - at);

                if ((room < 64) && ((((ulong)target) >> room) != 0UL)) {
                    return false;
                }

                var field = ((m_fieldMask << at) & m_wordMask);
                var bits = ((((ulong)target) << at) & m_wordMask);
                var known = m_known[@class];
                var value = Values[@class];

                if ((known & field & (value ^ bits)) != 0UL) {
                    return false;
                }

                if ((known & field) != field) {
                    m_undo.Push(item: (@class, known, value));
                    m_known[@class] = (known | field);
                    Values[@class] = (value | bits);
                }

                return true;
            }
        }
    }
}
