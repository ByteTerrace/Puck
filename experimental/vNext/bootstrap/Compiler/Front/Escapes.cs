using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Checks that views pointing into a function's local stack buffers do not escape that function.
/// </summary>
/// <remarks>
/// Uses flow-insensitive inclusion-based points-to analysis within one function (Andersen, 1994) to track
/// which local buffers each variable and buffer may reference. Because each place has a single origin
/// (<see cref="Ty.IsPlace"/>), stores update the targeted origins directly, and calls are assumed to store
/// any passed view into any writable view-containing argument so no escape summary is needed in interfaces.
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
                if (checking && Views(value.Type) && Points(value).Own.Count > 0) {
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
    /// a buffer from around it.
    /// </summary>
    void Block(Handed h) {
        var outer = inside;
        inside = new HashSet<Buffer>(ReferenceEqualityComparer.Instance);
        All(h.Body);
        if (checking && inside.Count > 0
            && (h.Around.Any(v => Of(v).Own.Overlaps(inside)) || held.Any(b => !inside.Contains(b.Key) && b.Value.Own.Overlaps(inside)))) {
            refuse(h, "this is a view of a buffer that ends with the block");
        }
        outer?.UnionWith(inside);
        inside = outer;
    }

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

    static bool Views(Ty type) => type.HoldsView || type is Ty.Ref or Ty.Maybe { Of.HoldsView: true };

    /// <summary>Checks every call in <paramref name="e"/> under the assumption that each call may store passed views into its writable arguments.</summary>
    void Calls(Expr e) {
        foreach (var child in Children(e)) {
            Calls(child);
        }
        if (e is Sequence q) {
            All(q.First);
        }
        if (e is Handed h) {
            Block(h);
        }
        if (e is not Invoke call) {
            return;
        }
        foreach (var a in call.Args.Where(a => a.Type is Ty.Ref { Target.HoldsView: true } or Ty.View { Writes: true, Element.HoldsView: true })) {
            Put(Given(call, OnlyWrites(a.Type is Ty.Ref r ? r.Target : ((Ty.View)a.Type).Element)), Points(a), call, "Call may store a view of a local stack buffer into storage that outlives this function");
        }
    }

    /// <summary>Returns the union of origins a call may return or store: passed views, arrays inside passed places, and views stored in those buffers.</summary>
    /// <param name="writes">True when the destination accepts only writable views, excluding read-only view arguments.</param>
    Origin Given(Invoke call, bool writes = false) {
        var all = new Origin();
        foreach (var a in call.Args.Where(a => Views(a.Type))) {
            var origin = Points(a);
            var element = a.Type is Ty.Ref r ? r.Target : (a.Type as Ty.View)?.Element;
            // A plain-element view keeps its own origin; a view-containing place can only expose an array inside it.
            if (!(writes && a.Type is Ty.View { Writes: false }) && (element is null || !element.HoldsView && a.Type is Ty.View || Arrays(element))) {
                all.Add(origin);
            }
            foreach (var b in origin.Own) {
                all.Add(In(b));
            }
        }
        all.Out = true;
        return all;
    }

    static bool OnlyWrites(Ty type) => type switch {
        Ty.View v => v.Writes,
        Ty.Record r => r.Members.All(m => OnlyWrites(m.Type)),
        Ty.Array a => OnlyWrites(a.Element),
        _ => !type.HoldsView,
    };

    static bool Arrays(Ty type) => type is Ty.Array || type is Ty.Record r && r.Members.Any(m => Arrays(m.Type));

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
                return Given(i);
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
