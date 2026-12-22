using Puck.Formats;

namespace Puck.Compiler;

// Start values for what stays in its place (spec/lang.md §6): `camps[i] = Camp()` puts a struct with arrays back as it began, and `camps = Camp()`
// every element of an array. Nothing is made beside it first: the place is zeroed, then what begins with something else is written, then what the
// line gives. A script in it stops and a name is nobody's, since both begin as zeros. A population in it is emptied (`Blank`).
public sealed partial class Checker {
    /// <summary>Writes to a place at an address, once its bytes are zero.</summary>
    delegate IEnumerable<Statement> Writes(Expr at);

    /// <summary>The longest list of start values that an assignment writes out one by one.</summary>
    const int MostListed = 256;

    /// <summary>
    /// Checks an assignment of a start value to a place that is not copied, or of one value to every element of an array. Returns null in
    /// <c>Taken</c> where <paramref name="right"/> is neither, so that it is a copy.
    /// </summary>
    (bool Taken, Statement? Made) Afresh(MemoryRead place, Syntax left, Syntax right) {
        var held = place.Type is Ty.Array array ? array.Flat.Element : place.Type;
        if (place.Type is not (Ty.Array or Ty.Record) || held.IsBroken || !(Makes(right, held) || place.Type is Ty.Array && !held.InPlace && One(right, held))) {
            return (false, null);
        }
        if (place.Type.IsOpen) {
            Unsized(place.Type, left.Span, left.Span);
            return (true, null);
        }
        var (store, at) = Keep(new Retyped(Ty.Ptr, place.At));
        var code = new List<Statement> { store };
        var (said, member, since) = (wrongs, place.Of is null ? null : sought, Moves);
        if (Started(right, place.Type, code) is not { } writes || wrongs != said) {
            return (true, null);
        }
        if (member is var (asked, population, of, id) && Changed(of, since)) {
            // Working out what the line gives may have removed the member.
            ahead!.AddRange(code);
            code.Clear();
            Fail(Lives(asked, population, of, id));
        }
        flow.Wrote(SpotOf(place.At), place.Type);
        code.AddRange(Blank(right, at, place.Type));
        code.AddRange(writes(at));
        adds.Add(place.Type);
        removes.Add(place.Type);
        return (true, new Do(new Sequence(code.ToArray(), Constant(Ty.U32, 0))) { Overwrites = place.Type });

        // One value that fits an element, and is no view or list of them.
        bool One(Syntax s, Ty type) => s.Kind is not (SyntaxKind.List or SyntaxKind.Text) && Quiet() is var quiet && quiet.Fit(s, type) is { Type.IsUnknown: false } && !quiet.diagnostics.Any;
    }

    /// <summary>Whether <paramref name="s"/> makes a struct by its name, with its members or with none.</summary>
    bool Makes(Syntax s, Ty type) => type is Ty.Record r && s is { Kind: SyntaxKind.Invoke, Nodes: [var callee, ..] } && !AtAddress(s, r)
        && (OpenNamed(callee) is (Ty.Record open, _, _) ? open.Name == r.Name && open.Home == r.Home : callee.Kind is SyntaxKind.Name or SyntaxKind.Select && Quiet().TypeCalled(callee) == type);

    /// <summary>Clears <paramref name="bytes"/> bytes.</summary>
    IEnumerable<Statement> Zeroed(Expr at, long bytes) {
        static Expr Zero(Ty type) => new Literal(type, new UInt128[type.Pir!.Lanes]) { Range = Range.Exactly(0) };
        var looped = bytes > Unrolled ? bytes & ~15L : 0;
        if (looped > 0) {
            var counter = Counter();
            yield return new Count(counter.Root, Constant(Ty.U32, 0), Constant(Ty.U32, looped / 16), looped / 16, new[] { new MemoryWrite(Ty.Words, new Advance(at, new Read(counter), 16), Zero(Ty.Words)) });
        }
        foreach (var w in Words(looped, bytes, 16)) {
            yield return new MemoryWrite(w.Type, Past(at, w.At), Zero(w.Type));
        }
    }

