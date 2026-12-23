using System.Runtime.CompilerServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// That a function may keep a view it is given: one in the parameter <paramref name="Of"/>, or one that <paramref name="Deep"/> views there lead to. It may
/// put it into what the parameter <paramref name="Into"/> leads to by <paramref name="At"/> views more than one, into its <see cref="Result"/>, or into <see cref="Room"/>.
/// </summary>
public readonly record struct KeptView(byte Of, byte Deep, byte Into, byte At) : IComparable<KeptView> {
    public const byte Result = 255, Room = 254;
    public int CompareTo(KeptView other) => (Of, Deep, Into, At).CompareTo((other.Of, other.Deep, other.Into, other.At));
}

/// <summary>A checked body as the walk over its views takes it: the statements as they are written, where each of them stands, and the whole block.</summary>
sealed record Walked(Seq<Statement> Body, IReadOnlyDictionary<object, Span> Spans, Span Block);

/// <summary>
/// Checks that views pointing into a function's local stack buffers do not escape that function, and finds which views that it is given it may keep.
/// </summary>
/// <remarks>
/// Uses flow-insensitive inclusion-based points-to analysis within one function (Andersen, 1994) to track
/// which local buffers each variable and buffer may reference. A buffer that holds views has an origin for what
/// they show, and so on down, however deep views lie in what views show. What a parameter shows counts as a buffer too, one for each view on the way, and
/// where one of those ends up is what the function keeps (<see cref="KeptView"/>). A call stores and returns what its function keeps and what fits there by
/// its type. Foreign code, code that takes bare addresses, and a block that the function was given count as keeping all.
/// </remarks>
sealed class Escapes {
    /// <summary>Set of buffers an expression may point into, distinguished by instance rather than size, plus whether it may point outside.</summary>
    sealed class Origin {
        /// <summary>The buffers of this function, and those that stand for what its parameters show.</summary>
        public HashSet<Buffer> Own { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<Buffer> Lent { get; } = new(ReferenceEqualityComparer.Instance);
        public bool Out { get; set; }
        public IEnumerable<Buffer> All => Own.Concat(Lent);
        /// <summary>Whether what is stored here outlives the function.</summary>
        public bool Outlives => Out || Lent.Count > 0;

        /// <summary>Merges <paramref name="o"/> into this origin and returns whether the set grew.</summary>
        public bool Add(Origin o) {
            var before = (Own.Count, Lent.Count, Out);
            Own.UnionWith(o.Own);
            Lent.UnionWith(o.Lent);
            Out |= o.Out;
            return before != (Own.Count, Lent.Count, Out);
        }
    }

    /// <summary>A view that a call reaches: which argument leads to it, over how many other views, and where it may point.</summary>
    /// <param name="Open">Whether it is no view but a value of a type that is left open, which may hold some.</param>
    readonly record struct Reach(int Of, int Deep, Shows View, bool Open, Origin At);

    readonly Dictionary<Variable, Origin> names = [];
    readonly Dictionary<Buffer, Origin> held = new(ReferenceEqualityComparer.Instance);
    /// <summary>What each buffer that a parameter shows stands for.</summary>
    readonly Dictionary<Buffer, (byte Of, byte Deep)> lent = new(ReferenceEqualityComparer.Instance);
    /// <summary>What the function gives, and what it puts into room that it takes or finds.</summary>
    readonly Origin result = new(), room = new();
    readonly Seq<Statement> body;
    readonly Func<FunctionSymbol, FunctionSymbol> now;
    Action<object, Message?>? refuse;
    bool changed;
    bool checking => refuse is not null;

    /// <param name="now">Returns the function of this check for one that a kept body calls.</param>
    public Escapes(Walked of, IReadOnlyList<Variable> parameters, Func<FunctionSymbol, FunctionSymbol> now) {
        (body, this.now) = (of.Body, now);
        foreach (var (p, i) in parameters.Select((p, i) => (p, i)).Where(x => x.i < KeptView.Room)) {
            var at = Of(p);
            for (var (deep, most) = (0, Levels(p.Type is Ty.Behaviour b ? b.Gives : p.Type)); deep < most; deep++) {
                var shown = new Buffer(0);
                lent.Add(shown, ((byte)i, (byte)deep));
                at.Lent.Add(shown);
                at = In(shown);
            }
        }
    }

