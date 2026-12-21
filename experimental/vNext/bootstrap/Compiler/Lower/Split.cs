using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Takes the steps of a loop whose steps do not depend on each other (<see cref="Apart"/>) out into a function, which <see cref="Pir.Split"/> runs in ranges on several cores.
/// </summary>
/// <remarks>
/// A <c>stack</c> buffer of the caller, the context, holds the values that the steps read, those that the last step leaves behind, and lines for each place in which the
/// ranges that ran there gather their sums. Sums wrap in between, as a part of a sum need not fit where the whole does. If a step can leave
/// the loop, the ranges only find the first one that does, and the caller then runs that step again for the values that it leaves behind. Later steps may
/// have run by then, so this is done only where nothing reads what the steps wrote: not a step, which would find it written, and not what follows.
/// </remarks>
public sealed class Split {
    /// <summary>Stands between the name of a function and the number of its loop in the name of the function of that loop's steps.</summary>
    public const string Suffix = FunctionSymbol.Made + "steps";
    /// <summary>Stands after the name of the function of a loop's steps in that of a function that runs the loop as written.</summary>
    public const string Written = FunctionSymbol.Made + "written";
    /// <summary>The bytes that one core writes at a time without taking them from another.</summary>
    const int Line = 64;

    readonly Function function;
    /// <summary>Says which buffer an address lies in.</summary>
    readonly Lazy<Steps> addresses;
    readonly List<string> buffers = [];
    readonly Func<Function, Loop, (Apart.Free Free, int Grain)?> which;
    readonly Func<Loop, bool>? written;
    readonly HashSet<string> names;
    readonly Dictionary<string, Instr> makers = new(StringComparer.Ordinal);
    readonly List<Function> made = [];
    readonly List<(Loop Loop, string? Steps, string? Why)> loops = [];
    int fresh;

    Split(Module m, Function f, Func<Function, Loop, (Apart.Free Free, int Grain)?> which, Func<Loop, bool>? written = null) {
        (function, this.which, this.written, addresses) = (f, which, written, new(() => new Steps(m, f, null)));
        names = [.. f.Params.Select(p => p.Name)];
        foreach (var i in Rewrite.All(f.Body)) {
            foreach (var d in i.Defines) {
                names.Add(d.Name);
                makers[d.Name] = i;
            }
            names.UnionWith(i.Regions.SelectMany(r => r.Params).Select(p => p.Name));
        }
    }

    /// <summary>
    /// Splits the loops for which <paramref name="which"/> gives the steps in a range, outermost first. A loop inside a split one is left as it is. Returns with each of them the function of
    /// its steps, or why it cannot be split.
    /// </summary>
    /// <param name="written">The loops that get a function besides that runs them as they are written, from the same context, for whoever wants to compare the two.</param>
    public static (Module Made, IReadOnlyList<(Loop Loop, string? Steps, string? Why)> Loops) Run(Module m, Func<Function, Loop, (Apart.Free Free, int Grain)?> which, Func<Loop, bool>? written = null) {
        var (added, loops) = (new List<Function>(), new List<(Loop, string?, string?)>());
        var functions = m.Functions.Select(f => {
            if (f.Effect is not (Effect.Sim or Effect.Present) || f.Stage != Stage.None || !Rewrite.All(f.Body).Any(i => i is Loop)) return f;
            var split = new Split(m, f, which, written);
            var body = split.Of(f.Body, []);
            added.AddRange(split.made);
            loops.AddRange(split.loops);
            return split.made.Count == 0 ? f : f with { Body = body };
        }).ToArray();
        return (added.Count == 0 ? m : m with { Functions = functions.Concat(added).ToArray() }, loops);
    }

    Value Fresh(string word, PType type) {
        string name;
        do name = $"{word}'{++fresh}"; while (!names.Add(name));
        return new(name, type);
    }

    /// <param name="around">The regions around <paramref name="r"/>, outermost first, each with the place of the instruction that holds the next.</param>
    Region Of(Region r, List<(Region In, int At)> around) {
        var body = new List<Instr>();
        for (var at = 0; at < r.Body.Count; at++) {
            List<(Region In, int At)> here = [.. around, (r, at)];
            var i = r.Body[at];
            if (i is Loop l && which(function, l) is var (free, grain) && Taken(l, free, grain, here) is { } instead) {
                body.AddRange(instead);
            } else {
                body.Add(i.Regions.Any() ? Rewrite.Map(i, v => v, v => v, inner => Of(inner, here)) : i);
            }
        }
        return r with { Body = body.ToArray() };
    }

