using System.Numerics;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// A <c>script</c> (<c>spec/lang.md §8</c>): code that waits. Where it stands, when it goes on and the locals that it needs then are one state field.
/// </summary>
public sealed class ScriptSymbol(string name, Syntax syntax) {
    /// <summary>Suffix of the type of the state field, which no name in a source can have.</summary>
    public const string Suffix = FunctionSymbol.Made + "script";
    /// <summary>Members of the state field: the value of the script's clock at which it goes on, and the variant that says where.</summary>
    public const string Due = Scripts.Due, At = Scripts.At;
    /// <summary>The member of a script that returns something: what it last returned, or none from its start until then.</summary>
    public const string Answer = Scripts.Answer;
    /// <summary>Variants of a script that does not run, and of one that is started and has not begun.</summary>
    public const string Idle = Scripts.Idle, Begins = Scripts.Begins;
    /// <summary>
    /// What <see cref="Due"/> holds in a struct while its script runs. No place has it: a start gives 0, and a <c>wait</c> of at least one tick in tick 1 or later
    /// gives 2 or more. It is due, so that a copy taken meanwhile goes on where the first one stood.
    /// </summary>
    public const int Runs = 1;
    /// <summary>Number of the variant of the first <c>wait</c>, and how many an enum of one byte has room for.</summary>
    public const int First = 2, Most = 256 - First;

    /// <summary>
    /// Locals that no source can name, which a <c>wait</c> inside an <c>until</c> keeps: the tick at which the wait itself is over, since the script is asked
    /// every tick there, and for a timed <c>until</c> the tick at which it ends, with how many <c>until</c>s stand around it.
    /// </summary>
    public const string Wake = FunctionSymbol.Made + "wake", Ends = FunctionSymbol.Made + "until";
    /// <summary>Whether an <c>until</c> says a time and not a condition.</summary>
    public static bool Timed(Syntax until) => until.Has("seconds") || until.Has("second") || until.Has("ticks") || until.Has("tick");

    /// <summary>The number input of a module that waits for seconds, which no source can name: the world fills it with its rate.</summary>
    public const string Rate = FunctionSymbol.Made + "rate";
    /// <summary>The most ticks per second that a world can have (<c>spec/lang.md §8</c>), and those of a module that no world has placed, as in an example.</summary>
    public const int MostRate = 50_400, UsualRate = 60;

    public string Name { get; } = name;
    public Syntax Syntax { get; } = syntax;
    /// <summary>The type of the state field, or null until <c>Checker.Shapes</c> has worked it out.</summary>
    public Ty.Record? Type { get; set; }
    public Ty.Enum Places => (Ty.Enum)Type!.Members[1].Type;
    public List<(string Name, Ty Type, Span At)> Parameters { get; } = [];
    /// <summary>What it returns, as state holds it, or <see cref="Ty.None"/>.</summary>
    public Ty Result { get; set; } = Ty.None;
    /// <summary>Whether other worlds ask for it. Then only they start it, and its answer is what it returns.</summary>
    public bool Exported => Syntax.Exported;
    /// <summary>Index of the <c>asker</c> parameter, or null for a script that one place of one world can ask.</summary>
    public int? Asker { get; set; }
    /// <summary>What its <c>where</c> says of the parameters. A start proves it. It is asked again when the script begins, since an edit can come between.</summary>
    public Seq<Fact> Facts { get; set; } = Seq<Fact>.Empty;
    /// <summary>
    /// For <c>script ride(car: &amp;Car, ...)</c>, the struct of which each has a script of its own, held as a member of the script's name, and what the
    /// script calls it. Null for a script of the module.
    /// </summary>
    public string? Of { get; } = Taken(syntax) is var (_, of, _) ? of : null;
    public string? Each { get; } = Taken(syntax) is var (each, _, _) ? each : null;
    /// <summary>For <c>script graze(id: flock.Id, sheep: &amp;Sheep, ...)</c>, the parameter that is the name of the member. It names the one population that has the script.</summary>
    public Syntax? Id { get; } = Taken(syntax) is var (_, _, id) ? id : null;
    /// <summary>How many parameters say whose script it is. A start does not give them.</summary>
    public int Skips => Of is null ? 0 : Id is null ? 1 : 2;
    static (string Name, string Of, Syntax? Id)? Taken(Syntax s) {
        var all = s.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Take(2).ToList() ?? [];
        Syntax? id = all is [{ Nodes: [.., { Kind: SyntaxKind.NamedType } named] } first, _] && named.Token(TokenKind.Dot) is not null && first.Token(TokenKind.Name) is not null ? first : null;
        return all.Skip(id is null ? 0 : 1).FirstOrDefault() is { Tree: not null } p && p.Token(TokenKind.Name) is { } n && p.Nodes is [.., { Kind: SyntaxKind.ReferenceType, Nodes: [var to] }] ? (p.TextOf(n), to.Text, id) : null;
    }
    /// <summary>How many structs with this script the state holds.</summary>
    public long Many { get; set; } = 1;
    /// <summary>The populations of which a member holds the struct, and whether all structs with this script lie in one.</summary>
    public List<FieldSymbol> Crowds { get; } = [];
    /// <summary>The one population, lying in structs of the state, of which every struct with this script is a member, or null.</summary>
    public Ty.Population? Within { get; set; }
    public bool Comes { get; set; }
    /// <summary>Draws from a source that one run of a script of a struct can take: the number of the struct stands above them in the index (<c>spec/lang.md §4</c>).</summary>
    public const int DrawBits = 16;
    public List<Stand> Stands { get; } = [];
    /// <summary>The function that runs the script from the place where it stands to its next <c>wait</c>.</summary>
    public FunctionSymbol Step { get; set; } = null!;

