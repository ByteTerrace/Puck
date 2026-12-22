using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Inlines small PIR functions after checking so that all range proofs stay valid at the call site.
/// </summary>
/// <remarks>
/// Because PIR functions exit only at the end (early exits become flags in <see cref="Lowering"/>), a call is replaced by its body with
/// arguments substituted for parameters—no branch or merge is introduced. Callees are processed bottom-up (Scheifler, CACM 1977), and newly
/// constant expressions are folded using the reference interpreter's arithmetic. Imported functions that travel (<see cref="ModuleProduct.Travels"/>)
/// are inlined like local functions; other imports stay calls so the plan can bind or rebind them. Entry points keep their names and signatures.
/// </remarks>
public sealed class Inliner {
    /// <summary>Estimated call cost in operations (frame, moves and spills). Eligible bodies this small bypass size limits unless the signature includes <c>u64x4</c>.</summary>
    public const int Always = 8;
    /// <summary>Largest loop-free leaf cost that bypasses growth checks inside an innermost loop.</summary>
    public const int InLoop = 80;
    /// <summary>Added operation budget (<c>size * addedCopies</c>) for ordinary callees outside the small-leaf rule.</summary>
    public const int Growth = 16;
    /// <summary>Growth budget (<c>size * addedCopies</c>) for loop-free leaves up to <see cref="InLoop"/> operations. Inlining avoids saving live registers across the call.</summary>
    public const int Leaves = 192;
    /// <summary>Largest callee cost considered under the ordinary growth rules.</summary>
    public const int Largest = 256;
    /// <summary>Combined caller and callee cost limit to bound allocator work. Only small calls without <c>u64x4</c> can bypass it.</summary>
    public const int Whole = 2048;

    readonly Dictionary<string, Function> functions;
    readonly Dictionary<string, int> sites = new(StringComparer.Ordinal);
    readonly HashSet<string> kept;
    readonly Dictionary<string, (Function Function, int Size, bool Leaf)> made = new(StringComparer.Ordinal);
    /// <summary>What <see cref="sites"/> held before each change, and the functions in the order they were made, so that a replay that fails can be taken back.</summary>
    readonly List<(string Callee, int Was)> trail = [];
    readonly List<string> order = [];

    readonly string module;
    Func<string, bool>? keep;
    Pieces? pieces;
    /// <summary>Digest of each processed function when <see cref="pieces"/> caches results.</summary>
    readonly Dictionary<string, Digest> digests = new(StringComparer.Ordinal);

    Inliner(Module m, IEnumerable<string> roots) {
        module = m.Name;
        functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        kept = [.. roots];
        foreach (var (calls, addressed) in m.Functions.Select(f => Bodies.Own.Of(f).Sites)) {
            foreach (var (callee, count) in calls) {
                sites[callee] = sites.GetValueOrDefault(callee) + count;
            }
            kept.UnionWith(addressed);
        }
    }

    /// <summary>Returns the module reachable from <paramref name="roots"/> after inlining eligible calls and verifying the result.</summary>
    /// <param name="keep">Functions (as <c>Module.name</c> without a generic specialization suffix) whose calls are not inlined so recorded call and branch statistics stay in their own bodies.</param>
    /// <param name="pieces">Reuses cached results for functions whose key is present instead of re-inlining, and stores new results. Disabled when <paramref name="keep"/> is set or during a recording build.</param>
    public static Module Run(Module m, IReadOnlyList<string> roots, Func<string, bool>? keep = null, Pieces? pieces = null) {
        m = Reached(Versions.Made(m), roots);
        var inliner = new Inliner(m, roots) { keep = keep };
        if (keep is null && CallRecords.Recorded is null) {
            inliner.pieces = pieces;
        }
        var done = ArgumentRanges.Run(Reached(m with { Functions = m.Functions.Select(f => inliner.Make(f.Name).Function).ToArray() }, roots), inliner.kept);
        Verifier.Verify(done);
        return done;
    }

    /// <summary>Returns whether <paramref name="f"/> passes or returns a <c>u64x4</c>, which would be scalarized across a call boundary and must be inlined.</summary>
    static bool InParts(Function f) => f.Params.Select(p => p.Type).Concat(f.Results).Any(t => t is { Kind: Kind.U64, Lanes: 4 });

