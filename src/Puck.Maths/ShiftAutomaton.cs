using System.Numerics;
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
/// lets more states share one word than whole fields would fit; an exact search finds offsets that satisfy every
/// transition.</summary>
/// <remarks>
/// <para>A packed value is any word whose low 5 bits (32-bit words) or 6 bits (64-bit words) are an offset;
/// <see cref="Step"/> and <see cref="Run"/> return such words with arbitrary high bits, and every member reads only
/// the offset. The word is 32 bits (5-bit fields) when the search finds 32-bit offsets and 64 bits (6-bit fields)
/// otherwise. A complete automaton of at most 6 states packs in 32 bits and one of at most 10 in 64, because fields
/// laid side by side satisfy every transition; the search reaches larger ones by overlapping them. A rejecting
/// transition costs no state: the offsets no state holds are the rejected run's, closed under every symbol, which is
/// how a 12-state UTF-8 validator that keeps every partial sequence apart fits 32-bit words.</para>
/// <para>The table load does not depend on the state, so a run's loads issue ahead of its shifts, and many
/// automata sharing one table step together a vector at a time (<see cref="StepLanes"/>). The packing is derived
/// from the transitions alone by a deterministic search: equal transitions give equal words on every machine.</para>
/// </remarks>
public sealed class ShiftAutomaton {
    /// <summary>The default bound on the window walks <see cref="TryPack"/> makes at each word width: enough for the
    /// twelve-state UTF-8 validator in 32-bit words with room to spare, and about ten seconds of work when spent.</summary>
    public const long DefaultSearchBudget = (1L << 27);
    /// <summary>The transition that rejects: the run moves to an offset no state holds and stays among them.</summary>
    public const int Reject = -1;
    /// <summary>The most states one automaton holds: one offset of a 64-bit word each.</summary>
    public const int MaxStates = 64;
    /// <summary>The most symbols one automaton reads: a byte's values.</summary>
    public const int MaxSymbols = 256;

