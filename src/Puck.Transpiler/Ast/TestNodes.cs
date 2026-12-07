namespace Puck.Transpiler.Ast;

/// <summary>A <c>world { … }</c> block inside a test's <c>given</c>, <c>when</c> or <c>expect</c> block: lines
/// addressed to one world of the composition the test stands at the root of.</summary>
public interface ITestWorldNode {
    /// <summary>Gets the world's own name, as its <c>world</c> declaration spells it.</summary>
    string World { get; }
    /// <summary>Gets the block's lines, in written order.</summary>
    IReadOnlyList<SyntaxNode> Entries { get; }
}
/// <summary>A loop inside a test's <c>given</c>, <c>when</c> or <c>expect</c> block, <c>for item in sequence { … }</c>
/// (or a <c>when</c> block's <c>repeat count { … }</c>), whose body holds the same entries as the block it stands
/// in.</summary>
public interface ITestLoopNode {
    /// <summary>Gets the name bound to each element, or <see langword="null"/> for a <c>repeat</c>.</summary>
    string? Item { get; }
    /// <summary>Gets the name bound to each element's 0-based position, or <see langword="null"/>.</summary>
    string? Index { get; }
    /// <summary>Gets the array walked, or a <c>repeat</c>'s count.</summary>
    ExpressionNode Sequence { get; }
    /// <summary>Gets the body's entries, in written order.</summary>
    IReadOnlyList<SyntaxNode> Entries { get; }
}
/// <summary>Reads the lines of a test's <c>given</c>, <c>when</c> or <c>expect</c> block.</summary>
public static class TestLines {
    /// <summary>Returns every line of a block's entries as written, each with the world it is addressed to, or
    /// <see langword="null"/> for a line written outside every world block. A loop's body is read once, its bound
    /// names unsubstituted.</summary>
    /// <typeparam name="TLine">The block's line node.</typeparam>
    /// <param name="entries">The block's entries.</param>
    /// <returns>The lines, in written order.</returns>
    public static IEnumerable<(string? World, TLine Line)> Of<TLine>(IReadOnlyList<SyntaxNode> entries) where TLine : SyntaxNode =>
        entries.SelectMany(selector: static entry => (entry switch {
            ITestWorldNode addressed => addressed.Entries.OfType<TLine>().Select(selector: line => (((string?)addressed.World), line)),
            ITestLoopNode loop => Of<TLine>(entries: loop.Entries),
            TLine line => [(((string?)null), line)],
            _ => Enumerable.Empty<(string?, TLine)>(),
        }));
}
/// <summary>One entry of a test's <c>given</c> block: a cell line, or a world of the composition holding cell
/// lines of its own.</summary>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public abstract record TestGivenItemNode(int Offset = 0, int Length = 0, int Line = 1, int Column = 1)
    : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>One <c>given</c> line: the initial value a cell of the generated test world boots at, written
/// <c>row = literal</c> or <c>row[key] = literal</c>.</summary>
/// <param name="Target">The row, keyed or slot-shaped.</param>
/// <param name="Value">The literal the cell boots at.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestGivenNode(
    RowRefNode Target,
    RhsNode Value,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestGivenItemNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>world { row = literal … }</c> inside a test's <c>given</c> block — the cells boot in the named
/// world of the composition the test stands at the root of.</summary>
/// <param name="World">The world's own name, as its <c>world</c> declaration spells it.</param>
/// <param name="Cells">The cell lines, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestGivenWorldNode(
    string World,
    IReadOnlyList<TestGivenNode> Cells,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestGivenItemNode(
    Offset,
    Length,
    Line,
    Column
), ITestWorldNode {
    IReadOnlyList<SyntaxNode> ITestWorldNode.Entries => Cells;
}
/// <summary><c>for item in sequence { row[item] = literal … }</c> inside a test's <c>given</c> block: the body's
/// lines once per element of an array known at compile time, the bound names read as constants in each line's key
/// and value. Compile-time only: the generated test world carries the cells it produces, exactly as the same lines
/// written out would.</summary>
/// <param name="Item">The name bound to each element.</param>
/// <param name="Index">The name bound to each element's 0-based position, or <see langword="null"/>.</param>
/// <param name="Sequence">The array walked.</param>
/// <param name="Body">The cell lines, world blocks and nested loops, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestGivenForNode(
    string Item,
    string? Index,
    ExpressionNode Sequence,
    IReadOnlyList<TestGivenItemNode> Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestGivenItemNode(
    Offset,
    Length,
    Line,
    Column
), ITestLoopNode {
    IReadOnlyList<SyntaxNode> ITestLoopNode.Entries => Body;
}
/// <summary>One step of a test's <c>when</c> block: a position on the generated tick grid, or a command a seat
/// submits at the position the preceding steps reached.</summary>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public abstract record TestStepNode(int Offset = 0, int Length = 0, int Line = 1, int Column = 1)
    : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>ticks N</c> — carries the tick cursor forward, which is how later steps and the expectation's own
