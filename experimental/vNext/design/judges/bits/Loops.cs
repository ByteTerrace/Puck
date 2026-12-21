// Views.copy and Views.equal for every length, by an invariant at the head of each loop that the tool checks:
// (a) the way in gives it, (b) it and one turn give it again, (c) it and the way out give the sentence.
// Only the induction that joins them is not checked. Lengths, the place of `to` and the turn k are variables.
public static class Loops {
    const ulong F = 0x4000_0000_0000, G = 0x5000_0000_0000, Sp = 0x7000_0000_0008;   // rsp is 8 mod 16 on entry
    static readonly int[] Kept = [3, 5, 12, 13, 14, 15];
    // Bits of equal weight lie beside each other, highest first. A turn counts 64 bytes, so bit i of k weighs i + 6.
    static int Level(int var, int weight) => (70 - weight) * 8 + var;

    public enum Plant { None, TooStrong, TooWeak }

    sealed class Run {
        public readonly Bdd B = new() { Most = 60_000_000 };
        public readonly int[] Lt, Lf, T, K, N, Turns, More;
        /// Where `from` (or `a`) and `b` lie: their low 12 bits are variables, so every alignment and every place within
        /// a page is judged at once.
        public readonly int[] Fa, Ga;
        public Entry E, H;
        /// What is known where the rules are read: a choice that it settles is made without reading the other side.
        public int Care = Bdd.True;
        public int[] Choose(int c, Func<int[]> yes, Func<int[]> no) { c = B.Restrict(c, Care); return c == Bdd.True ? yes() : c == Bdd.False ? no() : Vec.Pick(B, c, yes(), no()); }
        /// The shorter length is n, the other n + more: `to` is the shorter when `toShorter`. n is a variable when
        /// `last` and `fixedN` are null; with `last` it is 64 (k + 1) + last, so that turn k is the last one, else it is `fixedN`.
        public readonly bool ToShorter;
        public Run(bool toShorter, int? last = null, int? fixedN = null) {
            ToShorter = toShorter;
            int[] Number(int var, int bits, int shift = 0, bool signed = false) { var v = Enumerable.Range(0, bits).Select(i => B.Bit(Level(var, i + shift))).ToArray(); return [.. v, .. Enumerable.Repeat(signed ? v[^1] : Bdd.False, 64 - bits)]; }
            (N, More, T, K) = (Number(0, 32), Number(1, 32), Number(2, 40, 0, true), Number(3, 26, 6));
            if (last is { } l) N = Vec.Plus(B, Bytes(K), 64 + l); else if (fixedN is { } c) N = Vec.Of((ulong)c);
            int[] Low12(int var) => [.. Enumerable.Range(0, 64).Select(i => i < 12 ? B.Bit(Level(var, i)) : Bdd.False)];
            (Fa, Ga) = (Vec.Plus(B, Vec.Of(F), Low12(5)), Vec.Plus(B, Vec.Of(G), Low12(6)));
            var longer = Vec.Plus(B, N, More); (Lt, Lf) = toShorter ? (N, longer) : (longer, N);
            var less = Vec.Plus(B, N, -1); Turns = [.. Enumerable.Range(0, 64).Select(i => i + 6 < 64 ? less[i + 6] : Bdd.False)];   // (n - 1) >> 6, for n above 0
            E = Memory(1 << 20); H = Memory(1 << 21);
        }
        /// For equal: a byte of b is the partner of the byte of a at the same place.
        public static bool Pairs;
        public Entry Memory(int level) => new(B, level, Pairs ? a => Vec.Plus(B, a, Minus(Fa, Ga)) : null);
        public int[] Bytes(int[] k) => [.. Enumerable.Range(0, 64).Select(i => i >= 6 ? k[i - 6] : Bdd.False)];   // 64 k
        public int[] Left(int r) => [.. Enumerable.Range(0, 64).Select(i => B.Bit(1 << 22 | r * 64 + i))];
        public int[] Neg(int[] x) => Vec.Plus(B, [.. x.Select(Bdd.Not)], 1);
        public int[] Minus(int[] x, int[] y) => Vec.Plus(B, x, Neg(y));
        /// a lies in [low, low + count).
        public int Within(int[] a, int[] low, int[] count) => B.And(Vec.Below(B, a, low) ^ 1, Vec.Below(B, Minus(a, low), count));
        public int Same(int[] x, int[] y) => Vec.Same(B, x, y);
        public int[] Next(int[] k) => Vec.Plus(B, k, 1);
    }

