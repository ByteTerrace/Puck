using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Runs 32 steps of a loop over bytes at once, one in each lane of a <c>u8x32</c>, where <see cref="Apart"/> says that its steps are free of each other.
/// </summary>
/// <remarks>
/// A block of 32 steps needs each load and store to go through memory byte by byte, and each value that is stored to be worked out in 8 bits. What depends only on the
/// number of the step, such as whether a neighbour lies past the edge, has to be the same for the whole block: the steps where it is not run one by one before and after.
/// What depends on the lane is worked out for both sides and blended. A load that only some lanes make must lie where memory can be read (<see cref="Function.Holds"/>).
/// A store that only some lanes make writes back what stands there in the others. No other core writes there meanwhile: <see cref="Apart"/> counts
/// such a place as written by every step.
/// The interpreter runs the result, so <c>Laws/Passes.cs</c> holds it to the loop itself.
/// </remarks>
public sealed class Abreast {
    /// <summary>Lanes of a block, one byte each.</summary>
    const int Width = 32;
    /// <summary>More steps than this and the loop is left alone: each condition on the number of a step is worked out at every one.</summary>
    const int Most = 4096;
    static readonly PType Bytes = PType.Vec(Kind.U8, Width);

    /// <summary>The loop cannot be turned. It is left as it was.</summary>
    sealed class Unfit : Exception;

    static readonly AsyncLocal<bool> left = new();
    /// <summary>For the law alone: leaves every loop as it is, so that both forms can be priced.</summary>
    public static bool Left { get => left.Value; set => left.Value = value; }

    readonly Module module;
    readonly Function function;
    int copies;
    bool turned;

    Abreast(Module module, Function function) => (this.module, this.function) = (module, function);

    public static Function Run(Module module, Function f) {
        if (Left || !Rewrite.All(f.Body).Any(i => i is Loop l && Fits(l))) return f;
        // Threaded exits leave a condition where its answer is known, and value numbering drops the checks that hold anyway and hoists what each step would work out again.
        var clean = Values.Run(module, Exits.Run(f));
        var pass = new Abreast(module, clean);
        var made = pass.Of(clean.Body);
        return pass.turned ? f with { Body = Named(made) } : f;
    }

    /// <summary>The same region with other names for what <see cref="Exits"/> and <see cref="Values"/> named: both run again on this function, and count from the start again.</summary>
    static Region Named(Region r) {
        static Value Other(Value v) => v with { Name = v.Name.Replace("~", "~b", StringComparison.Ordinal) };
        return new(r.Params.Select(Other).ToArray(), r.Body.Select(i => Rewrite.Map(i, Other, Other, Named)).ToArray());
    }

    /// <summary>Whether <paramref name="l"/> could be turned once the functions that it calls stand in it: it has a known count, stores nothing but bytes, and has no loop inside.</summary>
    public static bool May(Loop l) => l is { Index: true, Results.Count: 0, Bound: >= Width and <= Most }
        && Rewrite.All(l.Body).All(i => i is not (Loop or Pir.Store { Stored.Type: not { Lanes: 1, Kind: Kind.U8 or Kind.Bool } }));

    /// <summary>Whether <paramref name="l"/> is an innermost loop that may have enough steps, and stores bytes.</summary>
    static bool Fits(Loop l) => l is { Bound: 0 or >= Width } && Rewrite.All(l.Body).ToList() is var all && all.Exists(i => i is Pir.Store)
        && all.TrueForAll(i => i is Load { Result.Type: { Lanes: 1, Kind: Kind.U8 or Kind.Bool } } or Pir.Store { Stored.Type: { Lanes: 1, Kind: Kind.U8 or Kind.Bool } } or If or Yield or Next || Values.IsExpression(i));

    Region Of(Region r) {
        var made = new List<Instr>();
        foreach (var i in r.Body) {
            if (i is Loop l && Fits(l) && Turned(l) is { } blocks) {
                turned = true;
                made.AddRange(blocks);
            } else {
                made.Add(Rewrite.Map(i, v => v, v => v, Of));
            }
        }
        return r with { Body = made.ToArray() };
    }

