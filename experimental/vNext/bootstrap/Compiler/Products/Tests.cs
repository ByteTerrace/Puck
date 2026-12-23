using Puck.Pir;

namespace Puck.Compiler;

/// <summary>An <c>example</c>, a <c>property</c> or a <c>workload</c> of the source, with the names that a failure shows, in the order in which the code reports them.</summary>
/// <param name="Name">The function that the block became.</param>
/// <param name="Chosen">The type for which the block of a generic function was made, or null.</param>
sealed record TestBlock(string Name, Syntax Syntax, IReadOnlyList<(string Name, PType Type, Span At)> Lets, Chosen? Chosen);

/// <summary>A module with its blocks of tests, whichever checker took it.</summary>
/// <param name="Whose">What the blocks were checked as: the same one stands for the same code.</param>
/// <param name="Pir">Gives the module with the blocks, for the modules that it reaches.</param>
/// <param name="Find">Gives the block that became a function.</param>
sealed record Tests(object Whose, Func<IEnumerable<ModuleProduct>, Module> Pir, Func<string, TestBlock> Find) {
    public static Tests Of(ModuleSymbol examples) => new(examples, others => Lowering.Lower(examples, others: others),
        name => examples.Functions.First(f => f.Name == name) is var f ? new(f.Name, f.Syntax, [.. f.Lets.Select(v => (v.Name, v.Type.Held!, v.Span))], f.Chosen) : null!);

    /// <summary>The blocks in what the checker in Puck handed over. The steps of a block say where it stands in <paramref name="syntax"/>.</summary>
    public static Tests Of(Module pir, Syntax syntax) => new(pir, _ => pir, name => {
        var f = pir.Functions.First(f => f.Name == name);
        var marks = Rewrite.All(f.Body).Select(i => i.Mark.At).Where(at => at > 0).ToList();
        var block = syntax.All(SyntaxKind.Example).First(e => marks.Any(at => e.Span.Start <= at && at < e.Span.End));
        // The report has a place for each `let` that it shows, and the store there says what it is.
        var report = f.Params[^1];
        var lets = Rewrite.All(f.Body).OfType<Pir.Store>().Where(s => s.Address == report && s.Offset >= ExampleReport.Lets).DistinctBy(s => s.Offset).OrderBy(s => s.Offset).Select(s => {
            var stands = Within(block).Where(n => n.Span.Start <= s.Mark.At && s.Mark.At < n.Span.End && n.Kind is SyntaxKind.Let or SyntaxKind.For or SyntaxKind.Bindings).LastOrDefault();
            return (stands.Tree is null ? "" : stands.Name(1) ?? "", s.Stored.Type, stands.Tree is null ? block.Span : stands.Span);
        }).ToList();
        return new(name, block, lets, null);
    });

    static IEnumerable<Syntax> Within(Syntax s) => s.Nodes.SelectMany(Within).Prepend(s);
}