    /// What the judge needs of one function.
    sealed class Judge {
        public required string Name;
        public required Action<Run, State, Symbolic> Start;          // the registers given and the regions
        public required Func<Run, int> Given;                        // what callers promise
        public required Func<Run, int[], Func<int[], int[]>> Rule;   // the memory at the head after k turns
        public required Func<Run, int[], Func<int[], int>> Any;      // where the rule lets a byte be anything
        public required Func<Run, int[], (int[] Low, int[] Count)> Turn;   // what one turn after k turns may change
        public required Func<Run, Func<int[], int[]>> Sentence;      // the memory when it returns
        public required Func<Run, int[], (int[] Low, int[] Count)> Rest;   // where the rule after k turns and the sentence may differ
        public Func<Run, State, int[], Symbolic, int, string?>? Answer;   // the answer of a way that returns, after k turns
        /// A way out before the last turn, with every length: what it can be held to there. Copy has none: it must not.
        public Func<Run, State, int[], int, string?>? Early;
        /// Whether it may write outside the stack: one that may not is held to having stored nothing there.
        public bool Writes = true;
        public required Func<Run, int[], int[]>[] Moves;             // what a register that changes each turn holds after k turns
        public required string[] MoveNames;
        public int Entry(byte[] text, int equal, int copy) => Name == "Views.copy" ? copy : equal;
    }

    static int Stack(Bdd b, int[] a) => b.And(Vec.Below(b, a, Vec.Of(Sp - 0x10000)) ^ 1, Vec.Below(b, a, Vec.Of(Sp + 8)));

    // The memory of a way agrees with `want` where `any` does not free it: at each byte stored, at each byte of the
    // stretch, and elsewhere because the head and `want` agree there, shown with an address that is free.
    static string? Memory(Run r, int when, Symbolic m, Func<int[], int[]> want, Func<int[], int> any, (int[] Low, int[] Count) stretch, string what, int most = 256) {
        var b = r.B;
        int Wrong(int[] a) => b.And(any(a) ^ 1, Vec.Same(b, m.Byte(a), want(a)) ^ 1);
        foreach (var (a, _) in m.Stores) if (b.And(b.And(when, Stack(b, a) ^ 1), Wrong(a)) != Bdd.False) return $"{what}: a byte stored is wrong";
        if (b.And(when, Vec.Below(b, Vec.Of((ulong)most), stretch.Count)) != Bdd.False) return $"{what}: more than {most} bytes to look at";
        for (var j = 0; j < most; j++) {
            var at = b.And(when, Vec.Below(b, Vec.Of((ulong)j), stretch.Count)); if (at == Bdd.False) break;
            if (b.And(at, Wrong(Vec.Plus(b, stretch.Low, j))) != Bdd.False) return $"{what}: byte {j} of what it must change is wrong";
        }
        // Whether the rule and `want` agree is a matter of their form, whatever memory was: a memory of its own shows it.
        int[] free = [.. Enumerable.Range(0, 64).Select(i => b.Bit(Level(4, i)))];
        var (saved, savedH) = (r.E, r.H); (r.E, r.H) = (r.Memory(1 << 23), r.Memory(1 << 24));
        try {
        var elsewhere = b.And(b.And(when, Stack(b, free) ^ 1), r.Within(free, stretch.Low, stretch.Count) ^ 1);
        if (b.And(elsewhere, b.And(any(free) ^ 1, Vec.Same(b, m.Head(free), want(free)) ^ 1)) != Bdd.False) return $"{what}: the memory is wrong where nothing was stored";
        } finally { (r.E, r.H) = (saved, savedH); }
        return null;
    }

    static string? Ends(Run r, int when, State t) {
        var b = r.B;
        foreach (var k in Kept) if (b.And(when, r.Same(t.R[k], r.Left(k)) ^ 1) != Bdd.False) return $"leaves r{k} changed";
        return b.And(when, r.Same(t.R[4], Vec.Of(Sp + 8)) ^ 1) != Bdd.False ? "leaves the stack pointer elsewhere" : null;
    }