    /// <summary>A <c>wait</c>: the name of its variant in saves, and the locals that are kept while the script stands there.</summary>
    public sealed record Stand(Syntax Wait, string Key, IReadOnlyList<Kept> Locals);

    /// <summary>A local that is kept over a <c>wait</c>.</summary>
    /// <param name="Loop">Start of the <c>for</c> whose end this holds, or -1 for a local of the source.</param>
    /// <param name="Type">Unknown for a local that does not declare it. Then the check of the body says so.</param>
    public sealed record Kept(string Name, string Member, Span Declared, int Loop, Ty Type);

    public static bool Is(Ty type) => type is Ty.Record r && r.Name.EndsWith(Suffix, StringComparison.Ordinal);
    public static string NameOf(Ty.Record type) => type.Name[..^Suffix.Length];
}

public sealed partial class Checker {
    /// <summary>The module's scripts by name, in the order in which a tick goes on with them.</summary>
    OrderedDictionary<string, ScriptSymbol> scripts = new(StringComparer.Ordinal);

    /// <summary>Works out the state field of each script. It follows from the text and from the types that it declares, before any body is checked.</summary>
    void Shapes() {
        foreach (var s in scripts.Values.Where(s => s.Type is null)) {
            s.Type = new Ty.Record(s.Name + ScriptSymbol.Suffix, []);  // While the types that it names are worked out.
            var quiet = Quiet();
            var head = quiet.Head(s);
            s.Parameters.AddRange(head.Parameters.Select(p => (p.Name, p.Type, p.Span)));
            (s.Result, s.Asker) = (head.Result, head.Asker);
            if (s.Syntax.Child(SyntaxKind.Block) is { } body) {
                quiet.Stood(s, body);
            }
            var places = new List<Ty.Value> {
                new(ScriptSymbol.Idle, 0, Seq<string>.Empty),
                Holding(ScriptSymbol.Begins, 1, s.Parameters.Select(p => (p.Name, p.Type))),
            };
            places.AddRange(s.Stands.Take(ScriptSymbol.Most).Select((w, i) => Holding(w.Key, i + ScriptSymbol.First, w.Locals.Select(l => (l.Member, l.Type)))));
            var at = new Ty.Enum(s.Name + FunctionSymbol.Made + "at", Pir.PType.Of(Kind.U8), false, places.ToArray(), Seq<Ty.Value>.Empty, "");
            (string, Ty)[] gives = s.Result != Ty.None && !s.Result.IsBroken && Keeps(s.Result) ? [(ScriptSymbol.Answer, Ty.Enum.Perhaps(s.Result))] : [];
            s.Type = new Ty.Record(s.Name + ScriptSymbol.Suffix, [(ScriptSymbol.Due, Ty.U64), (ScriptSymbol.At, at), .. gives], "");
        }

        static Ty.Value Holding(string key, int number, IEnumerable<(string Name, Ty Type)> held) {
            var members = held.Where(h => Keeps(h.Type) && !h.Type.IsBroken).ToArray();
            if (members.Length == 0) {
                return new Ty.Value(key, number, Seq<string>.Empty);
            }
            var of = new Ty.Record(key + FunctionSymbol.Made + "kept", members, "");
            return new Ty.Value(key, number, Seq<string>.Empty) { Of = of, Start = of.Starts.ToArray() };
        }
    }