/// firing tick are placed.</summary>
/// <param name="Ticks">How many simulation ticks to advance: a whole positive number known at compile time, read with
/// the enclosing loops' names bound.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestTicksStepNode(
    ExpressionNode Ticks,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestStepNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>seat&lt;n&gt;: &lt;command line&gt;</c> — one console/ingress line the named seat submits at the tick
/// the preceding steps reached; <c>seat&lt;n&gt; refused ["text"]: &lt;command line&gt;</c> declares that the world
/// refuses it.</summary>
/// <param name="Seat">The 1-based seat the line acts as.</param>
/// <param name="Command">The command line, verbatim to the end of its own line.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="Refused">Whether the step declares that the ingress refuses the line.</param>
/// <param name="Refusal">Text the recorded refusal must contain, or <see langword="null"/> for any refusal; written only
/// beside <paramref name="Refused"/>.</param>
public sealed partial record TestSeatStepNode(
    int Seat,
    string Command,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    bool Refused = false,
    string? Refusal = null
) : TestStepNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>world { seat&lt;n&gt;: &lt;command line&gt; … }</c> inside a test's <c>when</c> block — the steps are
/// submitted into the named world of the composition the test stands at the root of, at the tick the shared grid
/// cursor has reached.</summary>
/// <param name="World">The world's own name, as its <c>world</c> declaration spells it.</param>
/// <param name="Steps">The seat steps, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestWhenWorldNode(
    string World,
    IReadOnlyList<TestSeatStepNode> Steps,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestStepNode(
    Offset,
    Length,
    Line,
    Column
), ITestWorldNode {
    IReadOnlyList<SyntaxNode> ITestWorldNode.Entries => Steps;
}
/// <summary><c>for item in sequence { … }</c> or <c>repeat count { … }</c> inside a test's <c>when</c> block: the
/// body's steps once per element of an array known at compile time, or <c>count</c> times. A <c>for</c>'s bound
/// names substitute into each seat step's command line where it writes <c>{name}</c> (<c>{{</c> and <c>}}</c> are
/// literal braces), as an authored command's parameters do. Compile-time only: the generated schedule carries the
/// rows it produces, exactly as the same steps written out would.</summary>
/// <param name="Item">The name bound to each element, or <see langword="null"/> for a <c>repeat</c>.</param>
/// <param name="Index">The name bound to each element's 0-based position, or <see langword="null"/>.</param>
/// <param name="Sequence">The array a <c>for</c> walks, or the count a <c>repeat</c> runs.</param>
/// <param name="Body">The steps, world blocks and nested loops, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestWhenLoopNode(
    string? Item,
    string? Index,
    ExpressionNode Sequence,
    IReadOnlyList<TestStepNode> Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestStepNode(
    Offset,
    Length,
    Line,
    Column
), ITestLoopNode {
    /// <summary>Gets whether the loop is a <c>repeat</c>, whose <see cref="Sequence"/> is a count.</summary>
    public bool IsRepeat => (Item is null);

    IReadOnlyList<SyntaxNode> ITestLoopNode.Entries => Body;
}
/// <summary>One entry of a test's <c>expect</c> block: a gate line, or a world of the composition holding gate
/// lines of its own.</summary>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public abstract record TestExpectItemNode(int Offset = 0, int Length = 0, int Line = 1, int Column = 1)
    : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>One <c>expect</c> line: a gate expression the generated test world decides at its last reached
/// tick.</summary>
/// <param name="Predicate">The expectation, in the rule gate grammar.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestExpectationNode(
    PredicateNode Predicate,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestExpectItemNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>world { gate … }</c> inside a test's <c>expect</c> block — each gate becomes a verdict rule in the