    /// <summary>What takes the place of <paramref name="l"/>, or null if it stays as it is.</summary>
    List<Instr>? Turned(Loop l) {
        if (Apart.Of(module, function, l) is not Apart.Free { Leaves: false } free || free.Counts.Count != l.Results.Count) return null;
        if (free.Unless.Any(m => m.A.Step != 1 || m.B.Step != 1)) return null;
        var steps = new Steps(module, function, l, false, new(StringComparer.Ordinal));
        try {
            return steps.Last() is not { } last ? null : l.Index && l.Results.Count == 0 && last.Others.Count == 0 ? Known(l, steps, free, (int)Math.Min(last.Plus + 1, Most + 1)) : Asked(l, steps, free, last);
        } catch (Unfit) {
            return null;
        }
    }

    /// <summary>A loop of <paramref name="turns"/> steps.</summary>
    List<Instr>? Known(Loop l, Steps steps, Apart.Free free, int turns) {
        if (turns is < Width or > Most) return null;
        // What each step finds true by its number alone splits the loop: the longest run of steps that agree on all of it goes in blocks.
        var along = new Dictionary<string, bool[]>(StringComparer.Ordinal);
        foreach (var v in Rewrite.All(l.Body).SelectMany(i => i switch { If x => [x.Cond], Select x => [x.Cond], _ => Array.Empty<Value>() }).DistinctBy(v => v.Name)) {
            if (steps.Inside(v) && steps.Along(v, turns) is { } holds) along[v.Name] = holds;
        }
        var (from, to) = (0, 0);
        for (int start = 0, k = 1; k <= turns; k++) {
            if (k < turns && along.Values.All(h => h[k] == h[k - 1])) continue;
            if (k - start > to - from) (from, to) = (start, k);
            start = k;
        }
        if (to - from < Width) return null;
        var (blocks, rest) = ((to - from) / Width, (to - from) % Width);
        var made = new List<Instr>();
        One(l, 0, from, made);
        if (blocks == 1) {
            new Block(this, steps, l, Constant(from, made), along, from, to).Into(made);
        } else {
            var (index, next) = (Named("block", PType.U32), Named("block", PType.U32));
            var body = new List<Instr>();
            new Block(this, steps, l, index, along, from, to).Into(body);
            body.Add(new Binary(next, Arith.Add, Mode.Proved, index, Constant(Width, body)));
            body.Add(new Next(new[] { next }, null));
            var start = Constant(from, made);
            made.Add(new Loop(new[] { Named("block", PType.U32) }, false, blocks, new[] { start }, new Region(new[] { index }, body.ToArray())) { Mark = l.Mark });
        }
        if (rest > 0 && Again(l, steps)) {
            new Block(this, steps, l, Constant(to - Width, made), along, from, to).Into(made);
            rest = 0;
        }
        One(l, to - rest, turns - to + rest, made);
        if (free.Unless.Count == 0) return made;
        var ask = new List<Instr>();
        var apart = AllApart(free, Number(turns - 1, ask), ask);
        made.Add(new Yield(Seq<Value>.Empty));
        ask.Add(new If(Seq<Value>.Empty, apart, Plain(made), Plain([l, new Yield(Seq<Value>.Empty)])) { Mark = l.Mark, Answers = Answers.Mostly });
        return ask;
    }