    /// <summary>Whether it is given anything that it could keep.</summary>
    public bool Lends => lent.Count > 0;

    /// <summary>Walks the body until nothing new is found, with what the functions that it calls are known to keep by now.</summary>
    /// <returns>Which of the views that it is given the function may keep.</returns>
    public IEnumerable<KeptView> Walk() {
        do {
            changed = false;
            All(body);
        } while (changed);
        return Kept(result, KeptView.Result, 0).Concat(Kept(room, KeptView.Room, 0)).Concat(lent.SelectMany(x => Kept(In(x.Key), x.Value.Of, x.Value.Deep)));

        // What a parameter shows stands there from the start.
        IEnumerable<KeptView> Kept(Origin at, byte into, byte deep) => at.Lent.Select(b => lent[b]).Where(b => b != (into, (byte)(deep + 1))).Select(b => new KeptView(b.Of, b.Deep, into, deep));
    }

    /// <summary>Checks that no view of a local buffer escapes, after the last <see cref="Walk"/>.</summary>
    /// <param name="refuse">Invoked with the statement or call that lets one escape, and with what is to be said of a call.</param>
    public void Check(Action<object, Message?> refuse) {
        this.refuse = refuse;
        All(body);
        this.refuse = null;
    }

    /// <summary>How many views lead from a value of type <paramref name="type"/> to the last thing that it shows.</summary>
    static int Levels(Ty type) => Seen(type).Select(v => v.Open ? 1 : 1 + Levels(v.View.Of)).DefaultIfEmpty(0).Max();

    /// <summary>The views in a value of type <paramref name="type"/>, and the values in it whose type is left open. Such a one may hold views.</summary>
    static (Shows View, bool Open)[] Seen(Ty type) => Facts.Of(type).Seen;
    static IEnumerable<(Shows View, bool Open)> SeenIn(Ty type) => type.IsOpen ? type.Views.Select(v => (v, false)).Concat(Left(type).Select(o => (new Shows(o, false, false), true))) : type.Views.Select(v => (v, false));

    static IEnumerable<Ty> Left(Ty type) => type switch {
        Ty.Open => [type], Ty.Maybe m => Left(m.Of), Ty.Array a => Left(a.Element), Ty.Record r => r.Members.SelectMany(m => Left(m.Type)), Ty.Enum { Optional: true } e => Left(e.Some.Of!), _ => [],
    };

    Origin Of(Variable v) => names.TryGetValue(v, out var o) ? o : names[v] = new Origin();
    Origin In(Buffer b) => held.TryGetValue(b, out var o) ? o : held[b] = new Origin();

    void All(IEnumerable<Statement> list) {
        foreach (var s in list) {
            One(s);
        }
    }

    void One(Statement s) {
        switch (s) {
            case Store x:
                Calls(x.Value);
                changed |= Of(x.Place.Root).Add(Points(x.Value));
                break;
            case Branch b:
                Calls(b.Condition);
                All(b.Then);
                All(b.Else);
                break;
            case Count c:
                Calls(c.First);
                Calls(c.Last);
                All(c.Body);
                break;
            case Repeat r:
                Calls(r.Condition);
                All(r.Body);
                break;
            case Do d:
                Calls(d.Call);
                break;
            case Leave { Value: { } value } leave:
                Calls(value);
                if (!Views(value.Type)) break;
                if (gives is not null) {
                    // The block hands it to the function that runs it, so it may show a buffer from around the block, and none of its own.
                    gives.Add(Points(value));
                } else {
                    changed |= result.Add(Points(value));
                    if (Points(value).Own.Count > 0) refuse?.Invoke(leave, null);
                }
                break;
            case MemoryWrite w:
                Calls(w.At);
                Calls(w.Value);
                if (Views(w.Type)) Put(Points(w.Value), Points(w.At), w);
                break;
        }
    }

