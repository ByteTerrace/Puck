using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// What the checker in Puck hands over of one module, of which a session on trial (<see cref="Session.ByPuck"/>) makes a product. Nothing of it comes from the checker in C#.
/// </summary>
/// <param name="Pir">The module without what nothing reads, with the statement that each step was written for, or null where the checker found a mistake or stopped.</param>
/// <param name="Stops">What it does not take, as <c>path:line  function  reason</c>.</param>
sealed record FromPuck(Module? Pir, ModuleInterface? Face, LayoutDescriptor? State, ModuleInterface? Internals, IReadOnlyList<Reference> Names, IReadOnlyList<Diagnostic> Said, IReadOnlyList<Diagnostic> Remarks, IReadOnlyList<string> Stops) {
    /// <summary>Asks the checker in Puck. All that is on trial comes through here.</summary>
    /// <param name="others">The modules that this one can see. One that implements an interface is seen as that interface.</param>
    /// <param name="tests">Whether to hand over the blocks of tests too.</param>
    public static FromPuck Of(Source source, string name, IReadOnlyCollection<ModuleProduct> others, IEnumerable<DeclaredInterface> interfaces, bool tests) {
        using var tree = Both.Only(source, name);
        var bodies = others.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var (said, names) = (new Diagnostics(), new List<Reference>());
        var (text, face, why, where, stops, layout, marks, internals) = Front.Checked(tree, [.. others.Where(o => o.Implements is null).Select(o => o.Interface), .. interfaces.Select(i => i.Face)], asked => Bodies.Lent(asked, o => bodies.GetValueOrDefault(o) is { Travels: true } p ? p.Pir : null),
            tests: tests, said: said, interfaces: interfaces, signatures: true, names: names);
        string At(int at) => $"{source.Path}:{source.Position(Math.Min(at, source.Text.Length)).Line}";
        string[] stopped = [.. stops.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Select(s => $"{At(int.Parse(s[1]))}  {name}{(s[0].Length > 0 ? $".{s[0]}" : "")}  {s[2]}")];
        if (why is not null && stopped.Length == 0) stopped = [$"{At(where)}  {name}  {why}"];
        // Of a file with several modules it read one with blanks for the others.
        var told = said.All.Select(d => d with { Source = source, Message = Titled(d) }).ToLookup(d => d.Remark);
        if (told[false].Any() || stopped.Length > 0) return new(null, null, null, null, names, [.. told[false]], [.. told[true]], stopped);
        var made = Both.Marked(Parser.Parse(text), marks);
        made = made with { Functions = made.Functions.Select(Rows.Cleaned).ToArray() };
        Verifier.Verify(made);
        return new(made, ModuleInterface.Decode(face), layout.Length > 0 ? LayoutDescriptor.Decode(layout) : null, internals.Length > 0 ? ModuleInterface.Decode(internals) : null, names, [], [.. told[true]], []);
    }

    /// <summary>The message with the name that nobody knows, of which a report tells only once.</summary>
    static Message Titled(Diagnostic d) => d.Problem.StartsWith("Cannot find", StringComparison.Ordinal) || d.Code == "N010" ? d.Message with { Name = d.Source.Text[d.Span.Start..d.Span.End] } : d.Message;

    /// <summary>The interface that <paramref name="syntax"/> declares, which other modules implement, or null where it has a mistake.</summary>
    public static DeclaredInterface? Declared(Syntax syntax, Diagnostics d) {
        using var tree = Both.Only(syntax.Tree.Source, syntax.Name(1)!);
        var said = new Diagnostics();
        var (_, face, why, _, _, _, _, _) = Front.Checked(tree, [], said: said);
        d.AddRange([.. said.All.Select(e => e with { Source = syntax.Tree.Source })]);
        if (said.Any) return null;
        if (why is not null) throw Lacking($"the interface `{syntax.Name(1)}`: {why}");
        return new(syntax.Name(1)!, syntax.Has("platform"), ModuleInterface.Decode(face), syntax);
    }

    /// <summary>The code of <see cref="Lacking"/>, which no program can meet.</summary>
    public const string Code = "TRIAL";

    /// <summary>Says what stands between a command on trial and its answer. It never takes the answer of C# instead.</summary>
    public static Refusal Lacking(string what) => new(Code, $"the checker in Puck does not hand over {what}");
}