    /// <summary>
    /// A loop whose steps are counted only when it runs. Before it, one question: are there enough steps for a block, and are the views apart? If so the blocks run, and then a
    /// last block that ends with the loop. Where a step reads what the loop writes, that would do steps twice, and the loop itself goes on where the blocks end.
    /// </summary>
    List<Instr> Asked(Loop l, Steps steps, Apart.Free free, Steps.Final last) {
        var again = Again(l, steps);
        if (l.Index && !again) throw new Unfit();                                                               // it would count from 0 again
        var most = l.Bound == 0 ? uint.MaxValue : Math.Min(l.Bound, uint.MaxValue);
        // For estimates alone: whether the blocks run, from the mean count of steps where that is measured.
        double? often = l.Usual is { } mean ? mean >= Width ? 1 : 0 : null;
        // The number of the last step. A loop that ends after its first step gives a number that no question below lets through.
        List<Instr> made = [], lanes = [];
        if (last.Low < -(BigInteger.One << 32) || last.High >= BigInteger.One << 64) throw new Unfit();
        var final = Sum(null, last.Others, last.Plus, made);
        var many = Of(Arith.Sub, final, Number(Width - 1, made), made);
        var go = Truth(v => new Compare(v, Cmp.Lt, many, Number(most - (Width - 1), made)), made);
        if (free.Unless.Count > 0) {
            var ask = new List<Instr>();
            ask.Add(new Yield(new[] { AllApart(free, final, ask) }));
            var no = Constant(false, PType.Bool, out var never);
            var both = Named("apart", PType.Bool);
            made.Add(new If(new[] { both }, go, Plain(ask), Plain([never, new Yield(new[] { no })])) { Mark = l.Mark, Holds = often });
            go = both;
        }

        var count = Named("last", PType.U32);
        lanes.Add(new Conversion(count, ConvertOp.Wrap, final));
        var end = Of(Arith.Sub, count, Constant(Width - 1, lanes), lanes);
        var (index, next) = (Named("block", PType.U32), Named("block", PType.U32));
        var body = new List<Instr>();
        var bound = (int)Math.Min(most, int.MaxValue);
        new Block(this, steps, l, index, [], 0, bound).Into(body);
        body.Add(new Binary(next, Arith.Add, Mode.Wrap, index, Constant(Width, body)));
        var more = Truth(v => new Compare(v, Cmp.Le, next, end), body);
        body.Add(new Next(new[] { next }, more));
        var done = Named("block", PType.U32);
        var start = Constant(0, lanes);
        lanes.Add(new Loop(new[] { done }, false, most / Width, new[] { start }, new Region(new[] { index }, body.ToArray()), true) { Mark = l.Mark, Usual = l.Usual is { } steady ? Math.Max(1, Math.Floor(steady / Width)) : null });
        var left = Truth(v => new Compare(v, Cmp.Le, done, count), lanes);

        if (again) {
            var tail = new List<Instr>();
            new Block(this, steps, l, end, [], 0, bound).Into(tail);
            tail.Add(new Yield(Seq<Value>.Empty));
            lanes.Add(new If(Seq<Value>.Empty, left, Plain(tail), null) { Mark = l.Mark, Holds = often });
            lanes.Add(new Yield(After(l, free, Of(Arith.Add, count, Constant(1, lanes), lanes), lanes)));
            var whole = l with { Results = l.Results.Select(r => Named("end", r.Type)).ToArray() };
            made.Add(new If(l.Results, go, Plain(lanes), Plain([whole, new Yield(whole.Results)])) { Mark = l.Mark, Holds = often });
            return made;
        }
        lanes.Add(new Yield(After(l, free, done, lanes).Append(left).ToArray()));
        var yes = Constant(true, PType.Bool, out var always);
        var (begun, goes) = (l.Inits.Select(v => Named("begun", v.Type)).ToArray(), Named("left", PType.Bool));
        made.Add(new If(begun.Append(goes).ToArray(), go, Plain(lanes), Plain([always, new Yield(l.Inits.Append(yes).ToArray())])) { Mark = l.Mark, Holds = often });
        var remaining = l with { Usual = l.Usual is { } all ? all < Width ? all : Math.Max(1, all % Width) : null, Inits = begun, Results = l.Results.Select(r => Named("end", r.Type)).ToArray() };
        made.Add(new If(l.Results, goes, Plain([remaining, new Yield(remaining.Results)]), Plain([new Yield(begun)])) { Mark = l.Mark, Holds = often is null ? null : 1 });
        return made;
    }

    /// <summary>Whether a last block may do some steps twice: no step reads a buffer that the loop writes.</summary>
    static bool Again(Loop l, Steps steps) {
        var written = Rewrite.All(l.Body).OfType<Pir.Store>().Select(s => steps.Buffer(s.Address)?.Name).ToHashSet();
        return !written.Contains(null) && Rewrite.All(l.Body).OfType<Load>().All(x => steps.Buffer(x.Address) is { } b && !written.Contains(b.Name));
    }

    /// <summary>What the loop carries after <paramref name="count"/> steps.</summary>
    Value[] After(Loop l, Apart.Free free, Value count, List<Instr> into) => [.. l.Inits.Select((from, k) => {
        if (free.Counts.First(c => c.Carry == k).Step is not (not 0 and var by)) return from;
        var wide = Named("count", PType.Of(Kind.U64));
        into.Add(new Conversion(wide, ConvertOp.Convert, count));
        var way = Of(Arith.Mul, wide, Number(by, into), into);
        if (from.Type == PType.Ptr) {
            if (by < 0) throw new Unfit();
            var at = Named("at", PType.Ptr);
            into.Add(new Indexed(at, from, way, 1));
            return at;
        }
        if (!from.Type.IsInt || from.Type.IsVector || from.Type.Width > 64) throw new Unfit();
        var narrow = from.Type.Kind == Kind.U64 ? way : Named("count", from.Type);
        if (narrow != way) into.Add(new Conversion(narrow, ConvertOp.Wrap, way));
        return Of(Arith.Add, from, narrow, into);
    })];