    /// <summary>
    /// Walks a block for a behaviour. It becomes a function of its own, so its buffers end with each run: no view of one may be left in a variable or
    /// a buffer from around it, or in what it gives. What it is given to read in its place may be a buffer of the function that runs it, and is so taken.
    /// A value with views comes from what the call <paramref name="reached"/>.
    /// </summary>
    /// <returns>Where the views in what the block gives may point.</returns>
    Origin Block(Handed h, bool takes, IReadOnlyList<Reach> reached) {
        var made = given.TryGetValue(h, out var known) ? known : given[h] = new Origin();
        if (h.On is { } on) {
            changed |= made.Add(Of(on));
            return made;
        }
        var outer = (inside, gives);
        inside = new HashSet<Buffer>(ReferenceEqualityComparer.Instance);
        gives = new Origin();
        foreach (var v in h.Takes.Where(v => Views(v.Type))) {
            changed |= Of(v).Add(Given(reached, v.Type, takes));
            if (v.Type is not Ty.View { One: true }) continue;
            if (!lendsTo.TryGetValue(v, out var place)) lendsTo.Add(v, place = new Buffer(0));
            changed |= Of(v).Own.Add(place);
            inside.Add(place);
        }
        All(h.Body);
        if (inside.Count > 0 && (gives.Own.Overlaps(inside)
            || h.Around.Any(v => Of(v).Own.Overlaps(inside)) || held.Any(b => !inside.Contains(b.Key) && b.Value.Own.Overlaps(inside)))) {
            refuse?.Invoke(h, null);
        }
        outer.inside?.UnionWith(inside);
        gives.Own.ExceptWith(inside);
        changed |= made.Add(gives);
        (inside, gives) = outer;
        return made;
    }

    /// <summary>Where the views in what each block gives may point, and that of the block that is being walked; null outside one.</summary>
    readonly Dictionary<Handed, Origin> given = new(ReferenceEqualityComparer.Instance);
    Origin? gives;

    /// <summary>For each thing that a block reads in its place, the buffer of the function that runs the block in which it may lie.</summary>
    readonly Dictionary<Variable, Buffer> lendsTo = [];

    /// <summary>The buffers made in the block that is being walked; null outside one.</summary>
    HashSet<Buffer>? inside;

    /// <summary>Records views stored at <paramref name="where"/>, reporting an escape if local views reach caller-visible storage.</summary>
    void Put(Origin what, Origin where, object at, Func<Message>? say = null) {
        if (what.Own.Count > 0 && where.Outlives) refuse?.Invoke(at, say?.Invoke());
        foreach (var b in where.All) {
            changed |= In(b).Add(what);
        }
        if (where.Out) changed |= room.Add(what);
    }

    static bool Views(Ty type) => Seen(type).Length > 0;

    /// <summary>Checks every call in <paramref name="e"/>, each of which may store the views that its function keeps.</summary>
    void Calls(Expr e) {
        foreach (var child in Children(e)) {
            Calls(child);
        }
        if (e is Sequence q) {
            All(q.First);
        }
        if (e is not Invoke call) {
            return;
        }
        var (takes, keeps, reached) = (Takes(call), Keeps(call.Callee), Reached(call, false));
        foreach (var (h, i) in Blocks(call)) {
            // What one block gives, the function can hand to another, which a later turn of the walk sees.
            var made = Block(h, takes, [.. reached, .. Blocks(call).Where(b => given.ContainsKey(b.Of)).SelectMany(b => Reached(b.At, b.Of.As.Gives, given[b.Of], true))]);
            reached.AddRange(Reached(i, h.As.Gives, made, true));
        }
        foreach (var to in reached.Where(r => r.View.Writes && Views(r.View.Of)).ToList()) {
            // What it shows already lies there.
            foreach (var r in reached.Where(r => (r.Of, r.Deep) != (to.Of, to.Deep + 1) && keeps(r, to.Of, to.Deep) && Goes(r, to.View.Of, call))) {
                Put(r.At, to.At, call, () => Said(call, r, to));
            }
            if (takes) Put(new Origin { Out = true }, to.At, call);
        }
        // With a source the call can make room, which outlives this function too, and leave it in what it gives or writes.
        var shown = Shown(call.Type).Concat(reached.Where(r => r.View.Writes).SelectMany(r => Shown(r.View.Of))).Distinct().ToList();
        if (shown.Count == 0 || !takes && IsWorst(call.Callee)) return;
        foreach (var r in reached.Where(r => keeps(r, KeptView.Room, 0) && shown.Any(of => Goes(r, of, call)))) {
            Put(r.At, new Origin { Out = true }, call, () => Said(call, r, null));
        }
    }