    /// <summary>
    /// How a loop counts its steps. With its own index if <paramref name="Counter"/> is negative, else with the carried value of that number, which grows by one from <paramref name="Start"/>
    /// on while <paramref name="Test"/> finds it below <paramref name="End"/>, or with <paramref name="Inclusive"/> until it was there.
    /// </summary>
    readonly record struct Counting(int Counter, Value? Start = null, Value? End = null, bool Inclusive = false, Value? Test = null);

    /// <summary>
    /// Whether a value that a step counts, beside the number of the loop, decides that a step leaves. What is proved of such a value, that it lies in a buffer or is not zero, can rest on the
    /// step that left, and a step after that one, which another core has begun already, must not trust it. The number of a <c>for</c> alone is proved by the count of steps.
    /// </summary>
    bool ByCount(Loop l, Counting steps, IReadOnlyDictionary<int, long> counts, Value[] carries) {
        var counted = counts.Where(c => c.Value != 0).Select(c => carries[c.Key].Name).ToHashSet(StringComparer.Ordinal);
        if (counted.Count == 0) return false;
        if (l.Index) counted.Add(l.Body.Params[0].Name);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var work = new Stack<Value>([((Next)l.Body.Body[^1]).While!]);
        while (work.TryPop(out var v)) {
            if (v == steps.Test || !seen.Add(v.Name)) continue;
            if (counted.Contains(v.Name)) return true;
            // What a step loads says nothing of where it lay.
            foreach (var u in Maker(v) switch { null or Load => [], If x => x.Regions.Select(r => ((Yield)r.Body[^1]).Values[At(x.Results, v)]).Append(x.Cond), Loop x => x.Inits.Concat(((Next)x.Body.Body[^1]).Uses), var i => i.Uses }) work.Push(u);
        }
        return false;
    }

    /// <summary>Finds how a loop that <see cref="Lowering"/> made of <c>for</c> counts its steps, or <see langword="null"/> for another loop.</summary>
    Counting? Counted(Loop l) {
        if (l.Index) return l.Ends ? null : new(-1);
        var next = (Next)l.Body.Body[^1];
        if (!l.Ends || l.Bound > uint.MaxValue || next.While is null) return null;
        for (var k = 0; k < l.Inits.Count; k++) {
            var (p, given, more) = (l.Body.Params[k], next.Values[k], next.While);
            if (p.Type is not { IsInt: true, IsVector: false, Width: 32 or 64 }) continue;
            // If a step can leave, one `if` gives both: only a step that stays counts and compares.
            if (Maker(more) is If { Else: { } other } x && At(x.Results, more) is var m and >= 0 && At(x.Results, given) is var g and >= 0 && Constant(((Yield)other.Body[^1]).Values[m]) is { IsZero: true }) {
                var then = (Yield)x.Then.Body[^1];
                (more, given) = (then.Values[m], then.Values[g]);
            }
            if (Maker(given) is Binary { Op: Arith.Add } step && step.A == p && Constant(step.B) is { IsOne: true }
                && Maker(more) is Compare { Op: Cmp.Lt } test && (test.A == given || test.A == p) && !Within(l).Contains(test.B.Name)) {
                return new(k, l.Inits[k], test.B, test.A == p, test.Result);
            }
        }
        return null;
    }

    /// <summary>Returns which loops of a function count their steps as <c>for</c> does. No other can be split.</summary>
    public static Func<Loop, bool> Counts(Module m, Function f) => new Split(m, f, (_, _) => null) is var split ? l => split.Counted(l) is not null : _ => false;

