using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Ast;

/// <summary>Base class for all Abstract Syntax Tree nodes in the Puck authoring language.</summary>
/// <param name="Offset">The 0-based character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public abstract record SyntaxNode(int Offset = 0, int Length = 0, int Line = 1, int Column = 1) {
    /// <summary>Gets the source text span of this node.</summary>
    public SourceSpan Span => new(
        Offset,
        Length,
        Line,
        Column
    );
    /// <summary>Gets the comments, blank lines, and line breaks the author wrote around this node.</summary>
    public SyntaxTrivia Trivia { get; init; } = SyntaxTrivia.None;

    /// <summary>Returns this node carrying <paramref name="trivia"/> in place of its own.</summary>
    /// <param name="trivia">The trivia to attach.</param>
    /// <returns>A copy of this node, of this node's own type, carrying <paramref name="trivia"/>.</returns>
    public SyntaxNode WithTrivia(SyntaxTrivia trivia) => (this with { Trivia = trivia });
    /// <summary>Returns every syntax node this node holds directly, in the order the node declares them.</summary>
    /// <returns>The node's children; empty for a leaf.</returns>
    /// <remarks>An operand's atoms and a cell key's atom are children, since a reference walk has to reach their
    /// holes, but they were parsed from their own text and carry offsets into it, so
    /// <see cref="SyntaxWalk.PathAt"/> never stands in one. A member carrying a sub-grammar as text or as another
    /// tree (a pattern's match, an operand's parsed expression) holds no children.</remarks>
    public abstract IReadOnlyList<SyntaxNode> Children();
    /// <summary>Returns this node with each child replaced by what <paramref name="map"/> answers for it.</summary>
    /// <param name="map">The answer for each child position.</param>
    /// <returns>The rebuilt node, of this node's own type, carrying this node's span and trivia; this node itself
    /// when <paramref name="map"/> changed no child.</returns>
    public abstract SyntaxNode MapChildren(ISyntaxMap map);
}
/// <summary>Represents a top-level authoring document.</summary>
/// <param name="Schema">The schema identifier (e.g., 'puck.world.definition.v1').</param>
/// <param name="Statements">The top-level statements composing the document.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record DocumentNode(
    string? Schema,
    IReadOnlyList<StatementNode> Statements,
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
    /// <summary>Gets the span of the <c>schema:</c> header itself, so the trivia above it is the document's own
    /// rather than the first statement's. Empty when no schema was authored.</summary>
    public SourceSpan SchemaSpan { get; init; }
}
/// <summary>Base class for all statement nodes.</summary>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public abstract record StatementNode(int Offset = 0, int Length = 0, int Line = 1, int Column = 1)
    : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets the <c>allow</c> lines written directly before this statement, each acknowledging one
    /// diagnostic the author means to keep. They cover this statement's span and nothing else, never reach the
    /// lowered document, and change nothing a source means; only the diagnostics a compile reports read them
    /// (<see cref="Diagnostics.SourceAcknowledgements"/>).</summary>
    [SyntaxAnnotation]
    public IReadOnlyList<AllowNode> Allows { get; init; } = [];
}
/// <summary>One acknowledged diagnostic: <c>allow PUCK122 "why"</c>, written on the line before the row, <c>let</c>
/// or other statement it covers.</summary>
/// <param name="Code">The diagnostic code acknowledged (<see cref="Diagnostics.PuckDiagnosticCodes"/>).</param>
/// <param name="Reason">Why the author keeps what the diagnostic reports.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record AllowNode(
    string Code,
    string Reason,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>An expression used as a statement: e.g., a template invocation or call expression.</summary>