    /// <summary>Which views the function that is called keeps, by what leads to them, at the place that the last two arguments say.</summary>
    Func<Reach, int, int, bool> Keeps(Callee callee) => callee switch {
        Callee.Local { Function: var f } when now(f).Keeps is { } keeps => (r, into, at) => keeps.Contains(new((byte)r.Of, (byte)r.Deep, (byte)into, (byte)at)),
        Callee.Outside { External.Keeps: { } keeps } => (r, into, at) => keeps.Contains(new((byte)r.Of, (byte)r.Deep, (byte)into, (byte)at)),
        _ => (_, _, _) => true,
    };
    bool IsWorst(Callee callee) => callee switch { Callee.Local { Function: var f } => now(f).Keeps is null, Callee.Outside { External.Keeps: var keeps } => keeps is null, _ => true };

    /// <summary>Says which view <paramref name="call"/> may keep, and where: in what <paramref name="to"/> shows, or in room.</summary>
    Message Said(Invoke call, Reach from, Reach? to) {
        var (who, parameters) = call.Callee switch {
            Callee.Local { Function: var f } => (FunctionSymbol.Said(f.Name), f.Parameters.Select(p => p.Name).ToList()),
            Callee.Outside { External: var e } => (FunctionSymbol.Said(e.Name), e.Names?.ToList()),
            Callee.Given { Parameter: var p } => ($"`{p.Name}`", null),
            _ => ("This call", null),
        };
        string Named(int i) => parameters is { } all && i < all.Count ? $"`{all[i]}`" : i < call.Args.Count ? $"argument {i + 1}" : "what it gives";
        string Leads(int i, int deep) => deep == 0 ? Named(i) : $"what {Named(i)} shows";
        return new($"{who} may keep {Leads(from.Of, from.Deep)}, a view of a local `stack` buffer, in {(to is { } at ? Leads(at.Of, 1) : "room that it takes")}") {
            Note = $"{(!IsWorst(call.Callee) ? "" : call.Callee is Callee.Given ? "What a block does is not known here, so it counts as keeping all that it is given. " : $"{who} is foreign or takes bare addresses, so it counts as keeping all that it is given. ")}Stack buffers are freed when this function returns.",
            Help = "Pass a local destination buffer or caller-provided storage.",
        };
    }

    /// <summary>Whether code that is given a value of type <paramref name="type"/> can take memory with it: it holds an address, as a source does.</summary>
    static bool Takes(Invoke call) => call.Args.Any(a => Takes(a.Type));
    static bool Takes(Ty type) => Facts.Of(type).Takes;
    static bool TakesIn(Ty type) => type == Ty.Ptr || type == Ty.Host || type.Views.Any(v => Takes(v.Of)) || type switch {
        Ty.Record r => r.Members.Any(m => m.Type is not Ty.View && Takes(m.Type)), Ty.Array a => Takes(a.Element), Ty.Maybe m => Takes(m.Of), _ => false,
    };

    /// <summary>
    /// What a type says of its views, worked out once. A struct such as that of a checker leads to hundreds of views, and a call is asked for each pair of them,
    /// which took most of the time of checking <c>src/compiler</c>.
    /// </summary>
    sealed class Facts(Ty type) {
        static readonly ConditionalWeakTable<Ty, Facts> all = [];
        readonly Lazy<(Shows, bool)[]> seen = new(() => [.. SeenIn(type)]);
        readonly Lazy<Ty[]> shown = new(() => [.. ShownIn(type)]);
        readonly Lazy<bool> takes = new(() => TakesIn(type));
        readonly Lazy<(Ty Type, bool InRow)[]> inside = new(() => [.. Inside(type).Distinct()]);
        readonly ConditionalWeakTable<Ty, object> holds = [];

        public static Facts Of(Ty type) => all.GetValue(type, static t => new(t));
        public (Shows View, bool Open)[] Seen => seen.Value;
        public Ty[] Shown => shown.Value;
        public bool Takes => takes.Value;

        /// <summary>Whether something like <paramref name="to"/> lies inside, and if not <paramref name="one"/>, in a row.</summary>
        public bool Holds(Ty to, bool one) {
            var (any, row) = ((bool, bool))holds.GetValue(to, t => (inside.Value.Any(at => Alike(at.Type, t)), inside.Value.Any(at => at.InRow && Alike(at.Type, t))));
            return one ? any : row;
        }
    }

