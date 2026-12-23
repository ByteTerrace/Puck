namespace Puck.Compiler;

/// <summary>
/// Detects uses of references into enum or optional payloads after a possible write to the enclosing type.
/// </summary>
/// <remarks>
/// A write can replace the active variant and reinterpret the payload bytes. Invalidation is tracked
/// conservatively by enclosing type rather than by index, including calls taking writable storage that
/// may contain that type. Invalidated bindings are unioned at control-flow joins and iterated to a
/// fixed point across loops (Kildall, 1973).
/// </remarks>
sealed class HeldPlaces {
    Dictionary<Variable, HashSet<HeldPlace>> holds = [];
    readonly Action<Span, HeldPlace, string> refuse;
    readonly HashSet<Span> told = [];
    /// <summary>Variables currently invalidated; null on unreachable paths.</summary>
    HashSet<Variable>? ended = [];
    /// <summary>Invalidated sets collected at <c>break</c> and <c>continue</c> edges of the enclosing loop.</summary>
    (List<HashSet<Variable>> Out, List<HashSet<Variable>> Next) loop = ([], []);

    HeldPlaces(Action<Span, HeldPlace, string> refuse) => this.refuse = refuse;

    /// <summary>Checks <paramref name="f"/> for uses of payload references invalidated by writes to the enclosing enum or optional type.</summary>
    /// <param name="refuse">Callback invoked with the invalid use span, the originating payload binding, and the variable name (empty for aliasing calls).</param>
    public static void Check(FunctionSymbol f, Action<Span, HeldPlace, string> refuse) => new HeldPlaces(refuse).All(f.Body);

    static HashSet<Variable>? Join(HashSet<Variable>? a, HashSet<Variable>? b) => a is null ? b : b is null ? a : [.. a, .. b];

    /// <summary>Where a block for a behaviour ends for one call, to run again for the next; null outside one.</summary>
    List<HashSet<Variable>>? again;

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
            // What has ended is known of a script that runs. On its way to the place where it stood it has done nothing, and there each reference is new.
            case Branch { Guards: true } b:
                All(b.Then);
                break;
            case Branch { Resumes: true } b:
                var ran = ended;
                ended = [];
                All(b.Then);
                ended = Join(ended, ran);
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
                if (ended is not null) again?.Add(ended);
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
                Look(w.At);  // The value may have invalidated the destination before the store.
                Written(w.Type);
                break;
        }
    }

    void Either(Action a, Action b) {
        var before = ended is null ? null : new HashSet<Variable>(ended);
        var held = new Dictionary<Variable, HashSet<HeldPlace>>(holds);
        a();
        ((var one, ended), (var first, holds)) = ((ended, before), (holds, held));
        b();
        ended = Join(one, ended);
        // What an `if`, an `else` or a `match` gives is stored on each way, from another place.
        foreach (var (v, from) in first) holds[v] = holds.TryGetValue(v, out var others) && others != from ? [.. from, .. others] : from;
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

    /// <summary>Walks an expression in evaluation order, reporting invalidated reads and aliasing calls.</summary>
    void Look(Expr e) {
        switch (e) {
            case Read { Place.Root: var v, At: var at } when ended?.Contains(v) == true:
                // A name that the compiler keeps something under stands nowhere in the source.
                var held = holds[v].First();
                if (told.Add(at ?? held.Span)) {
                    refuse(at ?? held.Span, held, at is null ? "" : $"`{v.Name}`");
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
        // Reference and view arguments stay live until all argument expressions finish evaluating.
        foreach (var arg in call.Args.Where(a => a.Type is Ty.Ref or Ty.View)) {
            Look(arg);
        }
        var writable = call.Args.SelectMany(a => (a.Type is Ty.Owner o ? [o] : a.Type.Views.Where(v => v.Writes).Select(v => v.Of)).Select(t => (Arg: a, Type: t))).ToList();
        foreach (var arg in call.Args.Where(a => a.Type is Ty.Ref)) {
            // Passing a payload reference alongside writable storage of the same enum type lets the call overwrite it.
            if (From(arg).FirstOrDefault(h => writable.Any(w => w.Arg != arg && May(w.Type, h.Of))) is { } held && told.Add(Named(arg) ?? held.Span)) {
                refuse(Named(arg) ?? held.Span, held, "");
            }
        }
        foreach (var (_, type) in writable) {
            Written(type);
        }
        if (call.Args.OfType<Handed>().ToList() is { Count: > 0 } blocks) {
            // The function runs its blocks as often and in the order that it likes, so they are one loop together.
            var outer = again;
            Turns(() => {
                again = loop.Next;
                var begun = ended!;
                foreach (var h in blocks) {
                    ended = [.. begun];
                    All(h.Body);
                    if (ended is not null) loop.Next.Add(ended);
                }
                ended = null;  // Where each block ends, the next turn begins.
            });
            again = outer;
        }
        if (call.Callee is Callee.Given || call.Args.Any(a => a is Handed { On: not null })) {
            // What this function was given is a block of its caller, which may write whatever a parameter here refers to. It removes no member of a population that it handed over (T036).
            ended?.UnionWith(holds.Where(h => h.Value.Any(p => p.Of is Ty.Enum)).Select(h => h.Key));
        }
        if (call.Writes is { } own) {
            Written(own);
        }
    }

    static Span? Named(Expr e) => e is Read { At: { } at } ? at : Escapes.Children(e).Select(Named).FirstOrDefault(s => s is not null);

    /// <summary>Returns all payload bindings from which an address expression may originate.</summary>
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

    /// <summary>Returns whether an enum or a population of type <paramref name="of"/> can reside anywhere inside <paramref name="type"/>.</summary>
    internal static bool May(Ty type, Ty of) => type == of || type switch {
        Ty.Array a => May(a.Element, of),
        Ty.Population p => May(p.Element, of),
        Ty.View v => May(v.Element, of),
        Ty.Record r => r.Members.Any(m => May(m.Type, of)),
        Ty.Enum e => e.Values.Any(v => v.Of is not null && May(v.Of, of)),
        // What another module does with its state can reach the states of others again.
        Ty.Owner => of is Ty.Population { Home.Length: > 0 },
        _ => false,
    };
}