/// <param name="Expression">The evaluated expression.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ExpressionStatementNode(
    ExpressionNode Expression,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets whether this invocation was authored with the compile-time <c>use</c> keyword.</summary>
    public bool IsUse { get; init; }
    /// <summary>Gets the optional namespace applied to a <c>use</c> expansion.</summary>
    public string? UseAlias { get; init; }
}
/// <summary>An import declaration: <c>import "name" [as alias]</c>. The name names another source or document
/// beside the importer, never one of its files, and the import brings in what that names offers an importer
/// (<see cref="Modules.ModuleResolver"/>, <see cref="Lowering.IDocumentVocabulary.TryResolveImport"/>).</summary>
/// <param name="Path">The imported name, relative to the importing source's directory.</param>
/// <param name="Alias">The optional alias prefix for declared symbols.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ImportNode(
    string Path,
    string? Alias,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
) {
    // The suffixes of the files a name is carried in, the longest first, so a document file's whole suffix is the one
    // a spelling sheds.
    private static readonly string[] FileSuffixes = [".world.json", ".json", ".puck"];

    /// <summary>Gets the specific declarations selected by <c>import "lib" { a, b }</c>, or empty when all exported
    /// declarations of the library are imported.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];
    /// <summary>Gets whether this document import supplies defaults for ordinary imports.</summary>
    public bool Defaults { get; init; }
    /// <summary>Gets whether the import spells a file (<c>"skies.puck"</c>, <c>"theme.world.json"</c>) rather than
    /// the name it carries. An import has one spelling, the name, so a file spelling is refused by name
    /// (<see cref="Diagnostics.PuckDiagnosticCodes.ImportNamesFile"/>) and resolves nothing.</summary>
    public bool NamesFile => (Suffix.Length > 0);
    /// <summary>Gets the name the import means: its spelling less any file suffix.</summary>
    public string Name => Path[..^Suffix.Length];

    private string Suffix => (FileSuffixes.FirstOrDefault(predicate: suffix => Path.EndsWith(
        comparisonType: StringComparison.OrdinalIgnoreCase,
        value: suffix
    )) ?? string.Empty);
}
/// <summary>An export declaration exposing named symbols under a specific facet.</summary>
/// <param name="Facet">The export facet ('read', 'action', or 'binding').</param>
/// <param name="Names">The declared export names.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ExportNode(
    string Facet,
    IReadOnlyList<string> Names,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets whether the author wrote an export facet before the names.</summary>
    public bool FacetExplicit { get; init; } = true;
    /// <summary>Gets the authored span of each name's last segment, in order.</summary>
    public IReadOnlyList<SourceSpan> NameSpans { get; init; } = [];
}
/// <summary>A compile-time variable declaration: <c>let name = expression</c>.</summary>
/// <param name="Name">The identifier name.</param>
/// <param name="Value">The initializer expression.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record LetNode(
    string Name,
    ExpressionNode Value,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets the defining source path when this declaration came through an import.</summary>
    public string? DefinitionPath { get; init; }
    /// <summary>Gets the declaration's authored name span.</summary>
    public SourceSpan? NameSpan { get; init; }
}
/// <summary>A compile-time parametric template: <c>template name(p1 = v1, ...) { ... }</c>.</summary>
/// <param name="Name">The template identifier.</param>
/// <param name="Parameters">The formal parameters with optional default expressions.</param>
/// <param name="Body">The block containing the template definition.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TemplateNode(
    string Name,
    IReadOnlyList<TemplateParameterNode> Parameters,
    BlockNode Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : StatementNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets whether this declaration was authored as a typed <c>module</c>.</summary>
    public bool IsModule { get; init; }
    /// <summary>Gets whether this template declares a presentation shading program.</summary>
    public bool IsShade { get; init; }
    /// <summary>Gets whether this declaration was authored as a <c>rule template</c>: its body is rule-body statements
    /// (locals, a gate, effects), spliced into the rule body that calls it as a rule-body <c>for</c> is.</summary>
    public bool IsRuleBody { get; init; }
    /// <summary>Gets the defining source path when this declaration came through an import.</summary>
    public string? DefinitionPath { get; init; }
    /// <summary>Gets the declaration's authored name span.</summary>
    public SourceSpan? NameSpan { get; init; }
}
/// <summary>One formal parameter of a template declaration.</summary>
/// <param name="Name">The parameter name.</param>
/// <param name="DefaultValue">The optional default expression when omitted by caller.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record TemplateParameterNode(
    string Name,
    ExpressionNode? DefaultValue,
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
    /// <summary>Gets the optional module parameter kind.</summary>
    public string? Kind { get; init; }
    /// <summary>Gets the optional physical unit annotation (<c>height: m</c>) checked when an argument binds this parameter.</summary>
    public string? Unit { get; init; }
    /// <summary>Gets whether this shade parameter shapes the program rather than its runtime data.</summary>
    public bool IsStructural { get; init; }
    /// <summary>Gets the exports a <c>Module</c> argument must provide.</summary>
    public IReadOnlyList<string> RequiredExports { get; init; } = [];
}
/// <summary>A structural block statement: <c>identifier ["name"] { ... }</c>.</summary>
/// <param name="Identifier">The block section identifier (e.g., 'host', 'views', 'layout', 'seatRig').</param>
/// <param name="Name">An optional name identifying the instance (e.g. 'overview', 'figure-study').</param>
/// <param name="Target">An optional second identifier (e.g., 'solid Prism').</param>
/// <param name="Statements">The statements and properties enclosed in the block.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="NameExpression">An interpolated name, when the header wrote one instead of a literal; only a
/// lowering scope can resolve it, so <see cref="Name"/> stays null until then.</param>
public sealed partial record BlockNode(
    string Identifier,
    string? Name,
    string? Target,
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
) {
    /// <summary>Gets a value indicating whether <see cref="Name"/> was written as a quoted string rather than as a
    /// bare identifier. Both spellings read back the same string, so only a printer reads this.</summary>
    public bool NameQuoted { get; init; }
    /// <summary>Gets a value indicating whether <see cref="Identifier"/> was written as a quoted string rather than as
    /// a bare identifier. A quoted identifier opens no statement its word would otherwise open, and names a member
    /// that is not one bare name, so a printer writes it back quoted.</summary>
    public bool IdentifierQuoted { get; init; }
}
/// <summary>A key-value property assignment: <c>name: expression</c> or <c>name = expression</c>, or in a block's body a
/// member whose name is computed, as a table body's cell key is: <c>$"…": expression</c> or <c>[expression]: expression</c>,
/// which a compile-time <c>for</c> writes once an iteration under a different name.</summary>
/// <param name="Name">The property name, or an empty string when <see cref="NameExpression"/> computes it.</param>
/// <param name="Value">The assigned expression value.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="NameExpression">A computed name, written as an interpolation or an expression in brackets, or
/// <see langword="null"/> for a name written out; only a lowering scope can resolve it.</param>
public sealed partial record PropertyNode(
    string Name,
    ExpressionNode Value,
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
/// <summary>Base class for all expression nodes.</summary>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public abstract record ExpressionNode(int Offset = 0, int Length = 0, int Line = 1, int Column = 1)
    : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets whether explicit parentheses make this value an expression when used as a cell key.</summary>
    public bool Parenthesized { get; init; }
    internal (int Open, int Close)? Group { get; init; }
    /// <summary>Gets where this node was authored when an inlining brought it from another place: the source of the
    /// function body it came from and the calls that inlined it, or <see langword="null"/> for a node standing where it
    /// was written. Only an inlining that traces origins sets it (<see cref="Lowering.DocumentLowering.InlineFunctions"/>);
    /// record copies keep it, and structural identity ignores it.</summary>
    public SourceOrigin? Origin { get; init; }

    /// <inheritdoc/>
    public virtual bool Equals(ExpressionNode? other) => (ReferenceEquals(objA: this, objB: other) ||
        ((other is not null) && base.Equals(other: other) && (Parenthesized == other.Parenthesized) && Nullable.Equals(n1: Group, n2: other.Group)));
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(value1: base.GetHashCode(), value2: Parenthesized, value3: Group);
}
/// <summary>A literal scalar value (string, integer, float, boolean, or null) with optional unit suffix.</summary>
/// <param name="Value">The parsed raw value object.</param>
/// <param name="Unit">The optional unit symbol (e.g. 's', 'hz', 'deg').</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
/// <param name="RawText">
/// The exact author-typed digits of a numeric literal, before they were parsed into <see cref="Value"/>: for a
/// fractional literal the sign, integer part, fractional part, and exponent; for a hexadecimal literal the sign and
/// the <c>0x</c> spelling. A consumer that needs the author's own precision (an exact-fraction reduction, never a
/// double's raw bits) or the author's own base reads this instead of re-deriving text from the parsed value. Null
/// for every other literal, including a plain decimal integer, a bool, a string, or a value produced by folding an
/// expression rather than by parsing source text directly.
/// </param>
public sealed partial record LiteralExpressionNode(
    object? Value,
    string? Unit = null,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1,
    string? RawText = null
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets a value indicating whether a string value was written inside a <c>"""</c> fence, which carries
    /// no escapes. Only a printer reads this; both spellings decode to the same value.</summary>
    public bool RawFenced { get; init; }
}
/// <summary>A hex color literal: <c>#RRGGBB</c> or <c>#RRGGBBAA</c>.</summary>
/// <param name="Hex">The raw hex string including '#'.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ColorExpressionNode(
    string Hex,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A bare identifier reference: <c>foo</c>.</summary>
/// <param name="Name">The identifier name.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record IdentifierExpressionNode(
    string Name,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets the last segment's authored span when the identifier covers more than that name.</summary>
    public SourceSpan? NameSpan { get; init; }
}
/// <summary>A member access expression: <c>target.member</c>.</summary>
/// <param name="Target">The object or namespace expression.</param>
/// <param name="Member">The member identifier.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record MemberAccessExpressionNode(
    ExpressionNode Target,
    string Member,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets the authored member name span.</summary>
    public SourceSpan? NameSpan { get; init; }
}
/// <summary>A function or operation invocation: <c>name(arg1, name2: arg2)</c>.</summary>
/// <param name="Name">The function or operation name.</param>
/// <param name="Arguments">The positional and named argument expressions.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record CallExpressionNode(
    string Name,
    IReadOnlyList<ArgumentNode> Arguments,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Whether the call invokes a builtin already resolved at the site that passed it.</summary>
    public bool IsBuiltin { get; internal init; }
    /// <summary>Gets the authored span of the callee's last segment.</summary>
    public SourceSpan? NameSpan { get; init; }
}
/// <summary>An argument to a call expression, optionally named.</summary>
/// <param name="Name">The parameter name when explicitly named.</param>
/// <param name="Value">The argument expression.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ArgumentNode(
    string? Name,
    ExpressionNode Value,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : SyntaxNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A binary operator expression: <c>left op right</c>.</summary>
/// <param name="Left">The left-hand expression.</param>
/// <param name="Operator">The operator token ('+', '-', '*', '/', '==', '!=', '&gt;=', etc.).</param>
/// <param name="Right">The right-hand expression.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record BinaryExpressionNode(
    ExpressionNode Left,
    string Operator,
    ExpressionNode Right,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A run of infix operators of one binding level written without grouping, three operands or more:
/// <c>a + b - c + d</c>. It stands for the left-associated operations <c>((a + b) - c) + d</c>, one node however long
/// the run, so its length is no nesting: the parser, the trivia walk, the evaluator and the printer each walk its
/// operands in a loop. Two operands are a <see cref="BinaryExpressionNode"/>; a coalescence (<c>??</c>) never forms
/// a run.</summary>
/// <param name="Operands">The operands in written order, at least three.</param>
/// <param name="Operators">The operators, one fewer than the operands: <c>Operators[i]</c> joins the run before it to
/// <c>Operands[i + 1]</c>.</param>
/// <param name="Ends">For each operator, the source offset just past the operand it joins, where the left-associated
/// operation it stands for ends; every such operation starts where the run does.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ChainExpressionNode(
    IReadOnlyList<ExpressionNode> Operands,
    IReadOnlyList<string> Operators,
    IReadOnlyList<int> Ends,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Returns the left-associated operation the operator at <paramref name="index"/> stands for, over the
    /// value of the run before it: the node the parser would have built for that operator, with its span.</summary>
    /// <param name="index">The operator's index.</param>
    /// <param name="left">The run before the operator, or a stand-in for it.</param>
    /// <returns>The operation.</returns>
    public BinaryExpressionNode Link(int index, ExpressionNode left) => new(
        Column: Column,
        Left: left,
        Length: (Ends[index] - Offset),
        Line: Line,
        Offset: Offset,
        Operator: Operators[index],
        Right: Operands[index + 1]
    ) {
        Trivia = Trivia.TokenLink(index),
    };
    /// <summary>Returns the run as the left-associated operations it stands for, for a consumer that reads two
    /// operands at a time. The result nests as deep as the run is long.</summary>
    /// <returns>The outermost operation, parenthesized when the run is.</returns>
    public BinaryExpressionNode ToBinary() {
        var folded = Operands[0];

        for (var index = 0; (index < Operators.Count); index++) {
            folded = Link(index: index, left: folded);
        }
        var outer = (BinaryExpressionNode)folded;

        return (outer with { Parenthesized = Parenthesized, Trivia = (Trivia with { AfterToken = outer.Trivia.AfterToken, BeforeToken = outer.Trivia.BeforeToken, TokenLinks = null }) });
    }
}
/// <summary>A run of one prefix operator written over one operand, two or more: <c>not not ready</c>, <c>- -x</c>. It
/// stands for the operator applied <see cref="Count"/> times, innermost first, one node however long the run.</summary>
/// <param name="Operator">The operator token (<c>not</c>, <c>-</c> or <c>~</c>).</param>
/// <param name="Count">How many times the operator is written, at least two.</param>
/// <param name="Operand">The expression the innermost operator applies to.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record PrefixChainExpressionNode(
    string Operator,
    int Count,
    ExpressionNode Operand,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Returns the run as the nested prefix operations it stands for, for a consumer that reads one operator
    /// at a time. The result nests as deep as the run is long.</summary>
    /// <returns>The outermost operation, parenthesized when the run is.</returns>
    public UnaryExpressionNode ToUnary() {
        var nested = new UnaryExpressionNode(Column: Column, Length: Length, Line: Line, Offset: Offset, Operand: Operand, Operator: Operator);

        for (var index = 1; (index < Count); index++) {
            nested = new UnaryExpressionNode(Column: Column, Length: Length, Line: Line, Offset: Offset, Operand: nested, Operator: Operator);
        }
        return (nested with { Parenthesized = Parenthesized, Trivia = Trivia });
    }
}
/// <summary>A conditional expression: <c>condition ? whenTrue : whenFalse</c>, the rule language's own spelling of
/// <c>ExpressionOp.Select</c>. It binds looser than every infix operator and associates to the right, so
/// <c>a ? x : b ? y : z</c> reads as a chain.</summary>
/// <param name="Condition">The condition; a nonzero value selects <paramref name="WhenTrue"/>.</param>
/// <param name="WhenTrue">The value a true condition selects.</param>
/// <param name="WhenFalse">The value a false condition selects.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ConditionalExpressionNode(
    ExpressionNode Condition,
    ExpressionNode WhenTrue,
    ExpressionNode WhenFalse,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A value function's parameters and body: the value of the <see cref="LetNode"/> a
/// <c>function name(p, q = d) = body</c> declaration lowers to. It is compile-time, non-recursive and inlined: a call
/// in a document value or a shade program evaluates the body with its arguments bound (a parameter may be given a
/// function, which the body calls), and a call in a rule operand splices the body with its arguments substituted, so
/// the program is the expression written out.</summary>
/// <param name="Parameters">The parameters, each with an optional default.</param>
/// <param name="Body">The expression the function stands for.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record FunctionExpressionNode(
    IReadOnlyList<TemplateParameterNode> Parameters,
    ExpressionNode Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A name bound for one expression: <c>let name = value in body</c>. In a document value it evaluates
/// <paramref name="Value"/> once and <paramref name="Body"/> with the name bound to it; in a rule operand the body is
/// the program, with the value in place of the name.</summary>
/// <param name="Name">The name <paramref name="Body"/> reads.</param>
/// <param name="Value">The bound value; the name is not visible in it.</param>
/// <param name="Body">The expression the whole stands for.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record LetExpressionNode(
    string Name,
    ExpressionNode Value,
    ExpressionNode Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A record derived from another: <c>base with { member: value }</c> or <c>base with overrides</c>. It
/// evaluates to <paramref name="Base"/>'s object with each member <paramref name="Overrides"/> carries replaced, and
/// those it does not have added; shallow, so a nested override is spelled by nesting
/// (<c>weathering: plate.weathering with { seed: 72 }</c>). It lowers to the object written out.</summary>
/// <param name="Base">The record derived from; it evaluates to an object at compile time.</param>
/// <param name="Overrides">The object expression whose members replace or join the base's.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record WithExpressionNode(
    ExpressionNode Base,
    ExpressionNode Overrides,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A compile-time <c>for</c> loop producing elements directly inside an array literal:
/// <c>[for item in sequence { expr }]</c> or <c>[for (item, index) in sequence { expr }]</c>. Lowers to the flattened
/// sequence of element values across every iteration, identical to <c>map</c>/<c>flatMap</c> or writing the elements
/// out.</summary>
/// <param name="Item">The per-element loop variable name.</param>
/// <param name="Index">Optional 0-based iteration index variable name.</param>
/// <param name="Sequence">The compile-time array expression iterated over.</param>
/// <param name="Body">The element expressions produced on each iteration.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ForExpressionNode(
    string Item,
    string? Index,
    ExpressionNode Sequence,
    IReadOnlyList<ExpressionNode> Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets optional <c>let</c> declarations scoped to each iteration before <see cref="Body"/> evaluates.</summary>
    public IReadOnlyList<LetNode> Bindings { get; init; } = [];
}
/// <summary>A prefix operator expression: <c>-operand</c> or <c>~operand</c>, the rule language's two prefix
/// operators. A negative NUMERIC LITERAL never reaches this node — the primary reader folds the sign into the literal
/// so a unit suffix still reads against the value it signs (<c>-1.5m</c>) — so a <c>-</c> node's operand is always an
/// identifier, call, member access, or parenthesized expression.</summary>
/// <param name="Operator">The operator token ('-' or '~').</param>
/// <param name="Operand">The expression the operator applies to.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record UnaryExpressionNode(
    string Operator,
    ExpressionNode Operand,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A value with its unit annotated, as <c>let reach: m = 3</c> writes it: a bare number is read in the unit,
/// and a value that already carries a dimension must carry the unit's. It exists only at compile time and lowers to
/// the number in the field's own unit.</summary>
/// <param name="Value">The annotated value.</param>
/// <param name="Unit">The unit as written (<c>m</c>, <c>m/s</c>, <c>m/s^2</c>).</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record UnitAnnotationNode(
    ExpressionNode Value,
    string Unit,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary><c>for item in sequence { … }</c>, or <c>for (item, index) in sequence { … }</c> — a COMPILE-TIME
/// expansion whose body statements are emitted once per element, in place. Distinct from a cartridge rule's
/// <c>repeat</c>, which is a loop the machine itself runs.</summary>
/// <param name="Item">The name bound to each element.</param>
/// <param name="Index">The name bound to each element's ordinal, or <see langword="null"/>.</param>
/// <param name="Sequence">The expression yielding the array to walk.</param>
/// <param name="Body">The statements emitted per element.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ForStatementNode(
    string Item,
    string? Index,
    ExpressionNode Sequence,
    [property: SyntaxBody(nameof(ForStatementNode.Sequence))] IReadOnlyList<StatementNode> Body,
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
/// <summary>A compile-time <c>if cond { … } else { … }</c> in document or section position: the rows of the branch
/// the condition selects are emitted in place, and the other branch is never lowered. Distinct from a rule body's
/// <see cref="IfStatementNode"/>, which the rule evaluates when it runs.</summary>
/// <param name="Condition">The condition, known at compile time; zero and absence are false.</param>
/// <param name="Then">The statements emitted when the condition holds.</param>
/// <param name="Else">The statements emitted otherwise, or <see langword="null"/> when there is no <c>else</c>; an
/// <c>else if</c> is one nested <see cref="ConditionalStatementNode"/>.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ConditionalStatementNode(
    ExpressionNode Condition,
    [property: SyntaxBody(nameof(ConditionalStatementNode.Condition))] IReadOnlyList<StatementNode> Then,
    [property: SyntaxBody(alternate: true)] IReadOnlyList<StatementNode>? Else,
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
/// <summary>An index read: <c>target[index]</c>. An array takes a whole-number index, an object takes a string
/// key.</summary>
/// <param name="Target">The indexed expression.</param>
/// <param name="Index">The index or key.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record IndexExpressionNode(
    ExpressionNode Target,
    ExpressionNode Index,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A lambda: <c>item =&gt; expression</c>, or <c>(running, item) =&gt; expression</c>. It is a function a
/// call passes on (to a collection builtin, a function or a template) or a name binds, and is inlined where it is
/// called while lowering, never kept in the document (<c>DocumentLowering.CallableOf</c>).</summary>
/// <param name="Parameters">The parameter names, in written order.</param>
/// <param name="Body">The expression each application evaluates.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record LambdaExpressionNode(
    IReadOnlyList<string> Parameters,
    ExpressionNode Body,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>An array or vector expression: <c>[elem1, elem2, ...]</c>.</summary>
/// <param name="Elements">The enclosed expressions.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ArrayExpressionNode(
    IReadOnlyList<ExpressionNode> Elements,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>A range expression: <c>start..end</c>.</summary>
/// <param name="Start">The start bound expression, or <see langword="null"/> for an open start.</param>
/// <param name="End">The end bound expression, or <see langword="null"/> for an open end.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record RangeExpressionNode(
    ExpressionNode? Start,
    ExpressionNode? End,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>An anonymous inline object: <c>{ key: value, ... }</c>.</summary>
/// <param name="Properties">The properties declared within the object.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ObjectExpressionNode(
    IReadOnlyList<PropertyNode> Properties,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
);
/// <summary>An addon capability request statement: <c>request Capability "subject"</c>.</summary>
/// <param name="Capability">The requested capability name (e.g. Mutate, Observe, Emit, Control).</param>
/// <param name="Subject">The subject string (e.g. "section:state", "screen:0", "channel:events").</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record AddonRequestNode(
    string Capability,
    string Subject,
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
/// <summary>An addon machine-memory watch declaration: <c>watchMemory screen: 0, address: 0x02000000, length: 4</c>.</summary>
/// <param name="Screen">The screen-surface index hosting the watched machine.</param>
/// <param name="Address">The bus address to watch.</param>
/// <param name="WatchLength">The byte-range length (1..8).</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record AddonMemoryWatchNode(
    int Screen,
    long Address,
    int WatchLength,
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
/// <summary>A synthetic statement emitted during parser error recovery representing a failed statement span.</summary>
/// <param name="Message">The error message describing the failure.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record ErrorStatementNode(
    string Message,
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
/// <summary>One piece of an interpolated string.</summary>
public abstract record InterpolationSegment {
    private protected InterpolationSegment() {
    }

    /// <summary>Text carried through as written.</summary>
    /// <param name="Text">The literal run, with <c>{{</c>/<c>}}</c> already folded to one brace.</param>
    public sealed record Literal(string Text) : InterpolationSegment;
    /// <summary>A <c>{…}</c> hole, evaluated and formatted where it stands.</summary>
    /// <param name="Expression">The hole's expression.</param>
    public sealed record Hole(ExpressionNode Expression) : InterpolationSegment;
}
/// <summary>A parsed name, cell key or expression whose identifiers the document vocabulary binds by position.
/// The original text is retained for diagnostics and unchanged-source formatting.</summary>
/// <remarks>An interpolated string inside the text is an atom: it computes one name or one number while
/// lowering, and the operand grammar reads the result where the atom stood. The atoms are held parsed, so a
/// rewrite and a reference walk reach their holes. <see cref="Parsing.PuckParser.CreateOperand(string, Lowering.DocumentValueForm, int, int, int, int)"/> builds the node
/// with the atoms its text holds.</remarks>
/// <param name="Text">The operand text, trimmed.</param>
/// <param name="Form">Which grammar the vocabulary reads <paramref name="Text"/> in.</param>
/// <param name="Atoms">The interpolated strings inside <paramref name="Text"/>, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record OperandExpressionNode(
    string Text,
    Lowering.DocumentValueForm Form,
    IReadOnlyList<OperandAtom> Atoms,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets the parsed operand tree. Names remain unresolved until the document vocabulary lowers it.</summary>
    public Puck.State.ExpressionSpelling.SyntaxNode? Syntax { get; init; }
    /// <summary>Gets the syntax refusal, or an empty string when <see cref="Syntax"/> is present.</summary>
    public string SyntaxError { get; init; } = string.Empty;
    /// <summary>Gets a value indicating whether the parser already reported <see cref="SyntaxError"/> at this
    /// operand, so lowering, which reports the refusal of an operand the parser did not check, does not report it a
    /// second time.</summary>
    public bool SyntaxErrorReported { get; init; }

    /// <inheritdoc/>
    public override IReadOnlyList<SyntaxNode> Children() => ((Atoms.Count == 0) ? [] : [.. Atoms.Select(selector: static atom => atom.Value)]);
    /// <inheritdoc/>
    /// <remarks>The operand's text and atom spans are rebuilt around the answers, so the text never spells
    /// anything but what the node holds.</remarks>
    public override SyntaxNode MapChildren(ISyntaxMap map) => Rebuilt(map: map, syntax: Syntax);
    /// <summary>Returns this operand around <paramref name="syntax"/> and the atoms <paramref name="map"/> answers,
    /// with its text and atom spans spelling them.</summary>
    /// <param name="map">The answer for each atom.</param>
    /// <param name="syntax">The operand tree to carry; its atom indices index this operand's atoms.</param>
    /// <returns>The rebuilt operand; this operand itself when neither the tree nor the printed atoms changed, or
    /// when it holds no tree to print.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is <see langword="null"/>.</exception>
    public OperandExpressionNode Rebuilt(ISyntaxMap map, Puck.State.ExpressionSpelling.SyntaxNode? syntax) {
        ArgumentNullException.ThrowIfNull(map);
        var atoms = ((Atoms.Count == 0) ? [] : new InterpolatedStringNode[Atoms.Count]);
        var changed = !Equals(objA: syntax, objB: Syntax);

        for (var index = 0; (index < atoms.Length); index++) {
            atoms[index] = map.One(parent: this, child: Atoms[index].Value);
            changed |= (!ReferenceEquals(objA: atoms[index], objB: Atoms[index].Value) && !string.Equals(
                a: Formatting.PuckPrinter.PrintExpression(expression: atoms[index]),
                b: Formatting.PuckPrinter.PrintExpression(expression: Atoms[index].Value),
                comparisonType: StringComparison.Ordinal
            ));
        }
        return ((!changed || (syntax is null)) ? this : Parsing.PuckParser.RebuildOperand(atoms: atoms, original: this, syntax: syntax));
    }
}
/// <summary>One interpolated string inside an operand's text.</summary>
/// <param name="Start">The atom's first character within the operand's text.</param>
/// <param name="Length">The atom's length within the operand's text.</param>
/// <param name="Value">The parsed interpolated string.</param>
public sealed record OperandAtom(int Start, int Length, InterpolatedStringNode Value);
/// <summary>A <c>$"…"</c> or <c>$"""…"""</c> string, whose holes are evaluated while lowering.</summary>
/// <param name="Segments">The literal runs and holes, in written order.</param>
/// <param name="Offset">The character offset within the source text.</param>
/// <param name="Length">The character length of the node span.</param>
/// <param name="Line">The 1-based line number in source text.</param>
/// <param name="Column">The 1-based column number in source text.</param>
public sealed partial record InterpolatedStringNode(
    IReadOnlyList<InterpolationSegment> Segments,
    int Offset = 0,
    int Length = 0,
    int Line = 1,
    int Column = 1
) : ExpressionNode(
    Offset,
    Length,
    Line,
    Column
) {
    /// <summary>Gets a value indicating whether the string was written inside a <c>$"""</c> fence, which carries no
    /// escapes. Only a printer reads this; both spellings decode to the same segments.</summary>
    public bool RawFenced { get; init; }

    /// <inheritdoc/>
    public override IReadOnlyList<SyntaxNode> Children() => [.. Segments.OfType<InterpolationSegment.Hole>().Select(selector: static hole => hole.Expression)];
    /// <inheritdoc/>
    public override SyntaxNode MapChildren(ISyntaxMap map) {
        ArgumentNullException.ThrowIfNull(map);
        InterpolationSegment[]? rebuilt = null;

        for (var index = 0; (index < Segments.Count); index++) {
            if ((Segments[index] is InterpolationSegment.Hole hole) && (map.One(parent: this, child: hole.Expression) is var expression) && !ReferenceEquals(objA: expression, objB: hole.Expression)) {
                rebuilt ??= [.. Segments];
                rebuilt[index] = new InterpolationSegment.Hole(Expression: expression);
            }
        }
        return ((rebuilt is null) ? this : (this with { Segments = rebuilt }));
    }
}