    static int At(Seq<Value> all, Value v) => all.ToList().IndexOf(v);
    Instr? Maker(Value v) => makers.GetValueOrDefault(v.Name);
    BigInteger? Constant(Value v) => Maker(v) is Const { Result.Type: { IsVector: false, IsFloat: false } } c ? Literals.Value(c.Result.Type, c.Lanes[0]) : null;
    /// <summary>The bytes that can be read through a pointer of this function, or 0 where nothing says how many: what the steps know of it they know from the context.</summary>
    int Behind(Value v) => v.Type != PType.Ptr ? 0 : Maker(v) switch {
        Pir.Stack { Used: null } s => s.Bytes,
        Offset { Bytes: >= 0, Past.Count: 0 } o => Math.Max(0, Behind(o.Address) - o.Bytes),
        Load l => l.Holds,
        null => function.Params.ToList().IndexOf(v) is >= 0 and var k && k < function.Holds.Count ? function.Holds[k] : 0,
        _ => 0,
    };
    /// <summary>
    /// The number of the buffer that a pointer of this function lies in, from 1 on, or 0 if nothing says which. The steps are free of each other, so what they write through a pointer into one overlaps
    /// nothing that they reach through a pointer into another: <see cref="Compiler.Apart"/> found that, or the code asks it before.
    /// </summary>
    int Buffer(Value v) {
        if (v.Type != PType.Ptr || addresses.Value.Buffer(v) is not { } buffer) return 0;
        if (!buffers.Contains(buffer.Name)) buffers.Add(buffer.Name);
        return buffers.IndexOf(buffer.Name) + 1;
    }
    /// <summary>The names that a loop defines.</summary>
    static HashSet<string> Within(Loop l) => new(l.Body.Params.Concat(Rewrite.All(l.Body).SelectMany(i => i.Defines.Concat(i.Regions.SelectMany(r => r.Params)))).Select(v => v.Name), StringComparer.Ordinal);

    /// <summary>The value of a whole number or <c>bool</c>, or of each lane, that changes nothing: the greatest for <c>min</c>, the least for <c>max</c>, all bits for <c>and</c>, else zero.</summary>
    static BigInteger Neutral(PType t, Arith op) {
        var (least, most) = t.Kind == Kind.Bool ? (0, 1) : (Int.MinOf(t.Kind), Int.MaxOf(t.Kind));
        return op == Arith.Min ? most : op == Arith.Max ? least : op != Arith.And ? 0 : least.Sign < 0 ? -1 : most;
    }

    static Binary Gather(Value to, Arith op, Value a, Value b) => new(to, op, op == Arith.Add ? Mode.Wrap : Mode.Proved, a, b);

    /// <summary>Instructions made one after the other.</summary>
    sealed class Code(Split owner, Mark mark) {
        public List<Instr> Made { get; } = [];
        public void Add(Instr i) => Made.Add(i with { Mark = mark });
        public Value New(string word, PType type, Func<Value, Instr> make) {
            var v = owner.Fresh(word, type);
            Add(make(v));
            return v;
        }
        public Value Number(PType type, BigInteger n) => New("n", type, v => new Const(v, Enumerable.Repeat(Literals.Bits(type.Element, n), type.Lanes).ToArray()));
        public Region Region(Seq<Value> given, Action<Code> make) {
            var inner = new Code(owner, mark);
            make(inner);
            return new(given, inner.Made.ToArray());
        }
    }

