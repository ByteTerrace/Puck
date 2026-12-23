using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// What the checker (<c>src/compiler/checker</c>) hands over of one module, of which a session makes a product.
/// </summary>
/// <param name="Pir">The module without what nothing reads, with the statement that each step was written for, or null where the checker found a mistake or stopped.</param>
/// <param name="Starts">The scripts that each function starts or stops, as <see cref="Reach.Starts"/> has them.</param>
/// <param name="Passes">The graphics and compute passes of the module.</param>
/// <param name="Stops">What it does not take, as <c>path:line  function  reason</c>.</param>
sealed record Taken(Module? Pir, ModuleInterface? Face, LayoutDescriptor? State, ModuleInterface? Internals, IReadOnlyList<Reference> Names, (string From, string[] To)[] Starts, PassShape[] Passes, IReadOnlyList<Diagnostic> Said, IReadOnlyList<Diagnostic> Remarks, IReadOnlyList<string> Stops) {
    /// <summary>Asks the checker. All that a session takes from it comes through here.</summary>
    /// <param name="others">The modules that this one can see. One that implements an interface is seen as that interface.</param>
    /// <param name="tests">Whether to hand over the blocks of tests too.</param>
    /// <param name="given">Concrete module number inputs supplied by a world instance, or null for defaults.</param>
    /// <param name="unfolded">Keep given numbers symbolic while checking and substitute them only in lowering.</param>
    /// <param name="before">The state of the running plan that `migrate` takes over, or null where there is none.</param>
    /// <param name="known">The names of all modules, of which those that are not in <paramref name="others"/> have mistakes or are not imported.</param>
    /// <param name="settled">Whether nothing is left for `migrate` to take over, so that it is passed over.</param>
    public static Taken Of(Source source, string name, IReadOnlyCollection<ModuleProduct> others, IEnumerable<DeclaredInterface> interfaces, bool tests, Seq<Seq<UInt128>>? given = null, bool unfolded = false, LayoutDescriptor? before = null, bool settled = false, IEnumerable<string>? known = null) {
        using var tree = Only(source, name);
        var said = new Diagnostics();
        var made = Asked(tree, others, interfaces, Front.Asked.Signatures | Front.Asked.Names | Front.Asked.Starts | (tests ? Front.Asked.Tests : Front.Asked.Passes) | (unfolded ? Front.Asked.Unfolded : Front.Asked.None) | (settled ? Front.Asked.Settled : Front.Asked.None), said, given, before, known);
        string At(int at) => $"{source.Path}:{source.Position(Math.Min(at, source.Text.Length)).Line}";
        string[] stopped = [.. made.Stops.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Select(s => $"{At(int.Parse(s[1]))}  {name}{(s[0].Length > 0 ? $".{s[0]}" : "")}  {s[2]}")];
        if (made.Why is not null && stopped.Length == 0) stopped = [$"{At(made.At)}  {name}  {made.Why}"];
        // Of a file with several modules it read one with blanks for the others.
        var told = said.All.Select(d => d with { Source = source, Message = Titled(d) }).ToLookup(d => d.Remark);
        if (told[false].Any() || stopped.Length > 0) return new(null, null, null, null, made.Names, [], [], [.. told[false]], [.. told[true]], stopped);
        var pir = Read(made);
        return new(pir, ModuleInterface.Decode(made.Interface), made.Layout.Length > 0 ? LayoutDescriptor.Decode(made.Layout) : null, made.Signatures.Length > 0 ? ModuleInterface.Decode(made.Signatures) : null, made.Names,
            [.. made.Starts.Select(s => (s.From.Length > 0 ? $"{name}.{s.From}" : "", s.To.Select(to => $"{name}.{to}").ToArray()))], made.Passes, [], [.. told[true]], []);
    }

    /// <summary>The code of a module that has no mistake with a note of every assignment, before any pass, and the places where its scripts wait.</summary>
    /// <param name="given">The numbers that a world gives the module, or null for its own, and <paramref name="unfolded"/> as in <see cref="Of"/>.</param>
    /// <param name="before">The state that `migrate` takes over, as in <see cref="Of"/>.</param>
    public static (Module Pir, Front.ScriptWait[] Waits) Explained(Source source, string name, IReadOnlyCollection<ModuleProduct> others, IEnumerable<DeclaredInterface> interfaces, Seq<Seq<UInt128>>? given = null, bool unfolded = false, LayoutDescriptor? before = null) {
        using var tree = Only(source, name);
        var said = new Diagnostics();
        var made = Asked(tree, others, interfaces, Front.Asked.Explained | Front.Asked.Waits | (before is null ? Front.Asked.Settled : Front.Asked.None) | (unfolded ? Front.Asked.Unfolded : Front.Asked.None), said, given, before);
        if ((said.All.FirstOrDefault(d => !d.Remark) is { } wrong ? $"{wrong.Code} {wrong.Problem}" : made.Why ?? (made.Stops.Length > 0 ? made.Stops.Split('\n')[0].Split('\t')[^1] : null)) is { } why) {
            throw Lacking($"in the notes of `{name}` for `puckc why`: {source.Path}:{source.Position(Math.Min(said.All.FirstOrDefault(d => !d.Remark)?.Span.Start ?? made.At, source.Text.Length)).Line}  {why}");
        }
        var pir = Marked(Parser.Parse(made.Pir), made.Marks);
        Verifier.Verify(pir);
        return (pir, made.Waits);
    }