    /// <summary>Whether no two views of <paramref name="free"/> that may overlap do, in the steps from 0 to <paramref name="last"/>.</summary>
    Value AllApart(Apart.Free free, Value last, List<Instr> into) {
        (Value At, Value Size) Stretch(Apart.Span s) {
            var at = s.Base;
            if (s.From != 0) into.Add(new Offset(at = Named("at", PType.Ptr), s.Base, checked((int)s.From)));
            return (at, Of(Arith.Add, last, Number(s.Past - s.From, into), into));
        }
        return free.Unless.Select(m => {
            var (a, b) = (Stretch(m.A), Stretch(m.B));
            return Truth(v => new Disjoint(v, a.At, a.Size, b.At, b.Size), into);
        }).ToList().Aggregate((a, b) => Of(Arith.And, a, b, into));
    }

    // ---- small parts

    static Region Plain(List<Instr> body) => new(Seq<Value>.Empty, body.ToArray());
    Value Named(string name, PType type) => new($"{name}^{++copies}b", type);
    Value Truth(Func<Value, Instr> make, List<Instr> into) {
        var v = Named("is", PType.Bool);
        into.Add(make(v));
        return v;
    }
    Value Of(Arith op, Value a, Value b, List<Instr> into) {
        var v = Named("n", a.Type);
        into.Add(new Binary(v, op, op is Arith.Add or Arith.Sub or Arith.Mul ? Mode.Wrap : Mode.Proved, a, b));
        return v;
    }
    Value Constant(bool v, PType type, out Const made) {
        made = new(Named("c", type), new[] { v ? UInt128.One : 0 });
        return made.Result;
    }
    Value Constant(int v, List<Instr> into) {
        var c = Named("c", PType.U32);
        into.Add(new Const(c, new[] { (UInt128)v }));
        return c;
    }
    Value Number(long v, List<Instr> into) {
        var c = Named("c", PType.Of(Kind.U64));
        into.Add(new Const(c, new[] { (UInt128)unchecked((ulong)v) }));
        return c;
    }
    /// <summary>Adds up a number of 64 bits. A part of it may lie below zero, so it wraps.</summary>
    Value Sum(Value? start, IReadOnlyList<(Value Of, long By)> others, long plus, List<Instr> into) {
        var sum = start;
        foreach (var (of, by) in others) {
            var part = of.Type.Kind == Kind.U64 ? of : Named("wide", PType.Of(Kind.U64));
            if (part != of) into.Add(new Conversion(part, ConvertOp.Convert, of));
            if (by != 1) part = Of(Arith.Mul, part, Number(by, into), into);
            sum = sum is null ? part : Of(Arith.Add, sum, part, into);
        }
        return sum is null ? Number(plus, into) : plus == 0 ? sum : Of(Arith.Add, sum, Number(plus, into), into);
    }

    /// <summary>Appends <paramref name="count"/> steps of <paramref name="l"/> from step <paramref name="first"/> on, one by one.</summary>
    void One(Loop l, int first, int count, List<Instr> into) {
        if (count == 0) return;
        void Step(Value index, List<Instr> body) {
            var now = new Dictionary<string, Value>(StringComparer.Ordinal) { [l.Body.Params[0].Name] = index };
            var suffix = $"^{++copies}b";
            body.AddRange(l.Body.Body.Take(l.Body.Body.Count - 1).Select(i => Rewrite.Renamed(i, now, suffix)));
        }
        if (count <= 2) {
            for (var k = 0; k < count; k++) Step(Constant(first + k, into), into);
            return;
        }
        var (turn, index) = (Named("turn", PType.U32), Named("turn", PType.U32));
        var made = new List<Instr>();
        made.Add(new Binary(index, Arith.Add, Mode.Proved, turn, Constant(first, made)));
        Step(index, made);
        made.Add(new Next(Seq<Value>.Empty, null));
        into.Add(l with { Bound = count, Ends = false, Usual = null, Body = new Region(new[] { turn }, made.ToArray()) });
    }

