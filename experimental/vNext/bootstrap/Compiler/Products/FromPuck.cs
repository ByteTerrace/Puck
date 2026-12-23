using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// What the checker in Puck hands over of one module, of which a session on trial (<see cref="Session.ByPuck"/>) makes a product. Nothing of it comes from the checker in C#.
/// </summary>
/// <param name="Pir">The module without what nothing reads, with the statement that each step was written for, or null where the checker found a mistake or stopped.</param>
/// <param name="Starts">The scripts that each function starts or stops, as <see cref="Reach.Starts"/> has them.</param>
/// <param name="Passes">The graphics and compute passes of the module.</param>
/// <param name="Stops">What it does not take, as <c>path:line  function  reason</c>.</param>
sealed record FromPuck(Module? Pir, ModuleInterface? Face, LayoutDescriptor? State, ModuleInterface? Internals, IReadOnlyList<Reference> Names, (string From, string[] To)[] Starts, PassShape[] Passes, IReadOnlyList<Diagnostic> Said, IReadOnlyList<Diagnostic> Remarks, IReadOnlyList<string> Stops) {
    /// <summary>Asks the checker in Puck. All that is on trial comes through here.</summary>
    /// <param name="others">The modules that this one can see. One that implements an interface is seen as that interface.</param>
    /// <param name="tests">Whether to hand over the blocks of tests too.</param>
    /// <param name="given">Concrete module number inputs supplied by a world instance, or null for defaults.</param>
    /// <param name="unfolded">Keep given numbers symbolic while checking and substitute them only in lowering.</param>
    public static FromPuck Of(Source source, string name, IReadOnlyCollection<ModuleProduct> others, IEnumerable<DeclaredInterface> interfaces, bool tests, Seq<Seq<UInt128>>? given = null, bool unfolded = false) {
        using var tree = Both.Only(source, name);
        var bodies = others.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var said = new Diagnostics();
        var asked = Front.Asked.Signatures | Front.Asked.Names | Front.Asked.Starts | (tests ? Front.Asked.Tests : Front.Asked.Passes) | (unfolded ? Front.Asked.Unfolded : Front.Asked.None);
        var made = Front.Checked(tree, [.. others.Where(o => o.Implements is null).Select(o => o.Interface), .. interfaces.Select(i => i.Face)], asked => Bodies.Lent(asked, o => bodies.GetValueOrDefault(o) is { Travels: true } p ? p.Pir : null),
            asked: asked, said: said, interfaces: interfaces, given: given);
        string At(int at) => $"{source.Path}:{source.Position(Math.Min(at, source.Text.Length)).Line}";
        string[] stopped = [.. made.Stops.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Select(s => $"{At(int.Parse(s[1]))}  {name}{(s[0].Length > 0 ? $".{s[0]}" : "")}  {s[2]}")];
        if (made.Why is not null && stopped.Length == 0) stopped = [$"{At(made.At)}  {name}  {made.Why}"];
        // Of a file with several modules it read one with blanks for the others.
        var told = said.All.Select(d => d with { Source = source, Message = Titled(d) }).ToLookup(d => d.Remark);
        if (told[false].Any() || stopped.Length > 0) return new(null, null, null, null, made.Names, [], [], [.. told[false]], [.. told[true]], stopped);
        var pir = Both.Marked(Parser.Parse(made.Pir), made.Marks);
        pir = pir with { Functions = pir.Functions.Select(Rows.Cleaned).ToArray() };
        Verifier.Verify(pir);
        return new(pir, ModuleInterface.Decode(made.Interface), made.Layout.Length > 0 ? LayoutDescriptor.Decode(made.Layout) : null, made.Signatures.Length > 0 ? ModuleInterface.Decode(made.Signatures) : null, made.Names,
            [.. made.Starts.Select(s => (s.From.Length > 0 ? $"{name}.{s.From}" : "", s.To.Select(to => $"{name}.{to}").ToArray()))], made.Passes, [], [.. told[true]], []);
    }

    /// <summary>The message with the name that nobody knows, of which a report tells only once.</summary>
    static Message Titled(Diagnostic d) => d.Problem.StartsWith("Cannot find", StringComparison.Ordinal) || d.Code == "N010" ? d.Message with { Name = d.Source.Text[d.Span.Start..d.Span.End] } : d.Message;

    /// <summary>The interface that <paramref name="syntax"/> declares, which other modules implement, or null where it has a mistake.</summary>
    public static DeclaredInterface? Declared(Syntax syntax, Diagnostics d) {
        using var tree = Both.Only(syntax.Tree.Source, syntax.Name(1)!);
        var said = new Diagnostics();
        var made = Front.Checked(tree, [], said: said);
        d.AddRange([.. said.All.Select(e => e with { Source = syntax.Tree.Source })]);
        if (said.Any) return null;
        if (made.Why is { } why) throw Lacking($"the interface `{syntax.Name(1)}`: {why}");
        return new(syntax.Name(1)!, syntax.Has("platform"), ModuleInterface.Decode(made.Interface), syntax);
    }

    /// <summary>The code of <see cref="Lacking"/>, which no program can meet.</summary>
    public const string Code = "TRIAL";

    /// <summary>Says what stands between a command on trial and its answer. It never takes the answer of C# instead.</summary>
    public static Refusal Lacking(string what) => new(Code, $"the checker in Puck does not hand over {what}");
}