    /// <summary>What a script takes and returns, as state holds it.</summary>
    FunctionSymbol Head(ScriptSymbol s) {
        var head = new FunctionSymbol(s.Name, s.Syntax);
        foreach (var p in (s.Syntax.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []).Skip(s.Skips)) {
            if (p.Token(TokenKind.Name) is { } n && p.Nodes.Count > 0) {
                head.Parameters.Add(new Variable(p.TextOf(n), (s.Exported ? Asker(head, p) : null) ?? Stored(p.Nodes[^1], field: true), VariableKind.Parameter, n.Span));
            }
        }
        if (ResultNode(s.Syntax) is { } gives) head.Result = Stored(gives, field: true);
        return head;
    }

    /// <summary>
    /// Whether a value of this type can be kept over a <c>wait</c>. A local without a value yet is kept as it begins, so a struct that says facts has to begin
    /// as they say.
    /// </summary>
    static bool Keeps(Ty type) => type.IsKept && Unmet(type) is null;

    /// <summary>A local in scope: where its scope ends, how many loops stand around its declaration, and whether a loop needs it in any case.</summary>
    /// <param name="Loop">Start of the <c>for</c> whose end this is, or -1.</param>
    sealed record InScope(string Name, Span At, int End, int Loops, bool Always, int Loop, Func<Ty> Type);