    /// <summary>One block of steps, from the number of its first step on.</summary>
    /// <param name="along">Conditions that the number of the step decides, at each step.</param>
    /// <param name="from">The first step that a block may begin at. All steps up to <paramref name="to"/> agree on <paramref name="along"/>.</param>
    sealed class Block(Abreast pass, Steps steps, Loop loop, Value index, Dictionary<string, bool[]> along, int from, int to) {
        List<Instr> made = [];
        /// <summary>Values worked out so far, by name: lanes that hold the value itself, lanes that hold its low 8 bits, masks, and scalars that every step shares.</summary>
        Dictionary<string, Value> exact = new(StringComparer.Ordinal), low = new(StringComparer.Ordinal), masks = new(StringComparer.Ordinal), shared = new(StringComparer.Ordinal);
        /// <summary>What an <c>if</c> hands out: another value, or one of two by a mask.</summary>
        readonly Dictionary<string, Value> same = new(StringComparer.Ordinal);
        readonly Dictionary<string, (Value Mask, Value Then, Value Else)> mixed = new(StringComparer.Ordinal);
        /// <summary>The mask that each negated one was made from: a blend takes that one with its sides changed.</summary>
        readonly Dictionary<string, Value> opposite = new(StringComparer.Ordinal);
        readonly List<(Value Condition, bool Holds)> under = [];
        /// <summary>Places that every step has reached by here, so that a load of one lane can be made for all.</summary>
        HashSet<Steps.Start> sure = [];
        /// <summary>How many conditions that differ from lane to lane surround this place, and the stores that wait there for the other side.</summary>
        int deep;
        List<(Steps.Start To, Value What, Pir.Store By)> waiting = [];
        /// <summary>The stores that a load at this place would have to see, though memory does not have them yet.</summary>
        List<(Steps.Start To, Pir.Store By)> unseen = [];
        /// <summary>What stands at a place just before a store there.</summary>
        readonly Dictionary<Steps.Start, Value> there = [];

        public void Into(List<Instr> body) {
            made = body;
            Walk(loop.Body);
        }

        Value Add(Func<Value, Instr> make, PType? type = null) {
            var v = pass.Named("lanes", type ?? Bytes);
            made.Add(make(v));
            return v;
        }
        Value Whole(BigInteger v) => Add(r => new Const(r, Enumerable.Repeat((UInt128)v, Width).ToArray()));
        Value Spread(Value byByte) => Two(Arith.Or, Mode.Proved, Whole(0), byByte);
        Value Two(Arith op, Mode mode, Value a, Value b) => Add(r => new Binary(r, op, mode, a, b));
        BigInteger? Known(Value v) => steps.Maker(v) is Const { Result.Type.Lanes: 1 } c ? Literals.Value(c.Result.Type, c.Lanes[0]) : null;

        // ---- in order

        void Walk(Region r) {
            foreach (var i in r.Body) {
                switch (i) {
                    case Yield or Next: break;
                    case Load x: {
                        if (steps.Row(x) is not { Step: 1 } row || !unseen.TrueForAll(s => Elsewhere(s, (row, x))) || deep > 0 && !Reaches(row, x)) throw new Unfit();
                        if (deep == 0) sure.Add(row);
                        exact[x.Result.Name] = Add(v => new Load(v, At(row), 0) { Mark = x.Mark });
                        break;
                    }
                    case Pir.Store x: {
                        if (steps.Row(x) is not { Step: 1 } row) throw new Unfit();
                        if (deep > 0) {
                            waiting.Add((row, x.Stored, x));
                            unseen.Add((row, x));
                            break;
                        }
                        sure.Add(row);
                        made.Add(new Pir.Store(Low(x.Stored), At(row), 0) { Mark = x.Mark });
                        break;
                    }
                    case If x when Fixed(x.Cond): Shared(x); break;
                    case If x when along.TryGetValue(x.Cond.Name, out var holds): {
                        if ((holds[from] ? x.Then : x.Else) is not { } arm) break;
                        Walk(arm);
                        foreach (var (result, value) in x.Results.Zip(((Yield)arm.Body[^1]).Values)) same[result.Name] = value;
                        break;
                    }
                    case If x: Both(x); break;
                    default:
                        if (!Values.IsExpression(i)) throw new Unfit();
                        break;                                                                                  // worked out where it is asked for
                }
            }
        }

