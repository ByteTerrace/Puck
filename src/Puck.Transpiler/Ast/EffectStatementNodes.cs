using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Ast;

/// <summary>A structural reference to a state row, optionally keyed: <c>name</c> or <c>name[key]</c>. The parser
/// resolves the whole span through <c>ExpressionSpelling.TryParse</c> and requires exactly one <c>State</c> token
/// (PUCK003 otherwise), so <see cref="Name"/>/<see cref="Key"/> are already the token's own split — including a
/// <c>$zones[...]</c>-folded name and a second bracket group read back as the key (§1.5-F).</summary>
/// <param name="Name">The state row or reserved-channel name.</param>
/// <param name="Key">The optional cell key.</param>
/// <param name="FieldAccess">Whether <paramref name="Key"/> is a lexical pool field authored with dot syntax.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="KeyAtom">The interpolated string a key written <c>name[$"…"]</c> computes, which lowering evaluates
/// to the one key it spells, as it does the same atom in a read; <paramref name="Key"/> then holds the atom as
/// written.</param>
/// <param name="Operand">The authored indexed target, retained until lexical binding resolves its key.</param>
public sealed partial record RowRefNode(
    string Name,
    string? Key,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    bool FieldAccess = false,
    InterpolatedStringNode? KeyAtom = null,
    OperandExpressionNode? Operand = null
) : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <inheritdoc/>
    public override IReadOnlyList<SyntaxNode> Children() => ((KeyAtom, Operand) switch {
        (null, null) => [],
        ({ } atom, null) => [atom],
        (null, { } operand) => [operand],
        ({ } atom, { } operand) => [atom, operand],
    });
    /// <inheritdoc/>
    /// <remarks>A target that is a row and a key atom alone keeps its key text spelling the atom it holds.</remarks>
    public override SyntaxNode MapChildren(ISyntaxMap map) {
        ArgumentNullException.ThrowIfNull(map);
        var atom = map.Optional(parent: this, child: KeyAtom);
        var operand = map.Optional(parent: this, child: Operand);

        if (ReferenceEquals(objA: atom, objB: KeyAtom) && ReferenceEquals(objA: operand, objB: Operand)) {
            return this;
        }
        return (this with {
            Key = (((Operand is null) && (atom is not null)) ? Formatting.PuckPrinter.PrintExpression(expression: atom) : Key),
            KeyAtom = atom,
            Operand = operand,
        });
    }
}
/// <summary>Base class for a <c>setState</c>/<c>addState</c>/<c>push</c> right-hand side. Only the syntactic shape
/// is decided here (a string literal, a number carrying the <c>s</c> unit, or a parsed operand tree); classifying <see cref="RhsOperandNode"/> into
/// <c>Value</c>/<c>FromState</c>+<c>FromKey</c>/<c>Expression</c> per the spec's own table is lowering-stage work.</summary>
public abstract record RhsNode(int Offset = 0, int Length = 0, int Line = 1, int Column = 1)
    : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A string-literal right-hand side, destined for the effect's <c>Text</c> field.</summary>
/// <param name="Text">The decoded string value.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record RhsTextNode(
    string Text,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : RhsNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A number-with-<c>s</c>-unit right-hand side, destined for the effect's <c>ValueSeconds</c> field.</summary>
/// <param name="Seconds">The seconds value.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record RhsSecondsNode(
    decimal Seconds,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : RhsNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A parsed operand for the lowering
/// stage to classify (a single <c>Constant</c> token → <c>Value</c>, a single <c>State</c> token → <c>FromState</c>/
/// <c>FromKey</c>, anything else → an <c>Expression</c> program).</summary>
/// <param name="Expression">The parsed operand.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record RhsOperandNode(
    OperandExpressionNode Expression,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : RhsNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>Base class for every dedicated effect-statement node (§2). A call expression used as an effect —
/// <c>generate(...)</c> or any <c>Puck.World.Schema</c> extension arm — carries no dedicated node; it parses as an
/// ordinary <see cref="ExpressionStatementNode"/> wrapping a <see cref="CallExpressionNode"/>.</summary>
public abstract record EffectStatementNode(int Offset = 0, int Length = 0, int Line = 1, int Column = 1)
    : StatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>row[key] = rhs</c> — a <c>setState</c> effect.</summary>
