using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// What a session keeps of each function between builds (<c>spec/plan.md §1</c>, "Pieces of a function"): its body after
/// inlining and its machine code, each under a key over everything that pass reads, so an edit remakes only the functions
/// whose own PIR, callees or context changed and the rest of the module is put together from what was kept.
/// </summary>
/// <remarks>
/// Keys are content digests, as in a red-green query engine with early cutoff: a function whose inputs come out the same
/// after an edit is reused even where its module was rebuilt. Source positions are kept out of the keys, so text that moves
/// does not remake code; the statement map of kept code (<see cref="FunctionCode.Lines"/>) is carried to the new positions.
/// </remarks>
public sealed class Pieces {
    /// <summary>Entries kept of each kind before all of that kind are dropped.</summary>
    public const int Most = 1 << 15;
    readonly Dictionary<Digest, Function> lowered = [];
    readonly Dictionary<Digest, Inlining> inlined = [];
    readonly Dictionary<Digest, (FunctionCode Code, int[] Marks)> emitted = [];
    readonly Lock gate = new();
    /// <summary>Functions lowered, inlined and emitted afresh, and taken as kept, since the session began.</summary>
    public int Lowered, Inlined, Emitted, KeptLowered, KeptInlined, KeptEmitted;
    // A law's plant reaches only the compiles of its own flow, never a law beside it.
    static readonly AsyncLocal<bool> alone = new(), unsited = new(), tableless = new();
    /// <summary>For laws only: lowering's key holds the function's own tokens, and neither its relied record nor the module around it.</summary>
    public static bool Alone { get => alone.Value; set => alone.Value = value; }
    /// <summary>For laws only: a kept inlining is taken without asking whether each callee is called as often as it was.</summary>
    public static bool Unsited { get => unsited.Value; set => unsited.Value = value; }
    /// <summary>For laws only: the emitter's key forgets a table's values.</summary>
    public static bool Tableless { get => tableless.Value; set => tableless.Value = value; }

    /// <summary>
    /// One question the inliner asked of a call while making a function: the digest of the callee as it was made, how often
    /// the module called it then and whether it stays emitted (<see cref="Counted"/> where the answer read them), and whether
    /// the call was replaced by its body.
    /// </summary>
    public readonly record struct Asked(string Callee, Digest Made, int Sites, bool Kept, bool Counted, bool Inlined);
    /// <summary>A function as the inliner made it, its digest, whether it stayed emitted itself, and the questions it asked, in order.</summary>
    public sealed record Inlining((Function Function, int Size, bool Leaf) Result, Digest Digest, bool KeptSelf, IReadOnlyList<Asked> Asked);

