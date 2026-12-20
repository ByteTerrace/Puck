using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// A function's own buffers end with it, so no view of one outlives it (spec/lang.md §11): none is returned, stored in a place that is not the function's, or
/// given to a call that could store it in one. It follows which buffers each name may point into and which each buffer holds views of, whatever the
/// order of the statements (Andersen's inclusion of sets, 1994, inside one function). A place has one origin (<see cref="Ty.IsPlace"/>), so a store through it
/// reaches what it says; and a call is taken to store whatever it is given wherever it may, so nothing about this stands in an interface.
/// </summary>
sealed class Escapes {
    /// <summary>What an address may point into: buffers of the function, each by itself and never by its size, and whether anything else.</summary>
    sealed class Origin {
        public HashSet<Buffer> Own { get; } = new(ReferenceEqualityComparer.Instance);
        public bool Out { get; set; }

        /// <summary>Takes in another, and says whether that was news.</summary>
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

    /// <param name="refuse">Told the statement or the call at which a view of a buffer gets out, and how.</param>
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
                    Put(Points(w.Value), Points(w.At), w, "this keeps a view of a buffer that ends with the function, in a place that does not");
                }
                break;
        }
    }

    /// <summary>Stores views where an address points: what is the function's own goes only into what is.</summary>
    void Put(Origin what, Origin where, object at, string problem) {
        if (checking && what.Own.Count > 0 && where.Out) {
            refuse(at, problem);
        }
        foreach (var b in where.Own) {
            changed |= In(b).Add(what);
        }
    }

    static bool Views(Ty type) => type.HoldsView || type is Ty.Ref or Ty.Maybe { Of.HoldsView: true };

    /// <summary>Every call in an expression: each may store what it is given in every writable place it is given.</summary>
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
        foreach (var a in call.Args.Where(a => a.Type is Ty.Ref { Target.HoldsView: true } or Ty.View { Writes: true, Element.HoldsView: true })) {
            Put(Given(call, OnlyWrites(a.Type is Ty.Ref r ? r.Target : ((Ty.View)a.Type).Element)), Points(a), call, "this call may keep a view of a buffer of this function in a place that outlives it; give it a place of the function's own, or the buffer by itself");
        }
    }

    /// <summary>What a call may store or give back: the views it is given, the arrays in the places it is given, and what those places hold.</summary>
    /// <param name="writes">Whether it is stored where only views that write stand. One that only reads never becomes such a view.</param>
    Origin Given(Invoke call, bool writes = false) {
        var all = new Origin();
        foreach (var a in call.Args.Where(a => Views(a.Type))) {
            var origin = Points(a);
            var element = a.Type is Ty.Ref r ? r.Target : (a.Type as Ty.View)?.Element;
            // A view of plain elements is kept as it is. Of a place that holds views, only an array in it gives a view that can be.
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

    internal static IEnumerable<Expr> Children(Expr e) => e switch {
        Operate x => [x.A, x.B], Apply x => [x.A], Comparison x => [x.A, x.B], Logic x => [x.A, x.B], Choose x => [x.Condition, x.A, x.B], Limit x => [x.X, x.Low, x.High],
        Cast x => [x.A], Build x => x.Parts, Pick x => [x.From], TableRead x => [x.At], MemoryRead x => [x.At], Sequence x => [x.Then], Vouched x => [x.At], Retyped x => [x.A], HeldPlace x => [x.Address], Filled { Holds: { } held } => [held], Taken x => [x.From],
        AtomicUpdate x => x.Expected is null ? [x.At, x.Operand] : [x.At, x.Expected, x.Operand], Advance x => [x.From, x.By], WideProduct x => [x.A, x.B], ShaStep x => x.Words,
        ChecksumStep x => [x.State, x.Word], Draw x => [x.At],
        ProcessorQuery x => [x.Leaf, x.Subleaf], CarryStep x => [x.A, x.B, x.In], Corner x => [x.At], Shading x => x.Args, Invoke x => x.Args, _ => [],
    };
}