    private readonly ulong m_accepting;
    private readonly ulong m_live;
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
            m_live |= (1UL << offsets[state]);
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
    /// <exception cref="ArgumentException">The offset names no state (<see cref="IsRejected"/>).</exception>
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
    /// <summary>Returns whether a packed value's offset names no state: a run that met a <see cref="Reject"/>
    /// transition.</summary>
    /// <param name="packed">The packed value; only its offset bits are read.</param>
    /// <returns><see langword="true"/> when the run has rejected.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsRejected(ulong packed) => (((m_live >> (int)(packed & (ulong)(WordBits - 1))) & 1UL) == 0UL);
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
    /// <summary>Packs an automaton: finds an offset for every state such that one word per symbol holds every
    /// transition, trying 32-bit words first and 64-bit words after. A transition may be <see cref="Reject"/>: it
    /// then lands on some offset no state holds, and every such offset steps to another under every symbol, so a
    /// rejected run stays rejected (<see cref="IsRejected"/>) with no state spent on it.</summary>
    /// <param name="transitions">The transition table, row-major: entry <c>state * symbols + symbol</c> is the state
    /// that symbol moves that state to, or <see cref="Reject"/>. Its length is a multiple of
    /// <paramref name="symbols"/>, giving the state count, 1..<see cref="MaxStates"/>.</param>
    /// <param name="symbols">How many symbols the automaton reads, 1..<see cref="MaxSymbols"/>.</param>
    /// <param name="start">The start state.</param>
    /// <param name="accepting">The accepting states, bit <c>state</c> set for each.</param>
    /// <param name="automaton">The packed automaton, or <see langword="null"/> when no packing was found.</param>
    /// <param name="searchBudget">The most window walks (one class's word checked against one placement, a pass over
    /// the word's bits) the search makes at each word width before it moves to the next width or gives up; the work
    /// is proportional to it. A complete table whose fields fit side by side packs without a search.</param>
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
            ArgumentOutOfRangeException.ThrowIfLessThan(value: target, other: Reject, paramName: nameof(transitions));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: target, other: states, paramName: nameof(transitions));
        }

        var (classOf, columns) = ClassesOf(transitions: transitions, states: states, symbols: symbols);
        var complete = !transitions.Contains(value: Reject);

        foreach (var wordBits in (ReadOnlySpan<int>)[32, 64]) {
            var fieldBits = ((wordBits == 64) ? 6 : 5);
            byte[] offsets;
            ulong[] classWords;

            if (states > wordBits) {
                continue;
            }

            if (complete && ((states * fieldBits) <= wordBits)) {
                (offsets, classWords) = SideBySide(columns: columns, states: states, fieldBits: fieldBits);
            }
            else if (!new OffsetSearch(columns: columns, states: states, wordBits: wordBits, complete: complete).TryFind(budget: searchBudget, offsets: out offsets, words: out classWords)) {
                continue;
            }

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

        automaton = null;

        return false;
    }

    // State s at offset s × fieldBits: no two fields share a bit, so every word holds every transition outright.
    private static (byte[] Offsets, ulong[] Words) SideBySide(int[][] columns, int states, int fieldBits) {
        var offsets = new byte[states];
        var words = new ulong[columns.Length];

        for (var state = 0; (state < states); state++) {
            offsets[state] = (byte)(state * fieldBits);
        }

        for (var @class = 0; (@class < columns.Length); @class++) {
            for (var state = 0; (state < states); state++) {
                words[@class] |= ((ulong)offsets[columns[@class][state]] << offsets[state]);
            }
        }

        return (offsets, words);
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

    // An exact search for distinct offsets. Once offsets are chosen, each class's word is an independent problem: the
    // field (window) at every offset must take a value from an allowed set: the target's offset under a transition,
    // any dead offset (no state's) under a rejection, and any dead offset at a dead offset, which closes the dead
    // offsets under every symbol. A window shares all but one bit with the next, so the words that satisfy every
    // window are the paths of a de Bruijn walk, settled from the top bit down by carrying the set of reachable upper
    // bits: one interleave, mask and fold per bit, with zeros above the top.
    //
    // The search places the state with the fewest feasible offsets next, ascending by offset, and keeps an offset
    // in a state's domain only while placing the state there leaves every class's walk alive. Before every state is
    // placed a window is constrained only as far as is certain: a placed state's rejection or unplaced target needs a
    // value no placed state holds; an unplaced offset needs such a value too, unless a remaining state that may sit
    // there moves under the class to a placed state, whose offset is then allowed. Constraints only tighten as
    // states are placed, so a child's domains are filtered from its parent's. A complete automaton has no dead
    // offset to close, so its unplaced offsets are unconstrained.
    private sealed class OffsetSearch {
        private readonly int[][] m_columns;
        private readonly bool m_complete;
        private readonly ulong[][] m_domains;
        private readonly int m_fieldBits;
        private readonly ulong[] m_open;
        private readonly int[] m_offsets;
        private readonly int m_states;
        private readonly int[] m_stateAt;
        // The bits of a window above its lowest: how many values they take, a mask over a set of those values, and
        // a mask of one such value.
        private readonly int m_upperCount;
        private readonly ulong m_upperSet;
        private readonly ulong m_upperValue;
        private readonly int m_wordBits;
        private long m_budget;
        private ulong m_used;

        public OffsetSearch(int[][] columns, int states, int wordBits, bool complete) {
            m_columns = columns;
            m_states = states;
            m_wordBits = wordBits;
            m_complete = complete;
            m_fieldBits = ((wordBits == 64) ? 6 : 5);
            m_upperCount = (1 << (m_fieldBits - 1));
            m_upperSet = ((1UL << m_upperCount) - 1UL);
            m_upperValue = (ulong)(m_upperCount - 1);
            m_offsets = new int[states];
            m_offsets.AsSpan().Fill(value: -1);
            m_stateAt = new int[wordBits];
            m_stateAt.AsSpan().Fill(value: -1);
            m_open = new ulong[wordBits];
            m_domains = new ulong[(states + 1)][];

            for (var depth = 0; (depth <= states); depth++) {
                m_domains[depth] = new ulong[states];
            }
        }

        private ulong Offsets => ((m_wordBits == 64) ? ulong.MaxValue : ((1UL << m_wordBits) - 1UL));

        public bool TryFind(long budget, out byte[] offsets, out ulong[] words) {
            m_budget = budget;
            m_domains[0].AsSpan().Fill(value: Offsets);
            offsets = new byte[m_states];
            words = new ulong[m_columns.Length];

            if (!Assign(depth: 0)) {
                return false;
            }

            for (var state = 0; (state < m_states); state++) {
                offsets[state] = (byte)m_offsets[state];
            }

            for (var @class = 0; (@class < m_columns.Length); @class++) {
                words[@class] = Word(@class: @class);
            }

            return true;
        }

        private bool Assign(int depth) {
            if (depth == m_states) {
                for (var @class = 0; (@class < m_columns.Length); @class++) {
                    if (!Walks(@class: @class, domains: null)) {
                        return false;
                    }
                }

                return true;
            }

            var domains = m_domains[depth];
            var next = m_domains[(depth + 1)];
            var best = -1;

            for (var state = 0; (state < m_states); state++) {
                if (m_offsets[state] >= 0) {
                    continue;
                }

                var kept = 0UL;

                for (var rest = (domains[state] & ~m_used); (rest != 0UL); rest &= (rest - 1UL)) {
                    var offset = BitOperations.TrailingZeroCount(value: rest);

                    Place(state: state, offset: offset);

                    if (AllWalk(domains: domains)) {
                        kept |= (1UL << offset);
                    }

                    Lift(state: state, offset: offset);
                }

                if (m_budget < 0L) {
                    return false;
                }

                if (kept == 0UL) {
                    return false;
                }

                next[state] = kept;

                if ((best < 0) || (BitOperations.PopCount(value: kept) < BitOperations.PopCount(value: next[best]))) {
                    best = state;
                }
            }

            for (var rest = next[best]; (rest != 0UL); rest &= (rest - 1UL)) {
                var offset = BitOperations.TrailingZeroCount(value: rest);

                Place(state: best, offset: offset);

                if (Assign(depth: (depth + 1))) {
                    return true;
                }

                Lift(state: best, offset: offset);

                if (m_budget < 0L) {
                    return false;
                }
            }

            return false;
        }
        // The allowed values of class c's window at an offset; domains is null once every state is placed.
        private ulong Allowed(int @class, int offset, ulong[]? domains) {
            var state = m_stateAt[offset];

            if (state >= 0) {
                var target = m_columns[@class][state];

                return (((target >= 0) && (m_offsets[target] >= 0)) ? (1UL << m_offsets[target]) : ~m_used);
            }

            if (m_complete) {
                return ulong.MaxValue;
            }

            return ((domains is null) ? ~m_used : (~m_used | m_open[offset]));
        }
        private bool AllWalk(ulong[] domains) {
            for (var @class = 0; (@class < m_columns.Length); @class++) {
                if (!Walks(@class: @class, domains: domains)) {
                    return false;
                }
            }

            return true;
        }
        // Whether some word satisfies every window of a class: the set of upper bits reachable from the top, carried
        // down one bit at a time; a window is the new bit under the upper bits, so the windows a set reaches are
        // its bits doubled and paired (an interleave of the set with itself).
        private bool Walks(int @class, ulong[]? domains) {
            if (--m_budget < 0L) {
                return false;
            }

            if ((domains is not null) && !m_complete) {
                m_open.AsSpan().Clear();

                for (var state = 0; (state < m_states); state++) {
                    var target = m_columns[@class][state];

                    if ((m_offsets[state] >= 0) || (target < 0) || (m_offsets[target] < 0)) {
                        continue;
                    }

                    var value = (1UL << m_offsets[target]);

                    for (var rest = (domains[state] & ~m_used); (rest != 0UL); rest &= (rest - 1UL)) {
                        m_open[BitOperations.TrailingZeroCount(value: rest)] |= value;
                    }
                }
            }

            var reach = 1UL;

            for (var bit = (m_wordBits - 1); (bit >= 0); bit--) {
                var windows = (Interleave(upper: reach) & Allowed(@class: @class, offset: bit, domains: domains));

                reach = ((windows | (windows >> m_upperCount)) & m_upperSet);

                if (reach == 0UL) {
                    return false;
                }
            }

            return true;
        }
        private static ulong Interleave(ulong upper) => ((uint)upper).BitwisePair<uint, ulong>(other: (uint)upper);
        private void Lift(int state, int offset) {
            m_offsets[state] = -1;
            m_stateAt[offset] = -1;
            m_used &= ~(1UL << offset);
        }
        private void Place(int state, int offset) {
            m_offsets[state] = offset;
            m_stateAt[offset] = state;
            m_used |= (1UL << offset);
        }
        // A word for a class once every state is placed: the upper-bit sets from which the bits below can still be
        // completed, gathered from the bottom up, then each bit from the top chosen 0 when that leaves a completion.
        private ulong Word(int @class) {
            var completes = new ulong[(m_wordBits + 1)];
            var pairs = ((m_wordBits == 64) ? 0x5555_5555_5555_5555UL : 0x5555_5555UL);

            completes[0] = m_upperSet;

            for (var bit = 0; (bit < m_wordBits); bit++) {
                var below = completes[bit];
                var windows = (Allowed(@class: @class, offset: bit, domains: null) & (below | (below << m_upperCount)));

                completes[(bit + 1)] = ((windows | (windows >> 1)) & pairs).ParallelBitExtract(mask: pairs);
            }

            var word = 0UL;
            var upper = 0UL;

            for (var bit = (m_wordBits - 1); (bit >= 0); bit--) {
                for (var value = 0UL; (value < 2UL); value++) {
                    var window = (value | (upper << 1));

                    if ((((Allowed(@class: @class, offset: bit, domains: null) >> (int)window) & 1UL) != 0UL) && (((completes[bit] >> (int)(window & m_upperValue)) & 1UL) != 0UL)) {
                        word |= (value << bit);
                        upper = (window & m_upperValue);

                        break;
                    }
                }
            }

            return word;
        }
    }
}