    static string? Returns(Run r, Judge j, int when, State t, int[] k, Func<int[], int[]> rule, Func<int[], int> any, string what) {
        var m = t.Sym!;
        if (r.B.And(when, m.Bad) != Bdd.False) return $"{what}: touches memory outside what it was given";
        if (Ends(r, when, t) is { } e) return $"{what}: {e}";
        if (j.Answer?.Invoke(r, t, k, m, when) is { } a) return $"{what}: {a}";
        if (!j.Writes) return m.Stores.Any(s => r.B.And(when, Stack(r.B, s.At) ^ 1) != Bdd.False) ? $"{what}: stores where it may not" : null;
        return Memory(r, when, m, j.Sentence(r), _ => Bdd.False, j.Rest(r, k), what);   // the sentence frees no byte
    }

    static State Begin(Run r, Judge j) {
        var s = new State(r.B); for (var i = 0; i < 16; i++) s.R[i] = r.Left(i);
        s.R[4] = Vec.Of(Sp); var m = new Symbolic(r.B, a => r.E.At(a)); s.Sym = m;
        m.StackTop = Vec.Of(Sp + 8);
        for (var i = 0; i < 8; i++) m.Stores.Add((Vec.Of(Sp + (ulong)i), Vec.Of(Machine.Back >> (8 * i) & 0xFF, 8)));
        j.Start(r, s, m);
        return s;
    }

    static string? Prove(byte[] text, int entry, Judge j, Plant plant, Action<string> say, bool toShorter) {
        HashSet<int> heads;
        try { heads = ViewsJudge.Heads(text, entry, j.Name == "Views.copy", 200); }
        catch (Exception e) when (e is Refused or Outside or InvalidOperationException) { return "finding the loops: " + e.Message; }
        const int none = 64;                                       // the longest length that never comes to a loop
        // Lengths that never loop, one by one; the place of `to` and the other length stay variables.
        for (var n = 0; n <= none; n++) {
            var r = new Run(toShorter, fixedN: n); var b = r.B; var given = Given(r, j, toShorter); r.Care = given;
            try {
                var ways = new Machine(b, Product).WaysTo(text, entry, Begin(r, j), given, heads);
                if (Lost(b, ways, given)) return $"length {n}: the ways do not cover every input";
                if (Touched(b, ways, $"length {n}") is { } tn) return tn;
                foreach (var (when, t, at) in ways) {
                    if (at >= 0) return $"length {n} comes to a loop, so lengths without one are not all judged";
                    if (Returns(r, j, when, t, Vec.Of(0), a => r.E.At(a), _ => Bdd.False, $"length {n}") is { } e) return e;
                }
            } catch (Exception e) when (e is Refused or InvalidOperationException) { return $"length {n}: refused: " + e.Message; }
        }
        say($"{j.Name}: every length up to {none} holds");
        // (a) and (b) with every length; (c) with each length whose last turn is k.
        if (Loop(text, entry, j, heads, say, new Run(toShorter), none) is { } e1) return e1;
        for (var last = 1; last <= 64; last++) if (Loop(text, entry, j, heads, say, new Run(toShorter, last), none, last) is { } e2) return e2;
        say($"{j.Name}: (c) holds for each length past {none} as its last turn");
        return null;
    }

    // A way that touches memory outside what it was given is wrong wherever it is taken, whatever comes after it: no
    // check is made under the condition that it does not. `NOBADCHECK` takes this away, to show what it catches.
    static readonly bool CheckBad = Environment.GetEnvironmentVariable("NOBADCHECK") is null;
    static string? Touched(Bdd b, List<(int When, State Then, int At)> ways, string what) =>
        CheckBad && ways.Any(w => b.And(w.When, w.Then.Sym!.Bad) != Bdd.False) ? $"{what}: touches memory outside what it was given" : null;
    // The ways found must together be taken wherever `given` holds, or one was lost and its inputs go unjudged.
    static bool Lost(Bdd b, List<(int When, State Then, int At)> ways, int given) => ways.Aggregate(Bdd.False, (all, w) => b.Or(all, w.When)) != given;
    static int[] Product(int[] x, int[] y, bool signed) => throw new Refused("a product");
    static int Given(Run r, Judge j, bool toShorter) {
        var b = r.B; var given = b.And(j.Given(r), Vec.Below(b, Vec.Plus(b, r.N, r.More), Vec.Of(1UL << 32)));   // a length is below 2^32
        return toShorter ? given : b.And(given, r.Same(r.More, Vec.Of(0)) ^ 1);                                 // equal lengths once
    }

