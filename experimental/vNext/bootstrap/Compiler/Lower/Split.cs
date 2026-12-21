using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Takes the steps of a loop whose steps do not depend on each other (<see cref="Apart"/>) out into a function, which <see cref="Pir.Split"/> runs in ranges on several cores.
/// </summary>
/// <remarks>
/// A <c>stack</c> buffer of the caller, the context, holds the values that the steps read, and lines for each place in which the ranges that ran there gather their sums.
/// Sums wrap in between, as a part of a sum need not fit where the whole does. If a step can leave the loop, the ranges only find the first
/// one that does, and the caller then runs that step again for the values that it leaves behind. Later steps may have run by then, so this is
/// done only where what they wrote cannot be read any more.
/// </remarks>
public sealed class Split {
    /// <summary>The bytes that one core writes at a time without taking them from another.</summary>
    const int Line = 64;

    readonly Function function;
    readonly Func<Function, Loop, (Apart.Free Free, int Grain)?> which;
    readonly HashSet<string> names;
    readonly Dictionary<string, Instr> makers = new(StringComparer.Ordinal);
    readonly List<Function> made = [];
    int fresh;

    Split(Function f, Func<Function, Loop, (Apart.Free Free, int Grain)?> which) {
        (function, this.which) = (f, which);
        names = [.. f.Params.Select(p => p.Name)];
        foreach (var i in Rewrite.All(f.Body)) {
            foreach (var d in i.Defines) {
                names.Add(d.Name);
                makers[d.Name] = i;
            }
            names.UnionWith(i.Regions.SelectMany(r => r.Params).Select(p => p.Name));
        }
    }

