namespace Puck.Transpiler.Ast;

/// <summary><c>rules name [when gate] { ... }</c>. A group of rules that share common predicates, modes, bindings,
/// and/or collection contexts.</summary>
/// <param name="Name">The scope's name prefix.</param>
/// <param name="HeaderWhen">The optional <c>when</c> clause on the scope's header.</param>
/// <param name="Statements">The scope's body statements, in source order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="NameExpression">The interpolated name expression, or <see langword="null"/> when written literally.</param>
public sealed partial record RuleScopeNode(
    string Name,
    WhenStatementNode? HeaderWhen,
    [property: SyntaxBody(nameof(RuleScopeNode.HeaderWhen))] IReadOnlyList<StatementNode> Statements,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    ExpressionNode? NameExpression = null
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>stabilize name [maxPasses(N)] [until gate] { ... }</c>. A group of rules evaluated until convergence or pass ceiling.</summary>
public sealed partial record StabilizeGroupNode(
    string Name,
    ExpressionNode? MaxPasses,
    PredicateNode? UntilCondition,
    [property: SyntaxBody(nameof(StabilizeGroupNode.Undo))] IReadOnlyList<StatementNode> Statements,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    ExpressionNode? Undo = null,
    ExpressionNode? NameExpression = null
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
);
public enum WorkflowStepKind {
    Linear,
    Repeat,
    ForEach,
}
/// <summary>A step inside a <c>workflow</c> block. <see cref="Skip"/> is the authored <c>skip</c> word after the
/// step's name: the staged cursor advances past the step's own refusal instead of stalling on it.</summary>
public sealed partial record WorkflowStepNode(
    string Name,
    WorkflowStepKind Kind,
    PredicateNode? UntilCondition,
    string? ForEachVariable,
    ExpressionNode? ForEachCollection,
    [property: SyntaxBody(nameof(WorkflowStepNode.ForEachCollection))] IReadOnlyList<StatementNode> Statements,
    bool Skip = false,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    ExpressionNode? NameExpression = null
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>workflow name [until gate] { step ... repeatStep ... forEachStep ... }</c>. A declarative staged
/// workflow. <see cref="UntilCondition"/> disarms it, as <c>stabilize</c>'s does: while the gate holds no step runs and
/// the cursor goes back to the first step.</summary>
public sealed partial record WorkflowNode(
    string Name,
    [property: SyntaxBody(nameof(WorkflowNode.Undo))] IReadOnlyList<WorkflowStepNode> Steps,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    ExpressionNode? Undo = null,
    ExpressionNode? NameExpression = null,
    PredicateNode? UntilCondition = null
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>rule "name" { ... }</c>. <see cref="Statements"/> is the ordered body — a mix of
/// <see cref="WhenStatementNode"/> (at most one), <see cref="LocalStatementNode"/>, ordinary <see cref="PropertyNode"/>
/// entries (<c>mode</c>/<c>forEach</c>/<c>zones</c>, and a backquoted <c>`$replace`</c> override), at most one
/// <see cref="DecisionBlockNode"/>, and effect statements (§2, including a bare <see cref="ExpressionStatementNode"/>
/// call for <c>generate(...)</c> or any extension arm) — routed to their JSON fields by kind, not position.</summary>
/// <param name="Name">The rule's name.</param>
/// <param name="Statements">The rule's body statements, in source order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="NameExpression">An interpolated name, when the header wrote one instead of a literal; only a
/// lowering scope can resolve it, so <see cref="Name"/> stays empty until then.</param>
/// <param name="PoolForEach">The pool named by a whole-rule <c>for each</c> header, or none.</param>
/// <param name="PoolBinding">The lexical instance binding named by a whole-rule <c>for each</c> header, or none.</param>
public sealed partial record RuleBlockNode(
    string Name,
    [property: SyntaxBody] IReadOnlyList<StatementNode> Statements,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    ExpressionNode? NameExpression = null,
    string? PoolForEach = null,
    string? PoolBinding = null
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets a value indicating whether <see cref="Name"/> was written as a quoted string rather than as a
    /// bare identifier. A bare name that a template parameter bears takes the bound value; a quoted one is a literal.</summary>
    public bool NameQuoted { get; init; }
}
/// <summary><c>local name = &lt;operand&gt;</c>. The rule compiler infers the value's kind from the expression.</summary>
/// <param name="Name">The local's name.</param>
/// <param name="Expression">The parsed initializer operand.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="NameExpression">An interpolated name, when the statement wrote one instead of an identifier; only a
/// lowering scope can resolve it, so <see cref="Name"/> stays empty until then.</param>
public sealed partial record LocalStatementNode(
    string Name,
    OperandExpressionNode Expression,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    ExpressionNode? NameExpression = null
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>decision { ... }</c>. <see cref="Statements"/> mixes ordinary <see cref="PropertyNode"/> entries
/// (<c>periodSeconds</c>, required; <c>mode</c>/<c>scoreKind</c>/<c>commitmentSeconds</c>/<c>incumbentBonus</c>/
/// <c>seed</c>, elided by the lowering stage on their C# default), at most one <see cref="InterruptStatementNode"/>,
/// at most one <see cref="OnNoChoiceBlockNode"/>, and one or more <see cref="OptionBlockNode"/> entries.</summary>
public sealed partial record DecisionBlockNode(
    [property: SyntaxBody] IReadOnlyList<StatementNode> Statements,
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
/// <summary><c>option "name" { ... }</c>. <see cref="Statements"/> mixes at most one <see cref="WhenStatementNode"/>,
/// exactly one required <see cref="ScoreStatementNode"/>, an ordinary <see cref="PropertyNode"/> for
/// <c>neighbors: { ... }</c>, and effect statements.</summary>
/// <param name="Name">The option's name.</param>
/// <param name="Statements">The option's body statements, in source order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="NameExpression">The interpolated name expression, or <see langword="null"/> when written literally.</param>
public sealed partial record OptionBlockNode(
    string Name,
    [property: SyntaxBody] IReadOnlyList<StatementNode> Statements,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    ExpressionNode? NameExpression = null
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>score: &lt;operand&gt;</c> inside an <see cref="OptionBlockNode"/> — required (PUCK013 otherwise).</summary>
/// <param name="Expression">The parsed score operand.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ScoreStatementNode(
    OperandExpressionNode Expression,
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
/// <summary><c>interrupt Gate</c> inside a <see cref="DecisionBlockNode"/>, reusing the full gate grammar (§1).</summary>
/// <param name="Predicate">The parsed gate.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record InterruptStatementNode(
    PredicateNode Predicate,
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
/// <summary><c>onNoChoice { ... }</c> inside a <see cref="DecisionBlockNode"/>, reusing the effect-statement grammar (§2).</summary>
/// <param name="Effects">The effect statements, in source order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record OnNoChoiceBlockNode(
    [property: SyntaxBody] IReadOnlyList<StatementNode> Effects,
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
/// <summary>A bare keyword statement — an identifier with nothing else on its line, e.g. the <c>solid</c> flag
/// inside a <c>placement { }</c> row (§4.2) standing in for <c>solid: { margin: 0 }</c>.</summary>
/// <param name="Name">The bare keyword.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record FlagStatementNode(
    string Name,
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