    /// <summary>Rejects a module that still contains a direct call to a local function passing or returning <c>u64x4</c>.</summary>
    public static void Refuse(Module m) {
        foreach (var f in m.Functions) {
            if (Rewrite.All(f.Body).OfType<Call>().FirstOrDefault(c => m.Functions.FirstOrDefault(g => g.Name == c.Callee) is { } g && InParts(g)) is { } call) {
                // Goes checks the original body; cleanup can remove a dead stack buffer before Refuse runs.
                throw new Refusal("R013", $"`{f.Name}` calls `{call.Callee}`, which passes or returns `u64x4` and must be inlined. {(Rewrite.All(m.Functions.First(g => g.Name == call.Callee).Body).Any(i => i is Pir.Stack)
                    ? "Move `stack(...)` to the caller and pass its address." : $"Remove `stack(...)` or reduce combined cost below {Whole} operations.")}");
            }
        }
    }

    /// <summary>Returns the slice of <paramref name="m"/> containing only functions reachable from <paramref name="roots"/> and the tables, cells, and externals they reference.</summary>
    public static Module Reached(Module m, IEnumerable<string> roots) {
        var all = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>(roots);
        while (waiting.TryPop(out var name)) {
            if (reached.Add(name) && all.TryGetValue(name, out var f)) {
                foreach (var symbol in Bodies.Own.Of(f).Uses) {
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

    /// <summary>Returns the rewritten function, its cost, and whether it is a leaf (free of loops and calls after unrolling, using the unrolled cost).</summary>
    (Function Function, int Size, bool Leaf) Make(string name) {
        if (made.TryGetValue(name, out var f)) {
            return f;
        }
        // A function is made by a call from the one that calls it, so a chain of thousands that each call the next would not fit the
        // stack. Where a function begins by making the only one it calls, that one is made here first, the far end of the chain before
        // the near one, which is the order in which the calls would have made them.
        if (Only(name) is { } below && !made.ContainsKey(below)) {
            var chain = new Stack<string>();
            for (var at = below; at is not null && !made.ContainsKey(at); at = Only(at)) chain.Push(at);
            while (chain.Count > 0) Make(chain.Pop());
        }
        var key = pieces is null ? default : Pieces.InlineKey(module, functions[name]);
        if (pieces?.Inline(key) is { } kept && kept.KeptSelf == this.kept.Contains(name) && Again(kept)) {
            (made[name], digests[name]) = (kept.Result, kept.Digest);
            order.Add(name);
            pieces.Inline(key, kept, fresh: false);
            return kept.Result;
        }
        var body = new Body(this, functions[name]) { Asked = pieces is null ? null : [] };
        var run = body.Run();
        var whole = Unroll.ByTwo(Unroll.Fully(run)).Body;
        var leaf = !Rewrite.All(whole).Any(i => i is Loop or Call or CallPointer or Pir.Split);
        made.Add(name, f = (run, Size(leaf ? whole : run.Body), leaf));
        order.Add(name);
        if (pieces is not null) {
            var digest = digests[name] = Bodies.Own.Of(run).Text;
            pieces.Inline(key, new(f, digest, this.kept.Contains(name), body.Asked!), fresh: true);
        }
        return f;
    }

    /// <summary>
    /// The one function that <paramref name="name"/> calls, if making <paramref name="name"/> is sure to make that one before anything else: it is its
    /// only call, it stands in the body itself and not in a branch or a loop that may be dropped, and <see cref="Goes"/> would ask how large it is.
    /// </summary>
    string? Only(string name) {
        var body = functions[name].Body;
        Call? one = null;
        foreach (var i in Rewrite.All(body)) {
            if (i is not Call c) continue;
            if (one is not null) return null;
            one = c;
        }
        return one is not null && body.Body.Contains(one) && functions.TryGetValue(one.Callee, out var callee) && !Separate(callee) && !Stays(one.Callee, callee) ? one.Callee : null;
    }

    /// <summary>Returns whether a recording build keeps each call of <paramref name="callee"/>, so that its one body notes them all.</summary>
    bool Stays(string callee, Function f) {
        var named = (callee.Contains('.') ? callee : module + "." + callee).Split('\'')[0];
        return (CallRecords.Recorded?.Records(module, callee) == true || keep?.Invoke(named) == true) && CallRecords.Recording.Keepable(f);
    }

    /// <summary>
    /// Replays the recorded inlining decisions for a cached function in order, building each callee and updating call counts.
    /// If any decision differs, restores the previous counts and removes newly built entries, returning <see langword="false"/>.
    /// </summary>
    bool Again(Pieces.Inlining kept) {
        var (changes, before) = (trail.Count, order.Count);
        foreach (var a in kept.Asked) {
            var callee = a.Separate ? default : Make(a.Callee);
            if (a.Separate ? !(functions.TryGetValue(a.Callee, out var f) && Separate(f)) : digests[a.Callee] != a.Made || a.Counted && (sites.GetValueOrDefault(a.Callee) != a.Sites || this.kept.Contains(a.Callee) != a.Kept)) {
                for (; trail.Count > changes; trail.RemoveAt(trail.Count - 1)) sites[trail[^1].Callee] = trail[^1].Was;
                for (; order.Count > before; order.RemoveAt(order.Count - 1)) {
                    made.Remove(order[^1]);
                    digests.Remove(order[^1]);
                }
                return false;
            }
            if (a.Inlined) {
                Replaced(a.Callee, callee.Function);
            }
        }
        return true;
    }

    /// <summary>Updates call-site counts after inlining <paramref name="callee"/>: removes one site and, if the callee remains emitted, adds its inner call sites.</summary>
    void Replaced(string callee, Function body) {
        Add(callee, -1);
        if (sites[callee] > 0 || kept.Contains(callee)) {
            foreach (var (inner, count) in Bodies.Own.Of(body).Sites.Calls) {
                Add(inner, count);
            }
        }

        void Add(string name, int count) {
            var was = sites[name];
            trail.Add((name, was));
            sites[name] = was + count;
        }
    }

    /// <summary>Returns the static operation cost of <paramref name="r"/> using <see cref="Cost.Own"/>, counting each instruction once.</summary>
    static int Size(Region r) => Rewrite.All(r).Sum(i => i is If or Loop or Call or CallPointer ? 1 : (int)Cost.Own(i));

    /// <summary>Returns whether calls of <paramref name="f"/> are never inlined: its <c>stack</c> buffers would live as long as the caller's frame, or its depth counts its calls.</summary>
    /// <remarks>Every cycle of calls has a function with a depth, so the calls that can be inlined form none, and callees can be made before callers.</remarks>
    static bool Separate(Function f) => f.Depth > 0 || Rewrite.All(f.Body).Any(i => i is Pir.Stack);

    /// <summary>Returns whether to inline <paramref name="callee"/> into a caller of cost <paramref name="caller"/> under the <see cref="Always"/>, <see cref="InLoop"/>, <see cref="Largest"/>, <see cref="Growth"/>, <see cref="Leaves"/>, and <see cref="Whole"/> thresholds.</summary>
    bool Goes(string callee, int caller, bool innermost, bool thin, List<Pieces.Asked>? asked) {
        if (!functions.TryGetValue(callee, out var f)) {
            return false;  // An import.
        }
        if (Separate(f)) {
            asked?.Add(new(callee, default, 0, false, false, false) { Separate = true });
            return false;
        }
        if (Stays(callee, f)) {
            return false;
        }
        var (_, size, leaf) = Make(callee);
        if (InParts(f)) {
            var whole = caller + size <= Whole;
            asked?.Add(new(callee, digests[callee], 0, false, false, whole));
            return whole;
        }
        // Retained entry/address-taken functions remain emitted, so every call site adds a copy.
        var added = sites.GetValueOrDefault(callee) - (kept.Contains(callee) ? 0 : 1);
        leaf &= size <= InLoop;
        var goes = size <= Always || caller + size <= Whole && (innermost && leaf || !thin && size <= Largest && size * added <= (leaf ? Leaves : Growth));
        asked?.Add(new(callee, digests[callee], sites.GetValueOrDefault(callee), kept.Contains(callee), true, goes));
        return goes;
    }

    /// <summary>Rewrites one function body, tracking value substitutions and known constant operands.</summary>
    sealed class Body(Inliner owner, Function f) {
        readonly HashSet<string> names = [.. f.Params.Select(p => p.Name), .. Rewrite.All(f.Body).SelectMany(i => i.Defines.Concat(i.Regions.SelectMany(r => r.Params))).Select(v => v.Name)];
        readonly Dictionary<string, Value> now = new(StringComparer.Ordinal);
        readonly Dictionary<string, BigInteger[]> known = new(StringComparer.Ordinal);
        /// <summary>The ranges that proofs give their values.</summary>
        readonly Dictionary<string, (BigInteger Low, BigInteger High)> proved = new(StringComparer.Ordinal);
        /// <summary>Known scalar lanes for each constructed or updated vector, enabling direct <see cref="Extract"/> forwarding.</summary>
        readonly Dictionary<string, Value?[]> lanes = new(StringComparer.Ordinal);
        List<Instr> made = [];
        int size = Size(f.Body);
        /// <summary>Non-retained callers of at most <see cref="Always"/> operations skip growth-based inlining to limit duplication.</summary>
        readonly bool thin = Size(f.Body) <= Always && !owner.kept.Contains(f.Name);
        int copies;
        /// <summary>Inlining decisions recorded for this body in order when <see cref="pieces"/> caches results.</summary>
        public List<Pieces.Asked>? Asked { get; init; }
        /// <summary>Source mark of the outermost inlined call currently being spliced.</summary>
        Mark? within;
        /// <summary>The function whose body is being spliced.</summary>
        string? from;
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
                case Call c when owner.Goes(c.Callee, size, innermost, thin, Asked):
                    Inline(c);
                    return;
                case If x when Known(Of(x.Cond)) is { } truth:
                    // Drop the dead branch along with any proofs valid only inside it.
                    if ((truth[0] != 0 ? x.Then : x.Else) is { } arm) {
                        Splice(arm.Body, x.Results);
                    }
                    return;
                case Prove p when Known(Of(p.A)) is { } value: {
                    var holds = value.All(v => v >= p.Low && v <= p.High && !(p.NotZero && v.IsZero));
                    // A constant violating `p` marks an unreachable path; substitute any in-bounds value to keep PIR valid.
                    Constant(p.Result, holds ? value : [.. value.Select(_ => p.NotZero && p.Low.IsZero ? BigInteger.One : p.Low)]);
                    return;
                }
                case Prove p when proved.TryGetValue(Of(p.A).Name, out var range) && (p.Low > range.High || p.High < range.Low):
                    // So does a claim that contradicts one made around the call.
                    Constant(p.Result, [.. Enumerable.Repeat(p.NotZero && p.Low.IsZero ? BigInteger.One : p.Low, p.Result.Type.Lanes)]);
                    return;
                case Prove p:
                    proved[p.Result.Name] = (p.Low, p.High);
                    break;
                case Const c when !c.Result.Type.IsFloat:
                    known[c.Result.Name] = [.. c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l))];
                    break;
            }
            var outside = innermost;
            if (i is Loop loop) {
                innermost = !Rewrite.All(loop.Body).Any(x => x is Loop);
            }
            var next = Rewrite.Map(i, Of, v => v, Region);
            next = within is { } call ? next with { Mark = new(call.At, next.Mark.In ?? from, next.Mark.In is null ? next.Mark.At : next.Mark.Of) } : next;
            innermost = outside;
            if (WorkedOut.Folded(next, Known) is { } values) {
                foreach (var (result, value) in next.Defines.Zip(values)) {
                    Constant(result, value);
                }
                return;
            }
            switch (next) {
                case Pir.Select { Cond.Type.IsVector: false } x when Known(x.Cond) is [var taken]:
                    now[x.Result.Name] = taken.IsZero ? x.B : x.A;
                    return;
                // Fold wide products by zero, and ordinary wide products by one.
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
            // Decrement callee's call-site count; add inner call sites only if the callee remains emitted elsewhere.
            owner.Replaced(c.Callee, callee.Function);
            string suffix;
            do {
                suffix = $".i{++copies}";
            } while (names.Any(n => n.EndsWith(suffix, StringComparison.Ordinal)));
            var given = callee.Function.Params.Zip(c.Args).ToDictionary(p => p.First.Name, p => Of(p.Second), StringComparer.Ordinal);
            // What the callee knows to lie behind its pointers, a loop of it can ask here too.
            if (Rewrite.All(callee.Function.Body).Any(i => i is Loop)) {
                foreach (var (p, holds) in callee.Function.Params.Zip(callee.Function.Holds).Where(p => p.Second.Bytes > 0).ToArray()) {
                    var known = new Value(p.Name + suffix, PType.Ptr);
                    Add(new Offset(known, given[p.Name], 0) { Holds = holds with { Times = holds.Times is { } n ? given[n.Name] : null } });
                    given[p.Name] = known;
                }
            }
            var outside = (within, from);
            within ??= c.Mark;
            from = c.Callee;
            Splice(callee.Function.Body.Body.Select(i => Rewrite.Renamed(i, given, suffix)).ToArray(), c.Results);
            (within, from) = outside;
        }

        /// <summary>Emits <paramref name="body"/> without its terminator, mapping <paramref name="results"/> to the terminator's operands.</summary>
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