    /// <summary>Splits the loops for which <paramref name="which"/> gives the steps in a range, outermost first. A loop inside a split one is left as it is.</summary>
    public static Module Run(Module m, Func<Function, Loop, (Apart.Free Free, int Grain)?> which) {
        var added = new List<Function>();
        var functions = m.Functions.Select(f => {
            if (f.Effect is not (Effect.Sim or Effect.Present) || f.Stage != Stage.None || !Rewrite.All(f.Body).Any(i => i is Loop)) return f;
            var split = new Split(f, which);
            var body = split.Of(f.Body, []);
            added.AddRange(split.made);
            return split.made.Count == 0 ? f : f with { Body = body };
        }).ToArray();
        return added.Count == 0 ? m : m with { Functions = functions.Concat(added).ToArray() };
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
    /// How a loop counts its steps. With its own index if <paramref name="Counter"/> is negative, else with the carried value of that number, which starts at <paramref name="Start"/>
    /// and goes on while <paramref name="Test"/> finds it below <paramref name="End"/>, or with <paramref name="Inclusive"/> until it was there.
    /// </summary>
    readonly record struct Steps(int Counter, Value? Start = null, Value? End = null, bool Inclusive = false, Value? Test = null);

    /// <summary>Finds how a loop that <see cref="Lowering"/> made of <c>for</c> counts its steps, or <see langword="null"/> for another loop.</summary>
    Steps? Counted(Loop l) {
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

    static int At(Seq<Value> all, Value v) => all.ToList().IndexOf(v);
    Instr? Maker(Value v) => makers.GetValueOrDefault(v.Name);
    BigInteger? Constant(Value v) => Maker(v) is Const { Result.Type: { IsVector: false, IsFloat: false } } c ? Literals.Value(c.Result.Type, c.Lanes[0]) : null;
    /// <summary>The names that a loop defines.</summary>
    static HashSet<string> Within(Loop l) => new(l.Body.Params.Concat(Rewrite.All(l.Body).SelectMany(i => i.Defines.Concat(i.Regions.SelectMany(r => r.Params)))).Select(v => v.Name), StringComparer.Ordinal);

    /// <summary>Whether ranges can gather a sum: with an operation that has a neutral value, in one word.</summary>
    static bool Gathers(PType t, Arith op) => t is { IsVector: false, Width: <= 64 } && op switch {
        Arith.Add => t.IsInt,
        Arith.And or Arith.Or or Arith.Xor => t.IsInt || t.Kind == Kind.Bool,
        Arith.Min or Arith.Max => t.IsInt || t.IsFixed,
        Arith.Sub or Arith.Mul or Arith.Div or Arith.Rem or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr => false,
    };

    /// <summary>The value that changes nothing: the greatest for <c>min</c>, the least for <c>max</c>, all bits for <c>and</c>, else zero.</summary>
    static BigInteger Neutral(PType t, Arith op) {
        var (least, most) = t.IsFixed ? ((BigInteger)Fixed.Least(t.Kind), (BigInteger)Fixed.Max(t.Kind)) : t.Kind == Kind.Bool ? (0, 1) : (Int.MinOf(t.Kind), Int.MaxOf(t.Kind));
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
        public Value Number(PType type, BigInteger n) => New("n", type, v => new Const(v, new[] { Literals.Bits(type, n) }));
        public Region Region(Seq<Value> given, Action<Code> make) {
            var inner = new Code(owner, mark);
            make(inner);
            return new(given, inner.Made.ToArray());
        }
    }

    /// <summary>Returns what runs the steps of <paramref name="l"/> in ranges, or <see langword="null"/> if that cannot be.</summary>
    List<Instr>? Taken(Loop l, Apart.Free free, int grain, List<(Region In, int At)> here) {
        var next = (Next)l.Body.Body[^1];
        var carries = l.Body.Params.Skip(l.Index ? 1 : 0).ToArray();
        if (Counted(l) is not { } steps || !free.Sums.All(s => Gathers(carries[s.Carry].Type, s.Op))) return null;
        // The ranges after the step that left have added to the sums, and may have written.
        if (free.Leaves && (free.Sums.Count > 0 || !Unread(l, steps, free.Writes, here))) return null;
        var name = $"{function.Name}{FunctionSymbol.Made}steps{made.Count + 1}";
        var summed = free.Sums.Select(s => s.Carry).ToHashSet();

        // The context: the values that the steps read, then lines for the sums of each place.
        var inside = Within(l);
        Value[] read = [.. Rewrite.All(l.Body).SelectMany(i => i.Uses).Concat(l.Inits.Where((_, k) => !summed.Contains(k))).Where(v => !inside.Contains(v.Name)).DistinctBy(v => v.Name)];
        var end = 0;
        int Room(PType t) {
            var at = (end + t.Kind.Size - 1) / t.Kind.Size * t.Kind.Size;
            end = at + t.Kind.Size * t.Lanes;
            return at;
        }
        var held = read.Where(v => Maker(v) is not Const).Select(v => (Value: v, At: Room(v.Type))).ToList();
        // A buffer starts at a multiple of 16 bytes and not of a line, so a line that nobody writes stands before each place.
        var sums = end + Line;
        end = 0;
        var cells = free.Sums.Select(s => Room(carries[s.Carry].Type)).ToArray();
        var stride = (end + Line - 1) / Line * Line + Line;
        var room = Math.Max(16, free.Sums.Count == 0 ? sums - Line : sums + stride * Pir.Split.Places);
        Value Cell(Code c, Value context, Value place, int sum) => c.New("cell", PType.Ptr, v => new Indexed(v, c.New("cells", PType.Ptr, w => new Offset(w, context, (sums + 15) / 16 * 16 + cells[sum])), place, stride));
        room += 16;

        made.Add(Ranged());
        var code = new Code(this, l.Mark);
        var many = Count(code);
        if (free.Unless.Count == 0) {
            var always = code.Number(PType.Bool, 1);
            Named(code, always, Whole);
        } else {
            Value? apart = null;
            foreach (var meeting in free.Unless) {
                var (a, b) = (Span(code, meeting.A), Span(code, meeting.B));
                var before = code.New("before", PType.Bool, v => new Compare(v, Cmp.Le, a.End, b.Start));
                var after = code.New("after", PType.Bool, v => new Compare(v, Cmp.Le, b.End, a.Start));
                var one = code.New("apart", PType.Bool, v => new Binary(v, Arith.Or, Mode.Proved, before, after));
                apart = apart is null ? one : code.New("apart", PType.Bool, v => new Binary(v, Arith.And, Mode.Proved, apart, one));
            }
            Named(code, apart!, Whole);
        }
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

        // The addresses from the first byte that a step touches to the end of the last, for steps up or down.
        (Value Start, Value End) Span(Code c, Meeting.Side side) {
            var word = PType.Of(Kind.U64);
            Value By(Arith op, Value a, BigInteger b) => c.New("at", word, v => new Binary(v, op, Mode.Wrap, a, c.Number(word, b & ulong.MaxValue)));
            var start = c.New("start", word, v => new Conversion(v, ConvertOp.Convert, side.Start));
            var last = By(Arith.Mul, By(Arith.Sub, c.New("last", word, v => new Conversion(v, ConvertOp.Convert, many)), 1), side.Step);
            last = c.New("last", word, v => new Binary(v, Arith.Add, Mode.Wrap, start, last));
            return side.Step >= 0 ? (start, By(Arith.Add, last, side.Length)) : (last, By(Arith.Add, start, side.Length));
        }

        // The value of the counter at a step. It wraps only past the last.
        Value Counter(Code c, Value step) {
            var start = steps.Start!;
            var by = start.Type == PType.U32 ? step : c.New("step", start.Type, v => new Conversion(v, start.Type.Width > 32 ? ConvertOp.Convert : ConvertOp.Wrap, step));
            return Constant(start) is { IsZero: true } ? by : c.New("at", start.Type, v => new Binary(v, Arith.Add, Mode.Wrap, start, by));
        }

        // Runs all steps, and returns the values that the loop leaves behind.
        Value[] Whole(Code c) {
            var context = c.New("context", PType.Ptr, v => new Pir.Stack(v, room));
            foreach (var (v, at) in held) c.Add(new Pir.Store(v, context, at));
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
            var left = c.New("left", PType.U32, v => new Pir.Split(v, name, context, many, grain));
            if (free.Leaves) {
                // The step that left runs once more, now for what it leaves behind.
                var leaves = c.New("leaves", PType.Bool, v => new Compare(v, Cmp.Lt, left, many));
                Value[] results = [.. l.Results.Select(r => Fresh("leaving", r.Type))];
                var again = c.Region(Seq<Value>.Empty, c => {
                    var now = Given(c, left);
                    var suffix = $"'{++fresh}";
                    foreach (var i in l.Body.Body.Take(l.Body.Body.Count - 1)) c.Made.Add(Rewrite.Renamed(i, now, suffix));
                    c.Add(new Yield(next.Values.Select(v => now.GetValueOrDefault(v.Name, v)).ToArray()));
                });
                c.Add(new If(results, leaves, again, c.Region(Seq<Value>.Empty, c => {
                    var values = Last(c, l.Inits);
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
            return Last(c, ends);
        }

        // What the steps find in the carried values: what was there before the loop, and a counter that says which step it is.
        Dictionary<string, Value> Given(Code c, Value step) {
            var now = new Dictionary<string, Value>(StringComparer.Ordinal);
            if (l.Index) now[l.Body.Params[0].Name] = step;
            for (var k = 0; k < carries.Length; k++) {
                if (!summed.Contains(k)) now[carries[k].Name] = k == steps.Counter ? Counter(c, step) : l.Inits[k];
            }
            return now;
        }

        // After the last step a counter stands past it.
        Value[] Last(Code c, IEnumerable<Value> ends) => [.. ends.Select((v, k) => k == steps.Counter ? Counter(c, many) : v)];

        // The function that runs the steps of a range.
        Function Ranged() {
            Value context = Fresh("context", PType.Ptr), from = Fresh("from", PType.U32), to = Fresh("to", PType.U32), place = Fresh("place", PType.U32), step = Fresh("step", PType.U32);
            var c = new Code(this, l.Mark);
            foreach (var v in read) {
                if (Maker(v) is Const known) c.Made.Add(known);
            }
            foreach (var (v, at) in held) {
                // What is proved of a value holds here too.
                if (Maker(v) is Prove p) {
                    var loaded = c.New("held", v.Type, w => new Load(w, context, at));
                    c.Add(p with { A = loaded });
                } else {
                    c.Add(new Load(v, context, at));
                }
            }
            var through = new HashSet<Instr>(free.Sums.SelectMany(s => s.Through), ReferenceEqualityComparer.Instance);
            Value left = Fresh("left", PType.U32), found = Fresh("left", PType.U32);
            Value[] given = [.. free.Sums.Select(s => carries[s.Carry])], gathered = [.. given.Select(v => Fresh("part", v.Type))];
            Value[] zeros = [.. free.Sums.Select(s => c.Number(carries[s.Carry].Type, Neutral(carries[s.Carry].Type, s.Op)))];
            var body = c.Region((Value[])[step, .. free.Leaves ? [left] : Array.Empty<Value>(), .. given], c => {
                var now = Given(c, step);
                Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
                foreach (var i in l.Body.Body.Take(l.Body.Body.Count - 1)) Copy(i, c.Made);
                var after = c.New("step", PType.U32, v => new Binary(v, Arith.Add, Mode.Proved, step, c.Number(PType.U32, 1)));
                var goes = c.New("goes", PType.Bool, v => new Compare(v, Cmp.Lt, after, to));
                var values = new List<Value> { after };
                if (free.Leaves) {
                    // The condition fails as well after the last step of a loop that counts by itself: running that step again gives what it left behind, too.
                    var stays = Use(next.While!);
                    values.Add(c.New("left", PType.U32, v => new Pir.Select(v, stays, left, step)));
                    goes = c.New("goes", PType.Bool, v => new Binary(v, Arith.And, Mode.Proved, goes, stays));
                }
                values.AddRange(free.Sums.Select(s => Use(next.Values[s.Carry])));
                c.Add(new Next(values.ToArray(), goes));

                // A part of a sum need not fit, nor lie where the whole was proved to.
                void Copy(Instr i, List<Instr> made) {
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
            c.Add(new Loop((Value[])[Fresh("step", PType.U32), .. free.Leaves ? [found] : Array.Empty<Value>(), .. gathered], false, l.Bound,
                (Value[])[from, .. free.Leaves ? [to] : Array.Empty<Value>(), .. zeros], body, true));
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
    /// Whether no byte of <paramref name="writes"/> can be read once a step of <paramref name="l"/> has left it: they are buffers of this function that no loop around this one keeps, and
    /// with the values that a leaving step gives, no instruction after the loop reads them.
    /// </summary>
    bool Unread(Loop l, Steps steps, IReadOnlyList<Value> writes, List<(Region In, int At)> here) {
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
    bool? GoesOn(Loop l, Steps steps, Value of, BigInteger value) {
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
