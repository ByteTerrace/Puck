using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Puts the bodies of small functions where they are called, on PIR after checking, so every proof stands as the checker
/// made it. A PIR function leaves only at its end (an early exit is a flag, <see cref="Lowering"/>), so a call becomes the
/// body with its parameters replaced by the arguments: no jump, no merge. Callees come first (Scheifler, CACM 1977), and
/// what an argument then makes constant is folded by the reference interpreter's own arithmetic. An image is made with the functions of
/// other modules that travel (<see cref="ModuleProduct.Travels"/>), which are functions like its own here. Another import stays a call: the
/// plan binds it, and may bind it anew. The functions the image is entered by keep their places and signatures.
/// </summary>
public sealed class Inliner {
    /// <summary>What a call costs in operations: its frame, its moves, and the registers it makes its caller save. A body no larger always goes in.</summary>
    public const int Always = 8;
    /// <summary>The largest leaf body worth copying into an innermost loop.</summary>
    public const int InLoop = 80;
    /// <summary>The operations a larger function's calls may add to the image: its size, for each call but the one that takes its place.</summary>
    public const int Growth = 16;
    /// <summary>The same for a leaf of <see cref="InLoop"/> or fewer: its caller then keeps its registers through it.</summary>
    public const int Leaves = 192;
    /// <summary>The largest body that goes in at all.</summary>
    public const int Largest = 256;
    /// <summary>The operations past which a function takes no more but the smallest, which bounds the allocator's work.</summary>
    public const int Whole = 2048;

    readonly Dictionary<string, Function> functions;
    readonly Dictionary<string, int> sites = new(StringComparer.Ordinal);
    readonly HashSet<string> kept;
    readonly Dictionary<string, (Function Function, int Size, bool Leaf)> made = new(StringComparer.Ordinal);

    Inliner(Module m, IEnumerable<string> roots) {
        functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        kept = [.. roots];
        foreach (var i in m.Functions.SelectMany(f => Rewrite.All(f.Body))) {
            if (i is Call c) {
                sites[c.Callee] = sites.GetValueOrDefault(c.Callee) + 1;
            } else if (i is AddressOf a) {
                kept.Add(a.Symbol);
            }
        }
    }

    /// <summary>The module that <paramref name="roots"/> reach, its calls inlined by the model above.</summary>
    public static Module Run(Module m, IReadOnlyList<string> roots) {
        m = Reached(m, roots);
        var inliner = new Inliner(m, roots);
        var done = Reached(m with { Functions = m.Functions.Select(f => inliner.Make(f.Name).Function).ToArray() }, roots);
        Verifier.Verify(done);
        return done;
    }

    /// <summary>Whether a call of a function would take a <c>u64x4</c> apart and put it together again, which is slower than what it is for.</summary>
    static bool InParts(Function f) => f.Params.Select(p => p.Type).Concat(f.Results).Any(t => t is { Kind: Kind.U64, Lanes: 4 });

