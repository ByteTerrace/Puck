namespace Puck.Maths;

/// <summary>The answer of a <see cref="BooleanSatisfiability"/> solve.</summary>
public enum SatisfiabilityResult : byte {
    /// <summary>An assignment satisfies every clause; <see cref="BooleanSatisfiability.Value"/> reads it.</summary>
    Satisfiable,
    /// <summary>No assignment satisfies every clause.</summary>
    Unsatisfiable,
    /// <summary>The conflict budget ran out before either answer was established.</summary>
    Unknown,
}

/// <summary>A conflict-driven clause-learning solver for Boolean formulas in conjunctive normal form: clauses of
/// literals over numbered variables, a literal written as <c>+v</c> or <c>−v</c> for variable <c>v</c> ≥ 1. It
/// propagates units through two watched literals per clause (each watch carrying a blocking literal that skips a
/// satisfied clause unread), learns the first-unique-implication-point clause of each conflict with the literals its
/// other literals imply removed, jumps back to that clause's second-highest level, picks the most active unassigned
/// variable (activity bumped on every variable a conflict's analysis touches, with geometric decay) in its last
/// assigned polarity, restarts on the Luby sequence, and at restarts deletes the worse half of its learnt clauses by
/// how many decision levels each spanned.</summary>
/// <remarks>Every choice is a function of the clauses in the order they were added: the same formula gives the same
/// answer and the same assignment on every machine. Activities are integers: the bump grows by a nineteenth each
/// conflict (a decay of about 0.95) and every activity is shifted down together before one could overflow, so no
/// float reaches a choice, and ties go to the lower-numbered variable.</remarks>
public sealed class BooleanSatisfiability {
    private const ulong ActivityCeiling = (1UL << 62);
    // The least increment, so a nineteenth of it is never zero, a rescale included.
    private const ulong ActivityFloor = (1UL << 24);
    private const int ActivityRescale = 40;
    private const int ReduceFirst = 2000;
    private const int ReduceStep = 300;
    private const int RestartUnit = 100;

    // The clause arena: a clause at reference r holds its length at r, its glue at r + 1 (zero for a clause the
    // caller added, else how many decision levels the learnt clause spanned), and its literals from r + 2. Literal
    // v true is 2v and false 2v + 1, so negation flips the low bit; its watched literals are its first two.
    private int[] m_arena = new int[1024];
    private int m_arenaLength;
    private int m_learnts;
    // Per literal: its value (1 true, −1 false, 0 unassigned), and the clauses watching it become false, each with a
    // blocking literal from the same clause.
    private sbyte[] m_literalValue = new sbyte[4];
    private Watches[] m_watches = [new(), new(), new(), new()];
    // Per variable.
    private ulong[] m_activity = new ulong[2];
    private int[] m_heapIndex = [-1, -1];
    private int[] m_level = new int[2];
    private bool[] m_phase = new bool[2];
    private int[] m_reason = [-1, -1];
    private bool[] m_seen = new bool[2];
    private int[] m_heap = new int[2];
    private int m_heapCount;
    private int[] m_trail = new int[2];
    private int m_trailCount;
    private readonly List<int> m_trailLimits = [];
    private readonly Stack<int> m_implied = new();
    private readonly List<int> m_marked = [];
    private readonly List<int> m_clause = [];
    private ulong m_activityIncrement = ActivityFloor;
    private bool m_contradiction;
    private int m_propagated;

    /// <summary>Gets how many conflicts the last <see cref="Solve"/> met.</summary>
    public long Conflicts { get; private set; }
    /// <summary>Gets how many variables the formula has; they are numbered 1..<see cref="Variables"/>.</summary>
    public int Variables { get; private set; }

