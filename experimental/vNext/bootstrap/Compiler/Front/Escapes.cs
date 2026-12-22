using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Checks that views pointing into a function's local stack buffers do not escape that function.
/// </summary>
/// <remarks>
/// Uses flow-insensitive inclusion-based points-to analysis within one function (Andersen, 1994) to track
/// which local buffers each variable and buffer may reference. A buffer that holds views has an origin for what
/// they show, and so on down, however deep views lie in what views show. A call is assumed to return, and to store
/// wherever it can write, any view that its arguments reach and whose type fits, so no escape summary is needed in interfaces.
/// </remarks>
sealed class Escapes {
    /// <summary>Set of local buffers an expression may point into, distinguished by instance rather than size, plus whether it may point outside.</summary>
    sealed class Origin {
        public HashSet<Buffer> Own { get; } = new(ReferenceEqualityComparer.Instance);
        public bool Out { get; set; }

        /// <summary>Merges <paramref name="o"/> into this origin and returns whether the set grew.</summary>
        public bool Add(Origin o) {
            var before = (Own.Count, Out);
            Own.UnionWith(o.Own);
            Out |= o.Out;
            return before != (Own.Count, Out);
        }
    }

    readonly Dictionary<Variable, Origin> names = [];
    readonly Dictionary<Buffer, Origin> held = new(ReferenceEqualityComparer.Instance);
    readonly Action<object, string> refuse;
    bool changed, checking;

    Escapes(Action<object, string> refuse) => this.refuse = refuse;