    /// <summary>Returns what runs the steps of <paramref name="l"/> in ranges, or <see langword="null"/> if that cannot be, and notes which.</summary>
    List<Instr>? Taken(Loop l, Apart.Free free, int grain, List<(Region In, int At)> here) {
        var next = (Next)l.Body.Body[^1];
        var carries = l.Body.Params.Skip(l.Index ? 1 : 0).ToArray();
        List<Instr>? Not(string why) {
            loops.Add((l, null, why));
            return null;
        }
        if (Counted(l) is not { } steps) return Not("it does not count its steps as `for` does");
        // The loop's own number stays below its limit in every step. A count beside it is proved to stay in its range only because an earlier step would have left.
        if (free.Leaves && free.Counts.Any(c => c.Step != 0 && c.Carry != steps.Counter)) return Not("a step can leave it, and a value counts on beside the number of the step");
        // A loop with an index can end by a second condition on it, which is no step's leaving: then its limit is not the number of its steps.
        if (steps.Counter < 0 && next.While is not null && !free.Leaves) return Not("it ends by another condition on its count than its limit");
        // The ranges after the step that left have added to the sums, and may have written.
        if (free.Leaves && free.Sums.Count > 0) return Not("a step can leave the loop, and the steps after it would have been added up");
        if (free.Leaves && !Unread(l, steps, free.Writes, here)) return Not("a step can leave the loop, and what the steps after it write can still be read. Write into a `stack` buffer, and copy that after the loop");
        var name = $"{function.Name}{Suffix}{loops.Count(l => l.Steps is not null) + 1}";
        var counts = free.Counts.ToDictionary(c => c.Carry, c => c.Step);
        if (steps.Counter >= 0 && counts.GetValueOrDefault(steps.Counter) != 1) return Not("a step changes the count");
        if (free.Leaves && ByCount(l, steps, counts, carries)) return Not("a step can leave the loop because of what it counts, and the steps after it would count on");
        var summed = free.Sums.Select(s => s.Carry).ToHashSet();
        // Of the other carried values only what the last step says matters.
        int[] lasts = [.. Enumerable.Range(0, carries.Length).Where(k => !counts.ContainsKey(k) && !summed.Contains(k))];

        // The context: the values that the steps read, and for the last step's own their number, then lines for the sums of each place.
        var inside = Within(l);
        Value[] read = [.. Rewrite.All(l.Body).SelectMany(i => i.Uses).Concat(l.Inits.Where((_, k) => !summed.Contains(k))).Where(v => !inside.Contains(v.Name)).DistinctBy(v => v.Name)];
        var end = 0;
        int Room(PType t) {
            var at = (end + t.Kind.Size - 1) / t.Kind.Size * t.Kind.Size;
            end = at + t.Kind.Size * t.Lanes;
            return at;
        }
        var held = read.Where(v => Maker(v) is not Const).Select(v => (Value: v, At: Room(v.Type))).ToList();
        var number = lasts.Length == 0 ? 0 : Room(PType.U32);
        var left = lasts.Select(k => Room(carries[k].Type)).ToArray();
        // A buffer starts at a multiple of 16 bytes and not of a line, so a line that nobody writes stands before each place.
        var sums = end + Line;
        end = 0;
        var cells = free.Sums.Select(s => Room(carries[s.Carry].Type)).ToArray();
        var stride = (end + Line - 1) / Line * Line + Line;
        var room = Math.Max(16, free.Sums.Count == 0 ? sums - Line : sums + stride * Pir.Split.Places);
        Value Cell(Code c, Value context, Value place, int sum) => c.New("cell", PType.Ptr, v => new Indexed(v, c.New("cells", PType.Ptr, w => new Offset(w, context, (sums + 15) / 16 * 16 + cells[sum])), place, stride));
        room += 16;

        made.Add(Ranged());
        if (written?.Invoke(l) == true) made.Add(AsWritten());
        loops.Add((l, name, null));
        var code = new Code(this, l.Mark);
        var many = Count(code);
        // A loop that turns out to have few steps runs as written. If the number is known, whoever splits it has seen that they are enough.
        var apart = steps.Start is null ? code.Number(PType.Bool, 1) : code.New("enough", PType.Bool, v => new Compare(v, Cmp.Gt, many, code.Number(PType.U32, 2L * grain)));
        foreach (var meeting in free.Unless) {
            var (a, b) = (All(code, meeting.A), All(code, meeting.B));
            var before = code.New("before", PType.Bool, v => new Compare(v, Cmp.Le, a.End, b.Start));
            var after = code.New("after", PType.Bool, v => new Compare(v, Cmp.Le, b.End, a.Start));
            var (both, other) = (code.New("apart", PType.Bool, v => new Binary(v, Arith.Or, Mode.Proved, before, after)), apart);
            apart = code.New("apart", PType.Bool, v => new Binary(v, Arith.And, Mode.Proved, other, both));
        }
        Named(code, apart, Whole);
        return code.Made;

        // An `if` gives the results the names that later instructions read. The loop as it was stands in its other arm, which is dropped where nothing has to be asked.
        void Named(Code c, Value goes, Func<Code, Value[]> make) {
            var then = c.Region(Seq<Value>.Empty, c => {
                var values = make(c);
                c.Add(new Yield(values));
            });
            var before = (Loop)Rewrite.Renamed(l, new(StringComparer.Ordinal), $"'{++fresh}");
            foreach (var i in Rewrite.All(before.Body).Prepend(before)) names.UnionWith(i.Defines.Concat(i.Regions.SelectMany(r => r.Params)).Select(v => v.Name));
            c.Add(new If(l.Results, goes, then, new(Seq<Value>.Empty, new Instr[] { before, new Yield(before.Results) })) { Answers = Answers.Mostly });
        }

        // The number of steps, which is at least one.
        Value Count(Code c) {
            if (steps.Start is not { } start) return c.Number(PType.U32, l.Bound);
            var many = c.New("many", start.Type, v => new Binary(v, Arith.Sub, Mode.Wrap, steps.End!, start));
            if (steps.Inclusive) many = c.New("many", start.Type, v => new Binary(v, Arith.Add, Mode.Wrap, many, c.Number(start.Type, 1)));
            return start.Type == PType.U32 ? many : c.New("many", PType.U32, v => new Conversion(v, ConvertOp.Wrap, many));
        }

        // The addresses that all steps touch, for steps up or down.
        (Value Start, Value End) All(Code c, Apart.Span span) {
            var word = PType.Of(Kind.U64);
            Value By(Arith op, Value a, BigInteger b) => b.IsZero && op != Arith.Mul ? a : c.New("at", word, v => new Binary(v, op, Mode.Wrap, a, c.Number(word, b & ulong.MaxValue)));
            var first = c.New("base", word, v => new Conversion(v, ConvertOp.Convert, span.Base));
            var last = By(Arith.Mul, By(Arith.Sub, c.New("last", word, v => new Conversion(v, ConvertOp.Convert, many)), 1), span.Step);
            last = c.New("last", word, v => new Binary(v, Arith.Add, Mode.Wrap, first, last));
            var (low, high) = span.Step >= 0 ? (first, last) : (last, first);
            return (By(Arith.Add, low, span.From), By(Arith.Add, high, span.Past));
        }

        // A value that counts, at a step. It wraps only past the last.
        Value At(Code c, int k, Value step) {
            var (start, type, by) = (l.Inits[k], l.Inits[k].Type, counts[k]);
            if (by == 0) return start;
            if (type != PType.U32) step = c.New("step", type, v => new Conversion(v, type.Width > 32 ? ConvertOp.Convert : ConvertOp.Wrap, step));
            if (by != 1) step = c.New("step", type, v => new Binary(v, Arith.Mul, Mode.Wrap, step, c.Number(type, by)));
            return Constant(start) is { IsZero: true } ? step : c.New("at", type, v => new Binary(v, Arith.Add, Mode.Wrap, start, step));
        }

        // Runs all steps, and returns the values that the loop leaves behind.
        Value[] Whole(Code c) {
            var context = c.New("context", PType.Ptr, v => new Pir.Stack(v, room));
            foreach (var (v, at) in held) c.Add(new Pir.Store(v, context, at));
            if (lasts.Length > 0) c.Add(new Pir.Store(many, context, number));
            if (free.Sums.Any(s => !Neutral(carries[s.Carry].Type, s.Op).IsZero)) {
                var place = Fresh("place", PType.U32);
                c.Add(new Loop(Seq<Value>.Empty, true, Pir.Split.Places, Seq<Value>.Empty, c.Region(new[] { place }, c => {
                    foreach (var (s, k) in free.Sums.Select((s, k) => (s, k))) {
                        var neutral = c.Number(carries[s.Carry].Type, Neutral(carries[s.Carry].Type, s.Op));
                        c.Add(new Pir.Store(neutral, Cell(c, context, place, k), 0));
                    }
                    c.Add(new Next(Seq<Value>.Empty, null));
                })));
            }
            var ended = c.New("ended", PType.U32, v => new Pir.Split(v, name, context, many, grain));
            if (free.Leaves) {
                // The step that left runs once more, now for what it leaves behind.
                var leaves = c.New("leaves", PType.Bool, v => new Compare(v, Cmp.Lt, ended, many));
                Value[] results = [.. l.Results.Select(r => Fresh("leaving", r.Type))];
                var again = c.Region(Seq<Value>.Empty, c => {
                    var now = Given(c, ended);
                    var suffix = $"'{++fresh}";
                    foreach (var i in l.Body.Body.Take(l.Body.Body.Count - 1)) c.Made.Add(Rewrite.Renamed(i, now, suffix));
                    c.Add(new Yield(next.Values.Select(v => now.GetValueOrDefault(v.Name, v)).ToArray()));
                });
                c.Add(new If(results, leaves, again, c.Region(Seq<Value>.Empty, c => {
                    var values = Last(c, context, l.Inits);
                    c.Add(new Yield(values));
                })));
                return results;
            }
            var ends = l.Inits.ToArray();
            if (free.Sums.Count > 0) {
                var place = Fresh("place", PType.U32);
                Value[] so = [.. free.Sums.Select(s => Fresh("sum", carries[s.Carry].Type))], all = [.. so.Select(v => Fresh("sum", v.Type))];
                c.Add(new Loop(all, true, Pir.Split.Places, free.Sums.Select(s => l.Inits[s.Carry]).ToArray(), c.Region((Value[])[place, .. so], c => {
                    var sum = free.Sums.Select((s, k) => {
                        var cell = Cell(c, context, place, k);
                        var part = c.New("part", so[k].Type, v => new Load(v, cell, 0));
                        return c.New("sum", so[k].Type, v => Gather(v, s.Op, so[k], part));
                    }).ToArray();
                    c.Add(new Next(sum, null));
                })));
                foreach (var (s, sum) in free.Sums.Zip(all)) ends[s.Carry] = sum;
            }
            return Last(c, context, ends);
        }

        // What a step finds in the carried values. It does not read the last step's own, so what was there before the loop will do.
        Dictionary<string, Value> Given(Code c, Value step) {
            var now = new Dictionary<string, Value>(StringComparer.Ordinal);
            if (l.Index) now[l.Body.Params[0].Name] = step;
            for (var k = 0; k < carries.Length; k++) {
                if (!summed.Contains(k)) now[carries[k].Name] = counts.ContainsKey(k) ? At(c, k, step) : l.Inits[k];
            }
            return now;
        }

        // What the loop leaves behind after its last step: what counts stands past it.
        Value[] Last(Code c, Value context, IEnumerable<Value> ends) =>
            [.. ends.Select((v, k) => counts.ContainsKey(k) ? At(c, k, many) : summed.Contains(k) ? v : c.New("last", v.Type, w => new Load(w, context, left[Array.IndexOf(lasts, k)])))];

        // Takes the values that the steps read out of the context.
        void Read(Code c, Value context) {
            foreach (var v in read) {
                if (Maker(v) is Const known) c.Made.Add(known);
            }
            foreach (var (v, at) in held) {
                // What is proved of a value holds here too.
                if (Maker(v) is Prove p) {
                    var loaded = c.New("held", v.Type, w => new Load(w, context, at));
                    c.Add(p with { A = loaded });
                } else {
                    c.Add(new Load(v, context, at) { Holds = Behind(v), Buffer = Buffer(v) });
                }
            }
        }

        Function AsWritten() {
            var context = Fresh("context", PType.Ptr);
            var c = new Code(this, l.Mark);
            Read(c, context);
            c.Made.Add(l);
            c.Add(new Return(Seq<Value>.Empty));
            return new(name + Written, new Pir.Binding?[] { null }, Seq<PType>.Empty, Seq<Pir.Binding?>.Empty, function.Effect, Stage.None, null, new(new[] { context }, c.Made.ToArray()), Seq<int>.Empty);
        }

        // The function that runs the steps of a range.
        Function Ranged() {
            Value context = Fresh("context", PType.Ptr), from = Fresh("from", PType.U32), to = Fresh("to", PType.U32), place = Fresh("place", PType.U32), step = Fresh("step", PType.U32);
            var c = new Code(this, l.Mark);
            Read(c, context);
            var through = new HashSet<Instr>(free.Sums.SelectMany(s => s.Through), ReferenceEqualityComparer.Instance);
            Value stood = Fresh("ended", PType.U32), found = Fresh("ended", PType.U32);
            Value[] own = [.. lasts.Select(k => Fresh("last", carries[k].Type))], owns = [.. own.Select(v => Fresh("last", v.Type))];
            Value[] given = [.. free.Sums.Select(s => carries[s.Carry])], gathered = [.. given.Select(v => Fresh("part", v.Type))];
            Value[] zeros = [.. free.Sums.Select(s => c.Number(carries[s.Carry].Type, Neutral(carries[s.Carry].Type, s.Op)))];
            var body = c.Region((Value[])[step, .. free.Leaves ? [stood] : Array.Empty<Value>(), .. given, .. own], c => {
                // Which steps a range has is not known, only that none lies past the last. A loop inside a step finds that in the number, as it does in the index of the loop as written.
                var inner = Rewrite.All(l.Body).Any(i => i is Loop or Pir.Call);
                var now = Given(c, inner ? c.New("step", PType.U32, v => new Binary(v, Arith.Min, Mode.Proved, step, c.Number(PType.U32, l.Bound - 1))) : step);
                Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
                foreach (var i in l.Body.Body.Take(l.Body.Body.Count - 1)) Copy(i, c.Made);
                var after = c.New("step", PType.U32, v => new Binary(v, Arith.Add, Mode.Proved, step, c.Number(PType.U32, 1)));
                var goes = c.New("goes", PType.Bool, v => new Compare(v, Cmp.Lt, after, to));
                var values = new List<Value> { after };
                if (free.Leaves) {
                    var stays = Use(next.While!);
                    values.Add(c.New("ended", PType.U32, v => new Pir.Select(v, stays, stood, step)));
                    goes = c.New("goes", PType.Bool, v => new Binary(v, Arith.And, Mode.Proved, goes, stays));
                }
                values.AddRange(free.Sums.Select(s => Use(next.Values[s.Carry])));
                values.AddRange(lasts.Select(k => Use(next.Values[k])));
                c.Add(new Next(values.ToArray(), goes));

                // A part of a sum need not fit, nor lie where the whole was proved to. Whether steps are left is asked above, so the condition says only whether this one stays.
                void Copy(Instr i, List<Instr> made) {
                    if (free.Leaves && steps.Test is { } test && i.Defines.Contains(test)) {
                        made.Add(new Const(test, new UInt128[] { 1 }) { Mark = i.Mark });
                        return;
                    }
                    if (through.Contains(i) && i is Prove p) {
                        now[p.Result.Name] = Use(p.A);
                        return;
                    }
                    var copy = Rewrite.Map(i, Use, v => v, r => {
                        var body = new List<Instr>();
                        foreach (var x in r.Body) Copy(x, body);
                        return r with { Body = body.ToArray() };
                    });
                    made.Add(through.Contains(i) && copy is Binary { Op: Arith.Add or Arith.Sub, Mode: Mode.Proved, Result.Type.IsInt: true } b ? b with { Mode = Mode.Wrap } : copy);
                }
            });
            c.Add(new Loop((Value[])[Fresh("step", PType.U32), .. free.Leaves ? [found] : Array.Empty<Value>(), .. gathered, .. owns], false, l.Bound,
                (Value[])[from, .. free.Leaves ? [to] : Array.Empty<Value>(), .. zeros, .. lasts.Select(k => l.Inits[k])], body, true));
            if (lasts.Length > 0) {
                var many = c.New("many", PType.U32, v => new Load(v, context, number));
                var last = c.New("ends", PType.Bool, v => new Compare(v, Cmp.Eq, to, many));
                c.Add(new If(Seq<Value>.Empty, last, c.Region(Seq<Value>.Empty, c => {
                    foreach (var (v, at) in owns.Zip(left)) c.Add(new Pir.Store(v, context, at));
                    c.Add(new Yield(Seq<Value>.Empty));
                }), null));
            }
            foreach (var (s, k) in free.Sums.Select((s, k) => (s, k))) {
                var cell = Cell(c, context, place, k);
                var before = c.New("part", given[k].Type, v => new Load(v, cell, 0));
                var sum = c.New("part", given[k].Type, v => Gather(v, s.Op, before, gathered[k]));
                c.Add(new Pir.Store(sum, cell, 0));
            }
            c.Add(new Return(new[] { free.Leaves ? found : to }));
            Value[] taken = [context, from, to, place];
            return new(name, taken.Select(_ => (Pir.Binding?)null).ToArray(), Pir.Split.Results, new Pir.Binding?[] { null }, function.Effect, Stage.None, null, new(taken, c.Made.ToArray()), Seq<int>.Empty);
        }
    }