    // With `last`, n is 64 (k + 1) + last and the head after k turns is judged only on its ways out: (c). Without, the
    // way in must give the invariant (a) and each turn must give it again (b); a way out there is held only to what it
    // can be held to before its last turn.
    static string? Loop(byte[] text, int entry, Judge j, HashSet<int> heads, Action<string> say, Run r, int none, int? last = null) {
        var b = r.B; var given = Given(r, j, r.ToShorter); var machine = new Machine(b, Product); var zero = Vec.Of(0);
        given = b.And(given, Vec.Below(b, Vec.Of((ulong)none), r.N));
        int Within(int[] k) => Vec.Below(b, k, r.Turns);         // the head is met after k turns with a turn still to make
        try {
            r.Care = given; var ins = machine.WaysTo(text, entry, Begin(r, j), given, heads);
            if (Lost(b, ins, given)) return "the ways in do not cover every input";
            if (Touched(b, ins, "(a), the way in") is { } ta) return ta;
            foreach (var (when0, s0, _) in ins.Where(w => w.At < 0))   // a length past `none` that returns before the loop
                if (Returns(r, j, when0, s0, zero, a => r.E.At(a), _ => Bdd.False, $"past {none} without a loop") is { } e0) return e0;
            foreach (var (when1, s1, head) in ins.Where(w => w.At >= 0)) {
                var rule0 = j.Rule(r, zero); var any0 = j.Any(r, zero);
                if (last is null) {                                   // (a) the way in gives the invariant after 0 turns
                    if (b.And(when1, Within(zero) ^ 1) != Bdd.False) return "(a): the loop is entered with no turn to make";
                    if (Memory(r, when1, s1.Sym!, rule0, any0, (zero, zero), "(a)") is { } ea) return ea;
                }
                // Which register holds what: one that keeps its value over two turns keeps it; one that changes must hold
                // what a move says after 0, 1 and 2 turns; any other is unknown at the head. One turn is not enough: a
                // register set in each turn to what the turn before it worked on looks kept after the first.
                var two = b.And(when1, Vec.Below(b, Vec.Of(1), r.Turns)); var once = machine.WaysTo(text, head, s1, two, heads);
                if (Lost(b, once, two)) return "(a): the ways of a turn do not cover every input";
                if (Touched(b, once, "(a), a turn") is { } t1) return t1;
                var twice = once.Where(w => w.At == head && w.When != Bdd.False).ToList();
                if (twice.Count == 0) return "(a): no input turns the loop twice, so nothing tells its registers apart";
                var second = twice.SelectMany(w => machine.WaysTo(text, head, w.Then, b.And(w.When, Vec.Below(b, Vec.Of(2), r.Turns)), heads)).ToList();
                var thrice = second.Where(w => w.At == head && w.When != Bdd.False).ToList();
                if (Touched(b, second, "(a), a second turn") is { } t2) return t2;
                if (thrice.Count == 0) return "(a): no input turns the loop three times, so nothing tells its registers apart";
                var roles = new int[16]; Array.Fill(roles, -2);       // -2 unknown, -1 kept, else a move
                for (var i = 0; i < 16; i++) {
                    if (s1.R[i][0] == State.Unset) continue;
                    if (twice.Concat(thrice).All(w => w.Then.R[i].SequenceEqual(s1.R[i]))) { roles[i] = -1; continue; }
                    for (var mv = 0; mv < j.Moves.Length && roles[i] == -2; mv++)
                        if (b.And(when1, r.Same(s1.R[i], j.Moves[mv](r, zero)) ^ 1) == Bdd.False && twice.All(w => b.And(w.When, r.Same(w.Then.R[i], j.Moves[mv](r, Vec.Of(1))) ^ 1) == Bdd.False)
                            && thrice.All(w => b.And(w.When, r.Same(w.Then.R[i], j.Moves[mv](r, Vec.Of(2))) ^ 1) == Bdd.False)) roles[i] = mv;
                }
                for (var mv = 0; mv < j.Moves.Length; mv++) if (!roles.Contains(mv)) return $"(a): no register holds {j.MoveNames[mv]}";
                if (last is null) say($"{j.Name}: at {head}, " + string.Join(", ", Enumerable.Range(0, 16).Where(i => roles[i] >= 0).Select(i => $"r{i} holds {j.MoveNames[roles[i]]}")) + "; kept: " + string.Join(" ", Enumerable.Range(0, 16).Where(i => roles[i] == -1).Select(i => $"r{i}")));
                var sp = s1.R[4]; if (sp.Any(p => p is not (Bdd.True or Bdd.False))) return "rsp is not known at the head";
                var top = sp.Select((p, i) => p == Bdd.True ? 1UL << i : 0).Aggregate((x, y) => x | y);
                var stack = new List<(int[] At, int[] V)>();
                for (var a = top; a < Sp + 8; a++) {
                    var at = Vec.Of(a); var v = s1.Sym!.Byte(at);
                    if (!twice.Concat(thrice).All(w => w.Then.Sym!.Byte(at).SequenceEqual(v))) return "(a): the stack above rsp changes over a turn";
                    stack.Add((at, v));
                }
                // For (b) the memory at the head is any memory at all, not tied to what the registers hold: what holds for
                // any holds for this one, and the bytes of a turn are not compared with those read on the way in.
                if (last is null) (r.E, r.H) = (r.Memory(1 << 25), r.Memory(1 << 26));
                // The head after k turns, k below the number of turns; with `last`, k is the last turn.
                var k = r.K; var rule = j.Rule(r, k); var any = j.Any(r, k);
                var g = new State(b) { Sym = new Symbolic(b, a => r.Choose(any(a), () => r.H.At(a), () => rule(a))) { Regions = s1.Sym!.Regions, StackTop = s1.Sym!.StackTop, Stores = stack } };
                for (var i = 0; i < 16; i++) g.R[i] = roles[i] == -1 ? s1.R[i] : roles[i] >= 0 ? j.Moves[roles[i]](r, k) : Enumerable.Repeat(State.Unset, 64).ToArray();
                for (var i = 0; i < 16; i++) g.V[i] = twice.Concat(thrice).All(w => w.Then.V[i].SequenceEqual(s1.V[i])) ? s1.V[i] : Enumerable.Repeat(State.Unset, 256).ToArray();
                var next = r.Next(k); var ruleNext = j.Rule(r, next); var anyNext = j.Any(r, next);
                int back = 0, outs = 0;
                r.Care = b.And(when1, Within(k));
                var turns = machine.WaysTo(text, head, g, r.Care, heads);
                if (Lost(b, turns, r.Care)) return "the ways from the head do not cover every input";
                if (Touched(b, turns, "(b) or (c)") is { } tb) return tb;
                foreach (var (when, t, at) in turns) {
                    var m = t.Sym!;
                    if (b.And(when, m.Bad) != Bdd.False) return "(b) or (c): touches memory outside what it was given";
                    if (at == head) {                                 // (b) one turn gives the invariant after k + 1 turns
                        back++; if (last is not null) return "(c): the last turn turns again";
                        var ok = when;
                        if (b.And(when, Within(next) ^ 1) != Bdd.False) return "(b): turns again with no turn left";
                        for (var i = 0; i < 16; i++) {
                            if (roles[i] == -1 && b.And(ok, r.Same(t.R[i], s1.R[i]) ^ 1) != Bdd.False) return $"(b): r{i} does not keep its value";
                            if (roles[i] >= 0 && b.And(ok, r.Same(t.R[i], j.Moves[roles[i]](r, next)) ^ 1) != Bdd.False) return $"(b): r{i} does not hold {j.MoveNames[roles[i]]} after the turn";
                        }
                        for (var i = 0; i < 16; i++) if (g.V[i][0] != State.Unset && !t.V[i].SequenceEqual(g.V[i])) { var d = Enumerable.Range(0, 256).First(x => t.V[i][x] != g.V[i][x]); return $"(b): ymm{i} changes, bit {d}: {g.V[i][d]} to {t.V[i][d]}"; }
                        foreach (var (a, v) in stack) if (b.And(ok, Vec.Same(b, m.Byte(a), v) ^ 1) != Bdd.False) return "(b): the stack changes";
                        if (Memory(r, when, m, ruleNext, anyNext, j.Turn(r, k), "(b)") is { } eb) return eb;
                    } else if (at < 0) {
                        outs++;
                        if (last is not null) { if (Returns(r, j, when, t, k, rule, any, "(c)") is { } ec) return ec; }
                        else if (Ends(r, when, t) is { } ee) return $"(c): {ee}";
                        else if (j.Early?.Invoke(r, t, k, when) is { } early) return $"(c): {early}";
                    } else return $"a way from {head} comes to another loop at {at}";
                }
                if (last is null) say($"{j.Name}: at {head}, (a) holds and (b) holds on {back} ways back; {outs} ways out");
            }
        } catch (Exception e) when (e is Refused or InvalidOperationException) { return (last is null ? "(a) or (b)" : $"(c) at {last}") + ": refused: " + e.Message; }
        return null;
    }

