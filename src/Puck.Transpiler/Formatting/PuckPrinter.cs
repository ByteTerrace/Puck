using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;

namespace Puck.Transpiler.Formatting;

/// <summary>Prints a syntax tree back as <c>.puck</c> source.</summary>
/// <remarks>Printing is the only formatter: <c>puck format</c>, the language server's formatting request, and a
/// decompiler's output all parse and then print, so a formatted source can never mean something its author did not
/// write, and every one of them produces the same text. The layout a node prints in is the printer's own, except for
/// the comments, blank lines, and array or object line breaks the parse carried in on
/// <see cref="SyntaxTrivia"/>.</remarks>
public static partial class PuckPrinter {
    /// <summary>Prints a lowered value as a standalone Puck literal.</summary>
    public static string PrintValue(JsonNode? value) => PrintExpression(expression: ValueSyntax(value: value));
    /// <summary>Represents a lowered value as a Puck literal tree.</summary>
    /// <param name="value">The JSON value.</param>
    /// <returns>The corresponding literal expression.</returns>
    public static ExpressionNode ValueSyntax(JsonNode? value) => value switch {
        null => new LiteralExpressionNode(Value: null),
        JsonArray array => new ArrayExpressionNode(Elements: [.. array.Select(selector: ValueSyntax)]),
        JsonObject record => new ObjectExpressionNode(Properties: [.. record.Select(selector: pair =>
            new PropertyNode(Name: pair.Key, Value: ValueSyntax(value: pair.Value)))]),
        JsonValue scalar when (scalar.GetValueKind() == JsonValueKind.String) => new LiteralExpressionNode(Value: scalar.GetValue<string>()),
        JsonValue scalar when (scalar.GetValueKind() is JsonValueKind.True or JsonValueKind.False) => new LiteralExpressionNode(Value: scalar.GetValue<bool>()),
        _ => PuckParser.ParseExpression(source: value.ToJsonString()),
    };

    /// <summary>The spaces one indentation level costs. A <c>.puck</c> source has exactly one layout, so no caller,
    /// editor setting, or command-line option changes it.</summary>
    public const int IndentWidth = 2;
    /// <summary>The column a printed line stays within where the printer can break it: past it, a call's arguments,
    /// an array's elements and an object's properties take a line each, an operator or conditional chain breaks
    /// after its operators, and a gate after its <c>and</c> or <c>or</c>. A comment, a string and a key never break,
    /// so a line holding a long one passes it. Like <see cref="IndentWidth"/>, no caller or option changes it.</summary>
    public const int LineWidth = 120;