    /// <summary>Checks that no view referencing a local stack buffer escapes <paramref name="f"/>.</summary>
    /// <param name="refuse">Callback invoked with the offending statement or call node and reason when a local buffer view escapes.</param>
    public static void Check(FunctionSymbol f, Action<object, string> refuse) {
        var e = new Escapes(refuse);
        foreach (var p in f.Parameters) {
            e.Of(p).Out = true;
        }
        do {
            e.changed = false;
            e.All(f.Body);
        } while (e.changed);
        e.checking = true;
        e.All(f.Body);
    }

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
                if (gives is not null) {
                    // The block hands it to the function that runs it, so it may show a buffer from around the block, and none of its own.
                    if (Views(value.Type)) gives.Add(Points(value));
                } else if (checking && Views(value.Type) && Points(value).Own.Count > 0) {
                    refuse(leave, "this is a view of a buffer that ends with the function");
                }
                break;
            case MemoryWrite w:
                Calls(w.At);
                Calls(w.Value);
                if (w.Type.HoldsView) {
                    Put(Points(w.Value), Points(w.At), w, "Stores a view of a local stack buffer into storage that outlives this function");
                }
                break;
        }
    }

    /// <summary>
    /// Walks a block for a behaviour. It becomes a function of its own, so its buffers end with each run: no view of one may be left in a variable or
    /// a buffer from around it, or in what it gives. What it is given to read in its place may be a buffer of the function that runs it, and is so taken.
    /// A value with views comes from what the call <paramref name="reached"/>.
    /// </summary>
    /// <returns>Where the views in what the block gives may point.</returns>
    Origin Block(Handed h, bool takes, IReadOnlyList<(Shows View, Origin At)> reached) {
        var outer = (inside, gives);
        inside = new HashSet<Buffer>(ReferenceEqualityComparer.Instance);
        gives = new Origin();
        foreach (var v in h.Takes.Where(v => Views(v.Type))) {
            if (v.Type is not Ty.View { One: true }) {
                changed |= Of(v).Add(Given(reached, v.Type, takes));
                continue;
            }
            if (Of(v).Own.Count == 0) Of(v).Own.Add(new Buffer(0));
            inside.UnionWith(Of(v).Own);
        }
        All(h.Body);
        if (checking && inside.Count > 0 && (gives.Own.Overlaps(inside)
            || h.Around.Any(v => Of(v).Own.Overlaps(inside)) || held.Any(b => !inside.Contains(b.Key) && b.Value.Own.Overlaps(inside)))) {
            refuse(h, "this is a view of a buffer that ends with the block");
        }
        outer.inside?.UnionWith(inside);
        gives.Own.ExceptWith(inside);
        var made = given.TryGetValue(h, out var known) ? known : given[h] = new Origin();
        changed |= made.Add(gives);
        (inside, gives) = outer;
        return made;
    }

    /// <summary>Where the views in what each block gives may point, and that of the block that is being walked; null outside one.</summary>
    readonly Dictionary<Handed, Origin> given = new(ReferenceEqualityComparer.Instance);
    Origin? gives;

    /// <summary>The buffers made in the block that is being walked; null outside one.</summary>
    HashSet<Buffer>? inside;

    /// <summary>Records views stored at <paramref name="where"/>, reporting an escape if local views reach caller-visible storage.</summary>
    void Put(Origin what, Origin where, object at, string problem) {
        if (checking && what.Own.Count > 0 && where.Out) {
            refuse(at, problem);
        }
        foreach (var b in where.Own) {
            changed |= In(b).Add(what);
        }
    }

    static bool Views(Ty type) => type.Views.Any();

    /// <summary>Checks every call in <paramref name="e"/> under the assumption that each call may store passed views into its writable arguments.</summary>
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
        const string Kept = "Call may store a view of a local stack buffer into storage that outlives this function";
        var (takes, reached) = (Takes(call), call.Args.SelectMany(a => Reached(a.Type, Points(a), true)).ToList());
        foreach (var h in call.Args.OfType<Handed>()) {
            // What one block gives, the function can hand to another, which a later turn of the walk sees.
            var made = Block(h, takes, [.. reached, .. call.Args.OfType<Handed>().Where(given.ContainsKey).SelectMany(b => Reached(b.As.Gives, given[b], true))]);
            reached.AddRange(Reached(h.As.Gives, made, true));
        }
        foreach (var (view, origin) in reached.Where(r => r.View is { Writes: true, Of.HoldsView: true })) {
            Put(Given(reached, view.Of, takes), origin, call, Kept);
        }
        // With a source the call can make room, which outlives this function too, and leave it in what it gives or writes.
        if (checking && takes) {
            foreach (var of in Shown(call.Type).Concat(reached.Where(r => r.View.Writes).SelectMany(r => Shown(r.View.Of))).Distinct()) {
                Put(Given(reached, of, takes), new Origin { Out = true }, call, Kept);
            }
        }
    }

    /// <summary>Whether code that is given a value of type <paramref name="type"/> can take memory with it: it holds an address, as a source does.</summary>
    static bool Takes(Invoke call) => call.Args.Any(a => Takes(a.Type));
    static bool Takes(Ty type) => type == Ty.Ptr || type == Ty.Host || type.Views.Any(v => Takes(v.Of)) || type switch {
        Ty.Record r => r.Members.Any(m => m.Type is not Ty.View && Takes(m.Type)), Ty.Array a => Takes(a.Element), Ty.Maybe m => Takes(m.Of), _ => false,
    };

    /// <summary>The types that hold views and that the views in a value of type <paramref name="type"/> show, however deep.</summary>
    static IEnumerable<Ty> Shown(Ty type) => type.Views.Where(v => v.Of.HoldsView).SelectMany(v => Shown(v.Of).Prepend(v.Of));

    /// <summary>Returns each view that a value of type <paramref name="type"/> leads to, through what its views show, with where it may point. What lies behind a view that only reads is only read.</summary>
    IEnumerable<(Shows View, Origin At)> Reached(Ty type, Origin from, bool writes) {
        foreach (var view in type.Views) {
            var kept = view with { Writes = view.Writes && writes };
            yield return (kept, from);
            if (!view.Of.HoldsView) continue;
            var inner = new Origin { Out = from.Out };
            foreach (var b in from.Own) inner.Add(In(b));
            foreach (var deeper in Reached(view.Of, inner, kept.Writes)) yield return deeper;
        }
    }

    /// <summary>
    /// Returns the union of origins that a view in a value of type <paramref name="to"/> may have if a call made the value from the views that it
    /// <paramref name="reached"/>. Beside those a call has text and constants, in which nothing is stored, and what it <paramref name="takes"/> from a source.
    /// </summary>
    static Origin Given(IEnumerable<(Shows View, Origin At)> reached, Ty to, bool takes) {
        var all = new Origin { Out = takes };
        foreach (var (view, origin) in reached.Where(r => to.Views.Any(t => (r.View.Writes || !t.Writes) && Fits(r.View, t)))) {
            all.Add(origin);
        }
        return all;
    }

    /// <summary>
    /// Whether the view <paramref name="to"/> can be made from <paramref name="view"/>: a part of it, or an array inside what it shows. Its elements keep
    /// their type, since only an address can make others of them, and who takes one answers for how long it holds (<c>spec/lang.md §11</c>).
    /// </summary>
    static bool Fits(Shows view, Shows to) => (!view.One || to.One) && Alike(view.Of, to.Of) || Inside(view.Of).Any(at => (to.One || at.InRow) && Alike(at.Type, to.Of));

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
                foreach (var part in b.Parts.Where(p => p.Type.HoldsView || p.Type.Pir?.Kind == Kind.Ptr)) {
                    o.Add(Points(part));
                }
                break;
            case MemoryRead { Type.HoldsView: true } m: {
                var from = Points(m.At);
                foreach (var b in from.Own) {
                    o.Add(In(b));
                }
                o.Out |= from.Out;
                break;
            }
            case Invoke i when Views(i.Type):
                return Given(i.Args.SelectMany(a => Reached(a.Type, Points(a), true)).Concat(i.Args.OfType<Handed>().Where(given.ContainsKey).SelectMany(h => Reached(h.As.Gives, given[h], true))), i.Type, Takes(i));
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