    /// <summary>What writes the value <paramref name="s"/> into a place of <paramref name="type"/>, where <paramref name="first"/> takes what is worked out before anything is written. Null after a message.</summary>
    Writes? Started(Syntax s, Ty type, List<Statement> first) {
        if (type is Ty.Array array) {
            if (s.Kind is not (SyntaxKind.List or SyntaxKind.Text) && Entire(Quiet().Bind(s, type)) is not null) return Carried();
            var (element, count) = array.Flat;
            return Started(s, element, first) is { } each ? at => Turned(at, element, count, each) : null;
        }
        if (type is Ty.Population) {
            Error("T048", s.Span, new("A population starts without members") { Help = "Add them after this line, with `add(...)`." }, Stand(s.Span, "0"));
            return null;
        }
        if (type is not Ty.Record { InPlace: true } r) {
            return Worked(s, type) is { } value ? at => [new MemoryWrite(type, at, value)] : null;
        }
        if (s is not { Kind: SyntaxKind.Invoke } || s.Nodes[0] is var callee && OpenNamed(callee) is null && Quiet().TypeCalled(callee) != type) {
            return Carried();
        }
        TypeNoted(callee.Kind == SyntaxKind.Select ? callee.Token(TokenKind.Name)!.Value.Span : callee.Span, r);
        var given = new Writes?[r.Members.Count];
        var values = new Expr?[r.Members.Count];
        var bad = false;
        if (!Members(s, r, (a, i) => given[i] is null, (a, i) => {
            var member = r.Members[i].Type;
            values[i] = member.InPlace ? null : Worked(a.Value, member);
            given[i] = values[i] is { } value ? at => [new MemoryWrite(member, at, value)] : member.InPlace ? Started(a.Value, member, first) : null;
            bad |= given[i] is null;
        }) || bad) {
            return null;
        }
        var missing = r.Members.Where((m, i) => given[i] is null && m.Start is null && !(m.Type.InPlace ? m.Type.CanStart : m.Type.Begins)).ToList();
        if (missing.Count > 0) {
            Lacking(s, r, missing, $", or give {(missing.Count == 1 ? "it" : "them")} a default in `{r}`");
            return null;
        }
        if (r.Members.FirstOrDefault(m => m.Start is { } start && m.Type is Ty.Array of && start.Count > of.Flat.Element.Leaves.Count() && of.Flat.Count > MostListed) is { } long_) {
            Error("T011", s.Span, new($"`{long_.Name}` of `{r}` begins with a list of more than {MostListed} values") {
                Help = $"Keep the list in a constant, and assign it to `{long_.Name}`.",
            }, Stand(s.Span, $"{r}(null)"));
            return null;
        }
        if (ArgumentsOf(s).Count == 0 && r.Failing(true) is { } wrong) {
            Error("R021", s.Span, new($"The start values of `{r}` do not satisfy `{wrong.Said}`") { Help = "Give its members defaults that do." }, Stand(s.Span, $"{r}(null)"));
            return null;
        }
        // What the line gives has to satisfy what the struct says, beside what begins.
        Expr Of(int i) => values[i] ?? Began(r.Members[i].Type, new(r.Members[i].Start ?? r.Members[i].Type.Starts));
        if (r.Facts.FirstOrDefault(f => !Holds(f, i => Of(i))) is { } fact) {
            Broken(s.Span, r, fact, null, Stand(s.Span, $"{r with { Of = [] }}()"));
            return null;
        }
        var offsets = Measure.Struct((StructType)r.InMemory(), LayoutRule.State).Offsets;
        return at => r.Members.SelectMany((m, i) => (given[i] ?? Beginning(m.Type, m.Start))(To(at, r, i, offsets[i])));

        // A copy of a value that lies somewhere. It is taken before the place is zeroed, since it may lie in there.
        Writes? Carried() {
            var (store, room) = Keep(new Buffer((int)Bytes(type)));
            first.Add(store);
            if (Copied(new MemoryRead(type, room) { Viewed = true }, s, s) is not { } copied) return null;
            first.Add(copied);
            return at => Moved(at, room, Bytes(type));
        }

        Expr? Worked(Syntax s, Ty type) {
            var value = Unwrapped(() => Fit(s, type));
            if (value.Type.IsUnknown) return null;
            var (store, kept) = Keep(value);
            first.Add(store);
            return kept;
        }
    }

    /// <summary>What writes the start value of <paramref name="type"/> where it is not zero.</summary>
    static Writes Beginning(Ty type, Seq<Seq<UInt128>>? start) {
        static bool Nothing(IEnumerable<Seq<UInt128>> leaves) => leaves.All(l => l.All(x => x == 0));
        if (type is Ty.Array array) {
            var (element, count) = array.Flat;
            var per = element.Leaves.Count();
            if (start is { } all && all.Count > per) {
                return at => Enumerable.Range(0, count).SelectMany(k => Beginning(element, all.Skip(k * per).Take(per).ToArray())(Stepped(at, Constant(Ty.U64, k), new Ty.View(element, true))));
            }
            if (start is { } one ? Nothing(one) : !element.BeginsApart) {
                return _ => [];
            }
            var each = Beginning(element, start);
            return at => Turned(at, element, count, each);
        }
        if (start is null && type is Ty.Record { InPlace: true } r) {
            var offsets = Measure.Struct((StructType)r.InMemory(), LayoutRule.State).Offsets;
            return at => r.Members.SelectMany((m, i) => Beginning(m.Type, m.Start)(To(at, r, i, offsets[i])));
        }
        if (type is Ty.Population) return _ => [];
        if (type is Ty.Record { HoldsView: true } viewed) {
            // A view has no literal, and begins as zeros: the members beside it are written one by one.
            var offsets = Measure.Struct((StructType)viewed.InMemory(), LayoutRule.State).Offsets;
            var all = new Queue<Seq<UInt128>>(start ?? type.Starts);
            Writes[] each = [.. viewed.Members.Select(m => Beginning(m.Type, m.Type.Leaves.Select(_ => all.Dequeue()).ToArray()))];
            return at => viewed.Members.SelectMany((m, i) => each[i](To(at, viewed, i, offsets[i])));
        }
        Seq<UInt128>[] leaves = [.. start ?? type.Starts];
        return Nothing(leaves) ? _ => [] : at => [new MemoryWrite(type, at, Began(type, new(leaves)))];
    }

    /// <summary>Writes each of <paramref name="count"/> elements.</summary>
    static IEnumerable<Statement> Turned(Expr at, Ty element, int count, Writes each) {
        var i = new Variable("i", Ty.U64, VariableKind.Local, default);
        Statement[] body = [.. each(Stepped(at, new Read(Whole(i)) { Range = new(0, count - 1) }, new Ty.View(element, true)))];
        return body.Length == 0 ? [] : [new Count(i, Constant(Ty.U64, 0), Constant(Ty.U64, count), count, body)];
    }
}