    /// <summary>Finds the <c>wait</c>s of a script and what each keeps: the locals in scope that code after it reads, also in a later turn of a loop around it.</summary>
    void Stood(ScriptSymbol script, Syntax body) {
        var reads = new List<Syntax>();
        Names(body);
        var (scope, loops, found) = (new List<InScope>(), new List<Syntax>(), new List<(Syntax Wait, string Text, List<ScriptSymbol.Kept> Locals)>());
        foreach (var (name, type, at) in script.Parameters) {
            Add(name, at, body.Span.End, false, -1, () => type);
        }
        Look(body);
        // Where a wait of the same text comes or goes, each of them gets another key: then none is taken for its neighbour.
        foreach (var same in found.Select((w, i) => (w.Text, i)).GroupBy(x => x.Text, x => x.i).ToList()) {
            foreach (var (i, nth) in same.Select((i, nth) => (i, nth))) {
                found[i] = found[i] with { Text = $"{same.Key}_{nth + 1}_of_{same.Count()}" };
            }
        }
        script.Stands.AddRange(found.Select(w => new ScriptSymbol.Stand(w.Wait, w.Text, w.Locals)));

        void Names(Syntax s) {
            foreach (var n in s.Nodes) {
                if (n.Kind == SyntaxKind.Name && s.Kind is not (SyntaxKind.Arm or SyntaxKind.Bindings) && !(s.Kind is SyntaxKind.Invoke or SyntaxKind.Assign && n == s.Nodes[0])) {
                    reads.Add(n);
                }
                Names(n);
            }
        }
        void Add(string name, Span at, int end, bool always, int loop, Func<Ty> type) => scope.Add(new(name, at, end, loops.Count, always, loop, type));
        void Within(Action look) {
            var before = scope.Count;
            look();
            scope.RemoveRange(before, scope.Count - before);
        }
        void Look(Syntax s) {
            switch (s.Kind) {
                case SyntaxKind.Block:
                    Within(() => {
                        foreach (var n in s.Nodes) {
                            if (n.Kind is SyntaxKind.Let or SyntaxKind.Var) Declared(n, s.Span.End);
                            else Look(n);
                        }
                    });
                    break;
                case SyntaxKind.If when s.Nodes.Count > 1:
                    Within(() => {
                        if (s.Nodes[0].Kind == SyntaxKind.Let) Declared(s.Nodes[0], s.Nodes[1].Span.End);
                        Look(s.Nodes[1]);
                    });
                    foreach (var other in s.Nodes.Skip(2)) Look(other);
                    break;
                case SyntaxKind.For when s.Nodes.Count > 0 && s.Token(TokenKind.Name, 1) is { } n:
                    var (counter, stop) = Counter(s);
                    loops.Add(s);
                    Within(() => {
                        Add(s.TextOf(n), n.Span, s.Span.End, true, -1, () => counter);
                        if (stop is not null) Add(s.TextOf(n), n.Span, s.Span.End, true, s.Span.Start, () => stop);
                        Look(s.Nodes[^1]);
                    });
                    loops.RemoveAt(loops.Count - 1);
                    break;
                case SyntaxKind.While when s.Nodes.Count > 0:
                    loops.Add(s);
                    Look(s.Nodes[^1]);
                    loops.RemoveAt(loops.Count - 1);
                    break;
                case SyntaxKind.Until when s.Nodes.Count > 1:
                    // What its condition reads is read again at every wait inside, as in a loop that turns.
                    loops.Add(s);
                    Within(() => {
                        if (!scope.Exists(l => l.Name == ScriptSymbol.Wake)) Add(ScriptSymbol.Wake, Span.At(s.Span.Start), s.Nodes[1].Span.End, true, -1, () => Ty.U64);
                        if (ScriptSymbol.Timed(s)) Add(ScriptSymbol.Ends + loops.Count(o => o.Kind == SyntaxKind.Until), Span.At(s.Span.Start), s.Nodes[1].Span.End, true, -1, () => Ty.U64);
                        Look(s.Nodes[1]);
                    });
                    loops.RemoveAt(loops.Count - 1);
                    foreach (var other in s.Nodes.Skip(2)) Look(other);
                    break;
                case SyntaxKind.Match:
                    foreach (var arm in s.All(SyntaxKind.Arm)) {
                        Within(() => {
                            if (arm.Child(SyntaxKind.Bindings)?.Token(TokenKind.Name) is { } held) Add(Text(held.Span), held.Span, arm.Span.End, false, -1, () => Ty.Unknown);
                            if (arm.Child(SyntaxKind.Block) is { } then) Look(then);
                        });
                    }
                    break;
                case SyntaxKind.Wait:
                    found.Add((s, Saying(s), Held(s)));
                    break;
            }
        }
        void Declared(Syntax s, int end) {
            if (s.Child(SyntaxKind.Bindings) is { } group) {
                foreach (var n in group.Nodes.Where(n => n.Text is not ("" or "_"))) Add(n.Text, n.Span, end, false, -1, () => Ty.Unknown);
            } else if (s.Token(TokenKind.Name, 1) is { } n) {
                var typed = ResultNode(s);
                Add(s.TextOf(n), n.Span, end, false, -1, () => typed is { } t ? Stored(t, field: true) : Ty.Unknown);
            }
        }
        List<ScriptSymbol.Kept> Held(Syntax wait) {
            var (kept, members) = (new List<ScriptSymbol.Kept>(), new HashSet<string>(StringComparer.Ordinal));
            var from = wait.Has("until") ? wait.Span.Start : wait.Span.End;  // A condition is asked again whenever the script goes on.
            foreach (var l in scope) {
                bool Reads(Syntax n) => n.Text == l.Name && n.Span.Start < l.End && (n.Span.Start >= from || !Plants.Has(Plants.TurnUnkept) && loops.Skip(l.Loops).Any(o => Again(o, n)));
                if (!l.Always && !reads.Exists(Reads)) {
                    continue;
                }
                // The name says whether the end counts: an edit from `0..=n` to `0..n` would else find a counter that stands at its end.
                // A local that no source can name is kept under a name that a layout takes.
                var member = l.Loop < 0 ? l.Name.Replace(FunctionSymbol.Made, "_") : l.Name + (loops.Exists(o => o.Span.Start == l.Loop && o.Token(TokenKind.Inclusive) is not null) ? "_last" : "_end");
                while (!members.Add(member)) member += "_";
                kept.Add(new(l.Name, member, l.At, l.Loop, l.Type()));
            }
            return kept;
        }
        // The ends of a `for` are worked out once, so only its body runs again.
        static bool Again(Syntax loop, Syntax n) => (loop.Kind == SyntaxKind.For ? loop.Nodes[^1] : loop.Kind == SyntaxKind.Until ? loop.Nodes[0] : loop).Span is var span && span.Start <= n.Span.Start && n.Span.End <= span.End;

        // The type of a counter with the range of its two ends, and that of the end where it is no constant.
        (Ty Counter, Ty? Stop) Counter(Syntax s) {
            var parts = s.Nodes.Where(x => !IsType(x.Kind) && x.Kind != SyntaxKind.Block).ToList();
            if (parts.Count < 2) return (Ty.Unknown, null);
            var (first, last) = (Rough(parts[0]), Rough(parts[1]));
            var type = ResultNode(s) is { } typed ? Type(typed).Bare as Ty.Plain : first.Type ?? last.Type ?? (EitherNegative(parts[0], parts[1]) ? Ty.I32 : Ty.U32) as Ty.Plain;
            if (type is not { IsWhole: true }) return (Ty.Unknown, null);
            Ty Ranged(BigInteger low, BigInteger high) => new Range(low, high).Meet(type.Domain) is { IsEmpty: false } fits && (fits.Low, fits.High) != (type.Domain.Low, type.Domain.High)
                ? new Ty.Plain(type.Type, new Bounds(fits.Low, fits.High)) : type;
            var (from, to) = (first.Range ?? type.Domain, last.Range ?? type.Domain);
            return (Ranged(from.Low, to.High - (s.Token(TokenKind.Inclusive) is null ? 1 : 0)), Flexible(parts[1]) ? null : Ranged(to.Low, to.High));
        }
        // What declarations alone say of the end of a loop: a constant, or the range of a local or a state field.
        (Ty.Plain? Type, Range? Range) Rough(Syntax s) {
            if (Flexible(s)) {
                return (null, InConstant(() => Bind(s, Ty.I64)) is Literal { Type.IsUnknown: false } known ? known.Range : null);
            }
            var type = s.Kind != SyntaxKind.Name ? null : scope.LastOrDefault(l => l.Name == s.Text && l.Loop < 0) is { } local ? local.Type()
                : module.Syntax.Child(SyntaxKind.State)?.All(SyntaxKind.Field).Where(f => NameOf(f, 0) == s.Text && f.Nodes.Count > 0).Select(f => Stored(f.Nodes[0], field: true)).FirstOrDefault();
            return type is Ty.Plain { IsWhole: true } p ? (new Ty.Plain(p.Type), p.Domain) : (null, null);
        }
    }

    /// <summary>The key of a <c>wait</c> in saves: its text without numbers, so that another time is no other place.</summary>
    string Saying(Syntax wait) {
        const int Most = 40, Digits = 8;
        var words = new List<string>();
        for (var i = wait.First + 1; i < wait.End; i++) {
            if (tree.TokenAt(i) is { Kind: TokenKind.Name } t && Text(t.Span) is var word && word is not ("second" or "seconds" or "tick" or "ticks" or "until")) words.Add(word);
        }
        words.Insert(0, wait.Has("until") ? "until" : wait.Has("seconds") || wait.Has("second") ? "seconds" : "ticks");
        var text = string.Join('_', words);
        return text.Length <= Most ? text : $"{text[..(Most - Digits - 1)]}_{Digest.Of(Encoding.UTF8.GetBytes(text)).ToString()[..Digits]}";
    }
}