public sealed partial record SetCellStatementNode(
    RowRefNode Target,
    RhsNode Rhs,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>row[key] += rhs</c> — an <c>addState</c> effect.</summary>
public sealed partial record AddCellStatementNode(
    RowRefNode Target,
    RhsNode Rhs,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>row[key] op= rhs</c> for an arithmetic or bitwise <c>op</c> beyond plain assignment and addition,
/// which have their own nodes. The operator is carried as written; which of them a document's own effects can
/// express is the lowering vocabulary's answer.</summary>
/// <param name="Target">The assigned row reference.</param>
/// <param name="Operator">The compound operator as written, without the trailing <c>=</c> (<c>-</c>, <c>*</c>,
/// <c>/</c>, <c>%</c>, <c>&amp;</c>, <c>|</c>, <c>^</c>, <c>&gt;&gt;</c>, <c>&lt;&lt;</c>).</param>
/// <param name="Rhs">The right-hand side.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record CompoundAssignStatementNode(
    RowRefNode Target,
    string Operator,
    RhsNode Rhs,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>push row = rhs</c> — a <c>pushState</c> effect. <c>PushState</c> carries no key, unlike set/add.</summary>
public sealed partial record PushStatementNode(
    RowRefNode Target,
    RhsNode Rhs,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>remove row</c> / <c>remove row[key]</c> — a <c>removeStateCell</c> effect.</summary>
public sealed partial record RemoveCellStatementNode(
    RowRefNode Target,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>schedule row in delay</c> — a <c>scheduleState</c> effect. <c>Delay</c> is any value expression the
/// call form's <c>delaySeconds</c> argument takes (a number with or without a time unit, a name, a template parameter,
/// arithmetic over them), lowered against the same field, so <c>schedule row in 0.4s</c> and
/// <c>scheduleState(state: row, delaySeconds: 0.4s)</c> are one effect. It is a plain decimal on the wire, never an
/// <c>ExpressionProgram</c>.</summary>
public sealed partial record ScheduleStatementNode(
    RowRefNode Target,
    ExpressionNode Delay,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>transform call(...)</c> — wraps <c>ActionEffect.TransformState</c> around whatever
/// <c>StateTransform</c> call-form value follows. The destination is the call's own argument, so the statement
/// carries no result name of its own.</summary>
public sealed partial record TransformStatementNode(
    CallExpressionNode Transform,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>transaction { ... } [onFailure { ... }]</c>. A dedicated node rather than two independent blocks, so
/// <c>onFailure</c> unambiguously binds to its own enclosing <c>transaction</c>.</summary>
/// <param name="MainEffects">The transaction's own effect statements, in source order.</param>
/// <param name="OnFailureEffects">The <c>onFailure</c> body's effect statements, or <see langword="null"/> when absent.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TransactionStatementNode(
    [property: SyntaxBody] IReadOnlyList<StatementNode> MainEffects,
    [property: SyntaxBody(alternate: true)] IReadOnlyList<StatementNode>? OnFailureEffects,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets the span of the <c>onFailure</c> keyword itself, so a refusal drawn about that block reports
    /// on its own line rather than on the <c>transaction</c> that carries it.</summary>
    public SourceSpan? OnFailureSpan { get; init; }
}
/// <summary><c>if Gate { ... } [else { ... }]</c>, and the <c>else if</c> chain an <c>Else</c> holding a single
/// nested <see cref="IfStatementNode"/> spells. Inside a rule body, branches accept every rule-body statement: when
/// the condition folds at compile time, the chosen branch splices in place; when the condition reads state, a
/// <c>puck.world.definition.v1</c> rule lowers it to <c>ActionEffect.If</c> over effects only (refusing rule-body-only
/// declarations with PUCK147) and a <c>puck.cartridge.v1</c> rule lowers it to its own <c>if</c> action.</summary>
/// <param name="Condition">The branch gate, parsed by the same reader a rule's own <c>when</c> uses.</param>
/// <param name="Then">The statements run when the gate holds.</param>
/// <param name="Else">The statements run when it does not, or <see langword="null"/> for a bare <c>if</c>.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record IfStatementNode(
    PredicateNode Condition,
    [property: SyntaxBody(nameof(IfStatementNode.Condition))] IReadOnlyList<StatementNode> Then,
    [property: SyntaxBody(alternate: true)] IReadOnlyList<StatementNode>? Else,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets whether <see cref="Condition"/> is already the residual of a compile-time fold
    /// (<see cref="Lowering.DocumentLowering.ExpandBody"/>'s <c>foldIf</c>), so the runtime lowering reads it as it
    /// stands rather than folding it again. The parser never sets it.</summary>
    public bool ConditionFolded { get; init; }
}
/// <summary><c>repeat Count as name { ... }</c> — a bounded loop whose body runs <c>Count</c> times with
/// <c>name</c> bound to 0, 1, … Count-1. The count is a COUNT, never a range: there is no start operand to get
/// wrong and no inclusive/exclusive question to answer. A vocabulary that unrolls at compile time needs the count
/// to be a constant expression; that is the vocabulary's refusal to make, not the parser's.</summary>
/// <param name="Count">The number of iterations.</param>
/// <param name="Index">The name bound to the iteration ordinal inside <paramref name="Body"/>.</param>
/// <param name="Body">The statements run once per iteration.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record RepeatStatementNode(
    ExpressionNode Count,
    string Index,
    [property: SyntaxBody(nameof(RepeatStatementNode.Count))] IReadOnlyList<StatementNode> Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>break</c> — leaves the innermost enclosing <see cref="RepeatStatementNode"/>. Parsed anywhere a
/// statement is; whether a <c>break</c> outside a loop is an error is the lowering vocabulary's call, since only it
/// knows what its own runtime does with one.</summary>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record BreakStatementNode(
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>Claims an available pool slot and binds its record fields under an alias for the nested effects.</summary>
public sealed partial record ClaimStatementNode(
    string Pool,
    string Alias,
    [property: SyntaxBody] IReadOnlyList<StatementNode> Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(Offset, Length, Line, Column);
/// <summary>Claims an available pair-pool slot for two already-bound record instances.</summary>
public sealed partial record ClaimPairStatementNode(
    string Pool,
    string Left,
    string Right,
    string Alias,
    [property: SyntaxBody] IReadOnlyList<StatementNode> Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(Offset, Length, Line, Column);
/// <summary>Releases the slot currently bound to a pool alias.</summary>
public sealed partial record ReleaseStatementNode(
    string Alias,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(Offset, Length, Line, Column);
/// <summary>Iterates a named pool and binds each slot under an alias for the nested effects.</summary>
public sealed partial record PoolForEachStatementNode(
    string Pool,
    string Alias,
    [property: SyntaxBody] IReadOnlyList<StatementNode> Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(Offset, Length, Line, Column);
/// <summary><c>draw from [to] to</c> — syntactic sugar lowering to <c>StateTransform.Transfer</c> with <c>Selector = First</c> and count 1.</summary>
/// <param name="From">The pile a token leaves, named as any effect names a row.</param>
/// <param name="To">The pile the token joins.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record DrawStatementNode(
    RowRefNode From,
    RowRefNode To,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>deal Count [from] from [to] to</c> — syntactic sugar lowering to <c>StateTransform.Transfer</c> with <c>Selector = First</c> and count <paramref name="Count"/>.</summary>
/// <param name="Count">The number of tokens moved: the value a transfer's <c>count</c> takes, so a literal, a name
/// or arithmetic known at compile time.</param>
/// <param name="From">The pile the tokens leave, named as any effect names a row.</param>
/// <param name="To">The pile the tokens join.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record DealStatementNode(
    ExpressionNode Count,
    RowRefNode From,
    RowRefNode To,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>shuffle pile [with] draw</c> — syntactic sugar lowering to <c>StateTransform.Shuffle</c>.</summary>
/// <param name="Row">The pile shuffled, named as any effect names a row.</param>
/// <param name="Draw">The draw stream that orders it.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ShuffleStatementNode(
    RowRefNode Row,
    RowRefNode Draw,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : EffectStatementNode(
    Offset,
    Length,
    Line,
    Column
);