        /// <summary>Whether every lane may touch the place, also one whose step does not.</summary>
        bool Reaches(Steps.Start row, Instr by) => sure.Contains(row) || steps.Readable(by, from, to, under);

        /// <summary>Whether one step cannot touch the same byte with both. Different buffers that may overlap are asked about before the loop.</summary>
        bool Elsewhere((Steps.Start At, Pir.Store By) a, (Steps.Start At, Load By) b) => a.At.Base == b.At.Base && a.At.Others == b.At.Others ? a.At.From != b.At.From
            : steps.Buffer(a.By.Address) is { } x && steps.Buffer(b.By.Address) is { } y && x.Name != y.Name;

        /// <summary>Works out both sides of a condition that differs from lane to lane. Where only one side stores, the lanes of the other write back what stands there.</summary>
        void Both(If x) {
            var mask = Mask(x.Cond);
            var outer = waiting;
            var before = unseen;
            deep++;
            (waiting, unseen) = ([], [.. before]);
            Walk(x.Then);
            var then = waiting;
            var after = unseen;
            (waiting, unseen) = ([], [.. before]);
            if (x.Else is { } other) Walk(other);
            var otherwise = waiting;
            deep--;
            waiting = outer;
            unseen = deep > 0 ? [.. unseen, .. after] : [];
            foreach (var place in then.Concat(otherwise).GroupBy(s => s.To)) {
                var (to, (_, _, by)) = (place.Key, place.First());
                if (then.Count(s => s.To == to) > 1 || otherwise.Count(s => s.To == to) > 1) throw new Unfit();
                if (place.Count() == 1 && !Reaches(to, by)) throw new Unfit();
                Value Side(List<(Steps.Start To, Value What, Pir.Store By)> side) => side.Find(s => s.To == to) is { What: { } what } ? what
                    : there.TryGetValue(to, out var known) ? known : there[to] = pass.Named("there", by.Stored.Type);
                var stored = pass.Named("stored", by.Stored.Type);
                mixed[stored.Name] = (mask, Side(then), Side(otherwise));
                if (deep > 0) {
                    waiting.Add((to, stored, by));
                    continue;
                }
                var at = At(to);
                if (there.TryGetValue(to, out var stands)) exact[stands.Name] = Add(v => new Load(v, at, 0) { Mark = by.Mark });
                made.Add(new Pir.Store(Low(stored), at, 0) { Mark = by.Mark });
            }
            if (x.Results.Count == 0) return;
            foreach (var (result, a, b) in x.Results.Zip(((Yield)x.Then.Body[^1]).Values, ((Yield)x.Else!.Body[^1]).Values)) mixed[result.Name] = (mask, a, b);
        }

        /// <summary>An <c>if</c> whose condition is the same for the whole block stays one. What it hands out in lanes is worked out in its arms.</summary>
        void Shared(If x) {
            if (Rewrite.All(x.Then).Concat(x.Else is null ? [] : Rewrite.All(x.Else)).Any(i => i is Pir.Store) && deep > 0) throw new Unfit();
            var condition = Scalar(x.Cond);
            var (outside, reached, saved) = (made, sure, (exact, low, masks, shared));
            Region Arm(Region r, bool holds) {
                (made, sure) = ([], [.. reached]);
                (exact, low, masks, shared) = (new(saved.exact, StringComparer.Ordinal), new(saved.low, StringComparer.Ordinal), new(saved.masks, StringComparer.Ordinal), new(saved.shared, StringComparer.Ordinal));
                under.Add((x.Cond, holds));
                Walk(r);
                var values = ((Yield)r.Body[^1]).Values.Select(Exact).ToArray();
                under.RemoveAt(under.Count - 1);
                made.Add(new Yield(values));
                return r with { Body = made.ToArray() };
            }
            var then = Arm(x.Then, true);
            var other = x.Else is null ? null : Arm(x.Else, false);
            (made, sure) = (outside, reached);
            (exact, low, masks, shared) = saved;
            var results = x.Results.Select(_ => pass.Named("lanes", Bytes)).ToArray();
            made.Add(x with { Cond = condition, Then = then, Else = other, Results = results });
            foreach (var (result, lanes) in x.Results.Zip(results)) exact[result.Name] = lanes;
        }

