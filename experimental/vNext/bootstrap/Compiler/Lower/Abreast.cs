using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Runs 32 steps of a loop over bytes at once, or 16 over <c>u16</c>, 8 over <c>u32</c> or 4 over <c>u64</c>, one in each lane of 32 bytes (<see cref="PType.Full"/>), where <see cref="Apart"/> says that its steps are free of each other.
/// </summary>
/// <remarks>
/// A block of steps needs each load and store to go through memory one number after the other, all of one size, and each value that is stored to be worked out in as many bits. What depends only on the
/// number of the step, such as whether a neighbour lies past the edge, has to be the same for the whole block: the steps where it is not run one by one before and after.
/// What depends on the lane is worked out for both sides and blended. A load that only some lanes make must lie where memory can be read (<see cref="Function.Holds"/>).
/// A store that only some lanes make writes back what stands there in the others. No other core writes there meanwhile: <see cref="Apart"/> counts
/// such a place as written by every step.
/// The interpreter runs the result, so <c>Laws/Passes.cs</c> holds it to the loop itself.
/// </remarks>
public sealed class Abreast {
    /// <summary>More steps than this and the loop is left alone: each condition on the number of a step is worked out at every one.</summary>
    const int Most = 4096;
    /// <summary>What one lane holds for the loop at hand: the kind of all that it loads and stores.</summary>
    Kind each = Kind.U8;
    /// <summary>Bytes of a lane, and lanes of a block.</summary>
    int Size => each.Size;
    int Width => 32 / Size;
    /// <summary>The type of a block's lanes, and the greatest number that one holds: all of its bits.</summary>
    PType Whole => PType.Full(each);
    BigInteger Top => Int.MaxOf(each);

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
        var clean = Values.Run(module, Exits.Run(f), told: true);
        var pass = new Abreast(module, clean);
        var made = pass.Of(clean.Body);
        return pass.turned ? f with { Body = Named(made) } : f;
    }

    /// <summary>The same region with other names for what <see cref="Exits"/> and <see cref="Values"/> named: both run again on this function, and count from the start again.</summary>
    static Region Named(Region r) {
        static Value Other(Value v) => v with { Name = v.Name.Replace("~", "~b", StringComparison.Ordinal) };
        return new(r.Params.Select(Other).ToArray(), r.Body.Select(i => Rewrite.Map(i, Other, Other, Named)).ToArray());
    }

    /// <summary>What one lane holds for all that the loads and stores among <paramref name="all"/> move, or null if they differ or no lane does.</summary>
    static Kind? Each(IEnumerable<Instr> all) => all.Select(i => i switch { Load x => x.Result.Type, Pir.Store x => x.Stored.Type, _ => null }).OfType<PType>()
        .Select(t => t.IsVector ? Kind.Ptr : t.Kind == Kind.Bool ? Kind.U8 : t.Kind).Distinct().ToList() is [Kind.U8 or Kind.U16 or Kind.U32 or Kind.U64] and var only ? only[0] : null;

    /// <summary>Whether <paramref name="l"/> could be turned once the functions that it calls stand in it: it has a known count, stores numbers of one size if any, and has no loop inside.</summary>
    public static bool May(Loop l) => l is { Index: true, Results.Count: 0, Bound: <= Most } && Rewrite.All(l.Body).ToList() is var all && !all.Exists(i => i is Loop)
        && (all.OfType<Pir.Store>().Any() ? Each(all.OfType<Pir.Store>()) : Kind.U8) is { } each && l.Bound >= 32 / each.Size;

    /// <summary>Whether <paramref name="l"/> is an innermost loop that may have enough steps, reads and writes numbers of one size, and leaves something.</summary>
    static bool Fits(Loop l) => Rewrite.All(l.Body).ToList() is var all && Each(all) is { } each && (l.Bound == 0 || l.Bound >= 32 / each.Size) && (l.Results.Count > 0 || all.Exists(i => i is Pir.Store))
        && all.TrueForAll(i => i is Load or Pir.Store or If or Yield or Next || Values.IsExpression(i));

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
        each = Each(Rewrite.All(l.Body))!.Value;
        if (Apart.Of(module, function, l) is not Apart.Free free || free.Unless.Any(m => m.A.Step != Size || m.B.Step != Size)) return null;
        var steps = new Steps(module, function, l, false, new(StringComparer.Ordinal));
        try {
            // A count that is not followed is no reason to go on to the bound.
            return steps.Last() is not { } last || !free.Leaves && last.Counting.Count == 0 && Last(l).While is { } w && steps.Maker(w) is not Const ? null : l.Index && l.Results.Count == 0 && last.Others.Count == 0 && !free.Leaves ? Known(l, steps, free, (int)Math.Min(last.Plus + 1, Most + 1)) : Asked(l, steps, free, last);
        } catch (Unfit) {
            return null;
        }
    }

    /// <summary>A loop of <paramref name="turns"/> steps.</summary>
    List<Instr>? Known(Loop l, Steps steps, Apart.Free free, int turns) {
        if (turns < Width || turns > Most) return null;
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
            new Block(this, steps, l, Constant(from, made), along, from, to) { Made = made }.Run(free, []);
        } else {
            var (index, next) = (Named("block", PType.U32), Named("block", PType.U32));
            var body = new List<Instr>();
            new Block(this, steps, l, index, along, from, to) { Made = body, Ahead = made }.Run(free, []);
            body.Add(new Binary(next, Arith.Add, Mode.Proved, index, Constant(Width, body)));
            body.Add(new Next(new[] { next }, null));
            var start = Constant(from, made);
            made.Add(new Loop(new[] { Named("block", PType.U32) }, false, blocks, new[] { start }, new Region(new[] { index }, body.ToArray())) { Mark = l.Mark });
        }
        if (rest > 0 && Again(l, steps)) {
            new Block(this, steps, l, Constant(to - Width, made), along, from, to) { Made = made }.Run(free, []);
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
    /// A loop that carries something, or whose steps are counted only when it runs. Before it, one question: are there enough steps for a block, and are the views apart? If
    /// so the blocks run, and then a last block that ends with the loop. Where a step reads what the loop writes, or a sum counts each step, that would do steps twice, and
    /// the loop itself goes on where the blocks end. It also does the step that leaves, and the last one, where what it hands on belongs to one step alone.
    /// </summary>
    List<Instr> Asked(Loop l, Steps steps, Apart.Free free, Steps.Final last) {
        var alone = free.Leaves || l.Results.Count > free.Counts.Count + free.Sums.Count;
        if (free.Leaves && free.Sums.Count > 0) throw new Unfit();
        var again = !alone && free.Sums.All(s => s.Op != Arith.Add) && Again(l, steps);
        var most = l.Bound == 0 ? uint.MaxValue : Math.Min(l.Bound, uint.MaxValue);
        if (l.Index && (l.Bound == 0 || l.Body.Params[0].Type != PType.U32)) throw new Unfit();
        // The steps that a block needs behind its first one.
        var after = Width - 1 + (alone ? 1 : 0);
        if (most <= after || last.Low < -(BigInteger.One << 32) || last.High >= BigInteger.One << 64) throw new Unfit();
        var bound = (int)Math.Min(most, int.MaxValue);
        Block In(Value index, List<Instr> into, List<Instr>? ahead = null) => new(this, steps, l, index, [], 0, bound) { Leaves = free.Leaves, Counting = last.Counting, Made = into, Ahead = ahead };

        if (last.Others.Count == 0) {
            if (last.Plus < after || last.Plus >= most) throw new Unfit();
            var (made, turns) = (new List<Instr>(), last.Plus + 1);
            if (free.Unless.Count == 0) return Fixed(made);
            var ask = new List<Instr>();
            var apart = AllApart(free, Number(last.Plus, ask), ask);
            var results = l.Results.Select(r => Named("end", r.Type)).ToArray();
            var lanes = Fixed([], results);
            lanes.Add(new Yield(results));
            var whole = l with { Results = l.Results.Select(r => Named("end", r.Type)).ToArray() };
            ask.Add(new If(l.Results, apart, Plain(lanes), Plain([whole, new Yield(whole.Results)])) { Mark = l.Mark, Answers = Answers.Mostly });
            return ask;

            List<Instr> Fixed(List<Instr> into, IReadOnlyList<Value>? results = null) {
                results ??= l.Results;
                var count = Constant((int)last.Plus, into);
                var (done, sums, found) = Blocks(count, into);
                if (free.Leaves) {
                    into.AddRange(From(l, Found(done, found!, into), Begun(Found(done, found!, into), []), results, Width));
                    return into;
                }
                var blocks = (turns - (alone ? 1 : 0)) / Width;
                var rest = turns - blocks * Width;
                if (rest > 0 && !again) {
                    var start = Constant((int)(blocks * Width), into);
                    into.AddRange(From(l, start, Begun(start, sums), results, rest));
                    return into;
                }
                if (rest > 0) sums = In(Of(Arith.Sub, count, Constant(Width - 1, into), into), into).Run(free, sums);
                foreach (var (result, value) in results.Zip(Begun(Constant((int)turns, into), sums, into))) {
                    into.Add(result.Type == PType.Ptr ? new Offset(result, value, 0) : new Binary(result, Arith.Or, Mode.Proved, value, value));
                }
                return into;

                Value[] Begun(Value at, Value[] sums, List<Instr>? to = null) => After(l, free, at, sums, to ?? into);
            }
        }

        // No more steps than this are left for the loop itself, unless views that overlap leave it all of them, or its bound stops it before the count does.
        var few = free.Unless.Count == 0 && l.Ends ? Width : most;
        // For estimates alone: whether the blocks run, from the mean count of steps where that is measured.
        double? often = l.Usual is { } mean ? mean > after ? 1 : 0 : null;
        List<Instr> all = [], laned = [];
        // The number of the last step. A loop that ends after its first step gives a number that no question below lets through.
        var final = Sum(null, last.Others, last.Plus, all);
        var many = Of(Arith.Sub, final, Number(after, all), all);
        var go = Truth(v => new Compare(v, Cmp.Lt, many, Number(most - after, all)), all);
        if (free.Unless.Count > 0) {
            var ask = new List<Instr>();
            ask.Add(new Yield(new[] { AllApart(free, final, ask) }));
            var no = Constant(false, out var never);
            var both = Named("apart", PType.Bool);
            all.Add(new If(new[] { both }, go, Plain(ask), Plain([never, new Yield(new[] { no })])) { Mark = l.Mark, Holds = often });
            go = both;
        }
        var number = Named("last", PType.U32);
        laned.Add(new Conversion(number, ConvertOp.Wrap, final));
        var (past, gathered, leave) = Blocks(number, laned);

        if (again) {
            var left = Truth(v => new Compare(v, Cmp.Le, past, number), laned);
            var tail = new List<Instr>();
            tail.Add(new Yield(In(Of(Arith.Sub, number, Constant(Width - 1, tail), tail), tail).Run(free, gathered)));
            var more = gathered.Select(g => Named("lanes", g.Type)).ToArray();
            laned.Add(new If(more, left, Plain(tail), more.Length == 0 ? null : Plain([new Yield(gathered)])) { Mark = l.Mark, Holds = often });
            laned.Add(new Yield(After(l, free, Of(Arith.Add, number, Constant(1, laned), laned), more, laned)));
            var whole = l with { Results = l.Results.Select(r => Named("end", r.Type)).ToArray(), Bound = few == most ? l.Bound : few };
            all.Add(new If(l.Results, go, Plain(laned), Plain([whole, new Yield(whole.Results)])) { Mark = l.Mark, Holds = often });
            return all;
        }
        // Where the loop itself goes on: at which step, with what, and whether any step is left.
        var first = free.Leaves ? Found(past, leave!, laned) : past;
        List<Value> handed = [.. After(l, free, first, gathered, laned)], outset = [.. l.Inits], begun = [.. l.Inits.Select(v => Named("begun", v.Type))];
        List<Instr> plain = [];
        if (l.Index) {
            handed.Add(first);
            outset.Add(Constant(0, plain));
            begun.Add(Named("begun", PType.U32));
        }
        if (!alone) {
            handed.Add(Truth(v => new Compare(v, Cmp.Le, past, number), laned));
            outset.Add(Constant(true, out var always));
            plain.Add(always);
            begun.Add(Named("left", PType.Bool));
        }
        laned.Add(new Yield(handed.ToArray()));
        plain.Add(new Yield(outset.ToArray()));
        all.Add(new If(begun.ToArray(), go, Plain(laned), Plain(plain)) { Mark = l.Mark, Holds = often });
        var inits = begun.Take(l.Inits.Count).ToArray();
        var going = l with { Usual = l.Usual is { } usual ? usual <= after ? usual : free.Leaves ? 1 : Math.Max(1, usual % Width) : null };
        if (alone) {
            all.AddRange(From(going, l.Index ? begun[l.Inits.Count] : null, inits, l.Results, few));
            return all;
        }
        var ends = l.Results.Select(r => Named("end", r.Type)).ToArray();
        var remaining = From(going, l.Index ? begun[l.Inits.Count] : null, inits, ends, few);
        remaining.Add(new Yield(ends));
        all.Add(new If(l.Results, begun[^1], Plain(remaining), Plain([new Yield(inits)])) { Mark = l.Mark, Holds = often is null ? null : 1 });
        return all;

        // The blocks from step 0 on: the step behind the last one, what the lanes gathered, and the lanes that leave the loop in the last block.
        (Value Past, Value[] Gathered, Value? Leave) Blocks(Value count, List<Instr> into) {
            var end = Of(Arith.Sub, count, Constant(after, into), into);
            var body = new List<Instr>();
            Value[] starts = [Constant(0, into), .. free.Sums.Select(s => s.Op == Arith.Add ? Lanes(PType.Vec(Kind.U64, 4), 0, into) : Lanes(Whole, s.Op == Arith.Min ? Top : 0, into)), .. free.Leaves ? new[] { Constant(0, into) } : []];
            var known = last.Others.Count == 0 && !free.Leaves;
            var times = known ? (last.Plus + 1 - (alone ? 1 : 0)) / Width : most / Width;
            // One block is no loop.
            if (known && times == 1) return (Constant(Width, into), In(starts[0], into).Run(free, starts[1..]), null);
            Value[] given = [.. starts.Select(s => Named("block", s.Type))];
            var block = In(given[0], body, into);
            var sums = block.Run(free, given[1..(1 + free.Sums.Count)]);
            var next = Of(Arith.Add, given[0], Constant(Width, body), body);
            var more = Truth(v => new Compare(v, Cmp.Le, next, end), body);
            Value? leave = null;
            if (free.Leaves) {
                leave = Named("leave", PType.U32);
                body.Add(new GatherLanes(leave, Gather.Bits, block.Leaving(Last(l).While!)));
                var none = Truth(v => new Compare(v, Cmp.Eq, leave, Constant(0, body)), body);
                more = Of(Arith.And, more, none, body);
            }
            Value[] nexts = [next, .. sums, .. leave is null ? Array.Empty<Value>() : [leave]];
            Value[] ends = [.. starts.Select(s => Named("block", s.Type))];
            body.Add(new Next(nexts, known ? null : more));
            into.Add(new Loop(ends, false, times, starts, new Region(given, body.ToArray()), !known) { Mark = l.Mark, Usual = l.Usual is { } steady && !known ? Math.Max(1, Math.Floor(steady / Width)) : null });
            return (ends[0], ends[1..(1 + free.Sums.Count)], free.Leaves ? ends[^1] : null);
        }

        // The first step of the last block that leaves the loop, or the step behind it if none does: without a set bit `tzcnt` is 32.
        Value Found(Value past, Value leave, List<Instr> into) {
            var lane = Named("lane", PType.U32);
            into.Add(new Unary(lane, UnaryOp.Tzcnt, leave));
            // `leave` has a bit for each byte.
            if (Size > 1) lane = Of(Arith.Shr, lane, Constant(BitOperations.Log2((uint)Size), into), into);
            return Of(Arith.Add, Of(Arith.Sub, past, Constant(Width, into), into), lane, into);
        }
    }

    static Next Last(Loop l) => (Next)l.Body.Body[^1];

    /// <summary>The loop <paramref name="l"/> from the step <paramref name="start"/> on, at most <paramref name="most"/> steps. One that hands its steps their number counts it itself then.</summary>
    List<Instr> From(Loop l, Value? start, IReadOnlyList<Value> inits, IReadOnlyList<Value> results, long most) {
        if (!l.Index) return [l with { Inits = inits.ToArray(), Results = results.ToArray(), Bound = most == uint.MaxValue ? l.Bound : most }];
        var (index, last) = (l.Body.Params[0], Last(l));
        var body = l.Body.Body.Take(l.Body.Body.Count - 1).ToList();
        var step = last.While is null ? body : [];
        var next = Of(Arith.Add, index, Constant(1, step), step);
        var more = Truth(v => new Compare(v, Cmp.Lt, next, Constant((int)l.Bound, step)), step);
        if (last.While is { } stays) {
            // As the front end writes a loop that a step may leave, so that `Exits` sees where it goes then.
            var (goes, at, no) = (Named("is", PType.Bool), Named("n", PType.U32), Constant(false, out var never));
            step.Add(new Yield(new[] { more, next }));
            body.Add(new If(new[] { goes, at }, stays, Plain(step), Plain([never, new Yield(new[] { no, index })])) { Mark = l.Mark });
            (more, next) = (goes, at);
        }
        body.Add(new Next(last.Values.Prepend(next).ToArray(), more));
        return [new Loop(results.Prepend(Named("end", PType.U32)).ToArray(), false, most, inits.Prepend(start!).ToArray(), l.Body with { Body = body.ToArray() }, true) { Mark = l.Mark, Usual = l.Usual }];
    }

    /// <summary>Whether a last block may do some steps twice: no step reads a buffer that the loop writes.</summary>
    static bool Again(Loop l, Steps steps) {
        var written = Rewrite.All(l.Body).OfType<Pir.Store>().Select(s => steps.Buffer(s.Address)?.Name).ToHashSet();
        return !written.Contains(null) && Rewrite.All(l.Body).OfType<Load>().All(x => written.Count == 0 || steps.Buffer(x.Address) is { } b && !written.Contains(b.Name));
    }

    /// <summary>What the loop carries after <paramref name="count"/> steps: counts, sums from what the lanes <paramref name="gathered"/>, and as it began what no step reads.</summary>
    Value[] After(Loop l, Apart.Free free, Value count, IReadOnlyList<Value> gathered, List<Instr> into) => [.. l.Inits.Select((from, k) => {
        if (free.Sums.ToList().FindIndex(s => s.Carry == k) is >= 0 and var at) return Settled(free.Sums[at], from, gathered[at], into);
        if (free.Counts.FirstOrDefault(c => c.Carry == k) is not { Step: not 0 and var by }) return from;
        var wide = Named("count", PType.Of(Kind.U64));
        into.Add(new Conversion(wide, ConvertOp.Convert, count));
        var way = Of(Arith.Mul, wide, Number(by, into), into);
        if (from.Type == PType.Ptr) {
            if (by < 0) throw new Unfit();
            var there = Named("at", PType.Ptr);
            into.Add(new Indexed(there, from, way, 1));
            return there;
        }
        return Of(Arith.Add, from, Narrow(way, from.Type, into), into);
    })];

    /// <summary>A number of 64 bits as one of <paramref name="type"/>, whose lower bits it has.</summary>
    Value Narrow(Value v, PType type, List<Instr> into) {
        if (!type.IsInt || type.IsVector || type.Width > 64) throw new Unfit();
        if (type.Kind == Kind.U64) return v;
        var narrow = Named("count", type);
        into.Add(new Conversion(narrow, ConvertOp.Wrap, v));
        return narrow;
    }

    /// <summary>A sum that began at <paramref name="from"/>, with what the lanes gathered.</summary>
    Value Settled(Apart.Gathered sum, Value from, Value lanes, List<Instr> into) {
        if (sum.Op == Arith.Add) {
            var parts = Enumerable.Range(0, 4).Select(k => {
                var part = Named("part", PType.Of(Kind.U64));
                into.Add(new Extract(part, lanes, k));
                return part;
            }).ToList();
            return Of(Arith.Add, from, Narrow(Of(Arith.Add, Of(Arith.Add, parts[0], parts[1], into), Of(Arith.Add, parts[2], parts[3], into), into), from.Type, into), into);
        }
        // The greatest lane is the least of the complements.
        var (ones, greatest) = (sum.Op == Arith.Max ? Lanes(Whole, Top, into) : null, sum.Op == Arith.Max);
        var least = Named("least", PType.Of(each));
        into.Add(new GatherLanes(least, Gather.Least, greatest ? Of(Arith.Xor, lanes, ones!, into) : lanes));
        if (greatest) {
            var all = Named("c", least.Type);
            into.Add(new Const(all, new[] { (UInt128)Top }));
            least = Of(Arith.Xor, least, all, into);
        }
        if (from.Type != least.Type) {
            var wide = Named("wide", from.Type);
            into.Add(new Conversion(wide, ConvertOp.Convert, least));
            least = wide;
        }
        return Of(sum.Op, from, least, into);
    }

    Value Lanes(PType type, BigInteger all, List<Instr> into) {
        var c = Named("lanes", type);
        into.Add(new Const(c, Enumerable.Repeat((UInt128)all, type.Lanes).ToArray()));
        return c;
    }

    /// <summary>Whether no two views of <paramref name="free"/> that may overlap do, in the steps from 0 to <paramref name="last"/>.</summary>
    Value AllApart(Apart.Free free, Value last, List<Instr> into) {
        (Value At, Value Size) Stretch(Apart.Span s) {
            var at = s.Base;
            if (s.From != 0) into.Add(new Offset(at = Named("at", PType.Ptr), s.Base, checked((int)s.From)));
            var far = Size == 1 ? last : Of(Arith.Mul, last, Number(Size, into), into);
            return (at, Of(Arith.Add, far, Number(s.Past - s.From, into), into));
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
    Value Constant(bool v, out Const made) {
        made = new(Named("c", PType.Bool), new[] { v ? UInt128.One : 0 });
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
        Kind Each => pass.each;
        /// <summary>Bits of a lane, and all of them set.</summary>
        int Bits => 8 * pass.Size;
        BigInteger Top => pass.Top;
        List<Instr> made = [];
        public required List<Instr> Made { init => made = value; }
        /// <summary>Where a value from before the loop goes into lanes, if the block stands in a loop.</summary>
        public List<Instr>? Ahead { get; init; }
        /// <summary>Whether a step may leave the loop. Then the steps behind it do not happen, and no step reaches a place for certain.</summary>
        public bool Leaves { get; init; }
        /// <summary>Conditions that hold for as long as steps are left. They hold at each step of a block, which ends before the last step.</summary>
        public IReadOnlySet<string> Counting { get; init; } = new HashSet<string>();
        /// <summary>Values worked out so far, by name: lanes that hold the value itself, lanes that hold as many of its low bits as fit, masks, and scalars that every step shares.</summary>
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
        /// <summary>What was loaded since the last store, by place.</summary>
        Dictionary<Steps.Start, Value> loaded = [];
        /// <summary>What stands at a place just before a store there.</summary>
        readonly Dictionary<Steps.Start, Value> there = [];

        /// <summary>Does the steps. Takes what the lanes gathered before for each sum, and gives it back with what these steps add.</summary>
        public Value[] Run(Apart.Free free, IReadOnlyList<Value> gathered) {
            Value Carried(Apart.Gathered s) => loop.Body.Params[s.Carry + (loop.Index ? 1 : 0)];
            foreach (var (s, lanes) in free.Sums.Zip(gathered)) {
                if (s.Op == Arith.Add) continue;
                // The lanes begin at what changes nothing, all bits or none. That is also what they hand on where no step takes part, and it has to change nothing there either.
                var type = Carried(s).Type;
                if (s.Op is not (Arith.Min or Arith.Max) || !type.IsInt || type.Kind != Each && (type.Width <= Bits || (s.Op == Arith.Min || type.IsSigned) && s.Through.Any(i => i is If or Select))) throw new Unfit();
                exact[Carried(s).Name] = lanes;
            }
            Walk(loop.Body);
            return [.. free.Sums.Zip(gathered, (s, lanes) => {
                var next = Last(loop).Values[s.Carry];
                return s.Op != Arith.Add ? Exact(next) : Gains(next, Carried(s)).Aggregate(lanes, (sum, gain) => {
                    var part = Add(v => new GatherLanes(v, Gather.Sum, gain.Lanes), PType.Vec(Kind.U64, 4));
                    return Add(v => new Binary(v, gain.Less ? Arith.Sub : Arith.Add, Mode.Wrap, sum, part), part.Type);
                });
            })];
        }

        /// <summary>The lanes whose step leaves the loop, where <paramref name="stays"/> is what it goes on by.</summary>
        public Value Leaving(Value stays) => Not(Mask(stays));

        /// <summary>What each lane adds to the sum that a step finds in <paramref name="p"/>, or takes from it, on the way to <paramref name="v"/>.</summary>
        List<(bool Less, Value Lanes)> Gains(Value v, Value p) {
            if (v.Name == p.Name) return [];
            if (same.TryGetValue(v.Name, out var other)) return Gains(other, p);
            if (mixed.TryGetValue(v.Name, out var m)) return Either(m.Mask, m.Then, m.Else);
            switch (steps.Maker(v)) {
                case Prove x: return Gains(x.A, p);
                case Select x: return Either(Mask(x.Cond), x.A, x.B);
                case Binary { Op: Arith.Add or Arith.Sub } x: {
                    var (sum, gain) = Holds(x.A) ? (x.A, x.B) : x.Op == Arith.Add && Holds(x.B) ? (x.B, x.A) : throw new Unfit();
                    return [.. Gains(sum, p), (x.Op == Arith.Sub, Exact(gain))];
                }
                default: throw new Unfit();
            }
            List<(bool, Value)> Either(Value mask, Value a, Value b) {
                var (then, otherwise) = (Gains(a, p), Gains(b, p));
                return [.. then.Select(g => (g.Less, Two(Arith.And, Mode.Proved, mask, g.Lanes))), .. otherwise.Select(g => (g.Less, Two(Arith.And, Mode.Proved, Not(mask), g.Lanes)))];
            }
            bool Holds(Value x) => x.Name == p.Name || (same.TryGetValue(x.Name, out var o) ? Holds(o) : mixed.TryGetValue(x.Name, out var m) ? Holds(m.Then) && Holds(m.Else)
                : steps.Maker(x) switch { Prove y => Holds(y.A), Select y => Holds(y.A) && Holds(y.B), Binary { Op: Arith.Add } y => Holds(y.A) || Holds(y.B), Binary { Op: Arith.Sub } y => Holds(y.A), _ => false });
        }

        Value Add(Func<Value, Instr> make, PType? type = null) {
            var v = pass.Named("lanes", type ?? pass.Whole);
            made.Add(make(v));
            return v;
        }
        /// <summary>Constants that are the same in each lane.</summary>
        readonly Dictionary<string, BigInteger> fills = new(StringComparer.Ordinal);
        Value Whole(BigInteger v) {
            var c = Add(r => new Const(r, Enumerable.Repeat((UInt128)v, pass.Width).ToArray()));
            fills[c.Name] = v;
            return c;
        }
        Value One(BigInteger v) => Add(r => new Const(r, new[] { (UInt128)v }), PType.Of(Each));
        /// <summary>What <paramref name="one"/> makes of <paramref name="v"/>, which every step finds, in each lane. It is worked out once, before the blocks.</summary>
        Value Spread(Value v, Func<Value, Value> one) {
            if (Ahead is null) return Filled(one(Scalar(v)));
            var here = made;
            made = Ahead;
            var lanes = Filled(one(Scalar(v)));
            made = here;
            return lanes;
        }
        Value Filled(Value one) => Two(Arith.Or, Mode.Proved, Whole(0), one);
        Value Two(Arith op, Mode mode, Value a, Value b) => Add(r => new Binary(r, op, mode, a, b));
        BigInteger? Known(Value v) => steps.Maker(v) is Const { Result.Type.Lanes: 1 } c ? Literals.Value(c.Result.Type, c.Lanes[0]) : null;

        // ---- in order

        void Walk(Region r) {
            foreach (var i in r.Body) {
                switch (i) {
                    case Yield or Next: break;
                    case Load x: {
                        if (steps.Row(x) is not { } row || row.Step != pass.Size || !unseen.TrueForAll(s => Elsewhere(s, (row, x))) || (deep > 0 || Leaves) && !Reaches(row, x)) throw new Unfit();
                        if (deep == 0 && !Leaves) sure.Add(row);
                        if (!loaded.TryGetValue(row, out var lanes)) loaded[row] = lanes = Add(v => new Load(v, At(row), 0) { Mark = x.Mark });
                        exact[x.Result.Name] = lanes;
                        break;
                    }
                    case Pir.Store x: {
                        // The steps behind one that leaves do not store, and the lanes would.
                        if (Leaves || steps.Row(x) is not { } row || row.Step != pass.Size) throw new Unfit();
                        if (deep > 0) {
                            waiting.Add((row, x.Stored, x));
                            unseen.Add((row, x));
                            break;
                        }
                        sure.Add(row);
                        made.Add(new Pir.Store(Low(x.Stored), At(row), 0) { Mark = x.Mark });
                        loaded.Clear();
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
        bool Elsewhere((Steps.Start At, Pir.Store By) a, (Steps.Start At, Load By) b) => a.At.Base == b.At.Base && a.At.Others == b.At.Others ? Math.Abs(a.At.From - b.At.From) >= pass.Size
            : steps.Buffer(a.By.Address) is { } x && steps.Buffer(b.By.Address) is { } y && x.Name != y.Name;

        /// <summary>Works out both sides of a condition that differs from lane to lane. Where only one side stores, the lanes of the other write back what stands there.</summary>
        void Both(If x) {
            var mask = Mask(x.Cond);
            var outer = waiting;
            var before = unseen;
            deep++;
            (waiting, unseen) = ([], [.. before]);
            if (!Gone(x.Then)) Walk(x.Then);
            var then = waiting;
            var after = unseen;
            (waiting, unseen) = ([], [.. before]);
            if (x.Else is { } other && !Gone(other)) Walk(other);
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
                loaded.Clear();
            }
            if (x.Results.Count == 0) return;
            foreach (var (result, a, b) in x.Results.Zip(((Yield)x.Then.Body[^1]).Values, ((Yield)x.Else!.Body[^1]).Values)) mixed[result.Name] = (mask, a, b);

            // An arm that ends the loop is no block's: the loop itself does the step that leaves.
            bool Gone(Region arm) => Leaves && x.Results.ToList().IndexOf(Last(loop).While!) is >= 0 and var k && steps.Maker(((Yield)arm.Body[^1]).Values[k]) is Const c && c.Lanes[0] == 0;
        }

        /// <summary>An <c>if</c> whose condition is the same for the whole block stays one. What it hands out in lanes is worked out in its arms.</summary>
        void Shared(If x) {
            if (Rewrite.All(x.Then).Concat(x.Else is null ? [] : Rewrite.All(x.Else)).Any(i => i is Pir.Store) && deep > 0) throw new Unfit();
            var condition = Scalar(x.Cond);
            var (outside, reached, saved) = (made, sure, (exact, low, masks, shared, loaded));
            Region Arm(Region r, bool holds) {
                (made, sure) = ([], [.. reached]);
                (exact, low, masks, shared) = (new(saved.exact, StringComparer.Ordinal), new(saved.low, StringComparer.Ordinal), new(saved.masks, StringComparer.Ordinal), new(saved.shared, StringComparer.Ordinal));
                loaded = new(saved.loaded);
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
            (exact, low, masks, shared, loaded) = saved;
            // An arm may have stored.
            loaded.Clear();
            var results = x.Results.Select(_ => pass.Named("lanes", pass.Whole)).ToArray();
            made.Add(x with { Cond = condition, Then = then, Else = other, Results = results });
            foreach (var (result, lanes) in x.Results.Zip(results)) exact[result.Name] = lanes;
        }

        // ---- on demand

        /// <summary>The address of the block's first lane.</summary>
        Value At(Steps.Start row) {
            var first = Add(v => new Conversion(v, ConvertOp.Convert, index), PType.Of(Kind.U64));
            var at = Add(v => new Indexed(v, row.Base, first, pass.Size), PType.Ptr);
            if (row.Others.Count > 0) return Add(v => new Indexed(v, at, pass.Sum(null, row.Others, row.From, made), 1), PType.Ptr);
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
            (Ahead ?? made).Add(Rewrite.Map(i is Binary { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub or Arith.Mul, Result.Type.IsInt: true } b ? b with { Mode = Mode.Wrap } : i, u => uses[u.Name], _ => name, r => r));
            return shared[v.Name] = name;
        }

        /// <summary>Whether <paramref name="t"/> is a whole number without a sign that has fewer bits than a lane.</summary>
        bool Narrower(PType t) => t is { IsInt: true, IsSigned: false } && t.Width < Bits;

        /// <summary>Lanes that hold <paramref name="v"/> itself, a number that fits in a lane or a <c>bool</c> as 0 or 1.</summary>
        Value Exact(Value v) {
            if (same.TryGetValue(v.Name, out var other)) return Exact(other);
            if (exact.TryGetValue(v.Name, out var known)) return known;
            return exact[v.Name] = Made();

            Value Made() {
                if (Known(v) is { } c) return c >= 0 && c <= Top ? Whole(c) : throw new Unfit();
                if (mixed.TryGetValue(v.Name, out var m)) return Blended(m.Mask, Exact(m.Then), Exact(m.Else));
                var whole = v.Type.Kind == Each;
                if (Fixed(v) && v.Type.Kind != Kind.Bool) {
                    return whole ? Spread(v, one => one) : Narrower(v.Type) ? Spread(v, one => Add(x => new Conversion(x, ConvertOp.Convert, one), PType.Of(Each))) : throw new Unfit();
                }
                if (v.Type.Kind == Kind.Bool) return Two(Arith.And, Mode.Proved, Mask(v), Whole(1));
                switch (steps.Maker(v)) {
                    // max(a - b, 0), which is worked out in a wider type because the difference may lie below zero.
                    case Binary { Op: Arith.Max } x when Known(x.B) == 0 && Difference(x.A) is var (a, b): return Less(Exact(a), Exact(b));
                    case Binary { Op: Arith.Max } x when Known(x.A) == 0 && Difference(x.B) is var (a, b): return Less(Exact(a), Exact(b));
                    // min(a + b, c), where a lane holds c but not every sum.
                    case Binary { Op: Arith.Min } x when v.Type.Width > Bits && Known(x.B) is { Sign: >= 0 } most && most <= Top && Sum(x.A) is var (a, b): return Two(Arith.Min, Mode.Proved, More(Exact(a), Exact(b)), Whole(most));
                    case Binary { Op: Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor } x: return Two(x.Op, Mode.Proved, Exact(x.A), Exact(x.B));
                    case Binary { Op: Arith.Add or Arith.Sub, Mode: Mode.Sat } x when whole: return x.Op == Arith.Add ? More(Exact(x.A), Exact(x.B)) : Less(Exact(x.A), Exact(x.B));
                    case Binary { Op: Arith.Add or Arith.Sub or Arith.Mul or Arith.Shl, Mode: not Mode.Sat } when whole: return Low(v);
                    case Binary { Op: Arith.Shr } x when Each != Kind.U8 && Known(x.B) is { } by && by < Bits && !v.Type.IsSigned: return Shifted(x.Op, Exact(x.A), by);
                    case Conversion { Op: ConvertOp.Convert } x when !Holds(v.Type, x.A.Type): return Exact(x.A);
                    case Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type: { IsInt: true } or { Kind: Kind.Bool } } x when Holds(v.Type, x.A.Type): return Exact(x.A);
                    case Conversion { Op: ConvertOp.Wrap, A.Type.IsInt: true } x when whole: return Low(x.A);
                    case Conversion { Op: ConvertOp.Wrap, A.Type.IsInt: true } x when Narrower(v.Type): return Two(Arith.And, Mode.Proved, Low(x.A), Whole((BigInteger.One << v.Type.Width) - 1));
                    case Select x when along.TryGetValue(x.Cond.Name, out var holds): return Exact(holds[from] ? x.A : x.B);
                    case Select x: return Blended(Mask(x.Cond), Exact(x.A), Exact(x.B));
                    case Prove { Low.Sign: >= 0 } x when x.High <= Top: return Low(x.A);
                    default: throw new Unfit();
                }
            }
            // Whether every number of `of`, which has no sign, is one of `t`.
            static bool Holds(PType t, PType of) => t.IsInt && (of.Kind == Kind.Bool || !of.IsSigned && Int.MaxOf(t.Kind) >= Int.MaxOf(of.Kind));
        }

        /// <summary>A sum held to what a lane holds, and a difference held to zero. Lanes of 32 and 64 bits have no instruction for either.</summary>
        Value More(Value a, Value b) => Each is Kind.U8 or Kind.U16 ? Two(Arith.Add, Mode.Sat, a, b) : Two(Arith.Add, Mode.Wrap, a, Two(Arith.Min, Mode.Proved, b, Two(Arith.Xor, Mode.Proved, a, Whole(Top))));
        Value Less(Value a, Value b) => Each is Kind.U8 or Kind.U16 ? Two(Arith.Sub, Mode.Sat, a, b) : Two(Arith.Sub, Mode.Wrap, Two(Arith.Max, Mode.Proved, a, b), b);
        Value Shifted(Arith op, Value a, BigInteger by) => Two(op, op == Arith.Shl ? Mode.Wrap : Mode.Proved, a, One(by));

        /// <summary>Lanes that hold the low bits of <paramref name="v"/>, as many as a lane has.</summary>
        Value Low(Value v) {
            if (same.TryGetValue(v.Name, out var other)) return Low(other);
            if (exact.TryGetValue(v.Name, out var known) || low.TryGetValue(v.Name, out known)) return known;
            if (mixed.TryGetValue(v.Name, out var m)) return low[v.Name] = Blended(m.Mask, Low(m.Then), Low(m.Else));
            return low[v.Name] = steps.Maker(v) switch {
                Const { Result.Type: { Lanes: 1, IsFloat: false } } => Whole(Known(v)!.Value & Top),
                _ when !v.Type.IsInt || v.Type.Width < Bits => Exact(v),
                _ when Fixed(v) && v.Type.Kind != Each => Spread(v, one => Add(x => new Conversion(x, ConvertOp.Wrap, one), PType.Of(Each))),
                Binary { Op: Arith.Add or Arith.Sub or Arith.And or Arith.Or or Arith.Xor, Mode: not Mode.Sat } x => Two(x.Op, x.Op is Arith.Add or Arith.Sub ? Mode.Wrap : Mode.Proved, Low(x.A), Low(x.B)),
                // Lanes of 64 bits have no product below AVX-512.
                Binary { Op: Arith.Mul, Mode: not Mode.Sat } x when Each is Kind.U16 or Kind.U32 => Two(x.Op, Mode.Wrap, Low(x.A), Low(x.B)),
                Binary { Op: Arith.Shl } x when Each != Kind.U8 && Known(x.B) is { } by && by < Bits => Shifted(x.Op, Low(x.A), by),
                Binary { Op: Arith.Mul or Arith.Shl } => throw new Unfit(),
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
            Value All(bool holds) => Whole(holds ? Top : 0);
            return masks[v.Name] = steps.Maker(v) switch {
                _ when Counting.Contains(v.Name) => All(true),
                _ when mixed.TryGetValue(v.Name, out var m) => Both(m.Mask, Mask(m.Then), Mask(m.Else)),
                Const c => All(c.Lanes[0] != 0),
                _ when Fixed(v) => Spread(v, one => Add(x => new Select(x, one, One(Top), One(0)), PType.Of(Each))),
                // One of some constants held against another: the masks alone say it.
                Compare c when Known(c.B) is { } than && Chosen(c.A, c.Op, than) is { } held => held,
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

            bool Holds(Cmp op, BigInteger a, BigInteger b) => op switch { Cmp.Eq => a == b, Cmp.Ne => a != b, Cmp.Lt => a < b, Cmp.Le => a <= b, Cmp.Gt => a > b, _ => a >= b };
            Value? Chosen(Value x, Cmp op, BigInteger than) => same.TryGetValue(x.Name, out var o) ? Chosen(o, op, than) : mixed.TryGetValue(x.Name, out var m)
                ? Chosen(m.Then, op, than) is { } a && Chosen(m.Else, op, than) is { } b ? Both(m.Mask, a, b) : null : Known(x) is { } c ? All(Holds(op, c, than)) : null;
            // `mask ? a : b` of masks, where either may be the same in all lanes.
            Value Both(Value mask, Value a, Value b) => (Every(a), Every(b)) switch {
                (true, true) or (false, false) => a,
                (true, false) => mask,
                (false, true) => Not(mask),
                (false, _) => Two(Arith.And, Mode.Proved, Not(mask), b),
                (_, false) => Two(Arith.And, Mode.Proved, mask, a),
                (true, _) => Two(Arith.Or, Mode.Proved, mask, b),
                (_, true) => Two(Arith.Or, Mode.Proved, Not(mask), a),
                _ => Blended(mask, a, b),
            };
        }

        Value Not(Value mask) {
            if (opposite.TryGetValue(mask.Name, out var known)) return known;
            if (Every(mask) is { } holds) return Whole(holds ? 0 : Top);
            var not = Two(Arith.Xor, Mode.Proved, mask, Whole(Top));
            opposite[not.Name] = mask;
            return not;
        }

        /// <summary>What a mask says if it is a constant.</summary>
        bool? Every(Value mask) => fills.TryGetValue(mask.Name, out var each) ? each == 0 ? false : each == Top ? true : null : null;
    }
}