    /// <summary>The code of an answer, without what nothing reads and with the statement that each step was written for.</summary>
    internal static Module Read(Front.CheckResult answer) {
        var pir = Marked(Parser.Parse(answer.Pir), answer.Marks);
        pir = pir with { Functions = pir.Functions.Select(Rows.Cleaned).ToArray() };
        Verifier.Verify(pir);
        return pir;
    }

    static Front.CheckResult Asked(Tree tree, IReadOnlyCollection<ModuleProduct> others, IEnumerable<DeclaredInterface> interfaces, Front.Asked asked, Diagnostics? said, Seq<Seq<UInt128>>? given, LayoutDescriptor? before = null, IEnumerable<string>? known = null) {
        var bodies = others.ToDictionary(o => o.Name, StringComparer.Ordinal);
        return Front.Checked(tree, [.. others.Where(o => o.Implements is null).Select(o => o.Interface), .. interfaces.Select(i => i.Face)],
            names => Bodies.Lent(names, o => bodies.GetValueOrDefault(o) is { Travels: true } p ? p.Pir : null), asked: asked, said: said, interfaces: interfaces, given: given, before: before, known: known);
    }

    /// <summary>The message with the name that nobody knows, of which a report tells only once.</summary>
    static Message Titled(Diagnostic d) => d.Problem.StartsWith("Cannot find", StringComparison.Ordinal) || d.Code == "N010" ? d.Message with { Name = d.Source.Text[d.Span.Start..d.Span.End] } : d.Message;

    /// <summary>The interface that <paramref name="syntax"/> declares, which other modules implement, or null where it has a mistake.</summary>
    public static DeclaredInterface? Declared(Syntax syntax, Diagnostics d) {
        using var tree = Only(syntax.Tree.Source, syntax.Name(1)!);
        var said = new Diagnostics();
        var made = Front.Checked(tree, [], said: said);
        d.AddRange([.. said.All.Select(e => e with { Source = syntax.Tree.Source })]);
        if (said.Any) return null;
        if (made.Why is { } why) throw Lacking($"at the interface `{syntax.Name(1)}`: {why}");
        return new(syntax.Name(1)!, syntax.Has("platform"), ModuleInterface.Decode(made.Interface), syntax);
    }

    /// <summary>The code of <see cref="Lacking"/>.</summary>
    public const string Code = "CHK01";

    /// <summary>Says where the checker stopped with neither a message for the author nor code.</summary>
    public static Refusal Lacking(string where) => new(Code, $"The checker stops, which is a fault of puckc and says nothing against the program:\n{where}");

    /// <summary>
    /// The file <paramref name="source"/> with the module or interface <paramref name="name"/> as its only one, which is all that the checker looks at. Only blanks stand in the
    /// place of the others, so that each byte stays where it is.
    /// </summary>
    internal static Tree Only(Source source, string name) {
        var whole = Front.Parse(source, new Diagnostics());
        var others = whole.Root.Nodes.Where(n => n.Kind is SyntaxKind.Module or SyntaxKind.Interface && n.Name(1) != name).Select(n => n.Span).ToArray();
        if (others.Length == 0) return whole;
        var text = source.Text.ToCharArray();
        foreach (var span in others) for (var i = span.Start; i < span.End; i++) if (text[i] is not ('\n' or '\r')) text[i] = ' ';
        whole.Dispose();
        return Front.Parse(source.WithText(new string(text)), new Diagnostics());
    }

    /// <summary><paramref name="pir"/> with the marks that <paramref name="at"/> has for its instructions in their order.</summary>
    static Module Marked(Module pir, int[] at) {
        if (at.Length != pir.Functions.Sum(f => Rewrite.All(f.Body).Count())) throw new InvalidDataException($"`{pir.Name}` has {at.Length} marks for another number of steps.");
        var next = 0;
        Region On(Region r) => r with { Body = r.Body.Select(i => {
            var mark = new Mark(at[next++]);
            return Rewrite.Map(i, v => v, v => v, On) with { Mark = mark };
        }).ToArray() };
        return pir with { Functions = pir.Functions.Select(f => f with { Body = On(f.Body) }).ToArray() };
    }
}