        // ---- on demand

        /// <summary>The address of the block's first byte.</summary>
        Value At(Steps.Start row) {
            var sum = Add(v => new Conversion(v, ConvertOp.Convert, index), PType.Of(Kind.U64));
            if (row.Others.Count > 0) return Add(v => new Indexed(v, row.Base, pass.Sum(sum, row.Others, row.From, made), 1), PType.Ptr);
            var at = Add(v => new Indexed(v, row.Base, sum, 1), PType.Ptr);
            return row.From == 0 ? at : Add(v => new Offset(v, at, checked((int)row.From)), PType.Ptr);
        }

        /// <summary>Whether every step finds the same value.</summary>
        bool Fixed(Value v) => !steps.Inside(v) || steps.Maker(v) is { } i && Values.IsExpression(i) && i.Uses.All(Fixed);

        /// <summary>A value that every step shares, worked out once. Here it may be worked out where no step does, so it claims nothing.</summary>
        Value Scalar(Value v) {
            if (!steps.Inside(v)) return v;
            if (shared.TryGetValue(v.Name, out var known)) return known;
            var i = steps.Maker(v)!;
            if (i is Prove p) return shared[v.Name] = Scalar(p.A);
            var uses = i.Uses.DistinctBy(u => u.Name).ToDictionary(u => u.Name, Scalar, StringComparer.Ordinal);
            var name = pass.Named("shared", v.Type);
            // What may stop, or claims more than its operands show, is not worked out where no step does it.
            if (i is not (Const or Compare or Select or Unary { Op: UnaryOp.Not } or Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type: { IsInt: true } or { Kind: Kind.Bool }, Result.Type.IsInt: true }
                or Binary { Op: Arith.Add or Arith.Sub or Arith.Mul or Arith.And or Arith.Or or Arith.Xor or Arith.Min or Arith.Max, Result.Type: { IsInt: true } or { Kind: Kind.Bool } })) throw new Unfit();
            made.Add(Rewrite.Map(i is Binary { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub or Arith.Mul, Result.Type.IsInt: true } b ? b with { Mode = Mode.Wrap } : i, u => uses[u.Name], _ => name, r => r));
            return shared[v.Name] = name;
        }

