namespace Puck.Compiler;

/// <summary>
/// Where a name for what an enum holds ends (spec/lang.md §11). <c>&amp;brick[i]</c> names the struct in the room behind the number, and another
/// name written there makes other things of those bytes. So such a name ends at whatever may write an enum of that type: an assignment, or a call
/// that is given a writable place in which one may lie. The type decides and never the index. The statements are walked as they run, with the
/// names that have ended; what comes together joins both, and a loop goes round until nothing more ends (Kildall, 1973).
/// </summary>
sealed class HeldPlaces {
    readonly Dictionary<Variable, HashSet<HeldPlace>> holds = [];
    readonly Action<Span, HeldPlace, string> refuse;
    readonly HashSet<Span> told = [];
    /// <summary>The names that have ended here; null behind a leave.</summary>
    HashSet<Variable>? ended = [];
    /// <summary>What has ended where the loop around is left, and where it goes on to its next turn.</summary>
    (List<HashSet<Variable>> Out, List<HashSet<Variable>> Next) loop = ([], []);

    HeldPlaces(Action<Span, HeldPlace, string> refuse) => this.refuse = refuse;

    /// <param name="refuse">Told where a name is used that may have ended, what it was taken from, and why.</param>
    public static void Check(FunctionSymbol f, Action<Span, HeldPlace, string> refuse) => new HeldPlaces(refuse).All(f.Body);

    static HashSet<Variable>? Join(HashSet<Variable>? a, HashSet<Variable>? b) => a is null ? b : b is null ? a : [.. a, .. b];

    void All(IEnumerable<Statement> list) {
        foreach (var s in list) {
            One(s);
        }
    }

    void One(Statement s) {
        switch (s) {
            case Store x:
                Look(x.Value);
                if (From(x.Value) is { Count: > 0 } from) {
                    holds[x.Place.Root] = from;
                    ended?.Remove(x.Place.Root);
                }
                break;
            case Branch b:
                Look(b.Condition);
                Either(() => All(b.Then), () => All(b.Else));
                break;
            case Count c:
                Look(c.First);
                Look(c.Last);
                Turns(() => All(c.Body));
                break;
            case Repeat r:
                Turns(() => {
                    Look(r.Condition);
                    All(r.Body);
                });
                break;
            case Do d:
                Look(d.Call);
                if (d.Overwrites is { } type) {
                    Written(type);
                }
                break;
            case Leave l:
                if (l.Value is { } value) {
                    Look(value);
                }
                ended = null;
                break;
            case Fault:
                ended = null;
                break;
            case Break or Continue:
                if (ended is not null) {
                    (s is Break ? loop.Out : loop.Next).Add(ended);
                }
                ended = null;
                break;
            case MemoryWrite w:
                Look(w.At);
                Look(w.Value);
                Look(w.At);  // the value is written there once it is made
                Written(w.Type);
                break;
        }
    }

    void Either(Action a, Action b) {
        var before = ended is null ? null : new HashSet<Variable>(ended);
        a();
        (var one, ended) = (ended, before);
        b();
        ended = Join(one, ended);
    }

    void Turns(Action body) {
        var (around, before) = (loop, ended);
        while (before is not null) {
            (loop, ended) = (([], []), [.. before]);
            body();
            var after = loop.Next.Aggregate<HashSet<Variable>, HashSet<Variable>?>(ended, Join) is { } end ? Join(before, end)! : before;
            if (after.Count == before.Count) {
                ended = loop.Out.Aggregate<HashSet<Variable>, HashSet<Variable>?>(before, Join);
                break;
            }
            before = after;
        }
        loop = around;
    }

    /// <summary>What an expression does in its order: the names it uses, and the calls that may write.</summary>
    void Look(Expr e) {
        switch (e) {
            case Read { Place.Root: var v, At: var at } when ended?.Contains(v) == true:
                if (told.Add(at ?? default)) {
                    refuse(at ?? default, holds[v].First(), $"'{v.Name}'");
                }
                return;
            case Sequence q:
                All(q.First);
                Look(q.Then);
                return;
            case Logic l:
                Look(l.A);
                Either(() => Look(l.B), () => { });
                return;
            case Choose c:
                Look(c.Condition);
                Either(() => Look(c.A), () => Look(c.B));
                return;
        }
        foreach (var child in Escapes.Children(e)) {
            Look(child);
        }
        if (e is not Invoke call) {
            return;
        }
        // An argument that refers to a place is used once all of them are there.
        foreach (var arg in call.Args.Where(a => a.Type is Ty.Ref or Ty.View)) {
            Look(arg);
        }
        var writable = call.Args.Select(a => (Arg: a, Type: a.Type switch { Ty.Ref r => r.Target, Ty.View { Writes: true } v => v.Element, _ => null })).Where(x => x.Type is not null).ToList();
        foreach (var arg in call.Args.Where(a => a.Type is Ty.Ref)) {
            // What it names and the other argument are one memory, and the call would write under its own hands.
            if (From(arg).FirstOrDefault(h => writable.Any(w => w.Arg != arg && May(w.Type!, h.Of))) is { } held && told.Add(Named(arg) ?? held.Span)) {
                refuse(Named(arg) ?? held.Span, held, "");
            }
        }
        foreach (var (_, type) in writable) {
            Written(type!);
        }
        if (call.Writes is { } own) {
            Written(own);
        }
    }

    static Span? Named(Expr e) => e is Read { At: { } at } ? at : Escapes.Children(e).Select(Named).FirstOrDefault(s => s is not null);

    /// <summary>The places that an address comes from.</summary>
    HashSet<HeldPlace> From(Expr e) => e switch {
        HeldPlace h => [h, .. From(h.Address)],
        Read r => holds.GetValueOrDefault(r.Place.Root) ?? [],
        MemoryRead or Invoke or Comparison => [],
        Sequence q => From(q.Then),
        _ => [.. Escapes.Children(e).SelectMany(From)],
    };

    void Written(Ty type) {
        ended?.UnionWith(holds.Where(h => h.Value.Any(p => May(type, p.Of))).Select(h => h.Key));
    }

    /// <summary>Whether a value of an enum may lie in a place of this type.</summary>
    internal static bool May(Ty type, Ty.Enum of) => type == of || type switch {
        Ty.Array a => May(a.Element, of),
        Ty.View v => May(v.Element, of),
        Ty.Record r => r.Members.Any(m => May(m.Type, of)),
        Ty.Enum e => e.Values.Any(v => v.Of is not null && May(v.Of, of)),
        _ => false,
    };
}