    /// <summary>
    /// Whether no byte of <paramref name="writes"/> can be read once a step of <paramref name="l"/> has left it: they are buffers of this function that no loop around this one keeps, no
    /// step reads them, and with the values that a leaving step gives, no instruction after the loop does.
    /// </summary>
    bool Unread(Loop l, Counting steps, IReadOnlyList<Value> writes, List<(Region In, int At)> here) {
        if (writes.Count == 0) return true;
        if (!writes.All(w => Maker(w) is Pir.Stack)) return false;
        var aliases = new HashSet<string>(writes.Select(w => w.Name), StringComparer.Ordinal);
        foreach (var i in Rewrite.All(function.Body)) {
            switch (i) {
                case Offset o when aliases.Contains(o.Address.Name): aliases.Add(o.Result.Name); break;
                case Indexed x when aliases.Contains(x.Address.Name): aliases.Add(x.Result.Name); break;
                case Load or Pir.Call: break;
                case Pir.Store s when !aliases.Contains(s.Stored.Name): break;
                // The address goes where this does not follow it.
                case var other when other.Uses.Any(u => aliases.Contains(u.Name)): return false;
            }
        }
        // A loop around this one can come back to a buffer that was made before it.
        foreach (var (region, at) in here.SkipLast(1)) {
            if (region.Body[at] is Loop outer && !writes.All(w => Within(outer).Contains(w.Name))) return false;
        }
        if (Rewrite.All(l.Body).Any(i => Touches(i, []))) return false;
        var next = (Next)l.Body.Body[^1];
        for (var k = 0; k < l.Results.Count; k++) {
            // Of the numbers that this carried value can be, those with which the loop does not go on are the ones that a leaving step gives.
            if (Possible(next.Values[k], []) is not { } all || all.Any(v => GoesOn(l, steps, next.Values[k], v) is null)) continue;
            return all.Where(v => GoesOn(l, steps, next.Values[k], v) == false).All(v => !Reads(new(StringComparer.Ordinal) { [l.Results[k].Name] = [v] }));
        }
        return !Reads(new(StringComparer.Ordinal));

        // Follows the instructions after the loop, and past each `if` around it, with what is known of their operands.
        bool Reads(Dictionary<string, BigInteger[]> known) {
            for (var level = here.Count - 1; level >= 0; level--) {
                var (region, at) = here[level];
                if (region.Body.Skip(at + 1).Any(i => Touches(i, known))) return true;
                if (level > 0 && here[level - 1].In.Body[here[level - 1].At] is If x) Yields(x, region, known);
            }
            return false;
        }

        bool Touches(Instr i, Dictionary<string, BigInteger[]> known) {
            if (i is If x) {
                if (Known(known, x.Cond) is not [var truth]) return x.Regions.Any(r => r.Body.Any(y => Touches(y, new(known, StringComparer.Ordinal))));
                if ((truth.IsZero ? x.Else : x.Then) is not { } arm) return false;
                if (arm.Body.Any(y => Touches(y, known))) return true;
                Yields(x, arm, known);
                return false;
            }
            if (i is Loop inner) return inner.Body.Body.Any(y => Touches(y, new(known, StringComparer.Ordinal)));
            Learn(i, known);
            return i is Load or Pir.Call && i.Uses.Any(u => aliases.Contains(u.Name));
        }
    }