    /// <summary>Adds a variable.</summary>
    /// <returns>The new variable's number.</returns>
    public int AddVariable() {
        var variable = ++Variables;

        if (variable >= m_level.Length) {
            var capacity = (2 * m_level.Length);

            Array.Resize(array: ref m_activity, newSize: capacity);
            Array.Resize(array: ref m_heapIndex, newSize: capacity);
            Array.Resize(array: ref m_level, newSize: capacity);
            Array.Resize(array: ref m_phase, newSize: capacity);
            Array.Resize(array: ref m_reason, newSize: capacity);
            Array.Resize(array: ref m_seen, newSize: capacity);
            Array.Resize(array: ref m_heap, newSize: capacity);
            Array.Resize(array: ref m_trail, newSize: capacity);
            Array.Resize(array: ref m_literalValue, newSize: (2 * capacity));
            Array.Resize(array: ref m_watches, newSize: (2 * capacity));

            for (var literal = (2 * variable); (literal < m_watches.Length); literal++) {
                m_watches[literal] = new();
            }
        }

        m_reason[variable] = -1;
        m_heapIndex[variable] = -1;
        HeapInsert(variable: variable);

        return variable;
    }
    /// <summary>Adds a clause: at least one of its literals holds. A clause repeating a literal is reduced, one holding
    /// a literal and its negation is dropped, and an empty clause makes the formula unsatisfiable. Clauses may be
    /// added between solves.</summary>
    /// <param name="literals">The literals, each <c>+v</c> or <c>−v</c> for a variable 1..<see cref="Variables"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">A literal names no variable.</exception>
    public void AddClause(ReadOnlySpan<int> literals) {
        Backtrack(level: 0);

        var clause = m_clause;

        clause.Clear();

        foreach (var literal in literals) {
            var variable = Math.Abs(value: literal);

            if ((literal == 0) || (variable > Variables)) {
                throw new ArgumentOutOfRangeException(paramName: nameof(literals), message: $"Literal {literal} names no variable.");
            }

            var encoded = ((2 * variable) + ((literal < 0) ? 1 : 0));

            if (clause.Contains(item: (encoded ^ 1))) {
                return;
            }

            if (!clause.Contains(item: encoded)) {
                clause.Add(item: encoded);
            }
        }

        if (clause.Count == 0) {
            m_contradiction = true;
        }
        else if (clause.Count == 1) {
            m_contradiction |= !Enqueue(literal: clause[0], reason: -1);
        }
        else {
            _ = Attach(literals: clause, glue: 0);
        }
    }
    /// <summary>Searches for an assignment that satisfies every clause.</summary>
    /// <param name="conflictBudget">The most conflicts the search meets before it answers
    /// <see cref="SatisfiabilityResult.Unknown"/>.</param>
    /// <returns>The answer.</returns>
    public SatisfiabilityResult Solve(long conflictBudget) {
        Conflicts = 0L;
        Backtrack(level: 0);
        // Level-zero units propagate again from the start, so clauses added after an earlier solve see them.
        m_propagated = 0;

        if (m_contradiction || (Propagate() >= 0)) {
            m_contradiction = true;

            return SatisfiabilityResult.Unsatisfiable;
        }

        var learnt = new List<int>();
        var levelStamps = new int[(Variables + 1)];
        var stamp = 0;
        var reduceAt = (m_learnts + ReduceFirst);

        for (var restart = 1; ; restart++) {
            var limit = (Luby(index: restart) * RestartUnit);

            for (var conflicts = 0L; ; ) {
                var conflict = Propagate();

                if (conflict >= 0) {
                    if (++Conflicts > conflictBudget) {
                        Backtrack(level: 0);

                        return SatisfiabilityResult.Unknown;
                    }

                    if (m_trailLimits.Count == 0) {
                        m_contradiction = true;

                        return SatisfiabilityResult.Unsatisfiable;
                    }

                    Backtrack(level: Analyze(conflict: conflict, learnt: learnt));

                    if (learnt.Count == 1) {
                        _ = Enqueue(literal: learnt[0], reason: -1);
                    }
                    else {
                        var glue = 0;

                        stamp++;

                        foreach (var literal in learnt) {
                            var level = m_level[(literal >> 1)];

                            if (levelStamps[level] != stamp) {
                                levelStamps[level] = stamp;
                                glue++;
                            }
                        }

                        _ = Enqueue(literal: learnt[0], reason: Attach(literals: learnt, glue: glue));
                        m_learnts++;
                    }

                    m_activityIncrement += (m_activityIncrement / 19UL);

                    if (m_activityIncrement > ActivityCeiling) {
                        Rescale();
                    }

                    conflicts++;

                    continue;
                }

                if (conflicts >= limit) {
                    Backtrack(level: 0);

                    if (m_learnts >= reduceAt) {
                        Reduce();
                        reduceAt = (m_learnts + ReduceFirst + (ReduceStep * restart));
                    }

                    break;
                }

                var decision = PickBranch();

                if (decision < 0) {
                    return SatisfiabilityResult.Satisfiable;
                }

                m_trailLimits.Add(item: m_trailCount);
                _ = Enqueue(literal: decision, reason: -1);
            }
        }
    }
    /// <summary>Reads a variable's value in the assignment the last satisfiable <see cref="Solve"/> found.</summary>
    /// <param name="variable">The variable, 1..<see cref="Variables"/>.</param>
    /// <returns><see langword="true"/> when the variable is true.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="variable"/> is outside 1..<see cref="Variables"/>.</exception>
    public bool Value(int variable) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: variable, other: 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: variable, other: Variables);

        return (m_literalValue[(2 * variable)] == 1);
    }

    // The Luby restart sequence 1, 1, 2, 1, 1, 2, 4, …, one-based.
    // The order learnt clauses are reduced in, by arena reference: glue ascending, then length, then the newer first.
    private readonly record struct LearntOrder(int[] Arena) : IComparer<int> {
        public int Compare(int left, int right) {
            var order = Arena[(left + 1)].CompareTo(value: Arena[(right + 1)]);

            if (order == 0) {
                order = Arena[left].CompareTo(value: Arena[right]);
            }

            return ((order != 0) ? order : right.CompareTo(value: left));
        }
    }
    private static long Luby(int index) {
        var size = 1L;
        var sequence = 0;
        var position = (long)(index - 1);

        while (size < (position + 1L)) {
            sequence++;
            size = ((2L * size) + 1L);
        }

        while ((size - 1L) != position) {
            size = ((size - 1L) >> 1);
            sequence--;
            position %= size;
        }

        return (1L << sequence);
    }

    // The first-unique-implication-point clause of a conflict: resolve backward along the trail until one literal of
    // the conflict level remains, which goes first. Then every other literal whose reason's literals are all in the
    // clause, or are themselves so implied, is removed. The literal of the highest remaining level goes second, and
    // the level it names is the one to jump back to.
    private int Analyze(int conflict, List<int> learnt) {
        learnt.Clear();
        learnt.Add(item: 0);

        var level = m_trailLimits.Count;
        var pending = 0;
        var literal = -1;
        var index = (m_trailCount - 1);
        var clause = conflict;

        do {
            var size = m_arena[clause];

            for (var at = ((literal < 0) ? 0 : 1); (at < size); at++) {
                var other = m_arena[(clause + 2 + at)];
                var variable = (other >> 1);

                if (!m_seen[variable] && (m_level[variable] > 0)) {
                    m_seen[variable] = true;
                    Bump(variable: variable);

                    if (m_level[variable] == level) {
                        pending++;
                    }
                    else {
                        learnt.Add(item: other);
                    }
                }
            }

            while (!m_seen[(m_trail[index] >> 1)]) {
                index--;
            }

            literal = m_trail[index--];
            clause = m_reason[(literal >> 1)];
            m_seen[(literal >> 1)] = false;
            pending--;
        } while (pending > 0);

        learnt[0] = (literal ^ 1);

        var marked = m_marked;
        var kept = 1;

        marked.Clear();
        marked.AddRange(collection: learnt);

        for (var at = 1; (at < learnt.Count); at++) {
            if ((m_reason[(learnt[at] >> 1)] < 0) || !Implied(literal: learnt[at], marked: marked)) {
                learnt[kept++] = learnt[at];
            }
        }

        learnt.RemoveRange(index: kept, count: (learnt.Count - kept));

        var backjump = 0;

        if (learnt.Count > 1) {
            var highest = 1;

            for (var at = 2; (at < learnt.Count); at++) {
                if (m_level[(learnt[at] >> 1)] > m_level[(learnt[highest] >> 1)]) {
                    highest = at;
                }
            }

            (learnt[1], learnt[highest]) = (learnt[highest], learnt[1]);
            backjump = m_level[(learnt[1] >> 1)];
        }

        foreach (var other in marked) {
            m_seen[(other >> 1)] = false;
        }

        return backjump;
    }
    private int Attach(List<int> literals, int glue) {
        var reference = m_arenaLength;
        var needed = (reference + 2 + literals.Count);

        if (needed > m_arena.Length) {
            Array.Resize(array: ref m_arena, newSize: Math.Max(val1: needed, val2: (2 * m_arena.Length)));
        }

        m_arena[reference] = literals.Count;
        m_arena[(reference + 1)] = glue;

        for (var at = 0; (at < literals.Count); at++) {
            m_arena[(reference + 2 + at)] = literals[at];
        }

        m_arenaLength = needed;
        m_watches[(literals[0] ^ 1)].Add(clause: reference, blocker: literals[1]);
        m_watches[(literals[1] ^ 1)].Add(clause: reference, blocker: literals[0]);

        return reference;
    }
    private void Backtrack(int level) {
        if (m_trailLimits.Count <= level) {
            return;
        }

        var limit = m_trailLimits[level];

        for (var at = (m_trailCount - 1); (at >= limit); at--) {
            var literal = m_trail[at];
            var variable = (literal >> 1);

            m_phase[variable] = ((literal & 1) == 0);
            m_literalValue[literal] = 0;
            m_literalValue[(literal ^ 1)] = 0;
            m_reason[variable] = -1;

            if (m_heapIndex[variable] < 0) {
                HeapInsert(variable: variable);
            }
        }

        m_trailCount = limit;
        m_trailLimits.RemoveRange(index: level, count: (m_trailLimits.Count - level));
        m_propagated = m_trailCount;
    }
    // Both the activity and the increment stay at most 2^62, so their sum fits.
    private void Bump(int variable) {
        if ((m_activity[variable] += m_activityIncrement) > ActivityCeiling) {
            Rescale();
        }

        if (m_heapIndex[variable] >= 0) {
            HeapUp(at: m_heapIndex[variable]);
        }
    }
    // Shifts every activity and the increment down together. Order is kept, except that activities equal after the
    // shift now tie, and ties go to the lower variable; the heap is rebuilt since ties reorder it.
    private void Rescale() {
        for (var other = 1; (other <= Variables); other++) {
            m_activity[other] >>= ActivityRescale;
        }

        m_activityIncrement = Math.Max(val1: (m_activityIncrement >> ActivityRescale), val2: ActivityFloor);

        for (var at = ((m_heapCount / 2) - 1); (at >= 0); at--) {
            HeapDown(at: at);
        }
    }
    private bool Enqueue(int literal, int reason) {
        var value = m_literalValue[literal];

        if (value != 0) {
            return (value == 1);
        }

        var variable = (literal >> 1);

        m_literalValue[literal] = 1;
        m_literalValue[(literal ^ 1)] = -1;
        m_level[variable] = m_trailLimits.Count;
        m_reason[variable] = reason;
        m_trail[m_trailCount++] = literal;

        return true;
    }
    private bool HeapBefore(int left, int right) => ((m_activity[left] > m_activity[right]) || ((m_activity[left] == m_activity[right]) && (left < right)));
    private void HeapDown(int at) {
        while (true) {
            var child = ((2 * at) + 1);

            if (child >= m_heapCount) {
                return;
            }

            if (((child + 1) < m_heapCount) && HeapBefore(left: m_heap[(child + 1)], right: m_heap[child])) {
                child++;
            }

            if (!HeapBefore(left: m_heap[child], right: m_heap[at])) {
                return;
            }

            HeapSwap(left: at, right: child);
            at = child;
        }
    }
    private void HeapInsert(int variable) {
        m_heapIndex[variable] = m_heapCount;
        m_heap[m_heapCount++] = variable;
        HeapUp(at: (m_heapCount - 1));
    }
    private void HeapSwap(int left, int right) {
        (m_heap[left], m_heap[right]) = (m_heap[right], m_heap[left]);
        m_heapIndex[m_heap[left]] = left;
        m_heapIndex[m_heap[right]] = right;
    }
    private void HeapUp(int at) {
        while (at > 0) {
            var parent = ((at - 1) >> 1);

            if (!HeapBefore(left: m_heap[at], right: m_heap[parent])) {
                return;
            }

            HeapSwap(left: at, right: parent);
            at = parent;
        }
    }
    // Whether a learnt literal is implied by the clause's other literals: every literal of its reason, transitively
    // through reasons, is marked or fixed at level zero. Literals found implied are marked so later queries stop at
    // them; a failed query unmarks what it marked.
    private bool Implied(int literal, List<int> marked) {
        var stack = m_implied;
        var start = marked.Count;

        stack.Clear();

        stack.Push(item: literal);

        while (stack.TryPop(result: out var current)) {
            var reason = m_reason[(current >> 1)];
            var size = m_arena[reason];

            for (var at = 1; (at < size); at++) {
                var other = m_arena[(reason + 2 + at)];
                var variable = (other >> 1);

                if (m_seen[variable] || (m_level[variable] == 0)) {
                    continue;
                }

                if (m_reason[variable] < 0) {
                    for (var undo = start; (undo < marked.Count); undo++) {
                        m_seen[(marked[undo] >> 1)] = false;
                    }

                    marked.RemoveRange(index: start, count: (marked.Count - start));

                    return false;
                }

                m_seen[variable] = true;
                marked.Add(item: other);
                stack.Push(item: other);
            }
        }

        return true;
    }
    // The most active unassigned variable in its saved polarity, or −1 when every variable holds a value.
    private int PickBranch() {
        while (m_heapCount > 0) {
            var variable = m_heap[0];

            m_heap[0] = m_heap[--m_heapCount];
            m_heapIndex[m_heap[0]] = 0;
            m_heapIndex[variable] = -1;

            if (m_heapCount > 0) {
                HeapDown(at: 0);
            }

            if (m_literalValue[(2 * variable)] == 0) {
                return ((2 * variable) + (m_phase[variable] ? 0 : 1));
            }
        }

        return -1;
    }
    // Unit propagation: a clause is watched by the negations of its first two literals, so it is visited only when
    // one of them becomes false, and not even then when its blocking literal is true. Returns a falsified clause, or
    // −1.
    private int Propagate() {
        var arena = m_arena;
        var values = m_literalValue;

        while (m_propagated < m_trailCount) {
            var falsified = m_trail[m_propagated++];
            var falseLiteral = (falsified ^ 1);
            var watchers = m_watches[falsified];
            var clauses = watchers.Clauses;
            var blockers = watchers.Blockers;
            var count = watchers.Count;
            var kept = 0;

            for (var at = 0; (at < count); at++) {
                var clause = clauses[at];
                var blocker = blockers[at];

                if (values[blocker] == 1) {
                    clauses[kept] = clause;
                    blockers[kept++] = blocker;

                    continue;
                }

                var first = (clause + 2);

                if (arena[first] == falseLiteral) {
                    arena[first] = arena[(first + 1)];
                    arena[(first + 1)] = falseLiteral;
                }

                var other = arena[first];

                if ((other != blocker) && (values[other] == 1)) {
                    clauses[kept] = clause;
                    blockers[kept++] = other;

                    continue;
                }

                var end = (first + arena[clause]);
                var moved = false;

                for (var candidate = (first + 2); (candidate < end); candidate++) {
                    var literal = arena[candidate];

                    if (values[literal] != -1) {
                        arena[(first + 1)] = literal;
                        arena[candidate] = falseLiteral;
                        m_watches[(literal ^ 1)].Add(clause: clause, blocker: other);
                        moved = true;

                        break;
                    }
                }

                if (moved) {
                    continue;
                }

                clauses[kept] = clause;
                blockers[kept++] = other;

                if (!Enqueue(literal: other, reason: clause)) {
                    for (at++; (at < count); at++) {
                        clauses[kept] = clauses[at];
                        blockers[kept++] = blockers[at];
                    }

                    watchers.Count = kept;
                    m_propagated = m_trailCount;

                    return clause;
                }
            }

            watchers.Count = kept;
        }

        return -1;
    }
    // At level zero, deletes the worse half of the learnt clauses (higher glue, then longer, then older), keeping
    // every clause of glue two or less, and compacts the arena. Watched literals stay at each clause's first two
    // positions, so the watch lists are rebuilt from them; level-zero reasons are never read by analysis.
    private void Reduce() {
        var learnts = new List<int>();

        for (var reference = 0; (reference < m_arenaLength); reference += (2 + m_arena[reference])) {
            if (m_arena[(reference + 1)] > 0) {
                learnts.Add(item: reference);
            }
        }

        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: learnts).Sort(comparer: new LearntOrder(Arena: m_arena));

        // A dropped clause is marked by a negative glue, read once by the compaction below.
        for (var rank = (learnts.Count / 2); (rank < learnts.Count); rank++) {
            if (m_arena[(learnts[rank] + 1)] > 2) {
                m_arena[(learnts[rank] + 1)] = -1;
            }
        }

        foreach (var watchers in m_watches) {
            watchers.Count = 0;
        }

        var write = 0;

        m_learnts = 0;

        for (var reference = 0; (reference < m_arenaLength); ) {
            var length = (2 + m_arena[reference]);

            if (m_arena[(reference + 1)] >= 0) {
                Array.Copy(sourceArray: m_arena, sourceIndex: reference, destinationArray: m_arena, destinationIndex: write, length: length);
                m_learnts += ((m_arena[(write + 1)] > 0) ? 1 : 0);
                m_watches[(m_arena[(write + 2)] ^ 1)].Add(clause: write, blocker: m_arena[(write + 3)]);
                m_watches[(m_arena[(write + 3)] ^ 1)].Add(clause: write, blocker: m_arena[(write + 2)]);
                write += length;
            }

            reference += length;
        }

        m_arenaLength = write;

        for (var at = 0; (at < m_trailCount); at++) {
            m_reason[(m_trail[at] >> 1)] = -1;
        }
    }

    // A literal's watches: clause references and, beside each, a literal of that clause whose truth satisfies it.
    private sealed class Watches {
        public int[] Blockers = new int[4];
        public int[] Clauses = new int[4];
        public int Count;

        public void Add(int clause, int blocker) {
            if (Count == Clauses.Length) {
                Array.Resize(array: ref Clauses, newSize: (2 * Count));
                Array.Resize(array: ref Blockers, newSize: (2 * Count));
            }

            Clauses[Count] = clause;
            Blockers[Count++] = blocker;
        }
    }
}