    /// <summary>The types that hold views and that the views in a value of type <paramref name="type"/> show, however deep.</summary>
    static Ty[] Shown(Ty type) => Facts.Of(type).Shown;
    static IEnumerable<Ty> ShownIn(Ty type) => type.Views.Where(v => Views(v.Of)).SelectMany(v => Shown(v.Of).Prepend(v.Of));

    static IEnumerable<(Handed Of, int At)> Blocks(Invoke call) => call.Args.Select((a, i) => (a as Handed, i)).Where(x => x.Item1 is not null)!;

    /// <summary>What a call reaches from its arguments, from the block that it runs, and if <paramref name="blocks"/> also from what the blocks that it hands over give.</summary>
    List<Reach> Reached(Invoke call, bool blocks) {
        var all = call.Args.SelectMany((a, i) => Reached(i, a.Type, Points(a), true));
        if (call.Callee is Callee.Given { Parameter: var run }) all = all.Concat(Reached(call.Args.Count, call.Type, Of(run), true));
        if (blocks) all = all.Concat(Blocks(call).Where(b => given.ContainsKey(b.Of)).SelectMany(b => Reached(b.At, b.Of.As.Gives, given[b.Of], true)));
        return [.. all];
    }

    /// <summary>Returns each view that a value of type <paramref name="type"/> leads to, through what its views show, with where it may point. What lies behind a view that only reads is only read.</summary>
    IEnumerable<Reach> Reached(int of, Ty type, Origin from, bool writes, int deep = 0) {
        foreach (var (view, open) in Seen(type)) {
            var kept = view with { Writes = view.Writes && writes };
            yield return new(of, deep, kept, open, from);
            if (open || !Views(view.Of)) continue;
            var inner = new Origin { Out = from.Out };
            foreach (var b in from.All) inner.Add(In(b));
            foreach (var deeper in Reached(of, view.Of, inner, kept.Writes, deep + 1)) yield return deeper;
        }
    }

    /// <summary>
    /// Returns the union of origins that a view in a value of type <paramref name="to"/> may have if a call made the value from the views that it
    /// <paramref name="reached"/>. Beside those a call has text and constants, in which nothing is stored, and what it <paramref name="takes"/> from a source.
    /// </summary>
    static Origin Given(IEnumerable<Reach> reached, Ty to, bool takes, Invoke? call = null) {
        var all = new Origin { Out = takes };
        foreach (var r in reached.Where(r => Goes(r, to, call))) {
            all.Add(r.At);
        }
        return all;
    }

    /// <summary>Whether what <paramref name="r"/> reaches can lie in a value of type <paramref name="to"/> after <paramref name="call"/>. A block knows what a type is that is left open here, and may take it apart.</summary>
    static bool Goes(Reach r, Ty to, Invoke? call) => Seen(to).Any(t => r.Open || t.Open ? call?.Callee is Callee.Given || r.Open && t.Open && Alike(r.View.Of, t.View.Of) : (r.View.Writes || !t.View.Writes) && Fits(r.View, t.View));

    /// <summary>
    /// Whether the view <paramref name="to"/> can be made from <paramref name="view"/>: a part of it, or an array inside what it shows. Its elements keep
    /// their type, since only an address can make others of them, and who takes one answers for how long it holds (<c>spec/lang.md §11</c>).
    /// </summary>
    static bool Fits(Shows view, Shows to) => (!view.One || to.One) && Alike(view.Of, to.Of) || Facts.Of(view.Of).Holds(to.Of, to.One);

    /// <summary>The types of what lies inside a value of type <paramref name="type"/>, however deep, and whether it lies there in a row, as a view shows it.</summary>
    static IEnumerable<(Ty Type, bool InRow)> Inside(Ty type) => (type switch {
        Ty.Array a => [(a.Element, true)], Ty.Population p => [(p.Element, true)], Ty.Maybe m => [(m.Of, false)],
        Ty.Record r => r.Members.Select(m => (m.Type, false)), Ty.Enum e => e.Values.Where(v => v.Of is not null).Select(v => (v.Of!, false)),
        _ => Enumerable.Empty<(Ty, bool)>(),
    }).SelectMany(at => Inside(at.Item1).Prepend(at));