    /// <summary>Returns <paramref name="document"/> printed as source text.</summary>
    /// <param name="document">The tree to print.</param>
    /// <returns>The printed source, ending in a single newline.</returns>
    public static string Print(DocumentNode document) {
        ArgumentNullException.ThrowIfNull(argument: document);

        var writer = new Writer(wraps: true);

        writer.Document(document: document);

        return writer.ToString();
    }
    /// <summary>Returns <paramref name="document"/> printed as source text, or <see langword="null"/> when the tree
    /// carries a statement the parse failed on and the printer would silently drop.</summary>
    /// <param name="document">The tree to print.</param>
    /// <returns>The printed source, or <see langword="null"/>.</returns>
    public static string? TryPrint(DocumentNode document) {
        ArgumentNullException.ThrowIfNull(argument: document);

        var writer = new Writer(wraps: true);

        writer.Document(document: document);

        return (writer.Incomplete
            ? null
            : writer.ToString()
        );
    }
    /// <summary>Returns <paramref name="predicate"/> printed as the gate expression an author would write.</summary>
    /// <param name="predicate">The gate to print.</param>
    /// <returns>The printed gate, on one line and with no trailing newline.</returns>
    /// <remarks>Printed from the tree rather than copied from source, so the text is the same before and after a
    /// format — which is what lets a lowering carry a gate's own spelling into a document.</remarks>
    public static string PrintGate(PredicateNode predicate) {
        ArgumentNullException.ThrowIfNull(argument: predicate);

        var writer = new Writer(wraps: false);

        writer.Gate(predicate: predicate);

        return writer.ToString();
    }
    /// <summary>Returns <paramref name="expression"/> printed as an author would write it.</summary>
    /// <param name="expression">The expression to print.</param>
    /// <returns>The printed expression, with no trailing newline.</returns>
    public static string PrintExpression(ExpressionNode expression) {
        ArgumentNullException.ThrowIfNull(argument: expression);

        var writer = new Writer(wraps: false);

        writer.Value(expression: expression);

        return writer.ToString();
    }
    /// <summary>Parses <paramref name="source"/> and prints it back.</summary>
    /// <param name="source">The source text to format.</param>
    /// <param name="vocabulary">The vocabulary whose argument forms and bare modifiers the parse reads, or
    /// <see langword="null"/>.</param>
    /// <returns>The formatted source, or a null value with the diagnostics that stopped the parse, or with
    /// <see cref="PuckDiagnosticCodes.FormatRoundTrip"/> when the printed text does not parse back to the source's
    /// document (<see cref="SameDocument"/>).</returns>
    public static CompilationResult<string> Format(string source, IDocumentVocabulary? vocabulary = null) {
        ArgumentNullException.ThrowIfNull(argument: source);

        if (source.AsSpan().IsWhiteSpace()) {
            return new CompilationResult<string>(Diagnostics: new DiagnosticBag(), Value: string.Empty);
        }

        var parsed = PuckParser.ParseDocumentWithDiagnostics(
            source: source,
            vocabulary: vocabulary,
            defaultSchema: null,
            diagnostics: null,
            tokens: out var originalTokens
        );

        // What stops a format is a tree the parse could not build, never a diagnostic about what the tree MEANS:
        // an unfinished rule still formats while its author is writing it.
        if ((parsed.Value is not { } document) ||
            parsed.Diagnostics.Any(static diagnostic => diagnostic.Code is
                PuckDiagnosticCodes.OperandParse or PuckDiagnosticCodes.MissingSeparator or PuckDiagnosticCodes.DuplicateBinder) ||
            (TryPrint(document: document) is not { } printed)) {
            return new CompilationResult<string>(Diagnostics: parsed.Diagnostics, Value: null);
        }
        if (string.Equals(a: printed, b: source, comparisonType: StringComparison.Ordinal)) {
            return new CompilationResult<string>(Diagnostics: parsed.Diagnostics, Value: printed);
        }

        // A format never writes text that means something else: the printed text is parsed again and must hold the
        // document the source holds.
        var reparsed = PuckParser.ParseDocumentWithDiagnostics(printed, null, null, vocabulary, out var printedTokens);
        if (printedTokens is not null && MissingComment(originalTokens!, printedTokens) is { } missing) {
            var token = source[missing.Start..missing.End];
            parsed.Diagnostics.ReportError(
                PuckDiagnosticCodes.FormatCommentLoss,
                $"Formatting would drop the comment '{token}'.",
                originalTokens!.Span(missing.Start, missing.End)
            );
            return new CompilationResult<string>(Diagnostics: parsed.Diagnostics, Value: null);
        }
        if (printedTokens is not null && MissingComment(printedTokens, originalTokens!) is { } extra) {
            var token = printed[extra.Start..extra.End];
            var location = printedTokens.Span(extra.Start, extra.End);
            parsed.Diagnostics.ReportError(
                PuckDiagnosticCodes.FormatCommentLoss,
                $"Formatting would add another comment '{token}' at output line {location.Line}, column {location.Column}.",
                document.Span
            );
            return new CompilationResult<string>(Diagnostics: parsed.Diagnostics, Value: null);
        }

        if ((reparsed.Value is { } again) && (ErrorCount(diagnostics: reparsed.Diagnostics) <= ErrorCount(diagnostics: parsed.Diagnostics)) && SameDocument(left: document, right: again)) {
            return new CompilationResult<string>(Diagnostics: parsed.Diagnostics, Value: printed);
        }

        var refused = new DiagnosticBag();

        refused.AddRange(diagnostics: parsed.Diagnostics);
        refused.ReportError(
            code: PuckDiagnosticCodes.FormatRoundTrip,
            message: ((reparsed.Value is null)
                ? $"The formatted text does not parse ({reparsed.Diagnostics.FirstOrDefault(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error))?.Message}), so the source is left as written; this is a formatter defect"
                : "The formatted text parses to a different document than the source, so the source is left as written; this is a formatter defect"),
            span: document.Span
        );

        return new CompilationResult<string>(Diagnostics: refused, Value: null);

        static int ErrorCount(DiagnosticBag diagnostics) => diagnostics.Count(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));
    }

    private static SourceLexemes.Token? MissingComment(SourceLexemes.Index original, SourceLexemes.Index printed) {
        var remaining = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var comment in printed.Comments) {
            var key = CommentText(printed, comment);
            remaining[key] = remaining.GetValueOrDefault(key) + 1;
        }
        foreach (var comment in original.Comments) {
            var key = CommentText(original, comment);
            if (remaining.GetValueOrDefault(key) == 0) { return comment; }
            remaining[key]--;
        }
        return null;

        static string CommentText(SourceLexemes.Index tokens, SourceLexemes.Token token) =>
            tokens.Source[token.Start..token.End].TrimEnd().ReplaceLineEndings("\n");
    }

    /// <summary>Gets the document's own headers, <c>schema</c> and <c>basis</c>, which a property at the top level
    /// spelling one prints quoted. Inside any block they are ordinary properties.</summary>
    public static IReadOnlySet<string> DocumentHeaders { get; } = System.Collections.Frozen.FrozenSet.ToFrozenSet(
        comparer: StringComparer.Ordinal,
        source: ["basis", "schema"]
    );

    // The reader's own grammar, so what the printer writes is what the reader reads back.
    private static string Quote(string text) => PuckStrings.Write(value: text);

    /// <summary>Returns a name as the reader takes it back: bare when it is one name by
    /// <see cref="IdentifierSpelling"/>, and a quoted string otherwise.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The name's spelling.</returns>
    public static string PrintName(string name) => (IdentifierSpelling.IsName(text: name)
        ? name
        : Quote(text: name)
    );
    /// <summary>Returns an exported name as an <c>export</c> line spells it: each dotted segment bare, or backquoted
    /// when the bare form cannot carry it, as a name is wherever it stands.</summary>
    /// <param name="name">The exported name.</param>
    /// <returns>The spelling.</returns>
    public static string PrintExportName(string name) => QualifiedName.Parse(text: name).Print(segment: static segment => (IdentifierSpelling.IsName(text: segment) ? segment : $"`{segment}`"));
    /// <summary>Returns a property name as a statement reader takes it back: bare when it is one name that opens no
    /// other production where it stands — in a construct body one of
    /// <see cref="Parsing.PuckParser.ConstructBodyKeywords"/>, at the top level one of <see cref="DocumentHeaders"/>
    /// — and otherwise in the escape that reader reads: a backquoted name in a construct body, whose reader takes a
    /// member's name bare or backquoted and never as a string, and a quoted string everywhere else.</summary>
    /// <param name="name">The property name.</param>
    /// <param name="level">The nesting depth the property stands at; 0 is the document's top level.</param>
    /// <param name="construct">Whether the property stands directly in a construct body rather than in the document,
    /// a plain block or an object.</param>
    /// <returns>The property name's spelling.</returns>
    public static string PrintPropertyName(string name, int level, bool construct = false) => (construct
        ? ((IdentifierSpelling.IsName(text: name) && !Parsing.PuckParser.ConstructBodyKeywords.Contains(item: name)) ? name : ExpressionSpelling.PrintName(name: name, quoted: true))
        : ((IdentifierSpelling.IsName(text: name) && ((level > 0) || !DocumentHeaders.Contains(item: name))) ? name : Quote(text: name))
    );

    private sealed partial class Writer {
        private readonly StringBuilder m_builder = new();

        /// <summary>Whether the tree carried a statement the parse failed on, which has no spelling to print.</summary>
        public bool Incomplete { get; private set; }

        public override string ToString() => m_builder.ToString();

        private void Indent(int level) => m_builder.Append(
            repeatCount: (level * IndentWidth),
            value: ' '
        );
        private void EndLine() => m_builder.Append(value: '\n');
        private void Trailing(SyntaxTrivia trivia) {
            if (trivia.Trailing is not null) {
                m_builder.Append(value: ' ').Append(value: trivia.Trailing);
            }
            EndLine();
        }
        private void Pieces(IReadOnlyList<TriviaPiece> pieces, int level) {
            foreach (var piece in pieces) {
                if (piece.Kind == TriviaKind.BlankLine) {
                    EndLine();

                    continue;
                }
                Indent(level: level);
                m_builder.Append(value: piece.Text);
                EndLine();
            }
        }
        // A construct's header can carry a line comment, which would swallow the brace if it stayed there; it
        // prints above the statement, in written order, along with the statement's own leading trivia.
        private void Leading(SyntaxTrivia trivia, int level) {
            Pieces(
                level: level,
                pieces: trivia.Leading
            );
            Pieces(
                level: level,
                pieces: [.. trivia.Header.Where(predicate: IsLineComment)]
            );
        }
        private void Inner(SyntaxTrivia trivia, int level) {
            Pieces(
                level: level,
                pieces: trivia.Inner
            );
        }
        private void Alternate(SyntaxTrivia trivia, int level) {
            Pieces(
                level: level,
                pieces: trivia.Alternate
            );
        }
        // A block comment in a header stands where it was written: right after the word that opened the construct.
        private void InlineHeader(SyntaxTrivia trivia) {
            foreach (var piece in trivia.Header) {
                if (!IsLineComment(piece: piece)) {
                    m_builder.Append(value: ' ').Append(value: piece.Text);
                }
            }
        }
        private static bool IsLineComment(TriviaPiece piece) => (
            (piece.Kind == TriviaKind.Comment) &&
            piece.Text.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: "//"
            )
        );
        // One world block inside a test's `given`, `when` or `expect`: the world's own name in place of a keyword.
        private void TestWorldBlock(string world, int level, SyntaxTrivia trivia, Action write) => TestBlock(
            keyword: world,
            level: level,
            trivia: trivia,
            write: write
        );
        private void TestGivenCell(TestGivenNode cell, int level) {
            Leading(
                level: level,
                trivia: cell.Trivia
            );
            Indent(level: level);
            Row(row: cell.Target);
            m_builder.Append(value: " = ");
            Rhs(
                level: level,
                rhs: cell.Value
            );
            Trailing(trivia: cell.Trivia);
        }
        private void TestGivenItems(IReadOnlyList<TestGivenItemNode> items, int level) {
            foreach (var item in items) {
                switch (item) {
                    case TestGivenNode cell:
                        TestGivenCell(
                            cell: cell,
                            level: level
                        );

                        break;
                    case TestGivenWorldNode addressed:
                        TestWorldBlock(
                            level: level,
                            trivia: addressed.Trivia,
                            world: addressed.World,
                            write: () => {
                                foreach (var cell in addressed.Cells) {
                                    TestGivenCell(
                                        cell: cell,
                                        level: (level + 1)
                                    );
                                }
                            }
                        );

                        break;
                    case TestGivenForNode loop:
                        TestBlock(
                            keyword: TestLoopHead(item: loop.Item, index: loop.Index, level: level, sequence: loop.Sequence),
                            level: level,
                            trivia: loop.Trivia,
                            write: () => TestGivenItems(items: loop.Body, level: (level + 1))
                        );

                        break;
                    default:
                        break;
                }
            }
        }
        private void TestWhenItems(IReadOnlyList<TestStepNode> steps, int level) {
            foreach (var step in steps) {
                switch (step) {
                    case TestWhenWorldNode addressed:
                        TestWorldBlock(
                            level: level,
                            trivia: addressed.Trivia,
                            world: addressed.World,
                            write: () => {
                                foreach (var seat in addressed.Steps) {
                                    TestWhenStep(
                                        level: (level + 1),
                                        step: seat
                                    );
                                }
                            }
                        );

                        break;
                    case TestWhenLoopNode loop:
                        TestBlock(
                            keyword: TestLoopHead(item: loop.Item, index: loop.Index, level: level, sequence: loop.Sequence),
                            level: level,
                            trivia: loop.Trivia,
                            write: () => TestWhenItems(steps: loop.Body, level: (level + 1))
                        );

                        break;
                    default:
                        TestWhenStep(
                            level: level,
                            step: step
                        );

                        break;
                }
            }
        }
        // `for item in sequence`, `for (item, index) in sequence` or `repeat count`: a test loop's head, its block
        // printed after it as any test block's is.
        private string TestLoopHead(string? item, string? index, ExpressionNode sequence, int level) {
            var head = new StringBuilder();

            if (item is null) {
                head.Append(value: "repeat ");
            } else if (index is null) {
                head.Append(value: "for ").Append(value: item).Append(value: " in ");
            } else {
                head.Append(value: "for (").Append(value: item).Append(value: ", ").Append(value: index).Append(value: ") in ");
            }

            return head.Append(value: Capture(expression: sequence, level: level)).ToString();
        }
        private void TestWhenStep(TestStepNode step, int level) {
            Leading(
                level: level,
                trivia: step.Trivia
            );
            Indent(level: level);
            switch (step) {
                case TestTicksStepNode ticks:
                    m_builder.Append(value: "ticks ").Append(value: Capture(expression: ticks.Ticks, level: level));

                    break;
                case TestSeatStepNode seat:
                    m_builder.Append(value: "seat").Append(value: seat.Seat.ToString(provider: System.Globalization.CultureInfo.InvariantCulture));
                    if (seat.Refused) {
                        m_builder.Append(value: " refused");
                        if (seat.Refusal is { } refusal) {
                            m_builder.Append(value: ' ').Append(value: PuckStrings.Write(value: refusal));
                        }
                    }
                    m_builder.Append(value: ": ").Append(value: seat.Command);

                    break;
                default:
                    break;
            }
            Trailing(trivia: step.Trivia);
        }
        private void TestExpectItems(IReadOnlyList<TestExpectItemNode> items, int level) {
            foreach (var item in items) {
                switch (item) {
                    case TestExpectationNode expectation:
                        TestExpectation(
                            expectation: expectation,
                            level: level
                        );

                        break;
                    case TestExpectWorldNode addressed:
                        TestWorldBlock(
                            level: level,
                            trivia: addressed.Trivia,
                            world: addressed.World,
                            write: () => {
                                foreach (var expectation in addressed.Expectations) {
                                    TestExpectation(
                                        expectation: expectation,
                                        level: (level + 1)
                                    );
                                }
                            }
                        );

                        break;
                    case TestExpectForNode loop:
                        TestBlock(
                            keyword: TestLoopHead(item: loop.Item, index: loop.Index, level: level, sequence: loop.Sequence),
                            level: level,
                            trivia: loop.Trivia,
                            write: () => TestExpectItems(items: loop.Body, level: (level + 1))
                        );

                        break;
                    default:
                        break;
                }
            }
        }
        private void TestExpectation(TestExpectationNode expectation, int level) {
            Leading(
                level: level,
                trivia: expectation.Trivia
            );
            Indent(level: level);
            Predicate(
                parenthesize: false,
                predicate: expectation.Predicate
            );
            Trailing(trivia: expectation.Trivia);
        }
        // One of a test's three blocks: the keyword, its own body, and the trivia standing before its closing brace.
        private void TestBlock(string keyword, int level, SyntaxTrivia trivia, Action write) {
            Leading(
                level: level,
                trivia: trivia
            );
            Indent(level: level);
            m_builder.Append(value: keyword).Append(value: " {");
            if (trivia.Opening is { } opening) { m_builder.Append(value: ' ').Append(value: opening); }
            EndLine();
            write();
            Inner(
                level: (level + 1),
                trivia: trivia
            );
            Indent(level: level);
            m_builder.Append(value: '}');
            Trailing(trivia: trivia);
        }

        public void Gate(PredicateNode predicate) => Predicate(
            parenthesize: false,
            predicate: predicate
        );
        public void Document(DocumentNode document) {
            Leading(
                level: 0,
                trivia: document.Trivia
            );
            if (document.Schema is not null) {
                m_builder.Append(value: "schema: ").Append(value: Quote(text: document.Schema));
                EndLine();
            }
            if (document.Basis is not null) {
                m_builder.Append(value: "basis: ").Append(value: Quote(text: document.Basis));
                EndLine();
            }
            Statements(
                level: 0,
                statements: document.Statements
            );
            Inner(
                level: 0,
                trivia: document.Trivia
            );
            while (
                (m_builder.Length > 1) &&
                (m_builder[^1] == '\n') &&
                (m_builder[^2] == '\n')
            ) {
                m_builder.Length--;
            }
            if (
                (m_builder.Length > 0) &&
                (m_builder[^1] != '\n')
            ) {
                EndLine();
            }
        }

        private void Statements(IReadOnlyList<StatementNode> statements, int level) {
            foreach (var statement in statements) {
                Leading(
                    level: level,
                    trivia: statement.Trivia
                );
                foreach (var allow in statement.Allows) {
                    Indent(level: level);
                    m_builder.Append(value: "allow ").Append(value: allow.Code).Append(value: ' ').Append(value: Quote(text: allow.Reason));
                    EndLine();
                }
                Statement(
                    level: level,
                    statement: statement
                );
            }
        }

        // Whether the statements printing now are read by a construct body's reader, where a property spelling one
        // of PuckParser.ConstructBodyKeywords prints quoted; the document, a plain block and an object read every name as
        // a member.
        private bool m_construct;

        // The body of a braced construct, opened on the line the caller has already begun. `construct` is false for
        // a body the document's own statement reader reads: a plain block's, a template's or a border's.
        private void Body(IReadOnlyList<StatementNode> statements, IReadOnlyList<TriviaPiece> closing, int level, string? opening = null, bool construct = true) {
            m_builder.Append(value: " {");
            if (
                (statements.Count == 0) &&
                (closing.Count == 0) &&
                (opening is null)
            ) {
                m_builder.Append(value: '}');

                return;
            }
            if (opening is not null) { m_builder.Append(value: ' ').Append(value: opening); }
            EndLine();

            var enclosing = m_construct;

            m_construct = construct;
            Statements(
                level: (level + 1),
                statements: statements
            );
            m_construct = enclosing;
            Pieces(
                level: (level + 1),
                pieces: closing
            );
            Indent(level: level);
            m_builder.Append(value: '}');
        }
        // A compile-time `if` in document position, from its keyword on; an `else if` continues on the closing brace's line.
        private void ConditionalRows(ConditionalStatementNode branch, int level) {
            m_builder.Append(value: "if");
            InlineHeader(trivia: branch.Trivia);
            m_builder.Append(value: ' ');
            Expression(expression: branch.Condition, level: level);
            Body(closing: branch.Trivia.Inner, construct: m_construct, level: level, opening: branch.Trivia.Opening, statements: branch.Then);
            if (branch.Else is not { } otherwise) {
                return;
            }
            if ((otherwise.Count == 1) && (otherwise[0] is ConditionalStatementNode nested)) {
                m_builder.Append(value: " else ");
                ConditionalRows(branch: nested, level: level);

                return;
            }
            m_builder.Append(value: " else");
            Body(closing: branch.Trivia.Alternate, construct: m_construct, level: level, statements: otherwise);
        }
        private void WriteParameter(TemplateParameterNode parameter, int level) {
            if (parameter.IsStructural) { m_builder.Append("structural "); }
            m_builder.Append(parameter.Name);
            if (parameter.Kind is { } kind) {
                m_builder.Append(": ").Append(kind);
                if (parameter.RequiredExports.Count > 0) {
                    m_builder.Append(" exporting ").AppendJoin(", ", parameter.RequiredExports);
                }
            } else if (parameter.Unit is { } unit) {
                m_builder.Append(": ").Append(unit);
            }
            InlineGap(parameter.Trivia.Header, level);
            if (parameter.DefaultValue is { } fallback) {
                m_builder.Append(" = ");
                Expression(fallback, level);
            }
        }
        private void Statement(StatementNode statement, int level) {
            // A test's given, when and expect blocks hold one cell, step or expectation a line.
            if (statement is TestDeclarationNode) {
                Flat(print: () => StatementCore(level: level, statement: statement));

                return;
            }
            StatementCore(level: level, statement: statement);
        }
        private void StatementCore(StatementNode statement, int level) {
            // A failed statement has no spelling to print, so printing the tree would drop the text it stands for.
            if (statement is ErrorStatementNode) {
                Incomplete = true;

                return;
            }
            Indent(level: level);
            switch (Puck.Transpiler.Lowering.StateRowKinds.Canonical(statement)) {
                case WorldDeclarationNode world: {
                        m_builder.Append(value: (world.Entry
                            ? "entry world "
                            : "world "
                        ));
                        Expression(expression: world.Name, level: level);
                        m_builder.Append(value: " = ");
                        Expression(expression: world.Module, level: level);

                        break;
                    }
                case WorldLinkNode link: {
                        m_builder.Append(value: link.Kind).Append(value: ' ');
                        Expression(expression: link.Left, level: level);
                        m_builder.Append(value: ", ");
                        Expression(expression: link.Right, level: level);
                        if (link.Kind == "border") {
                            Body(closing: link.Trivia.Inner, construct: false, level: level, opening: link.Trivia.Opening, statements: link.Properties);
                        }

                        break;
                    }
                case ImportNode import: {
                        m_builder.Append(value: "import ").Append(value: Quote(text: import.Path));
                        if (import.Names.Count > 0) {
                            m_builder.Append(value: " { ").AppendJoin(separator: ", ", values: import.Names).Append(value: " }");
                        }
                        if (import.Alias is not null) { m_builder.Append(value: " as ").Append(value: import.Alias); }
                        if (import.Defaults) { m_builder.Append(value: " defaults"); }

                        break;
                    }
                case ExportNode export: {
                        m_builder.Append(value: "export");
                        if (export.FacetExplicit) { m_builder.Append(value: ' ').Append(value: export.Facet); }
                        for (var index = 0; (index < export.Names.Count); index++) {
                            m_builder.Append(value: ((index == 0)
                                ? " "
                                : ", "
                            )).Append(value: PrintExportName(name: export.Names[index]));
                        }

                        break;
                    }
                case LetNode { Value: FunctionExpressionNode function } declaration: {
                        m_builder.Append("function");
                        InlineGap(function.Trivia.Header, level);
                        m_builder.Append(' ').Append(declaration.Name);
                        InlineGap(function.Trivia.BeforeToken, level);
                        ParenthesizedList(function.Parameters, level, function.Trivia, WriteParameter);
                        InlineGap(function.Trivia.AfterToken, level);

                        var body = function.Body;

                        if (body is UnitAnnotationNode annotated) {
                            m_builder.Append(value: ": ").Append(value: annotated.Unit);
                            body = annotated.Value;
                        }
                        m_builder.Append(value: " = ");
                        Expression(
                            expression: body,
                            level: level
                        );

                        break;
                    }
                case LetNode declaration: {
                        m_builder.Append(value: "let ").Append(value: declaration.Name);

                        var value = declaration.Value;

                        if (value is UnitAnnotationNode annotated) {
                            m_builder.Append(value: ": ").Append(value: annotated.Unit);
                            value = annotated.Value;
                        }

                        m_builder.Append(value: " = ");
                        Expression(
                            expression: value,
                            level: level
                        );

                        break;
                    }
                case TemplateNode template: {
                        m_builder.Append(value: (template.IsShade ? "shade template" : (template.IsModule ? "module" : (template.IsRuleBody ? "rule template" : "template"))));
                        InlineGap(template.Trivia.Header, level);
                        m_builder.Append(value: ' ').Append(value: template.Name);
                        InlineGap(template.Trivia.BeforeToken, level);
                        ParenthesizedList(template.Parameters, level, template.Trivia, WriteParameter);
                        InlineGap(template.Trivia.AfterToken, level);
                        Body(
                            closing: template.Body.Trivia.Inner,
                            construct: false,
                            level: level,
                            opening: template.Body.Trivia.Opening,
                            statements: template.Body.Statements
                        );

                        break;
                    }
                case ForStatementNode loop: {
                        m_builder.Append(value: "for");
                        InlineHeader(trivia: loop.Trivia);
                        m_builder.Append(value: ' ');
                        if (loop.Index is null) {
                            m_builder.Append(value: loop.Item);
                        } else {
                            m_builder.Append(value: '(').Append(value: loop.Item).Append(value: ", ").Append(value: loop.Index).Append(value: ')');
                        }
                        m_builder.Append(value: " in ");
                        Expression(
                            expression: loop.Sequence,
                            level: level
                        );
                        // A compile-time loop's body is read by the reader of the body it stands in.
                        Body(
                            closing: loop.Trivia.Inner,
                            construct: m_construct,
                            level: level,
                            opening: loop.Trivia.Opening,
                            statements: loop.Body
                        );

                        break;
                    }
                case ConditionalStatementNode branch:
                    ConditionalRows(branch: branch, level: level);

                    break;
                case StateCellEntryNode cell:
                    CellEntry(cell: cell, level: level);

                    break;
                case BlockNode block: {
                        m_builder.Append(value: (block.IdentifierQuoted
                            ? Quote(text: block.Identifier)
                            : PrintName(name: block.Identifier)
                        ));
                        InlineHeader(trivia: block.Trivia);
                        if (block.Target is not null) { m_builder.Append(value: ' ').Append(value: PrintName(name: block.Target)); }
                        if (block.Name is not null) {
                            m_builder.Append(value: ' ').Append(value: (block.NameQuoted
                                ? Quote(text: block.Name)
                                : PrintName(name: block.Name)
                            ));
                        } else if (block.NameExpression is not null) {
                            m_builder.Append(value: ' ');
                            Expression(
                                expression: block.NameExpression,
                                level: level
                            );
                        }
                        Body(
                            closing: block.Trivia.Inner,
                            construct: false,
                            level: level,
                            opening: block.Trivia.Opening,
                            statements: block.Statements
                        );

                        break;
                    }
                case PropertyNode property: {
                        Property(
                            level: level,
                            property: property
                        );

                        break;
                    }
                case FlagStatementNode flag: {
                        m_builder.Append(value: flag.Name);

                        break;
                    }
                case ExpressionStatementNode expression: {
                        if (expression.IsUse && (expression.Expression is CallExpressionNode use)) {
                            m_builder.Append(value: "use ").Append(value: use.Name);
                            if (expression.UseAlias is { } alias) { m_builder.Append(value: " as ").Append(value: alias); }
                            ArgumentList(arguments: use.Arguments, level: level);
                        } else {
                            Expression(expression: expression.Expression, level: level);
                        }

                        break;
                    }
                case AddonRequestNode request: {
                        m_builder.Append(value: "request ").Append(value: request.Capability).Append(value: ' ').Append(value: Quote(text: request.Subject));

                        break;
                    }
                case AddonMemoryWatchNode watch: {
                        m_builder
                            .Append(value: "watchMemory screen: ").Append(value: watch.Screen.ToString(provider: CultureInfo.InvariantCulture))
                            .Append(value: ", address: ").Append(value: watch.Address.ToString(provider: CultureInfo.InvariantCulture))
                            .Append(value: ", length: ").Append(value: watch.WatchLength.ToString(provider: CultureInfo.InvariantCulture));

                        break;
                    }
                case WhenStatementNode gate: {
                        m_builder.Append(value: "when ");
                        Predicate(
                            level: level,
                            parenthesize: false,
                            predicate: gate.Predicate
                        );

                        break;
                    }
                case InterruptStatementNode interrupt: {
                        m_builder.Append(value: "interrupt ");
                        Predicate(
                            level: level,
                            parenthesize: false,
                            predicate: interrupt.Predicate
                        );

                        break;
                    }
                case ScoreStatementNode score: {
                        m_builder.Append(value: "score: ").Append(value: score.Expression.Text);

                        break;
                    }
                case GraphParameterNode parameter: {
                        m_builder.Append(value: "parameter ")
                            .Append(value: (parameter.PassQuoted ? Quote(text: parameter.Pass) : parameter.Pass))
                            .Append(value: '.')
                            .Append(value: (parameter.MemberQuoted ? Quote(text: parameter.Member) : parameter.Member))
                            .Append(value: " = ");
                        Expression(
                            expression: parameter.Value,
                            level: level
                        );

                        break;
                    }
                case LocalStatementNode local: {
                        m_builder.Append(value: "local ");
                        if (local.NameExpression is not null) {
                            Expression(
                                expression: local.NameExpression,
                                level: level
                            );
                        } else {
                            m_builder.Append(value: ExpressionSpelling.PrintName(name: local.Name));
                        }
                        m_builder.Append(value: " = ");
                        OperandText(enclose: true, level: level, text: local.Expression.Text);

                        break;
                    }
                case RuleBlockNode rule: {
                        m_builder.Append(value: "rule");
                        InlineHeader(trivia: rule.Trivia);
                        m_builder.Append(value: ' ');
                        if (rule.NameExpression is not null) {
                            Expression(
                                expression: rule.NameExpression,
                                level: level
                            );
                        } else {
                            m_builder.Append(value: (rule.NameQuoted
                                ? Quote(text: rule.Name)
                                : PrintName(name: rule.Name)
                            ));
                        }
                        if ((rule.PoolForEach is { } pool) && (rule.PoolBinding is { } binding)) {
                            m_builder.Append(value: " for each ").Append(value: binding).Append(value: " in ").Append(value: pool);
                        }
                        Body(
                            closing: rule.Trivia.Inner,
                            level: level,
                            opening: rule.Trivia.Opening,
                            statements: rule.Statements
                        );

                        break;
                    }
                case RuleScopeNode scope: {
                        m_builder.Append(value: "rules");
                        InlineHeader(trivia: scope.Trivia);
                        m_builder.Append(value: ' ');
                        if (scope.NameExpression is { } scopeNameExpr) { Expression(expression: scopeNameExpr, level: level); } else { m_builder.Append(value: PrintName(name: scope.Name)); }
                        if (scope.HeaderWhen is not null) {
                            m_builder.Append(value: " when ");
                            Predicate(
                                level: level,
                                parenthesize: false,
                                predicate: scope.HeaderWhen.Predicate
                            );
                        }
                        Body(
                            closing: scope.Trivia.Inner,
                            level: level,
                            opening: scope.Trivia.Opening,
                            statements: scope.Statements
                        );

                        break;
                    }
                case StabilizeGroupNode group: {
                        m_builder.Append(value: "stabilize");
                        InlineHeader(trivia: group.Trivia);
                        m_builder.Append(value: ' ');
                        if (group.NameExpression is { } groupNameExpr) { Expression(expression: groupNameExpr, level: level); } else { m_builder.Append(value: PrintName(name: group.Name)); }
                        if (group.Undo is { } undo) {
                            m_builder.Append(value: " undo(");
                            Expression(expression: undo, level: level);
                            m_builder.Append(value: ')');
                        }
                        if (group.MaxPasses is { } passes) {
                            m_builder.Append(value: " maxPasses(");
                            Expression(
                                expression: passes,
                                level: level
                            );
                            m_builder.Append(value: ')');
                        }
                        if (group.UntilCondition is { } until) {
                            m_builder.Append(value: " until ");
                            Predicate(
                                level: level,
                                parenthesize: false,
                                predicate: until
                            );
                        }
                        Body(
                            closing: group.Trivia.Inner,
                            level: level,
                            opening: group.Trivia.Opening,
                            statements: group.Statements
                        );

                        break;
                    }
                case WorkflowNode workflow: {
                        m_builder.Append(value: "workflow");
                        InlineHeader(trivia: workflow.Trivia);
                        m_builder.Append(value: ' ');
                        if (workflow.NameExpression is { } workflowNameExpr) { Expression(expression: workflowNameExpr, level: level); } else { m_builder.Append(value: PrintName(name: workflow.Name)); }
                        if (workflow.Undo is { } undo) {
                            m_builder.Append(value: " undo(");
                            Expression(expression: undo, level: level);
                            m_builder.Append(value: ')');
                        }
                        Body(
                            closing: workflow.Trivia.Inner,
                            level: level,
                            opening: workflow.Trivia.Opening,
                            statements: workflow.Steps
                        );

                        break;
                    }
                case WorkflowStepNode step: {
                        switch (step.Kind) {
                            case WorkflowStepKind.Repeat: {
                                    m_builder.Append(value: "repeatStep ");
                                    if (step.NameExpression is { } repeatNameExpr) { Expression(expression: repeatNameExpr, level: level); } else { m_builder.Append(value: PrintName(name: step.Name)); }
                                    if (step.UntilCondition is { } until) {
                                        m_builder.Append(value: " until ");
                                        Predicate(
                                            level: level,
                                            parenthesize: false,
                                            predicate: until
                                        );
                                    }

                                    break;
                                }
                            case WorkflowStepKind.ForEach: {
                                    m_builder.Append(value: "forEachStep ").Append(value: (step.ForEachVariable ?? step.Name)).Append(value: " in ");
                                    if (step.ForEachCollection is { } collection) {
                                        Expression(
                                            expression: collection,
                                            level: level
                                        );
                                    }

                                    break;
                                }
                            default: {
                                    m_builder.Append(value: "step ");
                                    if (step.NameExpression is { } stepNameExpr) { Expression(expression: stepNameExpr, level: level); } else { m_builder.Append(value: PrintName(name: step.Name)); }
                                    if (step.Skip) { m_builder.Append(value: " skip"); }

                                    break;
                                }
                        }
                        Body(
                            closing: step.Trivia.Inner,
                            level: level,
                            opening: step.Trivia.Opening,
                            statements: step.Statements
                        );

                        break;
                    }
                case DecisionBlockNode decision: {
                        m_builder.Append(value: "decision");
                        InlineHeader(trivia: decision.Trivia);
                        Body(
                            closing: decision.Trivia.Inner,
                            level: level,
                            opening: decision.Trivia.Opening,
                            statements: decision.Statements
                        );

                        break;
                    }
                case OptionBlockNode option: {
                        m_builder.Append(value: "option");
                        InlineHeader(trivia: option.Trivia);
                        m_builder.Append(value: ' ');
                        if (option.NameExpression is { } optionNameExpr) { Expression(expression: optionNameExpr, level: level); } else { m_builder.Append(value: Quote(text: option.Name)); }
                        Body(
                            closing: option.Trivia.Inner,
                            level: level,
                            opening: option.Trivia.Opening,
                            statements: option.Statements
                        );

                        break;
                    }
                case OnNoChoiceBlockNode fallback: {
                        m_builder.Append(value: "onNoChoice");
                        InlineHeader(trivia: fallback.Trivia);
                        Body(
                            closing: fallback.Trivia.Inner,
                            level: level,
                            opening: fallback.Trivia.Opening,
                            statements: fallback.Effects
                        );

                        break;
                    }
                case EnumDeclarationNode declaration: {
                        m_builder.Append(value: "enum");
                        InlineHeader(trivia: declaration.Trivia);
                        m_builder.Append(value: ' ');
                        if (declaration.NameExpression is { } enumNameExpr) { Expression(expression: enumNameExpr, level: level); } else { m_builder.Append(value: declaration.Name); }
                        m_builder.Append(value: " {");
                        if (
                            (declaration.Members.Count == 0) &&
                            (declaration.Trivia.Inner.Count == 0)
                        ) {
                            m_builder.Append(value: '}');

                            break;
                        }
                        EndLine();
                        foreach (var member in declaration.Members) {
                            Leading(
                                level: (level + 1),
                                trivia: member.Trivia
                            );
                            Indent(level: (level + 1));
                            m_builder.Append(value: member.Name);
                            Trailing(trivia: member.Trivia);
                        }
                        Inner(
                            level: (level + 1),
                            trivia: declaration.Trivia
                        );
                        Indent(level: level);
                        m_builder.Append(value: '}');

                        break;
                    }
                case RecordDeclarationNode declaration: {
                        m_builder.Append(value: "record");
                        InlineHeader(trivia: declaration.Trivia);
                        m_builder.Append(value: ' ');
                        if (declaration.NameExpression is { } recordNameExpr) { Expression(expression: recordNameExpr, level: level); } else { m_builder.Append(value: declaration.Name); }
                        m_builder.Append(value: " {");
                        if (
                            (declaration.Fields.Count == 0) &&
                            (declaration.Trivia.Inner.Count == 0)
                        ) {
                            m_builder.Append(value: '}');

                            break;
                        }
                        EndLine();
                        foreach (var field in declaration.Fields) {
                            Leading(
                                level: (level + 1),
                                trivia: field.Trivia
                            );
                            Indent(level: (level + 1));
                            m_builder.Append(value: field.Name).Append(value: ": ").Append(value: field.TypeName);
                            Modifiers(level: (level + 1), modifiers: field.Modifiers);
                            if (field.Default is { } defaultValue) {
                                m_builder.Append(value: " = ");
                                Expression(expression: defaultValue, level: (level + 1));
                            }
                            Trailing(trivia: field.Trivia);
                        }
                        Inner(
                            level: (level + 1),
                            trivia: declaration.Trivia
                        );
                        Indent(level: level);
                        m_builder.Append(value: '}');

                        break;
                    }
                case StatePoolDeclarationNode pool: {
                        m_builder.Append(value: "pool");
                        InlineHeader(trivia: pool.Trivia);
                        m_builder.Append(value: ' ');
                        if (pool.NameExpression is { } poolNameExpr) { Expression(expression: poolNameExpr, level: level); } else { m_builder.Append(value: pool.Name); }
                        m_builder.Append(value: " of ").Append(value: pool.RecordName);
                        if (pool.Capacity is { } capacity) {
                            m_builder.Append(value: " capacity(");
                            Expression(expression: capacity, level: level);
                            m_builder.Append(value: ')');
                        }
                        if (pool.Initializer is { } initializer) {
                            m_builder.Append(value: " = ");
                            Expression(expression: initializer, level: level);
                        }

                        break;
                    }
                case StatePairPoolDeclarationNode pool: {
                        m_builder.Append(value: "pairPool ");
                        if (pool.NameExpression is { } pairNameExpr) { Expression(expression: pairNameExpr, level: level); } else { m_builder.Append(value: pool.Name); }
                        m_builder.Append(value: " record ").Append(value: pool.RecordName).Append(value: " left ").Append(value: pool.LeftPool).Append(value: " right ").Append(value: pool.RightPool).Append(value: " maxLive ");
                        Expression(expression: pool.MaxLive, level: level);
                        m_builder.Append(value: " directed ").Append(value: (pool.Directed ? "true" : "false")).Append(value: " allowSelf ").Append(value: (pool.AllowSelf ? "true" : "false"));
                        break;
                    }
                case DerivedStateNode derived: {
                        m_builder.Append(value: "derive ").Append(value: derived.Name).Append(value: " = ");
                        Expression(expression: derived.Expression, level: level);

                        break;
                    }
                case TestDeclarationNode declaration: {
                        m_builder.Append(value: "test");
                        InlineHeader(trivia: declaration.Trivia);
                        m_builder.Append(value: ' ').Append(value: Quote(text: declaration.Name));
                        if (declaration.Subject is { } subject) {
                            m_builder.Append(value: " with ").Append(value: subject.Name);
                            ArgumentList(arguments: subject.Arguments, level: level);
                        }
                        m_builder.Append(value: " {");
                        EndLine();
                        if (declaration.Given is { } given) {
                            TestBlock(
                                keyword: "given",
                                level: (level + 1),
                                trivia: given.Trivia,
                                write: () => TestGivenItems(items: given.Cells, level: (level + 2))
                            );
                        }
                        if (declaration.When is { } when) {
                            TestBlock(
                                keyword: "when",
                                level: (level + 1),
                                trivia: when.Trivia,
                                write: () => TestWhenItems(steps: when.Steps, level: (level + 2))
                            );
                        }
                        if (declaration.Expect is { } expect) {
                            TestBlock(
                                keyword: "expect",
                                level: (level + 1),
                                trivia: expect.Trivia,
                                write: () => TestExpectItems(items: expect.Expectations, level: (level + 2))
                            );
                        }
                        Inner(
                            level: (level + 1),
                            trivia: declaration.Trivia
                        );
                        Indent(level: level);
                        m_builder.Append(value: '}');

                        break;
                    }
                case CellSetDeclarationNode declaration: {
                        m_builder.Append(value: "set ").Append(value: PrintName(name: declaration.Name)).Append(value: ": ").Append(value: declaration.Expression);

                        break;
                    }
                case PatternDeclarationNode pattern: {
                        Pattern(
                            level: level,
                            pattern: pattern
                        );

                        break;
                    }
                case StateTableDeclarationNode table: {
                        m_builder.Append(value: "table");
                        InlineHeader(trivia: table.Trivia);
                        DeclarationName(expression: table.NameExpression, level: level, name: table.Name);
                        Family(
                            index: table.MemberIndex,
                            level: level,
                            members: table.FamilyMembers,
                            size: table.FamilySize
                        );
                        TypeAnnotation(enumName: table.Enum, kind: table.Kind);
                        Modifiers(
                            level: level,
                            modifiers: table.Modifiers
                        );
                        if (table.Initializer is { } initializer) {
                            m_builder.Append(value: " = ");
                            Expression(
                                expression: initializer,
                                level: level
                            );

                            break;
                        }
                        Cells(
                            cells: table.Cells,
                            level: level,
                            trivia: table.Trivia
                        );

                        break;
                    }
                case StateGridDeclarationNode grid: {
                        m_builder.Append(value: "grid");
                        InlineHeader(trivia: grid.Trivia);
                        DeclarationName(expression: grid.NameExpression, level: level, name: grid.Name);
                        Family(
                            index: grid.MemberIndex,
                            level: level,
                            members: grid.FamilyMembers,
                            size: grid.FamilySize
                        );
                        TypeAnnotation(enumName: grid.Enum, kind: grid.Kind);
                        Modifiers(
                            level: level,
                            modifiers: grid.Modifiers
                        );
                        if (grid.HasBody) {
                            Cells(
                                cells: grid.Cells,
                                level: level,
                                trivia: grid.Trivia
                            );
                        }

                        break;
                    }
                case StateSlotDeclarationNode slot: {
                        m_builder.Append(value: "slot");
                        DeclarationName(expression: slot.NameExpression, level: level, name: slot.Name);
                        Family(
                            index: slot.MemberIndex,
                            level: level,
                            members: slot.FamilyMembers,
                            size: slot.FamilySize
                        );
                        TypeAnnotation(enumName: slot.Enum, kind: slot.Kind);
                        if (slot.Value is { } value) {
                            m_builder.Append(value: " = ");
                            Expression(
                                expression: value,
                                level: level
                            );
                        }
                        Modifiers(
                            level: level,
                            modifiers: slot.Modifiers
                        );

                        break;
                    }
                case StatePileDeclarationNode pile: {
                        m_builder.Append(value: "pile");
                        InlineHeader(trivia: pile.Trivia);
                        DeclarationName(expression: pile.NameExpression, level: level, name: pile.Name);
                        Family(
                            index: pile.MemberIndex,
                            level: level,
                            members: pile.FamilyMembers,
                            size: pile.FamilySize
                        );
                        m_builder.Append(value: " of");
                        DeclarationName(expression: pile.TokenRowExpression, level: level, name: pile.TokenRow);
                        Modifiers(
                            level: level,
                            modifiers: pile.Modifiers
                        );
                        if (pile.Initializer is { } initializer) {
                            m_builder.Append(value: " = ");
                            Expression(
                                expression: initializer,
                                level: level
                            );

                            break;
                        }
                        if (pile.Tokens.Count == 0) {
                            break;
                        }
                        m_builder.Append(value: " {");
                        EndLine();
                        foreach (var token in pile.Tokens) {
                            Indent(level: (level + 1));
                            m_builder.Append(value: PrintName(name: token.Key));
                            EndLine();
                        }
                        Indent(level: level);
                        m_builder.Append(value: '}');

                        break;
                    }
                default: {
                        Effect(
                            level: level,
                            statement: statement
                        );

                        break;
                    }
            }
            Trailing(trivia: statement.Trivia);
        }
        private void Effect(StatementNode statement, int level) {
            switch (statement) {
                case SetCellStatementNode set: {
                        Row(row: set.Target);
                        m_builder.Append(value: " = ");
                        Rhs(
                            level: level,
                            rhs: set.Rhs
                        );

                        break;
                    }
                case AddCellStatementNode add: {
                        Row(row: add.Target);
                        m_builder.Append(value: " += ");
                        Rhs(
                            level: level,
                            rhs: add.Rhs
                        );

                        break;
                    }
                case CompoundAssignStatementNode compound: {
                        Row(row: compound.Target);
                        m_builder.Append(value: ' ').Append(value: compound.Operator).Append(value: "= ");
                        Rhs(
                            level: level,
                            rhs: compound.Rhs
                        );

                        break;
                    }
                case PushStatementNode push: {
                        m_builder.Append(value: "push ");
                        Row(row: push.Target);
                        m_builder.Append(value: " = ");
                        Rhs(
                            level: level,
                            rhs: push.Rhs
                        );

                        break;
                    }
                case RemoveCellStatementNode remove: {
                        m_builder.Append(value: "remove ");
                        Row(row: remove.Target);

                        break;
                    }
                case ScheduleStatementNode schedule: {
                        m_builder.Append(value: "schedule ");
                        Row(row: schedule.Target);
                        m_builder.Append(value: " in ");
                        Expression(
                            expression: schedule.Delay,
                            level: level
                        );

                        break;
                    }
                case TransformStatementNode transform: {
                        m_builder.Append(value: "transform ");
                        Expression(
                            expression: transform.Transform,
                            level: level
                        );

                        break;
                    }
                case TransactionStatementNode transaction: {
                        m_builder.Append(value: "transaction");
                        InlineHeader(trivia: transaction.Trivia);
                        Body(
                            closing: transaction.Trivia.Inner,
                            level: level,
                            opening: transaction.Trivia.Opening,
                            statements: transaction.MainEffects
                        );
                        if (transaction.OnFailureEffects is { } failure) {
                            m_builder.Append(value: " onFailure");
                            Body(
                                closing: transaction.Trivia.Alternate,
                                level: level,
                                statements: failure
                            );
                        }

                        break;
                    }
                case IfStatementNode branch: {
                        m_builder.Append(value: "if");
                        InlineHeader(trivia: branch.Trivia);
                        m_builder.Append(value: ' ');
                        Predicate(
                            level: level,
                            parenthesize: false,
                            predicate: branch.Condition
                        );
                        Body(
                            closing: branch.Trivia.Inner,
                            level: level,
                            opening: branch.Trivia.Opening,
                            statements: branch.Then
                        );
                        if (branch.Else is { } otherwise) {
                            if (
                                (otherwise.Count == 1) &&
                                (otherwise[0] is IfStatementNode nested)
                            ) {
                                m_builder.Append(value: " else ");
                                Effect(
                                    level: level,
                                    statement: nested
                                );
                            } else {
                                m_builder.Append(value: " else");
                                Body(
                                    closing: branch.Trivia.Alternate,
                                    level: level,
                                    statements: otherwise
                                );
                            }
                        }

                        break;
                    }
                case RepeatStatementNode loop: {
                        m_builder.Append(value: "repeat");
                        InlineHeader(trivia: loop.Trivia);
                        m_builder.Append(value: ' ');
                        Expression(
                            expression: loop.Count,
                            level: level
                        );
                        m_builder.Append(value: " as ").Append(value: loop.Index);
                        Body(
                            closing: loop.Trivia.Inner,
                            level: level,
                            opening: loop.Trivia.Opening,
                            statements: loop.Body
                        );

                        break;
                    }
                case ClaimStatementNode claim: {
                        m_builder.Append(value: "claim ").Append(value: claim.Pool).Append(value: " as ").Append(value: claim.Alias);
                        Body(closing: claim.Trivia.Inner, level: level, opening: claim.Trivia.Opening, statements: claim.Body);
                        break;
                    }
                case ClaimPairStatementNode claim: {
                        m_builder.Append(value: "claim pair ").Append(value: claim.Pool).Append(value: " between ").Append(value: claim.Left).Append(value: ", ").Append(value: claim.Right).Append(value: " as ").Append(value: claim.Alias);
                        Body(closing: claim.Trivia.Inner, level: level, opening: claim.Trivia.Opening, statements: claim.Body);
                        break;
                    }
                case PoolForEachStatementNode each: {
                        m_builder.Append(value: "for each ").Append(value: each.Alias).Append(value: " in ").Append(value: each.Pool);
                        Body(closing: each.Trivia.Inner, level: level, opening: each.Trivia.Opening, statements: each.Body);
                        break;
                    }
                case ReleaseStatementNode release: {
                        m_builder.Append(value: "release ").Append(value: release.Alias);
                        break;
                    }
                case BreakStatementNode: {
                        m_builder.Append(value: "break");

                        break;
                    }
                case DrawStatementNode draw: {
                        m_builder.Append(value: "draw ");
                        Row(row: draw.From);
                        m_builder.Append(value: " to ");
                        Row(row: draw.To);

                        break;
                    }
                case DealStatementNode deal: {
                        m_builder.Append(value: "deal ");
                        Expression(expression: deal.Count, level: level);
                        m_builder.Append(value: " from ");
                        Row(row: deal.From);
                        m_builder.Append(value: " to ");
                        Row(row: deal.To);

                        break;
                    }
                case ShuffleStatementNode shuffle: {
                        m_builder.Append(value: "shuffle ");
                        Row(row: shuffle.Row);
                        m_builder.Append(value: " with ");
                        Row(row: shuffle.Draw);

                        break;
                    }
                default: {
                        break;
                    }
            }
        }
        private void Property(PropertyNode property, int level, bool objectMember = false) {
            var name = PrintPropertyName(
                construct: m_construct,
                level: level,
                name: property.Name
            );

            m_builder.Append(name);
            InlineGap(property.Trivia.BeforeToken, level);
            if (property.Value is not (ArrayExpressionNode or ObjectExpressionNode) ||
                (!objectMember && property.Value is ObjectExpressionNode) || property.Trivia.AfterToken.Count > 0) {
                m_builder.Append(':');
            }
            InlineGap(property.Trivia.AfterToken, level);
            m_builder.Append(' ');
            Expression(property.Value, level);
        }
        private void Row(RowRefNode row) {
            if (row.Operand is { } operand) {
                m_builder.Append(value: operand.Text);
                return;
            }
            m_builder.Append(value: row.Name);
            if (row.Key is null) {
                return;
            }
            if (row.FieldAccess) {
                m_builder.Append(value: '.').Append(value: row.Key);
                return;
            }
            if (row.KeyAtom is { } atom) {
                m_builder.Append(value: '[').Append(value: PrintExpression(expression: atom)).Append(value: ']');
                return;
            }
            // A key reads back in the document's own spelling — `$cell:row:key`, `$expr:<infix>` — which is not
            // what an author writes. `Puck.State` owns that fold, so it does it.
            m_builder.Append(value: '[');
            ExpressionSpelling.AppendSourceKey(
                into: m_builder,
                key: row.Key,
                brackets: true
            );
            m_builder.Append(value: ']');
        }
        private void Rhs(RhsNode rhs, int level) {
            switch (rhs) {
                case RhsTextNode text: {
                        m_builder.Append(value: Quote(text: text.Text));

                        break;
                    }
                case RhsSecondsNode seconds: {
                        m_builder.Append(value: Number(value: seconds.Seconds)).Append(value: 's');

                        break;
                    }
                case RhsOperandNode operand: {
                        OperandText(enclose: (operand.Expression.Form == DocumentValueForm.Expression), level: level, text: operand.Expression.Text);

                        break;
                    }
                default: {
                        break;
                    }
            }
        }
        // A row declaration's name, after its keyword: the name written out, or the interpolation that computes it.
        private void DeclarationName(string name, ExpressionNode? expression, int level) {
            m_builder.Append(value: ' ');
            if (expression is null) {
                m_builder.Append(value: name);

                return;
            }
            Expression(
                expression: expression,
                level: level
            );
        }
        private void Family(ExpressionNode? size, IReadOnlyList<FamilyMemberNode>? members, string? index, int level) {
            FamilyBracket(
                level: level,
                members: members,
                size: size
            );
            if ((index is not null) && ((size is not null) || (members is not null))) {
                m_builder.Append(value: " as ").Append(value: index);
            }
        }
        private void FamilyBracket(ExpressionNode? size, IReadOnlyList<FamilyMemberNode>? members, int level) {
            if (size is { } count) {
                m_builder.Append(value: '[');
                Expression(
                    expression: count,
                    level: level
                );
                m_builder.Append(value: ']');

                return;
            }
            if (members is null) {
                return;
            }
            m_builder.Append(value: '[');
            for (var index = 0; (index < members.Count); index++) {
                if (index > 0) { m_builder.Append(value: ", "); }

                var member = members[index];

                if (member.Row is not null) {
                    m_builder.Append(value: Quote(text: member.Row));

                    continue;
                }
                if (member.First is { } first) {
                    Expression(
                        expression: first,
                        level: level
                    );
                }
                if (member.Last is { } last) {
                    m_builder.Append(value: "..");
                    Expression(
                        expression: last,
                        level: level
                    );
                }
            }
            m_builder.Append(value: ']');
        }
        private void Modifiers(IReadOnlyList<StateModifierNode> modifiers, int level) {
            foreach (var modifier in modifiers) {
                m_builder.Append(value: ' ').Append(value: modifier.Name);
                if (modifier.Arguments.Count == 0) {
                    // `evicts` is the one modifier spelled without a call's parentheses.
                    if (!string.Equals(a: modifier.Name, b: "evicts", comparisonType: StringComparison.Ordinal)) { m_builder.Append(value: "()"); }

                    continue;
                }
                ArgumentList(
                    arguments: modifier.Arguments,
                    level: level
                );
            }
        }
        // A table's or grid's cell body: each cell entry and each `let`, `for` and `if` producing more prints as the
        // statement it is.
        private void Cells(IReadOnlyList<StatementNode> cells, SyntaxTrivia trivia, int level) {
            if (
                (cells.Count == 0) &&
                (trivia.Inner.Count == 0)
            ) {
                return;
            }
            m_builder.Append(value: " {");
            EndLine();
            Statements(
                level: (level + 1),
                statements: cells
            );
            Inner(
                level: (level + 1),
                trivia: trivia
            );
            Indent(level: level);
            m_builder.Append(value: '}');
        }
        // One cell entry: its key written out, interpolated (`$"…"`) or computed in brackets, then its value and modifiers.
        private void CellEntry(StateCellEntryNode cell, int level) {
            switch (cell.KeyExpression) {
                case null:
                    m_builder.Append(value: PrintName(name: cell.Key));

                    break;
                case InterpolatedStringNode interpolation:
                    Expression(expression: interpolation, level: level);

                    break;
                case { } computed:
                    m_builder.Append(value: '[');
                    Expression(expression: computed, level: level);
                    m_builder.Append(value: ']');

                    break;
            }
            m_builder.Append(value: " = ");
            Expression(
                expression: cell.Value,
                level: level
            );
            Modifiers(
                level: level,
                modifiers: cell.Modifiers
            );
        }
        private void Pattern(PatternDeclarationNode pattern, int level) {
            m_builder.Append(value: "pattern ").Append(value: pattern.Name).Append(value: ": ").Append(value: pattern.Kind).Append(value: " {");
            EndLine();
            if (pattern.Attribute is not null) {
                Indent(level: (level + 1));
                m_builder.Append(value: "attribute: ").Append(value: Quote(text: pattern.Attribute));
                EndLine();
            }
            if (pattern.Value is not null) {
                Indent(level: (level + 1));
                m_builder.Append(value: "value: ").Append(value: Quote(text: pattern.Value.Text));
                EndLine();
            }
            if (pattern.MaximumStates is { } budget) {
                Indent(level: (level + 1));
                m_builder.Append(value: "maxStates: ").Append(value: budget.ToString(provider: CultureInfo.InvariantCulture));
                EndLine();
            }
            if (pattern.Symbols.Count > 0) {
                Indent(level: (level + 1));
                m_builder.Append(value: "symbols {");
                EndLine();
                foreach (var symbol in pattern.Symbols) {
                    Indent(level: (level + 2));
                    m_builder.Append(value: symbol.Name).Append(value: " = ").Append(value: Number(value: symbol.Minimum));
                    if (symbol.Maximum != symbol.Minimum) { m_builder.Append(value: "..").Append(value: Number(value: symbol.Maximum)); }
                    EndLine();
                }
                Indent(level: (level + 1));
                m_builder.Append(value: '}');
                EndLine();
            }
            Indent(level: (level + 1));
            m_builder.Append(value: "match: ").Append(value: PatternSpelling.Print(node: pattern.Match));
            EndLine();
            Indent(level: level);
            m_builder.Append(value: '}');
        }
        // `level` is the line's own, which a broken `and`/`or` chain continues one level in from.
        private void Predicate(PredicateNode predicate, bool parenthesize, int level = 0) {
            if (predicate.Trivia.CommentedOperand is { } authored) {
                if (parenthesize) { m_builder.Append('('); }
                OperandText(authored, level, enclose: !parenthesize);
                if (parenthesize) { m_builder.Append(')'); }
                return;
            }
            switch (predicate) {
                case ComparisonPredicateNode comparison: {
                        if ((comparison.Comparator == "!=") &&
                            (comparison.Right.Syntax is ExpressionSpelling.Literal { Value: 0 }) &&
                            (comparison.Left.Syntax is not null) &&
                            (PuckParser.CreateGate(operand: comparison.Left) is ComparisonPredicateNode {
                                Comparator: "!=", Right.Syntax: ExpressionSpelling.Literal { Value: 0 }
                            } truth) &&
                            // By spelling: a call's argument list compares by reference, so its trees never match.
                            string.Equals(a: truth.Left.Text, b: comparison.Left.Text, comparisonType: StringComparison.Ordinal)) {
                            // Elide only an identical truth test. Compound comparisons and truth operators keep
                            // their expression boundary: fact comparisons can differ under absence or infinity.
                            var group = (comparison.Left.Syntax is ExpressionSpelling.Binary or ExpressionSpelling.Ternary);

                            if (group) { m_builder.Append(value: '('); }
                            OperandText(enclose: !group, level: level, text: comparison.Left.Text);
                            if (group) { m_builder.Append(value: ')'); }
                            break;
                        }
                        ComparisonOperand(comparison.Left, level);
                        m_builder.Append(value: ' ').Append(value: comparison.Comparator).Append(value: ' ');
                        ComparisonOperand(comparison.Right, level);

                        break;
                    }
                case CallPredicateNode call: {
                        Expression(
                            expression: call.Call,
                            level: level
                        );

                        break;
                    }
                case NotPredicateNode negation: {
                        m_builder.Append(value: "not ");
                        Predicate(
                            level: level,
                            parenthesize: (negation.Operand is AndPredicateNode or OrPredicateNode),
                            predicate: negation.Operand
                        );

                        break;
                    }
                case AndPredicateNode conjunction: {
                        Chain(
                            keyword: " and ",
                            level: level,
                            operands: conjunction.Operands,
                            parenthesize: parenthesize
                        );

                        break;
                    }
                case OrPredicateNode disjunction: {
                        Chain(
                            keyword: " or ",
                            level: level,
                            operands: disjunction.Operands,
                            parenthesize: parenthesize
                        );

                        break;
                    }
                default: {
                        break;
                    }
            }
        }
        private void ComparisonOperand(OperandExpressionNode operand, int level) {
            var group = (operand.Syntax is ExpressionSpelling.Binary or ExpressionSpelling.Ternary or ExpressionSpelling.Unary { Operator: "not" });

            if (group) { m_builder.Append(value: '('); }
            OperandText(enclose: !group, level: level, text: operand.Text);
            if (group) { m_builder.Append(value: ')'); }
        }
        // An `and`/`or` chain on one line, or one operand a line with the keyword ending the line before the
        // operand it joins.
        private void Chain(IReadOnlyList<PredicateNode> operands, string keyword, bool parenthesize, int level) {
            var broken = !Fits(node: operands, print: () => Chain(keyword: keyword, level: level, operands: operands, parenthesize: parenthesize));

            if (parenthesize || broken) { m_builder.Append(value: '('); }
            for (var index = 0; (index < operands.Count); index++) {
                if (index > 0) {
                    if (broken) {
                        m_builder.Append(value: keyword.TrimEnd());
                        Break(level: (level + 1));
                    } else {
                        m_builder.Append(value: keyword);
                    }
                }
                Predicate(
                    level: (level + 1),
                    parenthesize: (operands[index] is AndPredicateNode or OrPredicateNode),
                    predicate: operands[index]
                );
            }
            if (parenthesize || broken) { m_builder.Append(value: ')'); }
        }
        private static int Precedence(ExpressionNode @operator) => (@operator switch {
            UnaryExpressionNode { Operator: "not" } or PrefixChainExpressionNode { Operator: "not" } => PuckParser.InfixLevel(symbol: "not"),
            BinaryExpressionNode binary => PuckParser.InfixLevel(symbol: binary.Operator),
            ChainExpressionNode chain => PuckParser.InfixLevel(symbol: chain.Operators[0]),
            RangeExpressionNode => PuckParser.RangeLevel,
            ConditionalExpressionNode => PuckParser.ConditionalLevel,
            LambdaExpressionNode or LetExpressionNode => 0,
            _ => PuckParser.PrimaryLevel,
        });
        private static string Number(decimal value) => value.ToString(provider: CultureInfo.InvariantCulture);
        private static string Literal(LiteralExpressionNode literal) {
            var text = (literal.Value switch {
                null => "null",
                bool flag => (flag
                    ? "true"
                    : "false"),
                string value => ((literal.RawFenced && PuckStrings.CanFence(text: value))
                    ? $"\"\"\"{value}\"\"\""
                    : Quote(text: value)),
                double number => (literal.RawText ?? number.ToString(
                    format: "R",
                    provider: CultureInfo.InvariantCulture
                )),
                long number => (literal.RawText ?? number.ToString(provider: CultureInfo.InvariantCulture)),
                decimal number => Number(value: number),
                _ => Convert.ToString(
                    provider: CultureInfo.InvariantCulture,
                    value: literal.Value
                )!,
            });

            return ((literal.Unit is null)
                ? text
                : (text + literal.Unit)
            );
        }
    }
}