    BigInteger[]? Known(Dictionary<string, BigInteger[]> known, Value v) => known.GetValueOrDefault(v.Name) ?? (Constant(v) is { } c ? [c] : null);

    void Learn(Instr i, Dictionary<string, BigInteger[]> known) {
        if (!i.Defines.Any(d => known.ContainsKey(d.Name)) && Exits.Folded(i, v => Known(known, v)) is { } values) {
            foreach (var (d, v) in i.Defines.Zip(values)) known[d.Name] = v;
        }
    }

    void Yields(If x, Region arm, Dictionary<string, BigInteger[]> known) {
        foreach (var (r, v) in x.Results.Zip(arm.Body[^1].Uses)) {
            if (Known(known, v) is { } value) known.TryAdd(r.Name, value);
        }
    }

    /// <summary>The numbers that <paramref name="v"/> can be, or <see langword="null"/> if they are not all constants.</summary>
    HashSet<BigInteger>? Possible(Value v, HashSet<string> seen) {
        if (!seen.Add(v.Name)) return [];
        if (Constant(v) is { } c) return [c];
        static Value[] Carried(Loop l, int k) => [l.Inits[k], ((Next)l.Body.Body[^1]).Values[k]];
        var from = Maker(v) switch {
            If { Else: { } other } x => [((Yield)x.Then.Body[^1]).Values[At(x.Results, v)], ((Yield)other.Body[^1]).Values[At(x.Results, v)]],
            Pir.Select s => [s.A, s.B],
            Loop x => Carried(x, At(x.Results, v)),
            null when Rewrite.All(function.Body).OfType<Loop>().FirstOrDefault(x => x.Body.Params.Contains(v)) is { } x && At(x.Body.Params, v) - (x.Index ? 1 : 0) is >= 0 and var k => Carried(x, k),
            _ => null,
        };
        if (from is null) return null;
        var all = new HashSet<BigInteger>();
        foreach (var one in from) {
            if (Possible(one, seen) is not { } more) return null;
            all.UnionWith(more);
        }
        return all;
    }

    /// <summary>Whether a loop with steps left goes on when <paramref name="of"/> is <paramref name="value"/>, or <see langword="null"/> if that does not decide it.</summary>
    bool? GoesOn(Loop l, Counting steps, Value of, BigInteger value) {
        var known = new Dictionary<string, BigInteger[]>(StringComparer.Ordinal) { [of.Name] = [value] };
        if (steps.Test is { } test) known[test.Name] = [1];
        if (((Next)l.Body.Body[^1]).While is not { } goes) return true;
        foreach (var i in l.Body.Body) {
            if (i is If { Else: { } other } x && Known(known, x.Cond) is [var truth]) {
                var arm = truth.IsZero ? other : x.Then;
                foreach (var y in arm.Body) Learn(y, known);
                Yields(x, arm, known);
            } else {
                Learn(i, known);
            }
        }
        return Known(known, goes) is [var on] ? !on.IsZero : null;
    }
}