        /// <summary>Lanes that hold <paramref name="v"/> itself, a number from 0 to 255 or a <c>bool</c> as 0 or 1.</summary>
        Value Exact(Value v) {
            if (same.TryGetValue(v.Name, out var other)) return Exact(other);
            if (exact.TryGetValue(v.Name, out var known)) return known;
            return exact[v.Name] = Made();

            Value Made() {
                if (Known(v) is { } c) return c >= 0 && c <= 255 ? Whole(c) : throw new Unfit();
                if (mixed.TryGetValue(v.Name, out var m)) return Blended(m.Mask, Exact(m.Then), Exact(m.Else));
                var byByte = v.Type.Kind is Kind.U8;
                if (Fixed(v)) {
                    return byByte ? Spread(Scalar(v)) : throw new Unfit();
                }
                if (v.Type.Kind == Kind.Bool) return Two(Arith.And, Mode.Proved, Mask(v), Whole(1));
                switch (steps.Maker(v)) {
                    // max(a - b, 0), which is worked out in a wider type because the difference may lie below zero.
                    case Binary { Op: Arith.Max } x when Known(x.B) == 0 && Difference(x.A) is var (a, b): return Two(Arith.Sub, Mode.Sat, Exact(a), Exact(b));
                    case Binary { Op: Arith.Max } x when Known(x.A) == 0 && Difference(x.B) is var (a, b): return Two(Arith.Sub, Mode.Sat, Exact(a), Exact(b));
                    // min(a + b, c) with c up to 255.
                    case Binary { Op: Arith.Min } x when Known(x.B) is { Sign: >= 0 } most && most <= 255 && Sum(x.A) is var (a, b): return Two(Arith.Min, Mode.Proved, Two(Arith.Add, Mode.Sat, Exact(a), Exact(b)), Whole(most));
                    case Binary { Op: Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor } x: return Two(x.Op, Mode.Proved, Exact(x.A), Exact(x.B));
                    case Binary { Op: Arith.Add or Arith.Sub } x when byByte: return x.Mode == Mode.Sat ? Two(x.Op, Mode.Sat, Exact(x.A), Exact(x.B)) : Low(v);
                    case Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type.Kind: Kind.U8 or Kind.Bool } x when x.Result.Type.Kind != Kind.I8: return Exact(x.A);
                    case Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type.IsInt: true } x when byByte: return Low(x.A);
                    case Select x when along.TryGetValue(x.Cond.Name, out var holds): return Exact(holds[from] ? x.A : x.B);
                    case Select x: return Blended(Mask(x.Cond), Exact(x.A), Exact(x.B));
                    case Prove { Low.Sign: >= 0 } x when x.High <= 255: return Low(x.A);
                    default: throw new Unfit();
                }
            }
        }

        /// <summary>Lanes that hold the low 8 bits of <paramref name="v"/>.</summary>
        Value Low(Value v) {
            if (same.TryGetValue(v.Name, out var other)) return Low(other);
            if (exact.TryGetValue(v.Name, out var known) || low.TryGetValue(v.Name, out known)) return known;
            if (mixed.TryGetValue(v.Name, out var m)) return low[v.Name] = Blended(m.Mask, Low(m.Then), Low(m.Else));
            return low[v.Name] = steps.Maker(v) switch {
                Const { Result.Type: { Lanes: 1, IsFloat: false } } => Whole(Known(v)!.Value & 255),
                _ when Fixed(v) && v.Type.IsInt && v.Type.Kind != Kind.U8 => Spread(Add(x => new Conversion(x, ConvertOp.Wrap, Scalar(v)), PType.Of(Kind.U8))),
                Binary { Op: Arith.Add or Arith.Sub or Arith.And or Arith.Or or Arith.Xor, Mode: not Mode.Sat, Result.Type.IsInt: true } x => Two(x.Op, x.Op is Arith.Add or Arith.Sub ? Mode.Wrap : Mode.Proved, Low(x.A), Low(x.B)),
                Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type.IsInt: true } x => Low(x.A),
                Prove x => Low(x.A),
                _ => Exact(v),
            };
        }

        (Value, Value)? Difference(Value v) => steps.Maker(v) is Binary { Op: Arith.Sub, Mode: Mode.Proved, Result.Type.IsInt: true } b ? (b.A, b.B) : null;
        (Value, Value)? Sum(Value v) => steps.Maker(v) is Binary { Op: Arith.Add, Mode: Mode.Proved, Result.Type.IsInt: true } b ? (b.A, b.B) : null;

        Value Blended(Value mask, Value a, Value b) => a == b ? a : opposite.TryGetValue(mask.Name, out var other) ? Add(v => new BlendLanes(v, other, b, a)) : Add(v => new BlendLanes(v, mask, a, b));

        /// <summary>Lanes with every bit set where <paramref name="v"/> holds.</summary>
        Value Mask(Value v) {
            if (same.TryGetValue(v.Name, out var other)) return Mask(other);
            if (masks.TryGetValue(v.Name, out var known)) return known;
            Value Same(Value a, Value b) => Add(r => new MatchLanes(r, a, b));
            Value Not(Value a) {
                var not = Two(Arith.Xor, Mode.Proved, a, Whole(255));
                opposite[not.Name] = a;
                return not;
            }
            return masks[v.Name] = steps.Maker(v) switch {
                Compare { A.Type: { IsInt: true, Lanes: 1 } or { Kind: Kind.Bool, Lanes: 1 } } c when Exact(c.A) is var a && Exact(c.B) is var b => c.Op switch {
                    Cmp.Eq => Same(a, b), Cmp.Ne => Not(Same(a, b)),
                    Cmp.Le => Same(Two(Arith.Min, Mode.Proved, a, b), a), Cmp.Gt => Not(Same(Two(Arith.Min, Mode.Proved, a, b), a)),
                    Cmp.Ge => Same(Two(Arith.Max, Mode.Proved, a, b), a), _ => Not(Same(Two(Arith.Max, Mode.Proved, a, b), a)),
                },
                Binary { Op: Arith.And or Arith.Or or Arith.Xor } b => Two(b.Op, Mode.Proved, Mask(b.A), Mask(b.B)),
                Unary { Op: UnaryOp.Not } n => Not(Mask(n.A)),
                Load => Not(Same(Exact(v), Whole(0))),
                _ => throw new Unfit(),
            };
        }
    }
}