    /// <summary>Whether a view of the one can show the other. Limits of numbers, and whether views inside may write, do not count.</summary>
    static bool Alike(Ty a, Ty b) => (a, b) switch {
        (Ty.Plain x, Ty.Plain y) => x.Type == y.Type,
        (Ty.View x, Ty.View y) => Alike(x.Element, y.Element),
        (Ty.Array x, Ty.Array y) => Alike(x.Element, y.Element),
        (Ty.Maybe x, Ty.Maybe y) => Alike(x.Of, y.Of),
        (Ty.Record x, Ty.Record y) => x.Name == y.Name && x.Of.Count == y.Of.Count && x.Of.Zip(y.Of).All(of => Alike(of.First, of.Second)),
        (Ty.Enum x, Ty.Enum y) => x.Name == y.Name && (!x.Optional || Alike(x.Some.Of!, y.Some.Of!)),
        (Ty.Open x, Ty.Open y) => x.At == y.At,
        _ => a == b,
    };

    Origin Points(Expr e) {
        var o = new Origin();
        switch (e) {
            case Buffer b:
                o.Own.Add(b);
                inside?.Add(b);
                break;
            case Read r:
                return Of(r.Place.Root);
            case Retyped r:
                return Points(r.A);
            case HeldPlace h:
                return Points(h.Address);
            case Advance a:
                return Points(a.From);
            case Vouched v:
                return Points(v.At);
            case Pick p:
                return Points(p.From);
            case Sequence q:
                return Points(q.Then);
            case Choose c:
                o.Add(Points(c.A));
                o.Add(Points(c.B));
                break;
            case Build b:
                foreach (var part in b.Parts.Where(p => Views(p.Type) || p.Type.Pir?.Kind == Kind.Ptr)) {
                    o.Add(Points(part));
                }
                break;
            case Filled { Holds: { } part }:
                return Points(part);
            case Taken t when Views(t.Type):
                return Points(t.From);
            case MemoryRead m when Views(m.Type): {
                var from = Points(m.At);
                foreach (var b in from.All) {
                    o.Add(In(b));
                }
                o.Out |= from.Out;
                break;
            }
            // `room([T; n], &from, had)` begins with the elements of `had`, and may lie where that lay.
            case Invoke { Callee: Callee.Pointer { External.Name: "room'resize" } } i:
                o.Add(Points(i.Args[2]));
                o.Out = true;
                break;
            case Invoke i when Views(i.Type):
                var keeps = Keeps(i.Callee);
                return Given(Reached(i, true).Where(r => keeps(r, KeptView.Result, 0)), i.Type, Takes(i), i);
            default:
                o.Out = true;
                break;
        }
        return o;
    }

    /// <summary>Whether <paramref name="is"/> holds of an expression or of any part of it.</summary>
    internal static bool Within(Expr e, Func<Expr, bool> @is) => @is(e) || Children(e).Any(part => Within(part, @is));

    internal static IEnumerable<Expr> Children(Expr e) => e switch {
        Operate x => [x.A, x.B], Apply x => [x.A], Comparison x => [x.A, x.B], Logic x => [x.A, x.B], Lanewise x => [x.Each], Choose x => [x.Condition, x.A, x.B], Limit x => [x.X, x.Low, x.High],
        Cast x => [x.A], Build x => x.Parts, Pick x => [x.From], TableRead x => [x.At], MemoryRead x => [x.At], Sequence x => [x.Then], Vouched x => [x.At], Retyped x => [x.A], Limbs x => [x.Of], HeldPlace x => [x.Address], Filled { Holds: { } held } => [held], Taken x => [x.From],
        AtomicUpdate x => x.Expected is null ? [x.At, x.Operand] : [x.At, x.Expected, x.Operand], Advance x => [x.From, x.By], WideProduct x => [x.A, x.B], ShaStep x => x.Words,
        ChecksumStep x => [x.State, x.Word], Hashed x => x.Seed is null ? [x.A] : [x.A, x.Seed], DepositStep x => [x.Bits, x.Mask], Draw x => [x.Index],
        ProcessorQuery x => [x.Leaf, x.Subleaf], CarryStep x => [x.A, x.B, x.In], Corner x => [x.At], Shading x => x.Args, Invoke x => x.Args, _ => [],
    };
}