    /// <summary>The inliner's key of a function: its module and its own PIR. Its callees are asked again when it is taken (<see cref="Asked"/>).</summary>
    internal static Digest InlineKey(string module, Function f) => Bodies.Hash($"puck.inline.v1\n{module}\n{Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { f }))}");
    internal static Digest Of(Function f) => Bodies.Hash(Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { f })));

    internal Inlining? Inline(Digest key) {
        lock (gate) {
            return inlined.TryGetValue(key, out var hit) ? hit : null;
        }
    }

    internal void Inline(Digest key, Inlining made, bool fresh) {
        lock (gate) {
            if (fresh) {
                if (inlined.Count >= Most) inlined.Clear();
                inlined[key] = made;
                Inlined++;
            } else {
                KeptInlined++;
            }
        }
    }

    /// <summary>Lowers <paramref name="f"/>, or takes the PIR kept under <paramref name="key"/>.</summary>
    internal Function Lower(Digest key, Func<Function> make) {
        lock (gate) {
            if (lowered.TryGetValue(key, out var hit)) {
                KeptLowered++;
                return hit;
            }
        }
        var made = make();
        lock (gate) {
            if (lowered.Count >= Most) lowered.Clear();
            lowered[key] = made;
            Lowered++;
        }
        return made;
    }

    /// <summary>
    /// Lowering's key of each function of a checked module: its own tokens and place, its relied record (the sentences of the
    /// functions it calls, local or imported, each with the effect its body gives it, and the imported bodies it reaches), and
    /// what the module declares around its functions: every item that is no function, the values of constants and tables,
    /// the layouts, the answers of imported modules other than function sentences and bodies, and the module's numbers.
    /// </summary>
    /// <remarks>
    /// A function's checked body reads another function only through that function's sentence when it calls it: the checker
    /// runs calls only for module constants, whose values the key holds, and a call lowers to the callee's name. So an edit
    /// of a sentence re-lowers the functions that call it, and an edit of a body re-lowers that function alone.
    /// </remarks>
    internal static Func<FunctionSymbol, string, Digest> LowerKeys(ModuleSymbol m, Seq<Seq<UInt128>> numbers, IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> relied) {
        var around = new StringBuilder("puck.lower.v2\n").Append(m.Name).Append('\n').Append(m.Source.Path).Append('\n');
        around.Append(string.Join(' ', numbers.Select(n => string.Join(',', n)))).Append('\n');
        foreach (var item in m.Syntax.Nodes.Where(i => i.Kind is not (SyntaxKind.Function or SyntaxKind.Tick or SyntaxKind.Begin or SyntaxKind.Migrate or SyntaxKind.Entry or SyntaxKind.Pass))) {
            around.Append(Builder.Tokens(item)).Append('\n');
        }
        foreach (var (name, c) in m.Constants) around.Append(name).Append(' ').Append(string.Join(',', c.Values)).Append('\n');
        foreach (var t in m.Tables) around.Append(t.Name).Append(' ').Append(t.Element).Append(' ').Append(string.Join(',', t.Values)).Append('\n');
        around.Append(m.State?.Hash).Append(' ').Append(m.Previous?.Hash).Append('\n');
        var called = relied.Values.SelectMany(r => r.Select(q => q.Question)).ToHashSet(StringComparer.Ordinal);
        foreach (var (q, a) in m.Asked.Where(q => !called.Contains(q.Question))) around.Append(q).Append(' ').Append(a).Append('\n');
        var context = Bodies.Hash(around.ToString());
        return (f, kind) => {
            var text = new StringBuilder();
            if (!Alone) {
                text.Append(context).Append(' ').Append(Relied.Sentence(m, f)).Append('\n');
                foreach (var (q, a) in relied.GetValueOrDefault(f.Name) ?? []) text.Append(q).Append(' ').Append(a).Append('\n');
            }
            return Bodies.Hash(text.Append($"{m.Name} {kind} {f.Name} {f.Chosen} {f.Inbound} {f.Syntax.Span.Start}\n{Builder.Tokens(f.Syntax)}").ToString());
        };
    }

    /// <summary>The marks of a function's instructions in walk order: kept code maps its statements through them.</summary>
    static int[] Marks(Function f) => [.. Rewrite.All(f.Body).Select(i => i.Mark.At)];

    /// <summary>Emits <paramref name="f"/>, or takes its kept code when nothing that emission reads has changed.</summary>
    internal FunctionCode Emit(Module module, Function f, bool executable, Convention target, Tier tier, Func<FunctionCode> make) {
        var key = EmitKey(module, f, executable, target, tier);
        var marks = Marks(f);
        lock (gate) {
            if (emitted.TryGetValue(key, out var hit)) {
                KeptEmitted++;
                return hit.Marks.SequenceEqual(marks) ? hit.Code : Moved(hit.Code, hit.Marks, marks);
            }
        }
        var made = make();
        lock (gate) {
            if (emitted.Count >= Most) emitted.Clear();
            emitted[key] = (made, marks);
            Emitted++;
        }
        return made;
    }

    /// <summary>Kept code whose source moved: each statement start goes where the same instruction's mark went.</summary>
    static FunctionCode Moved(FunctionCode code, int[] was, int[] now) {
        var map = new Dictionary<int, int>();
        foreach (var (a, b) in was.Zip(now)) map.TryAdd(a, b);
        return code with { Lines = [.. code.Lines.Select(l => (l.At, map.TryGetValue(l.Statement, out var s) ? s : l.Statement))] };
    }

    /// <summary>
    /// What instruction selection and emission read: the function's PIR, the target, and of each symbol it names, an
    /// external's declaration, a table's element and values (value numbering folds a lookup at a known place), a cell, or a
    /// function's inbound convention and effect (value numbering joins calls of a pure one).
    /// </summary>
    static Digest EmitKey(Module module, Function f, bool executable, Convention target, Tier tier) {
        var bare = new Module("", Seq<PushBlock>.Empty, Seq<Function>.Empty);
        var text = new StringBuilder("puck.emit.v1\n").Append(executable).Append(' ').Append(target).Append(' ').Append(tier).Append('\n')
            .Append(Printer.Print(bare with { Functions = new[] { f } }));
        foreach (var name in Rewrite.All(f.Body).Select(i => i switch { Call c => c.Callee, Lookup l => l.Table, AddressOf a => a.Symbol, _ => null }).OfType<string>().Distinct()) {
            text.Append(name).Append(' ');
            if (module.Externals.FirstOrDefault(e => e.Name == name) is { } e) text.Append(Printer.Print(bare with { Externals = new[] { e } }));
            else if (module.Tables.FirstOrDefault(t => t.Name == name) is { } t) text.Append($"table {t.Element} {(Tableless ? t.Values.Count : string.Join(',', t.Values))}");
            else if (module.Cells.Contains(name)) text.Append("cell");
            else if (module.Functions.FirstOrDefault(g => g.Name == name) is { } g) text.Append($"fn {g.Inbound} {g.Effect}");
            text.Append('\n');
        }
        return Bodies.Hash(text.ToString());
    }
}