    // to = from + t: below `from`, at it, or past its end. Each of the first n bytes of `to` gets what `from` held.
    static Judge Copy(Plant plant) => new() {
        Name = "Views.copy",
        Start = (r, s, m) => {
            var to = Vec.Plus(r.B, r.Fa, r.T);
            (s.R[7], s.R[6], s.R[2], s.R[1]) = (to, r.Lt, r.Fa, r.Lf);
            m.Regions.Add((r.Fa, Vec.Plus(r.B, r.Fa, r.Lf), false, true)); m.Regions.Add((to, Vec.Plus(r.B, to, r.Lt), true, false));   // copy reads only `from`
        },
        Given = r => r.B.Or(r.B.Or(r.T[63], r.Same(r.T, Vec.Of(0))), Vec.Below(r.B, r.T, r.Lf) ^ 1),
        // After k turns the first 64 k bytes of `to` hold what `from` held (one byte more when too strong).
        Rule = (r, k) => a => {
            var to = Vec.Plus(r.B, r.Fa, r.T); var count = Vec.Plus(r.B, r.Bytes(k), plant == Plant.TooStrong ? 1 : 0);
            var done = plant == Plant.TooWeak ? Bdd.False : r.Within(a, to, count);
            return r.Choose(done, () => r.E.At(r.Minus(a, r.T)), () => r.E.At(a));
        },
        Any = (r, k) => a => plant == Plant.TooWeak ? r.Within(a, Vec.Plus(r.B, r.Fa, r.T), r.Bytes(k)) : Bdd.False,
        Turn = (r, k) => (Vec.Plus(r.B, Vec.Plus(r.B, r.Fa, r.T), r.Bytes(k)), Vec.Of(64)),
        Sentence = r => a => {
            var to = Vec.Plus(r.B, r.Fa, r.T); var done = r.Within(a, to, r.N);
            return r.Choose(done, () => r.E.At(r.Minus(a, r.T)), () => r.E.At(a));
        },
        Rest = (r, k) => (Vec.Plus(r.B, Vec.Plus(r.B, r.Fa, r.T), r.Bytes(k)), r.Minus(r.N, r.Bytes(k))),
        Moves = [(r, k) => k, (r, k) => Vec.Plus(r.B, r.Fa, r.Bytes(k)), (r, k) => Vec.Plus(r.B, Vec.Plus(r.B, r.Fa, r.T), r.Bytes(k))],
        MoveNames = ["k", "from + 64 k", "to + 64 k"],
        Early = (r, t, k, when) => r.B.And(when, Vec.Below(r.B, r.Next(k), r.Turns)) != Bdd.False ? "returns before its last turn" : null,
    };