    /// <summary>Refuses a module in which such a call is left.</summary>
    public static void Refuse(Module m) {
        foreach (var f in m.Functions) {
            if (Rewrite.All(f.Body).OfType<Call>().FirstOrDefault(c => m.Functions.FirstOrDefault(g => g.Name == c.Callee) is { } g && InParts(g)) is { } call) {
                throw new Refusal("R013", $"'{f.Name}' calls '{call.Callee}', which takes or gives a u64x4 and so has its body put there; {(Rewrite.All(m.Functions.First(g => g.Name == call.Callee).Body).Any(i => i is Pir.Stack)
                    ? "it has a stack(...), so give it the buffer's address" : $"that would pass {Whole} operations, so call it from fewer places")}");
            }
        }
    }

    /// <summary>The functions <paramref name="roots"/> reach, with the tables, cells and externals those use.</summary>
    public static Module Reached(Module m, IEnumerable<string> roots) {
        var all = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>(roots);
        while (waiting.TryPop(out var name)) {
            if (reached.Add(name) && all.TryGetValue(name, out var f)) {
                foreach (var symbol in Rewrite.All(f.Body).Select(i => i switch { Call c => c.Callee, Lookup l => l.Table, AddressOf a => a.Symbol, _ => null }).OfType<string>()) {
                    waiting.Push(symbol);
                }
            }
        }
        return m with {
            PushBlocks = Seq<PushBlock>.Empty,
            Functions = m.Functions.Where(f => reached.Contains(f.Name)).ToArray(),
            Tables = m.Tables.Where(t => reached.Contains(t.Name)).ToArray(),
            Cells = m.Cells.Where(reached.Contains).ToArray(),
            Externals = m.Externals.Where(e => reached.Contains(e.Name)).ToArray(),
        };
    }

    /// <summary>A function with its calls inlined, its operations, and whether it is a leaf. One whose loops are all written out later counts as it is then.</summary>
    (Function Function, int Size, bool Leaf) Make(string name) {
        if (!made.TryGetValue(name, out var f)) {
            var body = new Body(this, functions[name]).Run();
            var whole = Unroll.Run(body).Body;
            var leaf = !Rewrite.All(whole).Any(i => i is Loop or Call or CallPointer);
            made.Add(name, f = (body, Size(leaf ? whole : body.Body), leaf));
        }
        return f;
    }

    /// <summary>The operations a region holds (<see cref="Cost.Own"/>), each once, however often it runs.</summary>
    static int Size(Region r) => Rewrite.All(r).Sum(i => i is If or Loop or Call or CallPointer ? 1 : (int)Cost.Own(i));

    /// <summary>Whether a call of a function in a caller of this size goes in, by the model the README states.</summary>
    bool Goes(string callee, int caller, bool innermost, bool thin) {
        if (!functions.TryGetValue(callee, out var f) || Rewrite.All(f.Body).Any(i => i is Pir.Stack)) {
            return false;  // An import, or a frame's buffer: that one keeps a frame of its own, so no caller holds it longer.
        }
        var (_, size, leaf) = Make(callee);
        if (InParts(f)) {
            return caller + size <= Whole;
        }
        // A function the image is entered by stays whatever its calls do, so each of them adds a copy.
        var added = sites.GetValueOrDefault(callee) - (kept.Contains(callee) ? 0 : 1);
        leaf &= size <= InLoop;
        return size <= Always || caller + size <= Whole && (innermost && leaf || !thin && size <= Largest && size * added <= (leaf ? Leaves : Growth));
    }

    /// <summary>One function rewritten: what stands for each value that is gone, and what each constant is.</summary>
    sealed class Body(Inliner owner, Function f) {
        readonly HashSet<string> names = [.. f.Params.Select(p => p.Name), .. Rewrite.All(f.Body).SelectMany(i => i.Defines.Concat(i.Regions.SelectMany(r => r.Params))).Select(v => v.Name)];
        readonly Dictionary<string, Value> now = new(StringComparer.Ordinal);
        readonly Dictionary<string, BigInteger[]> known = new(StringComparer.Ordinal);
        /// <summary>The lanes of each vector that is put together here: what is read from one is the scalar itself, and may be a constant.</summary>
        readonly Dictionary<string, Value?[]> lanes = new(StringComparer.Ordinal);
        List<Instr> made = [];
        int size = Size(f.Body);
        /// <summary>It goes into every caller itself, and would take there what it is given here: so it is given no more than the smallest.</summary>
        readonly bool thin = Size(f.Body) <= Always && !owner.kept.Contains(f.Name);
        int copies;
        /// <summary>The call whose body goes in now: what that is made of stands where the call did.</summary>
        Mark? within;
        bool innermost;

        public Function Run() => Optimizer.Clean(f with { Body = Region(f.Body) });

        Value Of(Value v) => now.GetValueOrDefault(v.Name, v);
        BigInteger[]? Known(Value v) => known.GetValueOrDefault(v.Name);

        Region Region(Region r) {
            var outer = made;
            made = [];
            foreach (var i in r.Body) {
                Add(i);
            }
            var body = new Region(r.Params, made.ToArray());
            made = outer;
            return body;
        }

        void Add(Instr i) {
            switch (i) {
                case Call c when owner.Goes(c.Callee, size, innermost, thin):
                    Inline(c);
                    return;
                case If x when Known(Of(x.Cond)) is { } truth:
                    // The arm that never runs goes, and with it what was proved only there.
                    if ((truth[0] != 0 ? x.Then : x.Else) is { } arm) {
                        Splice(arm.Body, x.Results);
                    }
                    return;
                case Prove p when Known(Of(p.A)) is { } value: {
                    var holds = value.All(v => v >= p.Low && v <= p.High && !(p.NotZero && v.IsZero));
                    // Where a constant breaks the proof, no run comes here: any value the proof allows keeps the code legal.
                    Constant(p.Result, holds ? value : [.. value.Select(_ => p.NotZero && p.Low.IsZero ? BigInteger.One : p.Low)]);
                    return;
                }
                case Const c when !c.Result.Type.IsFloat:
                    known[c.Result.Name] = [.. c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l))];
                    break;
            }
            var outside = innermost;
            if (i is Loop loop) {
                innermost = !Rewrite.All(loop.Body).Any(x => x is Loop);
            }
            var next = Rewrite.Map(i, Of, v => v, Region);
            next = within is { } call ? next with { Mark = call } : next;
            innermost = outside;
            if (Exits.Folded(next, Known) is { } values) {
                foreach (var (result, value) in next.Defines.Zip(values)) {
                    Constant(result, value);
                }
                return;
            }
            switch (next) {
                case Pir.Select { Cond.Type.IsVector: false } x when Known(x.Cond) is [var taken]:
                    now[x.Result.Name] = taken.IsZero ? x.B : x.A;
                    return;
                // What a constant argument makes of a product: nothing, or the other factor.
                case MultiplyWide m when Known(m.A) is [{ IsZero: true }] || Known(m.B) is [{ IsZero: true }]:
                    Constant(m.Result, [BigInteger.Zero]);
                    return;
                case MultiplyWide { Carryless: false } m when Known(m.A) is [{ IsOne: true }] || Known(m.B) is [{ IsOne: true }]:
                    next = new Conversion(m.Result, ConvertOp.Convert, Known(m.A) is [{ IsOne: true }] ? m.B : m.A) { Mark = m.Mark };
                    break;
                case Extract e when Lanes(e.Vector)[e.Lane] is { } part:
                    now[e.Result.Name] = part;
                    return;
                case Construct c:
                    lanes[c.Result.Name] = [.. c.Parts.SelectMany(Lanes)];
                    break;
                case Insert x: {
                    var all = (Value?[])Lanes(x.Vector).Clone();
                    Lanes(x.Part).CopyTo(all, x.Lane);
                    lanes[x.Result.Name] = all;
                    break;
                }
            }
            made.Add(next);
        }

        Value?[] Lanes(Value v) => !v.Type.IsVector ? [v] : lanes.GetValueOrDefault(v.Name) ?? new Value?[v.Type.Lanes];

        void Constant(Value result, BigInteger[] value) {
            known[result.Name] = value;
            made.Add(new Const(result, value.Select(v => Literals.Bits(result.Type.Element, v)).ToArray()));
        }

        void Inline(Call c) {
            var callee = owner.Make(c.Callee);
            size += callee.Size;
            // One call fewer, and one more of each that its body makes, unless this was the last and the body moves.
            owner.sites[c.Callee]--;
            if (owner.sites[c.Callee] > 0 || owner.kept.Contains(c.Callee)) {
                foreach (var inner in Rewrite.All(callee.Function.Body).OfType<Call>()) {
                    owner.sites[inner.Callee]++;
                }
            }
            string suffix;
            do {
                suffix = $".i{++copies}";
            } while (names.Any(n => n.EndsWith(suffix, StringComparison.Ordinal)));
            var given = callee.Function.Params.Zip(c.Args).ToDictionary(p => p.First.Name, p => Of(p.Second), StringComparer.Ordinal);
            var outside = within;
            within ??= c.Mark;
            Splice(callee.Function.Body.Body.Select(i => Rewrite.Renamed(i, given, suffix)).ToArray(), c.Results);
            within = outside;
        }

        /// <summary>A region's instructions here, where its terminator's values stand for the results.</summary>
        void Splice(Seq<Instr> body, Seq<Value> results) {
            foreach (var i in body.Take(body.Count - 1)) {
                Add(i);
            }
            foreach (var (result, value) in results.Zip(body[^1].Uses)) {
                now[result.Name] = Of(value);
            }
        }
    }
}