/// named world's own generated document, decided at the tick that world reaches when the run's shared export step
/// is taken.</summary>
/// <param name="World">The world's own name, as its <c>world</c> declaration spells it.</param>
/// <param name="Expectations">The gate lines, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestExpectWorldNode(
    string World,
    IReadOnlyList<TestExpectationNode> Expectations,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestExpectItemNode(
    Offset,
    Length,
    Line,
    Column
), ITestWorldNode {
    IReadOnlyList<SyntaxNode> ITestWorldNode.Entries => Expectations;
}
/// <summary><c>for item in sequence { gate … }</c> inside a test's <c>expect</c> block: the body's gate lines once per
/// element of an array known at compile time, the bound names read as constants in each gate. Compile-time only: the
/// generated test world carries the verdict rules it produces, exactly as the same lines written out would.</summary>
/// <param name="Item">The name bound to each element.</param>
/// <param name="Index">The name bound to each element's 0-based position, or <see langword="null"/>.</param>
/// <param name="Sequence">The array walked.</param>
/// <param name="Body">The gate lines, world blocks and nested loops, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestExpectForNode(
    string Item,
    string? Index,
    ExpressionNode Sequence,
    IReadOnlyList<TestExpectItemNode> Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : TestExpectItemNode(
    Offset,
    Length,
    Line,
    Column
), ITestLoopNode {
    IReadOnlyList<SyntaxNode> ITestLoopNode.Entries => Body;
}
/// <summary>A test's <c>given</c> block — the cells the generated test world boots with.</summary>
/// <param name="Cells">The assignments and world blocks, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestGivenBlockNode(
    IReadOnlyList<TestGivenItemNode> Cells,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets every cell line the block carries as written, each with the world it is addressed to, or
    /// <see langword="null"/> for a line written outside every world block. A <c>for</c>'s body is read once, its
    /// bound names unsubstituted.</summary>
    public IEnumerable<(string? World, TestGivenNode Cell)> Lines => TestLines.Of<TestGivenNode>(entries: Cells);
}
/// <summary>A test's <c>when</c> block — the tick grid and the commands laid out along it.</summary>
/// <param name="Steps">The steps, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestWhenBlockNode(
    IReadOnlyList<TestStepNode> Steps,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets every step the block carries as written, in written order, each with the world it is addressed
    /// to, or <see langword="null"/> for a step written outside every world block. A loop's body is read once, its
    /// bound names unsubstituted.</summary>
    public IEnumerable<(string? World, TestStepNode Step)> Lines => TestLines.Of<TestStepNode>(entries: Steps);
}
/// <summary>A test's <c>expect</c> block — one expectation per line.</summary>
/// <param name="Expectations">The expectations and world blocks, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestExpectBlockNode(
    IReadOnlyList<TestExpectItemNode> Expectations,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets every gate line the block carries as written, each with the world it is addressed to, or
    /// <see langword="null"/> for a line written outside every world block. A <c>for</c>'s body is read once, its
    /// bound names unsubstituted.</summary>
    public IEnumerable<(string? World, TestExpectationNode Expectation)> Lines => TestLines.Of<TestExpectationNode>(entries: Expectations);
}
/// <summary><c>test "name" [with module(arguments)] { given { } when { } expect { } }</c> — behaviour stated in the
/// world's own language. The enclosing document carries no trace of it; each test lowers to a generated test world
/// of its own.</summary>
/// <param name="Name">The test's name, which names its generated world and its verdict rows.</param>
/// <param name="Given">The <c>given</c> block, or <see langword="null"/> when the test authored none.</param>
/// <param name="When">The <c>when</c> block, or <see langword="null"/> when the test authored none.</param>
/// <param name="Expect">The <c>expect</c> block, or <see langword="null"/> for a test that authored none — refused
/// by name, since a test with no expectation answers nothing.</param>
/// <param name="Subject">The module invocation the test is about, or <see langword="null"/> for a test whose
/// subject is the world it stands in.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TestDeclarationNode(
    string Name,
    TestGivenBlockNode? Given,
    TestWhenBlockNode? When,
    TestExpectBlockNode? Expect,
    CallExpressionNode? Subject = null,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
);