    // a and b far apart. Equal writes nothing; its answer is 1 when the lengths agree and so does each byte. After k
    // turns the first 64 k bytes of b are those of a: the head is met with every memory where that holds.
    static Judge Equal(Plant plant) {
        int[] Count(Run r, int[] k) => Vec.Plus(r.B, r.Bytes(k), plant == Plant.TooStrong ? 1 : 0);
        int[] Rule(Run r, int[] k, int[] a) => plant == Plant.TooWeak ? r.E.At(a) : r.Choose(r.Within(a, r.Ga, Count(r, k)), () => r.E.At(Vec.Plus(r.B, r.Minus(a, r.Ga), r.Fa)), () => r.E.At(a));
        // Whether a and b agree from 64 k to n, where n - 64 k is at most `most`; false where the lengths differ.
        int Agree(Run r, Symbolic m, int[] k, int when, int most = 256) {
            var b = r.B; var same = r.Same(r.Lt, r.Lf); if (b.And(when, same) == Bdd.False) return Bdd.False;
            var count = r.Minus(r.N, r.Bytes(k));
            if (b.And(b.And(when, same), Vec.Below(b, Vec.Of((ulong)most), count)) != Bdd.False) throw new Refused($"more than {most} bytes to compare");
            var all = same;
            for (var i = 0; i < most; i++) {
                var inside = Vec.Below(b, Vec.Of((ulong)i), count); if (b.And(b.And(when, same), inside) == Bdd.False) break;
                var at = Vec.Plus(b, r.Bytes(k), i);
                all = b.And(all, b.Or(inside ^ 1, Vec.Same(b, m.Byte(Vec.Plus(b, r.Fa, at)), m.Byte(Vec.Plus(b, r.Ga, at)))));
            }
            return all;
        }
        // A 1 must have every byte agree: those before 64 k shown with a place i that is free, the rest one by one.
        // A 0 must have a byte past 64 k that differs: enough, as the bytes before agree when the invariant holds.
        string? Answer(Run r, State t, int[] k, Symbolic m, int when) {
            var b = r.B; var rest = Agree(r, m, k, when); var answer = t.R[0];
            if (b.And(when, b.And(r.Same(answer, Vec.Of(1)) ^ 1, r.Same(answer, Vec.Of(0)) ^ 1)) != Bdd.False) return "the answer is neither 0 nor 1";
            var one = b.And(when, r.Same(answer, Vec.Of(1)));
            if (b.And(one, rest ^ 1) != Bdd.False) return "says 1 where a byte past the turns differs";
            if (b.And(b.And(when, r.Same(answer, Vec.Of(0))), rest) != Bdd.False) return "says 0 where every byte past the turns agrees";
            int[] i = [.. Enumerable.Range(0, 64).Select(x => b.Bit(Level(4, x)))];
            // Equal stores nothing there, so those bytes are the rule's; that they agree is a matter of its form, whatever
            // memory was, and a memory of its own shows it.
            var before = b.And(one, Vec.Below(b, i, r.Bytes(k))); if (before == Bdd.False) return null;
            var saved = r.E; r.E = r.Memory(1 << 23);
            try { if (b.And(before, Vec.Same(b, Rule(r, k, Vec.Plus(b, r.Fa, i)), Rule(r, k, Vec.Plus(b, r.Ga, i))) ^ 1) != Bdd.False) return "says 1 where a byte before the turns may differ"; }
            finally { r.E = saved; }
            return null;
        }
        return new() {
            Name = "Views.equal",
            Start = (r, s, m) => {
                (s.R[7], s.R[6], s.R[2], s.R[1]) = (r.Fa, r.Lt, r.Ga, r.Lf);
                m.Regions.Add((r.Fa, Vec.Plus(r.B, r.Fa, r.Lt), false, true)); m.Regions.Add((r.Ga, Vec.Plus(r.B, r.Ga, r.Lf), false, true));
            },
            Given = r => Bdd.True,
            Rule = (r, k) => a => Rule(r, k, a),
            Any = (r, k) => a => Bdd.False,
            Turn = (r, k) => (Vec.Plus(r.B, r.Ga, r.Bytes(k)), Vec.Of(64)),
            Sentence = r => a => r.E.At(a),
            Writes = false,
            Rest = (r, k) => (Vec.Of(0), Vec.Of(0)),
            Answer = Answer,
            // Before the last turn it may only give up, and only where the turn has found a byte that differs.
            Early = (r, t, k, when) => {
                var b = r.B; when = b.And(when, Vec.Below(b, r.Next(k), r.Turns)); if (when == Bdd.False) return null;
                var chunk = Bdd.True; var m = t.Sym!;
                for (var i = 0; i < 64; i++) { var at = Vec.Plus(b, r.Bytes(k), i); chunk = b.And(chunk, Vec.Same(b, m.Byte(Vec.Plus(b, r.Fa, at)), m.Byte(Vec.Plus(b, r.Ga, at)))); }
                return b.And(when, b.Or(chunk, r.Same(t.R[0], Vec.Of(0)) ^ 1)) != Bdd.False ? "gives up before its last turn without a byte that differs" : null;
            },
            Moves = [(r, k) => k], MoveNames = ["k"],
        };
    }

    public static int Run_(byte[] text, int equal, int copy, Plant plant, string? which) {
        var bad = 0;
        foreach (var make in new Func<Plant, Judge>[] { Equal, Copy }) {
            var j = make(plant); if (which is not null && j.Name != which) continue; Run.Pairs = j.Name == "Views.equal";
            var said = Prove(text, j.Entry(text, equal, copy), j, plant, Console.WriteLine, true) ?? Prove(text, j.Entry(text, equal, copy), j, plant, Console.WriteLine, false);
            Console.WriteLine(said is null ? $"{j.Name}: right for every length" : $"{j.Name}: {said}");
            if (said is not null) bad++;
        }
        return bad;
    }
}
