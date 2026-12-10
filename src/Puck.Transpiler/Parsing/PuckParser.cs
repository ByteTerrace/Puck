using Parlot;
using Parlot.Fluent;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Units;

namespace Puck.Transpiler.Parsing;

/// <summary>High-performance recursive-descent parser for the Puck authoring language.</summary>
public static partial class PuckParser {
    /// <summary>Reads the top-level schema directive by running the scanner/lexer only, skipping comments, strings, and nested blocks.</summary>
    /// <param name="source">The source text.</param>
    /// <param name="schema">The parsed top-level schema string, or null if omitted.</param>
    /// <returns>True if a top-level schema directive was found, false otherwise.</returns>
    public static bool TryReadDocumentSchema(string source, out string? schema) {
        schema = null;
        if (string.IsNullOrWhiteSpace(value: source)) {
            return false;
        }

        try {
            var context = CreateContext(source: source);

            SkipWhiteSpace(context: context);

            var braceDepth = 0;

            while (!context.Scanner.Cursor.Eof) {
                var cursor = context.Scanner.Cursor;
                var c = cursor.Current;

                if (c == '{') {
                    braceDepth++;
                    cursor.Advance();
                    SkipWhiteSpace(context: context);
                    continue;
                }

                if (c == '}') {
                    if (braceDepth > 0) {
                        braceDepth--;
                    }
                    cursor.Advance();
                    SkipWhiteSpace(context: context);
                    continue;
                }

                if (Tokens(context).At(cursor.Offset) is { Kind: SourceLexemes.Kind.String or SourceLexemes.Kind.Backquoted } token) {
                    cursor.Advance(token.End - token.Start);
                    SkipWhiteSpace(context);
                    continue;
                }

                // Numbers: digits or negative number
                if (char.IsDigit(c: c) || ((c == '-') && char.IsDigit(c: cursor.PeekNext()))) {
                    cursor.Advance();
                    while (!cursor.Eof && (char.IsLetterOrDigit(c: cursor.Current) || (cursor.Current == '.') || (cursor.Current == '_'))) {
                        cursor.Advance();
                    }
                    SkipWhiteSpace(context: context);
                    continue;
                }

                // Identifiers / keywords
                if (IdentifierSpelling.IsStart(character: c) || (c == IdentifierSpelling.Sigil)) {
                    if ((braceDepth == 0) && TryMatchKeyword(context: context, keyword: "schema")) {
                        SkipWhiteSpace(context: context);
                        if (TryConsume(c: ':', context: context)) {
                            SkipWhiteSpace(context: context);
                            if (TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var schemaVal) || TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out schemaVal)) {
                                schema = schemaVal;
                                return true;
                            }
                            return false;
                        }
                    }

                    // Not a matched top-level schema:, skip identifier as whole token
                    if (TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out _)) {
                        SkipWhiteSpace(context: context);
                        continue;
                    }
                }

                // Any other token (punctuation, operator)
                cursor.Advance();
                SkipWhiteSpace(context: context);
            }
        } catch {
            // Ignore lexer exceptions
        }

        return false;
    }
    /// <summary>Parses the entire Puck source text into a <see cref="DocumentNode"/>, collecting all diagnostics with resilient recovery.</summary>
    /// <param name="source">The source text of the Puck file.</param>
    /// <param name="defaultSchema">The default schema tag if omitted by author.</param>
    /// <param name="diagnostics">The DiagnosticBag to collect errors and warnings into.</param>
    /// <param name="vocabulary">Optional vocabulary providing schema-specific lexical rules.</param>
    /// <returns>A CompilationResult carrying the parsed DocumentNode and DiagnosticBag.</returns>
    public static CompilationResult<DocumentNode> ParseDocumentWithDiagnostics(
        string source,
        string? defaultSchema = null,
        DiagnosticBag? diagnostics = null,
        IDocumentVocabulary? vocabulary = null
    ) => ParseDocumentWithDiagnostics(source, defaultSchema, diagnostics, vocabulary, out _);

    internal static CompilationResult<DocumentNode> ParseDocumentWithDiagnostics(
        string source, string? defaultSchema, DiagnosticBag? diagnostics, IDocumentVocabulary? vocabulary, out SourceLexemes.Index? tokens
    ) {
        ArgumentNullException.ThrowIfNull(source);

        diagnostics ??= new DiagnosticBag();
        tokens = null;
        ParseContext context;
        try { context = CreateContext(diagnostics: diagnostics, source: source, vocabulary: vocabulary); } catch (PuckParseException error) {
            diagnostics.ReportError(code: error.Code, message: error.Reason, span: new SourceSpan(error.Offset, Math.Max(1, error.Length), error.Line, error.Column));
            return new CompilationResult<DocumentNode>(Diagnostics: diagnostics, Value: null);
        }
        tokens = Tokens(context);
        var schema = defaultSchema;
        var schemaSpan = SourceSpan.None;
        var statements = new List<StatementNode>();
        var recovering = false;

        SkipWhiteSpace(context: context);

        while (!context.Scanner.Cursor.Eof) {
            // Peek next token to check for the header schema directive
            if (TryMatchKeyword(context: context, keyword: "schema")) {
                var schemaStart = (context.Scanner.Cursor.Offset - "schema".Length);

                var (schemaLine, schemaCol) = GetLineAndColumn(buffer: source, offset: schemaStart);

                SkipWhiteSpace(context: context);
                TryConsume(c: ':', context: context);
                TryConsume(c: '=', context: context);
                SkipWhiteSpace(context: context);
                if (TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var schemaVal) || TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out schemaVal)) {
                    schema = schemaVal;
                    schemaSpan = new SourceSpan(schemaStart, (context.Scanner.Cursor.Offset - schemaStart), schemaLine, schemaCol);
                    ConsumeSeparator(context: context);
                    continue;
                }
                var (sLine, sCol) = GetLineAndColumn(buffer: source, offset: context.Scanner.Cursor.Offset);
                diagnostics.ReportError(code: PuckDiagnosticCodes.Syntax, message: "Expected schema identifier or string after 'schema'", span: new SourceSpan(context.Scanner.Cursor.Offset, 1, sLine, sCol));
                SynchronizeToStatementBoundary(context: context);
                continue;
            }

            if (context.Scanner.Cursor.Current == '}') {
                // A '}' left over once a statement failed is the failed statement's own closing brace, which recovery
                // stopped short of: it is the first error's echo, so it is skipped rather than reported again.
                if (!recovering) {
                    var (bLine, bCol) = GetLineAndColumn(buffer: source, offset: context.Scanner.Cursor.Offset);
                    diagnostics.ReportError(
                        code: PuckDiagnosticCodes.Syntax,
                        message: DiagnosticText.Compose(
                            fix: "Remove it, or add the '{' that should open the block it closes",
                            problem: "Unexpected closing brace '}' at the top level of the document, where no block is open"
                        ),
                        span: new SourceSpan(context.Scanner.Cursor.Offset, 1, bLine, bCol)
                    );
                }
                context.Scanner.Cursor.Advance();
                SkipWhiteSpace(context: context);
                continue;
            }

            var reportedBefore = diagnostics.Count;
            var statement = ParseStatement(context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);

            recovering = (diagnostics.Count > reportedBefore);
            if (statement is not null) {
                statements.Add(item: statement);
            }

            ConsumeSeparator(context: context);
        }

        var (line, col) = GetLineAndColumn(buffer: source, offset: 0);
        var doc = new DocumentNode(
            Schema: schema,
            Statements: statements,
            Offset: 0,
            Length: source.Length,
            Line: line,
            Column: col
        ) {
            SchemaSpan = schemaSpan,
        };

        try {
            return new CompilationResult<DocumentNode>(Diagnostics: diagnostics, Value: PuckSyntaxTrivia.Attach(document: doc, tokens: tokens));
        } catch (PuckParseException error) {
            diagnostics.ReportError(code: error.Code, message: error.Reason, span: new SourceSpan(error.Offset, 1, error.Line, error.Column));
            return new CompilationResult<DocumentNode>(Diagnostics: diagnostics, Value: null);
        }
    }
    /// <summary>Parses the entire Puck source text into a <see cref="DocumentNode"/>.</summary>
    /// <param name="source">The source text of the Puck file.</param>
    /// <param name="defaultSchema">The default schema tag if omitted by author.</param>
    /// <param name="vocabulary">Optional vocabulary providing schema-specific lexical rules.</param>
    /// <returns>The root document node.</returns>
    /// <exception cref="PuckParseException">Thrown when a syntax error is encountered.</exception>
    public static DocumentNode ParseDocument(string source, string? defaultSchema = null, IDocumentVocabulary? vocabulary = null) {
        var result = ParseDocumentWithDiagnostics(source, defaultSchema, vocabulary: vocabulary);

        if (result.Diagnostics.HasErrors) {
            var firstError = result.Diagnostics.First(predicate: d => (d.Severity == DiagnosticSeverity.Error));

            throw new PuckParseException(firstError.Message, offset: firstError.Span.Offset, line: firstError.Span.Line, column: firstError.Span.Column) {
                Code = firstError.Code,
                Length = firstError.Span.Length,
            };
        }
        return result.Value!;
    }
    /// <summary>Parses an expression string into an <see cref="ExpressionNode"/>.</summary>
    /// <param name="source">The expression source text.</param>
    /// <returns>The parsed expression AST.</returns>
    public static ExpressionNode ParseExpression(string source) {
        ArgumentNullException.ThrowIfNull(source);
        var context = CreateContext(source: source);

        SkipWhiteSpace(context: context);
        var expr = ParseExpression(context: context);

        SkipWhiteSpace(context: context);

        if (!context.Scanner.Cursor.Eof) {
            throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "Separate statements with a newline or ';', or remove the extra text",
                problem: $"Unexpected token {DescribeTokenAt(context: context)} after a complete expression"
            ));
        }

        return expr;
    }

    private static StatementNode ParseStatement(ParseContext context, DiagnosticBag? diagnostics = null, string? schema = null, IDocumentVocabulary? vocabulary = null) {
        SkipWhiteSpace(context: context);
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        if (cursor.Eof) {
            throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "Complete the statement, or remove the dangling keyword",
                problem: "The source ends where a statement is expected"
            ));
        }

        if (TryParseAllow(allow: out var allow, context: context, diagnostics: diagnostics)) {
            ConsumeSeparator(context: context);
            SkipWhiteSpace(context: context);
            if (cursor.Eof || (cursor.Current == '}')) {
                var refusal = DiagnosticText.Compose(fix: "Write the statement it acknowledges on the next line, or delete the 'allow'", problem: "An 'allow' covers the statement written after it, and none follows");

                if (diagnostics is null) {
                    throw new PuckParseException(refusal, offset: startOffset, line: line, column: col) { Code = PuckDiagnosticCodes.AllowRefused };
                }
                diagnostics.ReportError(code: PuckDiagnosticCodes.AllowRefused, message: refusal, span: new SourceSpan(startOffset, Math.Max(val1: 1, val2: (cursor.Offset - startOffset)), line, col));

                return new ErrorStatementNode(refusal, startOffset, Math.Max(val1: 1, val2: (cursor.Offset - startOffset)), line, col);
            }

            var covered = ParseStatement(context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);

            return ((allow is null) ? covered : (covered with { Allows = [allow, .. covered.Allows] }));
        }

        try {
            return ParseStatementCore(context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);
        } catch (PuckParseException ex) {
            if (diagnostics is null) {
                throw;
            }
            diagnostics.ReportError(code: ex.Code, message: ReasonOf(buffer: context.Scanner.Buffer, fault: ex), span: new SourceSpan(ex.Offset, ex.Length > 0 ? ex.Length : Math.Max(1, cursor.Offset - ex.Offset), ex.Line, ex.Column));
            SynchronizeToStatementBoundary(context, startOffset);
            var len = Math.Max(val1: 1, val2: (cursor.Offset - startOffset));

            return new ErrorStatementNode(ex.Message, startOffset, len, line, col);
        } catch (Exception internalError) {
            if (diagnostics is null) {
                throw;
            }
            var internalMessage = UnreadableStatementReason(fault: internalError);

            diagnostics.ReportError(code: PuckDiagnosticCodes.Syntax, message: internalMessage, span: new SourceSpan(startOffset, Math.Max(val1: 1, val2: (cursor.Offset - startOffset)), line, col));
            SynchronizeToStatementBoundary(context: context);
            var len = Math.Max(val1: 1, val2: (cursor.Offset - startOffset));

            return new ErrorStatementNode(Column: col, Length: len, Line: line, Message: internalMessage, Offset: startOffset);
        }
    }
    // `allow CODE "reason"` acknowledges one diagnostic over the statement that follows it. A property or block named
    // `allow` (`allow: x`, `allow { }`) is not one: the keyword must be followed on its line by a code. An `allow` the
    // compile cannot honour is refused by name and covers nothing (allow is null), and the statement still parses.
    private static bool TryParseAllow(ParseContext context, DiagnosticBag? diagnostics, out AllowNode? allow) {
        allow = null;

        var cursor = context.Scanner.Cursor;
        var start = cursor.Offset;

        if (!TryMatchKeywordFollowedByName(admitted: NameForms.Identifier, context: context, keyword: "allow")) {
            return false;
        }

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: start);

        _ = SkipSpacesOnLine(context: context);
        _ = TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var code);
        _ = SkipSpacesOnLine(context: context);

        var reason = (TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var text) ? text : null);
        var span = new SourceSpan(start, (cursor.Offset - start), line, col);
        var refusal = (!PuckDiagnosticCodes.Declares(code: code)
            ? DiagnosticText.Compose(fix: "Use a code the compiler reports, such as PUCK122; the reference page lists them all", problem: $"'allow {code}' names no diagnostic the compiler reports")
            : (string.IsNullOrWhiteSpace(value: reason)
                ? DiagnosticText.Compose(example: $"'allow {code} \"why the statement keeps this\"'", fix: $"Write why the statement keeps what {code} reports, as a quoted reason after the code", problem: $"'allow {code}' gives no reason")
                : null));

        if (refusal is null) {
            allow = new AllowNode(code, reason!, start, span.Length, line, col);
        } else if (diagnostics is null) {
            throw new PuckParseException(refusal, offset: start, line: line, column: col) { Code = PuckDiagnosticCodes.AllowRefused };
        } else {
            diagnostics.ReportError(code: PuckDiagnosticCodes.AllowRefused, message: refusal, span: span);
        }

        return true;
    }
    // Recovers a rule-body statement one level inside the rule's own '{', mirroring ParseStatement above. Recovering
    // here rather than letting a fault escape to ParseStatement's own catch matters: that catch resynchronizes
    // assuming it sits at the block it started in, so a fault surfacing there from one level inside a rule body
    // leaves the rule's own closing '}' unconsumed for the document loop to mis-report as a second, spurious
    // "unexpected closing brace" (ParseFaultReportLawTests). Defined in PuckParser.Rules.cs: ParseRuleBodyStatementCore.
    private static StatementNode ParseRuleBodyStatement(ParseContext context, DiagnosticBag? diagnostics) =>
        RecoverBodyStatement(
            context: context,
            diagnostics: diagnostics,
            parse: static (bodyContext, bodyDiagnostics, startOffset, line, col) =>
                ParseRuleBodyStatementCore(col: col, context: bodyContext, diagnostics: bodyDiagnostics, line: line, startOffset: startOffset)
        )!;
    // Recovers one statement inside a braced body (`rule`, `if`, `for`, `transaction`, `claim`, `repeat`, `decision`),
    // keeping brace balance intact so a failed inner statement never causes an outer block to exit early.
    private static StatementNode? RecoverBodyStatement(
        ParseContext context,
        DiagnosticBag? diagnostics,
        Func<ParseContext, DiagnosticBag?, int, int, int, StatementNode?> parse
    ) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        try {
            return parse(context, diagnostics, startOffset, line, col);
        } catch (Exception ex) when ((diagnostics is not null)) {
            var (code, offset, faultLine, faultCol, message) = (((ex as PuckParseException) is { } pex)
                ? (pex.Code, pex.Offset, pex.Line, pex.Column, ReasonOf(buffer: context.Scanner.Buffer, fault: pex))
                : (PuckDiagnosticCodes.Syntax, startOffset, line, col, UnreadableStatementReason(fault: ex))
            );

            var length = ex is PuckParseException { Length: > 0 } located ? located.Length : Math.Max(1, cursor.Offset - offset);
            diagnostics.ReportError(code, message, new SourceSpan(offset, length, faultLine, faultCol));
            SynchronizeToStatementBoundary(context, startOffset);

            return new ErrorStatementNode(message, startOffset, Math.Max(val1: 1, val2: (cursor.Offset - startOffset)), line, col);
        }
    }
    private static StatementNode ParseStatementCore(ParseContext context, DiagnosticBag? diagnostics, string? schema = null, IDocumentVocabulary? vocabulary = null) {
        SkipWhiteSpace(context: context);
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;
        var startPosition = cursor.Position;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        // `entry world name = module(...)` marks the world a composition boots; `entry` alone is an ordinary name.
        var entry = false;

        if (TryMatchKeyword(context: context, keyword: "entry")) {
            SkipWhiteSpace(context: context);
            var worldPosition = cursor.Position;

            if (TryMatchKeyword(context: context, keyword: "world")) {
                cursor.ResetPosition(position: worldPosition);
                entry = true;
            } else {
                cursor.ResetPosition(position: startPosition);
            }
        }

        if (TryMatchKeyword(context: context, keyword: "world")) {
            SkipWhiteSpace(context: context);
            if (!entry && (cursor.Current is ':' or '[' or '{')) {
                cursor.ResetPosition(position: startPosition);
            } else {
                var name = ParseExpression(context: context);

                SkipWhiteSpace(context: context);
                if (!TryConsume(c: '=', context: context)) {
                    throw CreateException(context: context, message: "Expected '=' after world name");
                }
                if (ParseExpression(context: context) is not CallExpressionNode module) {
                    throw CreateException(context: context, message: "Expected module invocation after '='");
                }
                return new WorldDeclarationNode(name, module, entry, startOffset, (cursor.Offset - startOffset), line, col);
            }
        }

        string? linkKind = null;

        if (TryMatchKeyword(context: context, keyword: "border")) {
            SkipWhiteSpace(context: context);
            if (cursor.Current is ':' or '[' or '{') {
                cursor.ResetPosition(position: startPosition);
            } else {
                linkKind = "border";
            }
        } else if (TryMatchKeyword(context: context, keyword: "door")) {
            SkipWhiteSpace(context: context);
            if (cursor.Current is ':' or '[' or '{') {
                cursor.ResetPosition(position: startPosition);
            } else {
                linkKind = "door";
            }
        }
        if (linkKind is not null) {
            var left = ParseExpression(context: context);

            SkipWhiteSpace(context: context);
            if (!TryConsume(c: ',', context: context)) {
                throw CreateException(context: context, message: $"Expected ',' between {linkKind} endpoints");
            }
            var right = ParseExpression(context: context);

            SkipWhiteSpace(context: context);
            if (linkKind == "door") {
                if (cursor.Current == '{') {
                    throw CreateException(context: context, message: "A door takes no property block");
                }
                return new WorldLinkNode(linkKind, left, right, [], startOffset, (cursor.Offset - startOffset), line, col);
            }
            var body = ParseBlock(context, identifier: linkKind, name: null, target: null, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);

            return new WorldLinkNode(linkKind, left, right, body.Statements, startOffset, (cursor.Offset - startOffset), line, col) { Trivia = body.Trivia };
        }

        // `parameter pass.member = value` binds one graph parameter; `parameter:` alone is an ordinary property.
        if (TryMatchKeyword(context: context, keyword: "parameter")) {
            SkipWhiteSpace(context: context);
            if (cursor.Current is ':' or '[' or '{') {
                cursor.ResetPosition(position: startPosition);
            } else {
                if (!TryReadName(admitted: NameForms.Identifier | NameForms.String, context: context, spelling: out var passSpelling, text: out var pass)) {
                    throw CreateException(context: context, message: "Expected a pass name after 'parameter'");
                }
                SkipWhiteSpace(context: context);
                if (!TryConsume(c: '.', context: context)) {
                    throw CreateException(context: context, message: $"Expected '.' and a member after 'parameter {pass}'");
                }
                if (!TryReadName(admitted: NameForms.Identifier | NameForms.String, context: context, spelling: out var memberSpelling, text: out var member)) {
                    throw CreateException(context: context, message: $"Expected a member name after 'parameter {pass}.'");
                }
                SkipWhiteSpace(context: context);
                if (!TryConsume(c: '=', context: context)) {
                    throw CreateException(context: context, message: $"Expected '=' after 'parameter {pass}.{member}'");
                }

                var value = ParseExpression(context: context);

                return new GraphParameterNode(pass, member, value, passSpelling.Quoted, memberSpelling.Quoted, startOffset, (cursor.Offset - startOffset), line, col);
            }
        }

        // `function name(p, q = d) = expression`, with optional parameter and result unit annotations (`p: m`, `): m =`).
        if (TryMatchStatementKeyword(context: context, keyword: "function")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var functionName)) {
                throw CreateException(context: context, message: "Expected a name after 'function'");
            }
            var nameSpan = NameTailSpan(context, functionName);
            var parameters = ParseParameterList(context: context, owner: $"function '{functionName}'");

            SkipWhiteSpace(context: context);
            string? returnUnit = null;

            if (TryConsume(c: ':', context: context)) {
                SkipWhiteSpace(context: context);
                returnUnit = ScanUnit(context: context);
                if (returnUnit is null) {
                    throw CreateException(context: context, message: $"Expected a return unit after ':' in function '{functionName}'");
                }
                SkipWhiteSpace(context: context);
            }
            if (!TryConsume(c: '=', context: context)) {
                throw CreateException(context: context, message: $"Expected '=' and the expression function '{functionName}' stands for");
            }
            var body = ParseExpression(context: context);

            if (returnUnit is not null) {
                body = new UnitAnnotationNode(Column: body.Column, Length: body.Length, Line: body.Line, Offset: body.Offset, Unit: returnUnit, Value: body);
            }
            var functionLength = (context.Scanner.Cursor.Offset - startOffset);

            return new LetNode(Column: col, Length: functionLength, Line: line, Name: functionName, Offset: startOffset,
                Value: new FunctionExpressionNode(Body: body, Column: col, Length: functionLength, Line: line, Offset: startOffset, Parameters: parameters)) { NameSpan = nameSpan };
        }

        if (TryMatchStatementKeyword(context: context, keyword: "let")) {
            return ParseLetStatement(context, startOffset, line, col);
        }

        if (TryMatchStatementKeyword(context: context, keyword: "for")) {
            return ParseForStatement(col: col, context: context, diagnostics: diagnostics, line: line, schema: schema, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchStatementKeyword(context: context, keyword: "if")) {
            return ParseIfStatement(col: col, context: context, diagnostics: diagnostics, line: line, schema: schema, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchStatementKeyword(context: context, keyword: "use")) {
            SkipWhiteSpace(context: context);
            var callStart = cursor.Offset;

            var (callLine, callColumn) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: callStart);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var moduleName)) {
                throw CreateException(context: context, message: "Expected module name after 'use'");
            }
            moduleName = ReadDottedIdentifier(context, moduleName, "Expected module name after '.'", out var nameSpan);
            string? alias = null;

            SkipWhiteSpace(context: context);
            if (TryMatchKeyword(context: context, keyword: "as")) {
                SkipWhiteSpace(context: context);
                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out alias)) {
                    throw CreateException(context: context, message: "Expected alias identifier after 'as'");
                }
            }
            SkipWhiteSpace(context: context);
            var invocation = ParseCallExpression(col: callColumn, context: context, functionName: moduleName, line: callLine, startOffset: callStart, nameSpan: nameSpan);

            return new ExpressionStatementNode(invocation, startOffset, (cursor.Offset - startOffset), line, col) {
                IsUse = true,
                UseAlias = alias,
            };
        }

        if (TryMatchStatementKeyword(context: context, keyword: "import")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var importPath)) {
                throw CreateException(context: context, message: "Expected string path after 'import'");
            }

            var selectedNames = new List<string>();
            string? alias = null;

            var suffixStart = cursor.Position;
            SkipWhiteSpace(context: context);
            if (TryConsume(c: '{', context: context)) {
                SkipWhiteSpace(context: context);
                while (!cursor.Eof && (cursor.Current != '}')) {
                    if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var selected)) {
                        throw CreateException(context: context, message: "Expected an exported declaration name inside 'import \"...\" { ... }'");
                    }
                    selectedNames.Add(item: selected);
                    SkipWhiteSpace(context: context);
                    if (!TryConsume(c: ',', context: context)) { break; }
                    SkipWhiteSpace(context: context);
                }
                if (!TryConsume(c: '}', context: context)) {
                    throw CreateException(context: context, message: "Expected '}' closing selective import list");
                }
                suffixStart = cursor.Position;
                SkipWhiteSpace(context: context);
            }
            if (TryMatchKeyword(context: context, keyword: "as")) {
                SkipWhiteSpace(context: context);
                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out alias)) {
                    throw CreateException(context: context, message: "Expected alias identifier after 'as'");
                }
                suffixStart = cursor.Position;
            }

            var importEnd = cursor.Position;
            cursor.ResetPosition(position: suffixStart);
            var defaults = SkipSpacesOnLine(context: context) && TryMatchKeyword(context: context, keyword: "defaults");
            if (!defaults) { cursor.ResetPosition(position: importEnd); }
            var len = (context.Scanner.Cursor.Offset - startOffset);
            var import = new ImportNode(Alias: alias, Column: col, Length: len, Line: line, Offset: startOffset, Path: importPath) { Defaults = defaults, Names = selectedNames };

            if (import.NamesFile) {
                diagnostics?.ReportError(
                    code: PuckDiagnosticCodes.ImportNamesFile,
                    message: DiagnosticText.Compose(fix: $"An import names what the file carries, never the file: use 'import \"{import.Name}\"'", problem: $"'import \"{importPath}\"' spells a file name"),
                    span: new SourceSpan(Column: col, Length: len, Line: line, Offset: startOffset)
                );
            }

            return import;
        }

        if (TryMatchStatementKeyword(context: context, keyword: "export")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var facet)) {
                throw CreateException(context: context, message: "Expected export facet ('read', 'action', 'binding') after 'export'");
            }

            var names = new List<string>();
            var nameSpans = new List<SourceSpan>();
            var facetExplicit = (facet is "read" or "reads" or "action" or "actions" or "binding" or "bindings");

            if (!facetExplicit) {
                var exportName = ReadDottedIdentifier(context, facet, "Expected export name after '.'", out var nameSpan);

                names.Add(item: exportName);
                nameSpans.Add(nameSpan);
                facet = "read";
                SkipWhiteSpace(context: context);
                while (TryConsume(c: ',', context: context)) {
                    SkipWhiteSpace(context: context);
                    if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var nextName)) {
                        throw CreateException(context: context, message: "Expected export name after ','");
                    }
                    nextName = ReadDottedIdentifier(context, nextName, "Expected export name after '.'", out nameSpan);
                    names.Add(item: nextName);
                    nameSpans.Add(nameSpan);
                    SkipWhiteSpace(context: context);
                }
            }

            // A facet with zero names ends its line right after the facet word (an empty exported array
            // round-trips this way), so names crossing a newline must be told apart from the next statement: a
            // continuation line is one indented deeper than the `export` keyword's own column. Without that test a
            // bare `export action` swallows the following statement's leading token as an export name.
            if (facetExplicit && (!AtEndOfLogicalStatement(context, context.Scanner.Cursor.Offset)
                || ContinuesOnDeeperIndentedLine(context, context.Scanner.Cursor.Offset, col))) {
                while (true) {
                    SkipWhiteSpace(context: context);
                    var nameStart = cursor.Offset;
                    if (TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var exportName)) {
                        exportName = ReadDottedIdentifier(context, exportName, "Expected export name after '.'", out var nameSpan);
                        names.Add(item: exportName);
                        nameSpans.Add(nameSpan);
                    } else if ((context.Scanner.Cursor.Current == '`') && TryReadBackquotedName(context: context, name: out var backquoted)) {
                        names.Add(item: backquoted);
                        nameSpans.Add(Tokens(context).Span(nameStart + 1, cursor.Offset - 1));
                    } else if (TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var exportStr)) {
                        // An exported name is a name: one the bare form cannot carry is backquoted, never quoted.
                        diagnostics?.ReportError(
                            code: PuckDiagnosticCodes.ArgumentWrittenBare,
                            message: DiagnosticText.Compose(fix: $"Write the name bare: `{exportStr}`", problem: "An exported name is written as a quoted string"),
                            span: new SourceSpan(startOffset, (context.Scanner.Cursor.Offset - startOffset), line, col)
                        );
                        names.Add(item: exportStr);
                        nameSpans.Add(Tokens(context).Span(nameStart, cursor.Offset));
                    } else {
                        break;
                    }

                    SkipWhiteSpace(context: context);
                    if (!TryConsume(c: ',', context: context)) {
                        break;
                    }
                }
            }

            var len = (context.Scanner.Cursor.Offset - startOffset);

            return new ExportNode(Column: col, Facet: facet, Length: len, Line: line, Names: names, Offset: startOffset) { FacetExplicit = facetExplicit, NameSpans = nameSpans };
        }

        var shadeStart = cursor.Position;
        var isShade = TryMatchStatementKeyword(context: context, keyword: "shade");

        if (isShade) {
            SkipWhiteSpace(context: context);
            if (!TryMatchKeyword(context: context, keyword: "template")) {
                cursor.ResetPosition(position: shadeStart);
                isShade = false;
            }
        }
        var isModule = (!isShade && TryMatchStatementKeyword(context: context, keyword: "module"));

        if (isShade || isModule || TryMatchStatementKeyword(context: context, keyword: "template")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var templateName)) {
                throw CreateException(context: context, message: "Expected identifier after 'template'");
            }
            var nameSpan = NameTailSpan(context, templateName);

            var owner = (isShade ? $"shade template '{templateName}'" : (isModule ? $"module '{templateName}'" : $"template '{templateName}'"));
            var parameters = ParseParameterList(allowModuleKinds: isModule, allowStructural: isShade, context: context, owner: owner);

            SkipWhiteSpace(context: context);
            if (cursor.Current != '{') {
                throw CreateException(context: context, message: $"Expected '{{' body for template '{templateName}'");
            }

            var bodyStart = cursor.Offset;
            var (bodyLine, bodyColumn) = GetLineAndColumn(context.Scanner.Buffer, bodyStart);
            var body = ParseBlock(context, identifier: templateName, name: null, target: null, startOffset: bodyStart, line: bodyLine, col: bodyColumn, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);
            var len = (cursor.Offset - startOffset);

            return new TemplateNode(Body: body, Column: col, Length: len, Line: line, Name: templateName, Offset: startOffset, Parameters: parameters) { IsModule = isModule, IsShade = isShade, NameSpan = nameSpan };
        }

        if (TryMatchRuleScopeKeyword(context: context)) {
            return ParseRuleScopeBlock(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchStabilizeKeyword(context: context)) {
            return ParseStabilizeBlock(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchWorkflowKeyword(context: context)) {
            return ParseWorkflowBlock(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchEnumKeyword(context: context)) {
            return ParseEnumDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchRecordKeyword(context: context)) {
            return ParseRecordDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        // A row or pool declaration opens only when its name follows the keyword on the same line, so an ordinary
        // `table: ...`, `slot: ...` or `pool: ...` property, its colon right after the word, still parses as a property.
        // A row declaration's name may be an interpolation, which no property spells either.
        if (TryMatchKeywordFollowedByName(admitted: NameForms.Identifier | NameForms.Interpolated, context: context, keyword: "pool")) {
            return ParseStatePoolDeclaration(col: col, context: context, line: line, startOffset: startOffset);
        }
        if (TryMatchKeywordFollowedByName(admitted: NameForms.Identifier | NameForms.Interpolated, context: context, keyword: "pairPool")) {
            return ParseStatePairPoolDeclaration(col: col, context: context, line: line, startOffset: startOffset);
        }

        if (TryMatchSetKeyword(context: context)) {
            return ParseSetDeclaration(col: col, context: context, line: line, startOffset: startOffset);
        }

        if (TryMatchPatternKeyword(context: context)) {
            return ParsePatternDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchDeriveKeyword(context: context)) {
            return ParseDerivedState(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchTestKeyword(context: context)) {
            return ParseTestDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchStatementKeyword(context: context, keyword: "rule")) {
            SkipWhiteSpace(context: context);
            if (TryMatchKeyword(context: context, keyword: "template")) {
                return ParseRuleTemplate(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
            }
            return ParseRuleBlock(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchRowKeyword(context, "table")) {
            return ParseStateTableDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchRowKeyword(context, "slot")) {
            return ParseStateSlotDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchRowKeyword(context, "pile")) {
            return ParseStatePileDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchRowKeyword(context, "grid")) {
            return ParseStateGridDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset, vocabulary: vocabulary);
        }

        // Addon capability request: request Mutate "section:state"
        if (TryMatchStatementKeyword(context: context, keyword: "request")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var capability)) {
                throw CreateException(context: context, message: "Expected capability name (e.g. Mutate, Observe, Emit) after 'request'");
            }

            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var subject) && !TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out subject)) {
                throw CreateException(context: context, message: $"Expected subject string or identifier after capability '{capability}'");
            }

            var len = (cursor.Offset - startOffset);

            return new AddonRequestNode(Capability: capability, Column: col, Length: len, Line: line, Offset: startOffset, Subject: subject);
        }

        // Addon machine-memory watch: watchMemory screen: 0, address: 0x02000000, length: 4
        if (TryMatchStatementKeyword(context: context, keyword: "watchMemory")) {
            SkipWhiteSpace(context: context);
            var screen = 0;
            var address = 0L;
            var watchLength = 1;

            while (!cursor.Eof) {
                SkipWhiteSpace(context: context);
                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var key)) {
                    break;
                }
                SkipWhiteSpace(context: context);
                TryConsume(c: ':', context: context);
                TryConsume(c: '=', context: context);
                SkipWhiteSpace(context: context);
                var valExpr = ParseExpression(context: context);

                if (string.Equals(a: key, b: "screen", comparisonType: StringComparison.OrdinalIgnoreCase) && (valExpr is LiteralExpressionNode { Value: long sVal })) {
                    screen = ((int)sVal);
                } else if (string.Equals(a: key, b: "address", comparisonType: StringComparison.OrdinalIgnoreCase) && (valExpr is LiteralExpressionNode { Value: long aVal })) {
                    address = aVal;
                } else if ((string.Equals(a: key, b: "length", comparisonType: StringComparison.OrdinalIgnoreCase) || string.Equals(a: key, b: "watchLength", comparisonType: StringComparison.OrdinalIgnoreCase)) && (valExpr is LiteralExpressionNode { Value: long lVal })) {
                    watchLength = ((int)lVal);
                }

                SkipWhiteSpace(context: context);
                if (!TryConsume(c: ',', context: context)) {
                    break;
                }
            }
            var len = (cursor.Offset - startOffset);

            return new AddonMemoryWatchNode(Address: address, Column: col, Length: len, Line: line, Offset: startOffset, Screen: screen, WatchLength: watchLength);
        }

        // A member whose name is computed, as a table body's cell key is: an interpolation or, by the one bracket rule, an
        // expression in brackets, then the value a property takes.
        if (TryParseComputedProperty(col: col, context: context, line: line, startOffset: startOffset) is { } computed) {
            return computed;
        }

        // Identifier or string starting token
        if (!TryReadName(admitted: NameForms.Identifier | NameForms.String, context: context, spelling: out var firstSpelling, text: out var firstId)) {
            throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "A statement starts with a keyword, a name or a block; check for a missing '}' above or a stray character",
                problem: $"Unexpected token {DescribeTokenAt(context: context)} where a statement begins"
            ));
        }

        // Raw position right after `firstId`, before the whitespace skip below can erase the newline a bare
        // keyword statement (§4.2's `solid` flag) depends on — see the fallback at the bottom of this method.
        var afterFirstIdPosition = cursor.Position;
        var afterFirstIdOffset = cursor.Offset;

        RefuseMisplacedConstruct(col: col, context: context, identifier: firstId, line: line, nextOffset: afterFirstIdOffset, startOffset: startOffset);

        var callee = firstId;
        SourceSpan? calleeSpan = null;

        if (!firstSpelling.Quoted && TryReadQualifiedCallee(callee: out var qualified, context: context, initialName: firstId)) {
            callee = qualified;
            calleeSpan = NameTailSpan(context, callee);
        }

        SkipWhiteSpace(context: context);

        // Check if invocation: name(...) or alias.name(...)
        if (cursor.Current == '(') {
            var callExpr = ParseCallExpression(col: col, context: context, functionName: callee, line: line, startOffset: startOffset, nameSpan: calleeSpan);
            var len = (cursor.Offset - startOffset);

            return new ExpressionStatementNode(Column: col, Expression: callExpr, Length: len, Line: line, Offset: startOffset);
        }

        // Check if property: key: expr, key = expr or key [ ... ]
        if (TryParsePropertyTail(col: col, context: context, line: line, name: firstId, startOffset: startOffset) is { } property) {
            return property;
        }

        // Check if block without name: firstId { ... }
        if (cursor.Current == '{') {
            return (ParseBlock(context, identifier: firstId, name: null, target: null, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary) with { IdentifierQuoted = firstSpelling.Quoted });
        }

        // Bare keyword statement: `firstId` ended its own line, so nothing can belong to it — e.g. the `solid`
        // flag inside a `placement { }` row. Tested BEFORE the two-token block form below, because that form spans
        // whitespace including newlines and would otherwise read a flag and the block statement following it as one
        // `identifier name { }` header.
        if ((context.Scanner.Buffer[startOffset] != '"') && AtEndOfLogicalStatement(context, afterFirstIdOffset)) {
            cursor.ResetPosition(position: afterFirstIdPosition);

            return new FlagStatementNode(Column: col, Length: (afterFirstIdOffset - startOffset), Line: line, Name: firstId, Offset: startOffset);
        }

        // A block header whose name is an interpolation: `shape Superellipsoid $"braid-{i}" { … }`. The name is
        // not known until lowering, so it rides the node as an expression instead of a string.
        if ((cursor.Current == '$') && (cursor.PeekNext() == '"')) {
            if (TryReadName(admitted: NameForms.Interpolated | NameForms.String, context: context, spelling: out var nameSpelling, text: out _) && (nameSpelling.Expression is { } nameExpr)) {
                SkipWhiteSpace(context: context);

                if (cursor.Current == '{') {
                    var interpolated = ParseBlock(context, identifier: firstId, name: null, target: null, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);

                    return (interpolated with { IdentifierQuoted = firstSpelling.Quoted, NameExpression = nameExpr });
                }
            }

            throw CreateException(context: context, message: $"Expected '{{' after an interpolated name for '{firstId}'");
        }

        // Otherwise, named block or block with target:
        // Examples: layout "study" { ... }
        //           solid Prism "p1" { ... }
        //           seatRig "study" { ... }
        if (TryReadName(admitted: NameForms.Identifier | NameForms.String, context: context, spelling: out var secondSpelling, text: out var secondId)) {
            SkipWhiteSpace(context: context);
            if (cursor.Current == '{') {
                return (ParseBlock(context, identifier: firstId, name: secondId, target: null, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary) with { IdentifierQuoted = firstSpelling.Quoted, NameQuoted = secondSpelling.Quoted });
            }

            if ((cursor.Current == '$') && (cursor.PeekNext() == '"')) {
                if (TryReadName(admitted: NameForms.Interpolated | NameForms.String, context: context, spelling: out var targetedSpelling, text: out _) && (targetedSpelling.Expression is { } targetedName)) {
                    SkipWhiteSpace(context: context);

                    if (cursor.Current == '{') {
                        var interpolated = ParseBlock(context, identifier: firstId, name: null, target: secondId, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);

                        return (interpolated with { IdentifierQuoted = firstSpelling.Quoted, NameExpression = targetedName });
                    }
                }

                throw CreateException(context: context, message: $"Expected '{{' after an interpolated name for '{firstId} {secondId}'");
            }

            if (TryReadName(admitted: NameForms.Identifier | NameForms.String, context: context, spelling: out var thirdSpelling, text: out var thirdId)) {
                SkipWhiteSpace(context: context);
                if (cursor.Current == '{') {
                    return (ParseBlock(context, identifier: firstId, name: thirdId, target: secondId, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary) with { IdentifierQuoted = firstSpelling.Quoted, NameQuoted = thirdSpelling.Quoted });
                }
            }
        }

        throw Tokens(context).Fault(afterFirstIdOffset,
            $"A property named '{firstId}' needs ':' or '=' before its value. For a named block, follow the block name with '{{'.");
    }
    // `for item in sequence { … }` and `for (item, index) in sequence { … }`.
    // `body` parses one statement of the loop's body where the loop stands somewhere other than a document block,
    // such as a rule group's body; null parses document statements.
    private static ForStatementNode ParseForStatement(ParseContext context, int startOffset, int line, int col, DiagnosticBag? diagnostics, string? schema = null, IDocumentVocabulary? vocabulary = null, Func<ParseContext, DiagnosticBag?, StatementNode?>? body = null) {
        var cursor = context.Scanner.Cursor;

        var (item, index, sequence) = ParseForHead(context: context);
        var statements = ParseBracedBody(body: body, closing: "a 'for' body", context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);

        return new ForStatementNode(item, index, sequence, statements, startOffset, (cursor.Offset - startOffset), line, col);
    }
    // A rule reads a gate and document positions read a compile-time value. Both share the branch syntax.
    private static StatementNode ParseIfStatement(ParseContext context, int startOffset, int line, int col, DiagnosticBag? diagnostics, string? schema = null, IDocumentVocabulary? vocabulary = null, Func<ParseContext, DiagnosticBag?, StatementNode?>? body = null, bool rule = false) {
        var cursor = context.Scanner.Cursor;
        SyntaxNode condition = rule ? ParseGate(context, diagnostics) : ParseExpression(context);

        SkipWhiteSpace(context: context);
        if (!TryConsume(c: '{', context: context)) {
            throw CreateException(context: context, message: "Expected '{' starting an 'if' body");
        }

        var then = ParseBracedBody(body: body, closing: "an 'if' body", context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);
        IReadOnlyList<StatementNode>? otherwise = null;
        var savedPosition = cursor.Position;

        SkipWhiteSpace(context: context);
        if (TryMatchKeyword(context: context, keyword: "else")) {
            SkipWhiteSpace(context: context);

            var elseStart = cursor.Offset;

            var (elseLine, elseCol) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: elseStart);

            if (TryMatchKeyword(context: context, keyword: "if")) {
                otherwise = [ParseIfStatement(body: body, col: elseCol, context: context, diagnostics: diagnostics, line: elseLine, rule: rule, schema: schema, startOffset: elseStart, vocabulary: vocabulary)];
            } else {
                if (!TryConsume(c: '{', context: context)) {
                    throw CreateException(context: context, message: "Expected '{' or 'if' after 'else'");
                }

                otherwise = ParseBracedBody(body: body, closing: "an 'else' body", context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);
            }
        } else {
            cursor.ResetPosition(position: savedPosition);
        }

        var length = cursor.Offset - startOffset;
        return condition is PredicateNode gate
            ? new IfStatementNode(gate, then, otherwise, startOffset, length, line, col)
            : new ConditionalStatementNode((ExpressionNode)condition, then, otherwise, startOffset, length, line, col);
    }
    // The statements of a compile-time body after its opening brace, through its closing one. `body` parses one statement
    // where the body stands somewhere other than a document block; null parses document statements.
    private static List<StatementNode> ParseBracedBody(ParseContext context, DiagnosticBag? diagnostics, string? schema, IDocumentVocabulary? vocabulary, string closing, Func<ParseContext, DiagnosticBag?, StatementNode?>? body = null) {
        var cursor = context.Scanner.Cursor;
        var statements = new List<StatementNode>();

        SkipWhiteSpace(context: context);
        while (!cursor.Eof && (cursor.Current != '}')) {
            var statement = ((body is null)
                ? ParseStatement(context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary)
                : RecoverBodyStatement(context: context, diagnostics: diagnostics, parse: (input, bag, _, _, _) => body(arg1: input, arg2: bag)));

            if (statement is not null) {
                statements.Add(item: statement);
            }
            ConsumeSeparator(context: context);
            SkipWhiteSpace(context: context);
        }

        if (!TryConsume(c: '}', context: context)) {
            throw CreateException(context: context, message: $"Expected '}}' closing {closing}");
        }

        return statements;
    }
    // `item in sequence {` or `(item, index) in sequence {` after the `for` keyword, through the body's opening brace.
    private static (string Item, string? Index, ExpressionNode Sequence) ParseForHead(ParseContext context) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);

        var binders = new Dictionary<string, SourceSpan>(StringComparer.Ordinal);
        var names = cursor.Current == '('
            ? ReadList(context, '(', ')', "generator bindings", ListSeparators.Comma, _ => ReadBinder(context, "generator bindings", binders))
            : [ReadBinder(context, "generator bindings", binders)];
        if (names.Count is < 1 or > 2) {
            throw CreateException(context, "A generator takes an item name and an optional index name");
        }
        var item = names[0];
        var index = names.Count == 2 ? names[1] : null;

        SkipWhiteSpace(context: context);

        if (!TryMatchKeyword(context: context, keyword: "in")) {
            throw CreateException(context: context, message: "Expected 'in' after a 'for' binding");
        }

        var sequence = ParseExpression(context: context);

        SkipWhiteSpace(context: context);

        if (!TryConsume(c: '{', context: context)) {
            throw CreateException(context: context, message: "Expected '{' starting a 'for' body");
        }

        return (item, index, sequence);
    }
    private static BlockNode ParseBlock(ParseContext context, string identifier, string? name, string? target, int startOffset, int line, int col, DiagnosticBag? diagnostics = null, string? schema = null, IDocumentVocabulary? vocabulary = null) {
        if (!TryConsume(c: '{', context: context)) {
            throw CreateException(context: context, message: $"Expected '{{' starting block for '{identifier}'");
        }

        var statements = new List<StatementNode>();

        SkipWhiteSpace(context: context);

        while (!context.Scanner.Cursor.Eof && (context.Scanner.Cursor.Current != '}')) {
            var stmt = ParseStatement(context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);

            if (stmt is not null) {
                statements.Add(item: stmt);
            }
            ConsumeSeparator(context: context);
        }

        if (!TryConsume(c: '}', context: context)) {
            throw CreateException(context: context, message: $"Expected '}}' closing block for '{identifier}'");
        }

        // A placement row (§4.2) authoring both the bare `solid` flag and an explicit `solid: { }` override leaves
        // the emitter no single answer for the field — diagnosed here, where both spellings are already visible.
        if (string.Equals(a: identifier, b: "placement", comparisonType: StringComparison.Ordinal)) {
            var sawBareSolid = statements.Exists(match: static s => (s is FlagStatementNode { Name: "solid" }));
            var sawSolidOverride = statements.Exists(match: static s => (s is PropertyNode { Name: "solid" } or BlockNode { Identifier: "solid" }));

            if (sawBareSolid && sawSolidOverride) {
                diagnostics?.ReportError(code: PuckDiagnosticCodes.SolidSpelledTwice, message: DiagnosticText.Compose(fix: "Keep one: the bare 'solid' flag for the default solid, or the 'solid { }' block to override it", problem: $"The placement '{name}' writes both the bare 'solid' flag and an explicit 'solid {{ }}' block"), span: new SourceSpan(startOffset, (context.Scanner.Cursor.Offset - startOffset), line, col));
            }
        }

        var len = (context.Scanner.Cursor.Offset - startOffset);

        return new BlockNode(Identifier: identifier, Name: name, Target: target, Statements: statements, Offset: startOffset, Length: len, Line: line, Column: col);
    }
    private static void SynchronizeToStatementBoundary(ParseContext context, int statementStart = -1) {
        var cursor = context.Scanner.Cursor;
        var tokens = Tokens(context);
        if (statementStart < 0) { statementStart = cursor.Offset; }
        var offset = cursor.Offset;

        // The failed reader may have looked through the end of the statement for a continuation.
        if (offset > statementStart && tokens.HasLineBreak(tokens.TriviaStart(offset), offset)) { return; }

        while (offset < tokens.Source.Length) {
            var next = tokens.SkipTrivia(offset);
            if (tokens.HasLineBreak(offset, next)) {
                offset = next;
                break;
            }
            offset = next;
            if (offset >= tokens.Source.Length || tokens.Source[offset] == '}') { break; }
            if (tokens.Source[offset] is ';' or ',') {
                offset++;
                break;
            }
            if (tokens.At(offset) is { Kind: not SourceLexemes.Kind.None } token) {
                offset = token.End;
            } else if (tokens.Close(offset) is var close && close >= 0) {
                offset = close + 1;
            } else {
                offset++;
            }
        }
        if (offset > cursor.Offset) { cursor.Advance(offset - cursor.Offset); }
        SkipWhiteSpace(context);
    }
    private static ExpressionNode ParsePostfixExpression(ParseContext context, bool allowWith = true) {
        var expr = ParsePrimaryExpression(context: context);

        while (true) {
            SkipWhiteSpace(context: context);

            var tokens = Tokens(context);
            var next = context.Scanner.Cursor.Offset;
            var previousEnd = tokens.TriviaStart(next);
            var separated = tokens.HasLineBreak(previousEnd, next);
            var cur = context.Scanner.Cursor.Current;

            if ((cur == '.') && (context.Scanner.Cursor.PeekNext() != '.')) {
                context.Scanner.Cursor.Advance();
                SkipWhiteSpace(context: context);
                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var member)) {
                    throw CreateException(context: context, message: "Expected member identifier after '.'");
                }
                var len = (context.Scanner.Cursor.Offset - expr.Offset);

                expr = new MemberAccessExpressionNode(Target: expr, Member: member, Offset: expr.Offset, Length: len, Line: expr.Line, Column: expr.Column) { NameSpan = NameTailSpan(context, member) };
                continue;
            }

            // Index read: expr[index]. The '[' must be ADJACENT — an array's elements are newline-separated, so a
            // '[' that opens the next line is the next element, never an index on the previous one.
            if ((cur == '[') && previousEnd == next) {
                context.Scanner.Cursor.Advance();

                var index = ReadNestedExpression(context);

                SkipWhiteSpace(context: context);

                if (!TryConsume(c: ']', context: context)) {
                    throw CreateException(context: context, message: "Expected ']' closing an index");
                }

                expr = new IndexExpressionNode(Target: expr, Index: index, Offset: expr.Offset, Length: (context.Scanner.Cursor.Offset - expr.Offset), Line: expr.Line, Column: expr.Column);

                continue;
            }

            // Function call on identifier expression: expr(arg1, arg2)
            if (cur == '(' && BreaksListItem(context)) { break; }
            if ((cur == '(') && (expr is IdentifierExpressionNode identExpr)) {
                expr = ParseCallExpression(context, identExpr.Name, identExpr.Offset, identExpr.Line, identExpr.Column, identExpr.NameSpan ?? identExpr.Span);
                continue;
            }
            if ((cur == '(') && (expr is MemberAccessExpressionNode memberCall) && (QualifiedName.From(expression: memberCall) is { } qualifiedName)) {
                expr = ParseCallExpression(context, qualifiedName.ToString(), memberCall.Offset, memberCall.Line, memberCall.Column, memberCall.NameSpan);
                continue;
            }

            // A derived record: `base with { member: value }` or `base with overrides`. Left-associative:
            // `a with b with c` reads as `(a with b) with c`, while `a with b.c` reads as `a with (b.c)`.
            if (allowWith && !separated && (cur == 'w')) {
                var before = context.Scanner.Cursor.Position;

                if (TryMatchKeyword(context: context, keyword: "with")) {
                    SkipWhiteSpace(context: context);
                    var overrides = ParsePostfixExpression(allowWith: false, context: context);
                    var withLength = ((overrides.Offset + overrides.Length) - expr.Offset);

                    expr = new WithExpressionNode(Base: expr, Overrides: overrides, Offset: expr.Offset, Length: withLength, Line: expr.Line, Column: expr.Column);
                    continue;
                }
                context.Scanner.Cursor.ResetPosition(position: before);
            }

            break;
        }

        return expr;
    }
    private static ExpressionNode ParsePrimaryExpression(ParseContext context) {
        SkipWhiteSpace(context: context);
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        if (cursor.Eof) {
            throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "Write the value after the operator or the colon",
                problem: "The source ends where an expression is expected"
            ));
        }

        if (cursor.Current == '`') {
            if (!TryReadBackquotedName(context: context, name: out var quoted)) {
                throw CreateException(context: context, message: "Expected a nonempty backquoted name");
            }
            var length = (cursor.Offset - startOffset);

            SkipWhiteSpace(context: context);
            return ((cursor.Current == '(' && !BreaksListItem(context))
                ? ParseCallExpression(col: col, context: context, functionName: quoted, line: line, startOffset: startOffset,
                    nameSpan: Tokens(context).Span(startOffset + 1, startOffset + length - 1))
                : new IdentifierExpressionNode(Column: col, Length: length, Line: line, Name: $"`{quoted}`", Offset: startOffset));
        }

        if (TryMatchKeyword(context: context, keyword: "asset")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var path)) {
                throw CreateException(context: context, message: "Expected a quoted path after 'asset'");
            }
            return new AssetExpressionNode(path, startOffset, (cursor.Offset - startOffset), line, col);
        }

        // Parentheses: ( expr )
        if (cursor.Current == '(') {
            cursor.Advance();
            var inner = ReadNestedExpression(context);

            SkipWhiteSpace(context: context);
            if (!TryConsume(c: ')', context: context)) {
                throw CreateException(context: context, message: "Expected ')' closing parenthesized expression");
            }
            return inner with { Parenthesized = true, Group = (startOffset, cursor.Offset - 1) };
        }

        // Array: [ ... ]
        if (cursor.Current == '[') {
            return ParseArrayExpression(context: context);
        }

        // Object: { ... }
        if (cursor.Current == '{') {
            return ParseObjectExpression(context: context);
        }

        // Hex color: #RRGGBB / #RRGGBBAA
        if (cursor.Current == '#') {
            return ParseHexColor(context: context);
        }

        // Every string form: "…", """…""", and either with a `$` prefix.
        if ((cursor.Current == '"') || ((cursor.Current == '$') && (cursor.PeekNext() == '"'))) {
            if (TryReadName(admitted: NameForms.Interpolated | NameForms.String, context: context, spelling: out var stringSpelling, text: out _) && (stringSpelling.Expression is { } stringNode)) {
                return stringNode;
            }

            throw CreateException(context: context, message: "Malformed string literal");
        }

        // Number literal: integer or decimal, optionally negative
        if (char.IsDigit(c: cursor.Current) || ((cursor.Current == '-') && (char.IsDigit(c: cursor.PeekNext()) || (cursor.PeekNext() == '.')))) {
            return ParseNumberWithOptionalUnit(context: context);
        }

        // Identifier, boolean, or null — the extended form, so a reserved-channel argument like
        // `$board:cellOf:board:placement:$each` or a `$zones[...]`-folded selector (§9-A8) reads as one token here,
        // the same way ExpressionSpelling's own lexer folds it.
        if (TryReadName(admitted: NameForms.Extended, context: context, spelling: out _, text: out var ident)) {
            var len = (cursor.Offset - startOffset);

            if (string.Equals(a: ident, b: "true", comparisonType: StringComparison.Ordinal)) {
                return new LiteralExpressionNode(Value: true, Unit: null, Offset: startOffset, Length: len, Line: line, Column: col);
            }
            if (string.Equals(a: ident, b: "false", comparisonType: StringComparison.Ordinal)) {
                return new LiteralExpressionNode(Value: false, Unit: null, Offset: startOffset, Length: len, Line: line, Column: col);
            }
            if (string.Equals(a: ident, b: "null", comparisonType: StringComparison.Ordinal)) {
                return new LiteralExpressionNode(Value: null, Unit: null, Offset: startOffset, Length: len, Line: line, Column: col);
            }

            return new IdentifierExpressionNode(Column: col, Length: len, Line: line, Name: ident, Offset: startOffset) {
                NameSpan = !ident.StartsWith('$') && QualifiedName.HasMember(ident) ? NameTailSpan(context, ident) : null,
            };
        }

        throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "An expression is a number, a string, a name, a call, a list '[...]', an object '{...}' or an operator between them",
                problem: $"Unexpected token {DescribeTokenAt(context: context)} where an expression begins"
            ));
    }
    private static LiteralExpressionNode ParseNumberWithOptionalUnit(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        // Read sign if present
        var isNegative = false;

        if (cursor.Current == '-') {
            isNegative = true;
            cursor.Advance();
        }

        // Check for hex literal: 0x...
        if ((cursor.Current == '0') && ((cursor.PeekNext() == 'x') || (cursor.PeekNext() == 'X'))) {
            cursor.Advance(count: 2);
            var hexStart = cursor.Offset;

            while (!cursor.Eof && (char.IsAsciiHexDigit(c: cursor.Current) || (cursor.Current == '_'))) {
                cursor.Advance();
            }
            var rawHex = context.Scanner.Buffer[hexStart..cursor.Offset].Replace("_", "");
            var spelling = context.Scanner.Buffer[startOffset..cursor.Offset];

            if (rawHex.Length == 0) {
                throw Tokens(context).Fault(startOffset, $"'{spelling}' has no hexadecimal digits. Write at least one digit after '0x'.", length: cursor.Offset - startOffset);
            }

            if (!long.TryParse(rawHex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hexVal)) {
                throw Tokens(context).Fault(startOffset, $"'{spelling}' does not fit a 64-bit hexadecimal integer.", length: cursor.Offset - startOffset);
            }
            var totalHexVal = (isNegative ? -hexVal : hexVal);

            return new LiteralExpressionNode(Value: totalHexVal, Unit: null, Offset: startOffset, Length: (cursor.Offset - startOffset), Line: line, Column: col, RawText: context.Scanner.Buffer[startOffset..cursor.Offset]);
        }

        var numStart = cursor.Offset;
        var hasDecimalPoint = false;

        while (!cursor.Eof) {
            if (char.IsDigit(c: cursor.Current) || (cursor.Current == '_')) {
                cursor.Advance();
            } else if ((cursor.Current == '.') && !hasDecimalPoint && char.IsDigit(c: cursor.PeekNext())) {
                hasDecimalPoint = true;
                cursor.Advance();
            } else {
                break;
            }
        }

        var numLength = (cursor.Offset - numStart);

        if (numLength == 0) {
            throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "Write at least one digit after the sign or the decimal point",
                problem: "A number is started but has no digits"
            ));
        }

        // Scientific notation is part of the number, never a unit suffix: a canonical document holds small
        // magnitudes as "8.57E-05", and reading the 'E' as a unit both loses the exponent and mis-reports the field.
        var hasExponent = false;

        if (!cursor.Eof && (cursor.Current is 'e' or 'E')) {
            var afterExponent = (cursor.Offset + 1);
            var buffer = context.Scanner.Buffer;

            var signedExponent = afterExponent < buffer.Length && buffer[afterExponent] is '+' or '-';
            if (signedExponent) {
                afterExponent++;
            }
            if ((afterExponent < buffer.Length) && char.IsAsciiDigit(c: buffer[afterExponent])) {
                hasExponent = true;
                cursor.Advance(count: (afterExponent - cursor.Offset));
                while (!cursor.Eof && char.IsAsciiDigit(c: cursor.Current)) {
                    cursor.Advance();
                }
                numLength = (cursor.Offset - numStart);
            } else if (signedExponent) {
                cursor.Advance(afterExponent - cursor.Offset);
                throw Tokens(context).Fault(startOffset, $"'{buffer[startOffset..afterExponent]}' needs digits after the exponent sign.", length: afterExponent - startOffset);
            }
        }

        var cleanNumStr = context.Scanner.Buffer.Substring(length: numLength, startIndex: numStart).Replace(newValue: "", oldValue: "_");
        var signedNumStr = (isNegative ? ("-" + cleanNumStr) : cleanNumStr);
        object numVal;

        if (hasDecimalPoint || hasExponent) {
            if (!double.TryParse(signedNumStr, System.Globalization.CultureInfo.InvariantCulture, out var d)) {
                throw CreateException(context: context, message: DiagnosticText.Compose(
                    fix: "Write the number with digits, an optional decimal point and an optional exponent, such as 1.5 or 2e-3",
                    problem: $"'{signedNumStr}' is not a valid decimal number"
                ));
            }
            numVal = d;
        } else {
            if (!long.TryParse(signedNumStr, System.Globalization.CultureInfo.InvariantCulture, out var l)) {
                if (ulong.TryParse(cleanNumStr, System.Globalization.CultureInfo.InvariantCulture, out var ul) && !isNegative) {
                    numVal = ul;
                } else {
                    throw Tokens(context).Fault(startOffset, $"'{context.Scanner.Buffer[startOffset..cursor.Offset]}' does not fit a 64-bit integer. Use an exponent to write an approximate decimal.", length: cursor.Offset - startOffset);
                }
            } else {
                numVal = l;
            }
        }

        // A unit suffix written against the digits: s, ms, m, deg, %, lx, …, or a compound of them (m/s, m/s^2).
        var unit = ScanUnit(context: context);
        var totalLen = (cursor.Offset - startOffset);
        var rawText = ((hasDecimalPoint || hasExponent) ? signedNumStr : null);

        return new LiteralExpressionNode(Column: col, Length: totalLen, Line: line, Offset: startOffset, RawText: rawText, Unit: unit, Value: numVal);
    }
    // A unit as written, from the cursor: a suffix of letters or '%', optionally raised with '^' and a whole power,
    // then any number of '/' and another such suffix, all with no white space between. A '/' not followed at once by
    // a letter is a division and ends the unit. Returns null when no unit starts here.
    private static string? ScanUnit(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var buffer = context.Scanner.Buffer;

        if (cursor.Eof || !(char.IsLetter(c: cursor.Current) || (cursor.Current == '%'))) {
            return null;
        }

        var unitStart = cursor.Offset;

        while (true) {
            if (cursor.Current == '%') {
                cursor.Advance();
            } else {
                while (!cursor.Eof && char.IsLetter(c: cursor.Current)) {
                    cursor.Advance();
                }
            }

            var at = cursor.Offset;

            if ((at < buffer.Length) && (buffer[at] == '^')) {
                var digits = (at + 1);

                if ((digits < buffer.Length) && (buffer[digits] == '-')) {
                    digits++;
                }

                if ((digits < buffer.Length) && char.IsAsciiDigit(c: buffer[digits])) {
                    cursor.Advance(count: (digits - at));
                    while (!cursor.Eof && char.IsAsciiDigit(c: cursor.Current)) {
                        cursor.Advance();
                    }
                }
            }

            at = cursor.Offset;

            if (((at + 1) < buffer.Length) && (buffer[at] == '/') && (char.IsLetter(c: buffer[(at + 1)]) || (buffer[(at + 1)] == '%'))) {
                cursor.Advance();

                continue;
            }

            return buffer[unitStart..cursor.Offset];
        }
    }
    // After `let name:`, reads a unit annotation and the '=' that ends it (`let reach: m = 3`), or reads nothing and
    // leaves the cursor where it was (`let reach: 3`, the colon spelling of '=').
    private static string? TryReadUnitAnnotation(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;

        SkipWhiteSpace(context: context);

        if (ScanUnit(context: context) is { } unit) {
            SkipWhiteSpace(context: context);

            if (!cursor.Eof && (cursor.Current == '=') && (cursor.PeekNext() is not ('=' or '>'))) {
                cursor.Advance();
                SkipWhiteSpace(context: context);

                return unit;
            }
        }

        cursor.ResetPosition(position: saved);

        return null;
    }
    private static ColorExpressionNode ParseHexColor(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        cursor.Advance(); // consume '#'
        var hexStart = cursor.Offset;

        while (!cursor.Eof && char.IsAsciiHexDigit(c: cursor.Current)) {
            cursor.Advance();
        }

        var hex = ("#" + context.Scanner.Buffer.Substring(length: (cursor.Offset - hexStart), startIndex: hexStart));

        if (!HexColor.TryCanonicalize(canonical: out _, value: hex)) {
            throw CreateException(context: context, message: DiagnosticText.Compose(
                example: "#f80, #ff8800 or #ff880080",
                fix: "Write a colour as '#' and 3, 4, 6 or 8 hexadecimal digits",
                problem: $"The colour '{hex}' has {(hex.Length - 1).ToString(provider: System.Globalization.CultureInfo.InvariantCulture)} hexadecimal digits"
            ));
        }

        return new ColorExpressionNode(Hex: hex, Offset: startOffset, Length: (cursor.Offset - startOffset), Line: line, Column: col);
    }
    private static LetNode ParseLetStatement(ParseContext context, int start, int line, int column) {
        var cursor = context.Scanner.Cursor;
        if (!TryReadName(context, NameForms.Identifier, out var name, out _)) {
            throw CreateException(context, "Expected identifier after 'let'");
        }
        var nameSpan = NameTailSpan(context, name);
        var colon = false;
        if (!TryConsume(context, '=') && !(colon = TryConsume(context, ':'))) {
            throw CreateException(context, $"Expected '=' or ':' after variable name '{name}'");
        }
        var unit = colon ? TryReadUnitAnnotation(context) : null;
        SkipWhiteSpace(context);
        var valueStart = cursor.Offset;
        var value = ParseExpression(context);
        if (unit is not null) {
            var (valueLine, valueColumn) = GetLineAndColumn(context.Scanner.Buffer, valueStart);
            value = new UnitAnnotationNode(Unit: unit, Value: value, Offset: valueStart, Length: cursor.Offset - valueStart, Line: valueLine, Column: valueColumn);
        }
        return new LetNode(Name: name, Value: value, Offset: start, Length: cursor.Offset - start, Line: line, Column: column) { NameSpan = nameSpan };
    }

    private static ArrayExpressionNode ParseArrayExpression(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var start = cursor.Offset;
        var (line, column) = GetLineAndColumn(context.Scanner.Buffer, start);
        var elements = ReadList(context, '[', ']', "array", ListSeparators.Array, _ => ReadArrayItem(context));
        return new ArrayExpressionNode(Elements: elements, Offset: start, Length: cursor.Offset - start, Line: line, Column: column);
    }

    private static ExpressionNode ReadArrayItem(ParseContext context) =>
        TryParseForExpression(context, out var loop) ? loop : ParseExpression(context);
    private static bool TryParseForExpression(ParseContext context, out ForExpressionNode loop) {
        loop = null!;
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;

        if (!TryMatchStatementKeyword(context: context, keyword: "for")) {
            return false;
        }

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);
        var (item, index, sequence) = ParseForHead(context: context);
        var bindings = new List<LetNode>();
        var nodes = ReadList<SyntaxNode>(context, '{', '}', "generator body", ListSeparators.Array, itemIndex => {
            var start = cursor.Offset;
            if (itemIndex == bindings.Count && TryMatchStatementKeyword(context, "let")) {
                var (bindingLine, bindingColumn) = GetLineAndColumn(context.Scanner.Buffer, start);
                var binding = ParseLetStatement(context, start, bindingLine, bindingColumn);
                bindings.Add(binding);
                return binding;
            }
            return ReadArrayItem(context);
        }, opened: true);
        var body = nodes.OfType<ExpressionNode>().ToArray();

        loop = new ForExpressionNode(
            Body: body,
            Column: col,
            Index: index,
            Item: item,
            Length: (cursor.Offset - startOffset),
            Line: line,
            Offset: startOffset,
            Sequence: sequence
        ) { Bindings = bindings };

        return true;
    }
    private static ObjectExpressionNode ParseObjectExpression(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var start = cursor.Offset;
        var (line, column) = GetLineAndColumn(context.Scanner.Buffer, start);
        var properties = ReadList(context, '{', '}', "object", ListSeparators.Object, itemIndex => {
            var property = cursor.Offset;
            var (propertyLine, propertyColumn) = GetLineAndColumn(context.Scanner.Buffer, property);
            if (!TryReadName(context, NameForms.Identifier | NameForms.String, out var key, out _)) {
                throw CreateException(context, $"Expected property key inside object, got {DescribeTokenAt(context: context)}");
            }

            SkipWhiteSpace(context);
            var value = cursor.Current switch {
                ':' or '=' => ReadPropertyValue(),
                '{' => ParseObjectExpression(context),
                '[' => ParseArrayExpression(context),
                _ => throw CreateException(context, $"Expected ':', '=', '{{', or '[' after property key '{key}'"),
            };
            return new PropertyNode(Name: key, Value: value, Offset: property, Length: cursor.Offset - property, Line: propertyLine, Column: propertyColumn);

            ExpressionNode ReadPropertyValue() {
                cursor.Advance();
                return ParseMemberValue(context);
            }
        });
        return new ObjectExpressionNode(Properties: properties, Offset: start, Length: cursor.Offset - start, Line: line, Column: column);
    }

    private static CallExpressionNode ParseCallExpression(ParseContext context, string functionName, int startOffset, int line, int col, SourceSpan? nameSpan = null) {
        var cursor = context.Scanner.Cursor;
        var arguments = ReadList(context, '(', ')', $"call to '{functionName}'", ListSeparators.Comma, index => {
            var start = cursor.Offset;
            var beforeName = cursor.Position;
            var (argumentLine, argumentColumn) = GetLineAndColumn(context.Scanner.Buffer, start);
            var name = TryReadName(context, NameForms.Identifier, out var candidate, out _) && TryConsume(context, ':')
                ? candidate
                : null;
            if (name is null) { cursor.ResetPosition(beforeName); }
            var value = ParseArgumentValue(context, functionName, name, index);
            return new ArgumentNode(Name: name, Value: value, Offset: start, Length: cursor.Offset - start, Line: argumentLine, Column: argumentColumn);
        });
        var tokens = Tokens(context);
        var next = tokens.SkipTrivia(cursor.Offset);
        if (next < tokens.Source.Length && tokens.Source[next] == '(' && !tokens.HasLineBreak(cursor.Offset, next)) {
            throw tokens.Fault(next, "A call's result cannot be called.");
        }
        nameSpan ??= tokens.At(startOffset) is { Kind: SourceLexemes.Kind.String } quoted
            ? tokens.Span(startOffset + quoted.Fence, quoted.End - quoted.Fence)
            : tokens.Span(startOffset, startOffset + functionName.Length);
        return new CallExpressionNode(Name: functionName, Arguments: arguments, Offset: startOffset, Length: cursor.Offset - startOffset, Line: line, Column: col) { NameSpan = nameSpan };
    }
    private static bool TryMatchKeyword(ParseContext context, string keyword) {
        var cursor = context.Scanner.Cursor;
        var offset = cursor.Offset;

        if ((cursor.Buffer.Length - offset) < keyword.Length) {
            return false;
        }

        if (!cursor.Buffer.AsSpan(offset, keyword.Length).SequenceEqual(other: keyword.AsSpan())) {
            return false;
        }

        var nextOffset = (offset + keyword.Length);

        if (nextOffset < cursor.Buffer.Length) {
            var nextChar = cursor.Buffer[nextOffset];

            if (IdentifierSpelling.IsPart(character: nextChar)) {
                return false;
            }
        }

        cursor.Advance(count: keyword.Length);
        return true;
    }
    // A statement keyword followed by ':', '{' or '[' is an ordinary property or block of that name instead
    // (`template: "{state.title}"` in an element row), as `world`, `border`, `door` and `parameter` are, so a
    // document-level or block member never needs quoting for spelling one.
    // `(p, q: m = d)`: the one parameter-list reader for templates, modules, shade templates, rule templates and
    // functions. Every binder takes an optional unit annotation (`p: m`) and default; a module parameter may also
    // declare a kind (`Point`, `Module exporting a, b`), and a shade parameter may carry `structural`.
    private static List<TemplateParameterNode> ParseParameterList(ParseContext context, string owner, bool allowModuleKinds = false, bool allowStructural = false) {
        var cursor = context.Scanner.Cursor;
        var binders = new Dictionary<string, SourceSpan>(StringComparer.Ordinal);
        return ReadList(context, '(', ')', $"{owner}'s parameters", ListSeparators.Comma, itemIndex => {
            var parameterStart = cursor.Offset;
            var (parameterLine, parameterColumn) = GetLineAndColumn(context.Scanner.Buffer, parameterStart);
            var structural = allowStructural && TryMatchKeyword(context, "structural");
            var parameterName = ReadBinder(context, $"{owner}'s parameters", binders);

            string? kind = null;
            string? unit = null;
            var requiredExports = new List<string>();

            SkipWhiteSpace(context: context);
            if (TryConsume(c: ':', context: context)) {
                SkipWhiteSpace(context: context);
                if (allowModuleKinds) {
                    var beforeAnnotation = cursor.Position;
                    var scannedUnit = ScanUnit(context: context);

                    if ((scannedUnit is not null) && UnitConversion.TryRead(degrees: false, unit: scannedUnit, value: out _)) {
                        unit = scannedUnit;
                        SkipWhiteSpace(context: context);
                    } else {
                        cursor.ResetPosition(position: beforeAnnotation);
                        if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out kind)) {
                            throw CreateException(context: context, message: $"Expected parameter kind or unit after '{parameterName}:'");
                        }
                        SkipWhiteSpace(context: context);
                        if (string.Equals(a: kind, b: "Module", comparisonType: StringComparison.Ordinal) && TryMatchKeyword(context: context, keyword: "exporting")) {
                            while (true) {
                                SkipWhiteSpace(context: context);
                                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var required)) {
                                    throw CreateException(context: context, message: "Expected export name after 'exporting'");
                                }
                                requiredExports.Add(item: required);
                                SkipWhiteSpace(context: context);
                                var beforeComma = cursor.Position;

                                if (!TryConsume(c: ',', context: context)) { break; }
                                SkipWhiteSpace(context: context);
                                var afterComma = cursor.Position;

                                if (cursor.Current == ')') {
                                    cursor.ResetPosition(position: beforeComma);
                                    break;
                                }
                                if (TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out _)) {
                                    SkipWhiteSpace(context: context);
                                    if (cursor.Current == ':') {
                                        cursor.ResetPosition(position: beforeComma);
                                        break;
                                    }
                                }
                                cursor.ResetPosition(position: afterComma);
                            }
                        }
                    }
                } else {
                    unit = ScanUnit(context: context);
                    if (unit is null) {
                        throw CreateException(context: context, message: $"Expected a unit after '{parameterName}:'");
                    }
                    SkipWhiteSpace(context: context);
                }
            }
            var fallback = (TryConsume(c: '=', context: context) ? ParseExpression(context: context) : null);

            return new TemplateParameterNode(
                Column: parameterColumn,
                DefaultValue: fallback,
                Length: (cursor.Offset - parameterStart),
                Line: parameterLine,
                Name: parameterName,
                Offset: parameterStart
            ) {
                IsStructural = structural,
                Kind = kind,
                RequiredExports = requiredExports,
                Unit = unit,
            };
        });
    }
    // `rule template name(p, q = d) { … }`: rule-body statements spliced into the rule body that calls the template.
    private static TemplateNode ParseRuleTemplate(ParseContext context, int startOffset, int line, int col, DiagnosticBag? diagnostics) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var templateName)) {
            throw CreateException(context: context, message: "Expected a name after 'rule template'");
        }
        var nameSpan = NameTailSpan(context, templateName);
        var parameters = ParseParameterList(context: context, owner: $"rule template '{templateName}'");

        SkipWhiteSpace(context: context);
        var bodyStart = cursor.Offset;

        if (!TryConsume(c: '{', context: context)) {
            throw CreateException(context: context, message: $"Expected '{{' body for rule template '{templateName}'");
        }
        var statements = new List<StatementNode>();

        SkipWhiteSpace(context: context);
        while (!cursor.Eof && (cursor.Current != '}')) {
            statements.Add(item: ParseRuleBodyStatement(context: context, diagnostics: diagnostics));
            ConsumeSeparator(context: context);
            SkipWhiteSpace(context: context);
        }
        if (!TryConsume(c: '}', context: context)) {
            throw CreateException(context: context, message: $"Expected '}}' closing rule template '{templateName}'");
        }
        var (bodyLine, bodyColumn) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: bodyStart);
        var body = new BlockNode(Column: bodyColumn, Identifier: templateName, Length: (cursor.Offset - bodyStart), Line: bodyLine, Name: null, Offset: bodyStart, Statements: statements, Target: null);

        return new TemplateNode(Body: body, Column: col, Length: (cursor.Offset - startOffset), Line: line, Name: templateName, Offset: startOffset, Parameters: parameters) { IsRuleBody = true, NameSpan = nameSpan };
    }
    private static bool TryMatchStatementKeyword(ParseContext context, string keyword) {
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;

        if (!TryMatchKeyword(context: context, keyword: keyword)) {
            return false;
        }

        var buffer = cursor.Buffer;
        var probe = Tokens(context).SkipTrivia(cursor.Offset);
        // A keyword followed by ':', '{', '[' or a lone '=' is a member named by the word, never the statement.
        if ((probe < buffer.Length) && ((buffer[probe] is ':' or '{' or '[') || ((buffer[probe] == '=') && (((probe + 1) >= buffer.Length) || (buffer[(probe + 1)] != '='))))) {
            cursor.ResetPosition(position: saved);

            return false;
        }

        return true;
    }
    private static bool TryMatchRowKeyword(ParseContext context, string keyword) {
        if (TryMatchKeywordFollowedByName(context, keyword, NameForms.Identifier | NameForms.Interpolated | NameForms.String, acrossLines: true)) {
            return true;
        }
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;
        if (!TryMatchKeyword(context, keyword)) { return false; }
        var tokens = Tokens(context);
        var next = tokens.SkipTrivia(cursor.Offset);
        if (next == tokens.Source.Length || tokens.Source[next] is '}' or ',' or ';') { return true; }
        cursor.ResetPosition(saved);
        return false;
    }

    private static bool TryMatchKeywordFollowedByName(ParseContext context, string keyword, NameForms admitted, bool acrossLines = false) {
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;
        if (!TryMatchKeyword(context, keyword)) { return false; }

        var tokens = Tokens(context);
        var next = tokens.SkipTrivia(cursor.Offset, sameLine: !acrossLines);
        var token = tokens.At(next);
        if (next != cursor.Offset &&
            ((token.Kind == SourceLexemes.Kind.String && (admitted & (token.Interpolated ? NameForms.Interpolated : NameForms.String)) != 0) ||
            ((admitted & NameForms.Identifier) != 0 && IdentifierSpelling.ScanName(tokens.Source, next) > 0))) {
            return true;
        }

        cursor.ResetPosition(saved);
        return false;
    }
    // A call statement through an aliased import, `m.sized(size: 7)`: the dotted segments must touch and end at '(',
    // the same callee the expression parser builds from a member access (QualifiedName.From). Anything else (a row
    // write `row.key = 1`) puts the cursor back and answers false.
    private static bool TryReadQualifiedCallee(ParseContext context, string initialName, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out string? callee) {
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;
        var name = initialName;

        while (!cursor.Eof && (cursor.Current == '.')) {
            cursor.Advance();

            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var member)) {
                break;
            }
            name += $".{member}";
        }
        if ((name.Length != initialName.Length) && !cursor.Eof && (cursor.Current == '(')) {
            callee = name;

            return true;
        }
        cursor.ResetPosition(position: saved);
        callee = null;

        return false;
    }
    private static SourceSpan NameTailSpan(ParseContext context, string name) {
        var end = context.Scanner.Cursor.Offset;
        var length = name.Length - (name.LastIndexOf(QualifiedName.Separator) + 1);
        return Tokens(context).Span(end - length, end);
    }

    private static string ReadDottedIdentifier(ParseContext context, string initialName, string expectedAfterDotMessage, out SourceSpan nameSpan) {
        var result = initialName;
        nameSpan = NameTailSpan(context, initialName);

        while (true) {
            SkipWhiteSpace(context: context);
            if (!TryConsume(c: '.', context: context)) {
                break;
            }
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var member)) {
                throw CreateException(context: context, message: expectedAfterDotMessage);
            }
            result += $".{member}";
            nameSpan = NameTailSpan(context, member);
        }

        return result;
    }
    private static bool TryConsume(ParseContext context, char c) {
        SkipWhiteSpace(context: context);
        if (!context.Scanner.Cursor.Eof && (context.Scanner.Cursor.Current == c)) {
            context.Scanner.Cursor.Advance();
            return true;
        }
        return false;
    }
    private static void ConsumeSeparator(ParseContext context) {
        SkipWhiteSpace(context: context);
        while (!context.Scanner.Cursor.Eof && ((context.Scanner.Cursor.Current == ';') || (context.Scanner.Cursor.Current == ','))) {
            context.Scanner.Cursor.Advance();
            SkipWhiteSpace(context: context);
        }
    }
    private static SourceLexemes.Index Tokens(ParseContext context) => ((PuckParseContext)context).Tokens;

    private static void SkipWhiteSpace(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var next = Tokens(context).SkipTrivia(cursor.Offset);
        if (next > cursor.Offset) { cursor.Advance(next - cursor.Offset); }
    }
    private static ParseContext CreateContext(string source, IDocumentVocabulary? vocabulary = null, DiagnosticBag? diagnostics = null) =>
        new PuckParseContext(new Scanner(buffer: source), vocabulary, diagnostics);

    // The vocabulary and the bag ride the context so the expression grammar, which threads neither, can ask how a
    // call's argument is written.
    private sealed class PuckParseContext(Scanner scanner, IDocumentVocabulary? vocabulary, DiagnosticBag? diagnostics) : ParseContext(scanner) {
        public IReadOnlySet<string>? RuleLocals { get; set; }
        public SourceLexemes.Index Tokens { get; } = new(scanner.Buffer);
        public DiagnosticBag? Bag { get; } = diagnostics;
        public IDocumentVocabulary? Vocabulary { get; } = vocabulary;

        public int ExpressionDepth { get; set; }
        public bool LineSeparatedItems { get; set; }
    }

    // An argument the vocabulary owns (a name, a cell key, a value expression) carries its parsed operand tree
    // and the author's spelling. A string literal and a container still parse as themselves, so lowering can refuse the
    // literal by name and a list of names stays a list.
    private static ExpressionNode ParseArgumentValue(ParseContext context, string callName, string? argumentName, int positionalIndex) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        if (
            (context is PuckParseContext { Vocabulary: { } vocabulary } owned) &&
            ((argumentName ?? vocabulary.NameCallArgument(callName: callName, positionalIndex: positionalIndex)) is { } resolved) &&
            (vocabulary.ClassifyArgument(argumentName: resolved, callName: callName) is var form and (DocumentValueForm.Name or DocumentValueForm.Key or DocumentValueForm.Expression)) &&
            !IsWholeStringOrContainer(context, cursor.Offset)
        ) {
            var start = cursor.Offset;

            var (line, column) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: start);
            var text = ScanOperandSpan(context: context, stopKeywords: null);

            if (text.Length == 0) {
                throw CreateException(context: context, message: $"Expected a value for '{resolved}' in call to '{callName}'");
            }

            // An absent member is `null` in every form; it names nothing.
            if (string.Equals(a: text, b: "null", comparisonType: StringComparison.Ordinal)) {
                return new IdentifierExpressionNode(Column: column, Length: (cursor.Offset - start), Line: line, Name: text, Offset: start);
            }

            var span = new SourceSpan(start, (cursor.Offset - start), line, column);

            var operand = CreateOperand(context, text, span, form);

            if (form == DocumentValueForm.Expression) {
                operand = ValidateOperand(operand, owned.Bag);
            } else {
                var respelled = ExpressionSpelling.ToSourceDialect(text: text);

                if (!string.Equals(a: respelled, b: text, comparisonType: StringComparison.Ordinal)) {
                    owned.Bag?.ReportError(
                        code: PuckDiagnosticCodes.OperandColonChannel,
                        message: DiagnosticText.Compose(fix: $"Write it as '{respelled}'", problem: $"'{text}' spells a reserved channel with colons"),
                        span: span
                    );
                }
            }

            return operand;
        }

        return ParseMemberValue(context: context);
    }
    // A member's value is read by the compile-time grammar where that grammar reads all of it. What it refuses or
    // leaves unfinished is an operand of the vocabulary's own grammar when that grammar reads it, and is held as
    // written for lowering to classify; anything else is the compile-time grammar's own error.
    private static ExpressionNode ParseMemberValue(ParseContext context) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);

        var position = cursor.Position;

        if (IsWholeStringOrContainer(context, position.Offset)) {
            return ParseExpression(context: context);
        }

        PuckParseException? refusal = null;
        ExpressionNode? parsed = null;

        try {
            parsed = ParseExpression(context: context);

            // The compile-time grammar reads ahead for an operator, so it may already stand past a line break: it
            // read the whole member when a line ended behind it or a terminator stands in front of it.
            if (AtEndOfLogicalStatement(context, Tokens(context).TriviaStart(cursor.Offset), expressionClosers: true)) {
                return parsed;
            }
        } catch (PuckParseException error) {
            refusal = error;
        }

        var failed = cursor.Position;

        cursor.ResetPosition(position: position);

        var (line, column) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: position.Offset);
        var held = ScanOperandSpan(context: context, stopKeywords: null);

        var operand = CreateOperand(context, held, new SourceSpan(position.Offset, cursor.Offset - position.Offset, line, column), DocumentValueForm.Unclassified);

        if ((held.Length > 0) && (operand.Syntax is not null)) {
            return operand;
        }
        if (refusal is not null) {
            throw refusal;
        }

        cursor.ResetPosition(position: failed);

        return parsed!;
    }
    // An interpolation can stand alone or supply one atom to an operand.
    private static bool IsWholeStringOrContainer(ParseContext context, int offset) {
        var tokens = Tokens(context);
        return offset < tokens.Source.Length &&
            (tokens.Source[offset] is '"' or '[' or '{' ||
            (tokens.At(offset) is { Kind: SourceLexemes.Kind.String } token && AtEndOfLogicalStatement(context, token.End, expressionClosers: true)));
    }

    private static readonly Puck.Abstractions.CodeDerivedTable<string, int[]> LineStartsCache = new();

    private static int[] GetLineStarts(string buffer) =>
        LineStartsCache.GetValue(key: buffer, derive: static b => {
            var starts = new List<int> { 0 };

            for (var i = 0; (i < b.Length); i++) {
                if (b[i] == '\n' || (b[i] == '\r' && (i + 1 >= b.Length || b[i + 1] != '\n'))) {
                    starts.Add(item: (i + 1));
                }
            }

            return starts.ToArray();
        });
    internal static (int Line, int Column) GetLineAndColumn(string buffer, int offset) {
        var starts = GetLineStarts(buffer: buffer);
        var idx = Array.BinarySearch(array: starts, value: offset);

        if (idx >= 0) {
            return (Line: (idx + 1), Column: 1);
        }

        var lineIdx = (~idx - 1);

        if (lineIdx < 0) {
            lineIdx = 0;
        }

        return (Line: (lineIdx + 1), Column: ((offset - starts[lineIdx]) + 1));
    }

    // A construct that only exists inside one enclosing block, the block it needs, and the code that names its
    // misplacement. `Quoted` marks the ones followed by a quoted name; the rest open with an operand. Both shapes
    // are distinguishable from an ordinary property or block of the same name (`when: 120` in a capture row,
    // `transform { }` as a nested object), which stay legal wherever they appear.
    private static readonly (string Keyword, string Owner, string Code, bool Quoted)[] MisplacedConstructs = [
        ("option", "decision", PuckDiagnosticCodes.DecisionStructure, true),
        ("when", "rule", PuckDiagnosticCodes.DecisionStructure, false),
        ("local", "rule", PuckDiagnosticCodes.DecisionStructure, false),
        ("interrupt", "decision", PuckDiagnosticCodes.DecisionStructure, false),
        ("push", "rule", PuckDiagnosticCodes.EffectOutsideEffectsBody, false),
        ("remove", "rule", PuckDiagnosticCodes.EffectOutsideEffectsBody, false),
        ("schedule", "rule", PuckDiagnosticCodes.EffectOutsideEffectsBody, false),
    ];

    // Refuses a rule-body-only keyword found where an ordinary statement belongs, naming the block it needs instead
    // of letting the generic statement grammar fail further along the line on an unrelated token.
    private static void RefuseMisplacedConstruct(ParseContext context, string identifier, int nextOffset, int startOffset, int line, int col) {
        var buffer = context.Scanner.Buffer;
        var probe = nextOffset;

        while ((probe < buffer.Length) && ((buffer[probe] == ' ') || (buffer[probe] == '\t'))) {
            probe++;
        }
        if (probe >= buffer.Length) {
            return;
        }
        var next = buffer[probe];

        foreach (var (keyword, owner, code, quoted) in MisplacedConstructs) {
            if (!string.Equals(a: identifier, b: keyword, comparisonType: StringComparison.Ordinal)) {
                continue;
            }
            var shapeMatches = (quoted ? (next == '"') : (IdentifierSpelling.IsStart(character: next) || (next is IdentifierSpelling.Sigil or '`')));

            if (!shapeMatches) {
                return;
            }
            throw new PuckParseException(DiagnosticText.Compose(fix: $"Move it inside the '{owner}' block it belongs to", problem: $"'{keyword}' is only valid inside a '{owner}' body"), startOffset, line, col) {
                Code = code,
            };
        }
    }
    // The text a parse fault reports. A fault that says what the grammar expected also names what the source holds
    // there, as a compiler error does ("Expected '}' closing a 'for' body, but found 'let'").
    private static string ReasonOf(string buffer, PuckParseException fault) {
        var reason = fault.Reason;

        if (!reason.StartsWith(comparisonType: StringComparison.Ordinal, value: "Expected ") || reason.Contains(comparisonType: StringComparison.Ordinal, value: "found") || reason.Contains(comparisonType: StringComparison.Ordinal, value: ", got ")) {
            return reason;
        }

        return (TokenAt(buffer: buffer, offset: fault.Offset) is { } token
            ? $"{reason}, but found '{token}'"
            : $"{reason}, but the file ends here");
    }
    // The whole token starting at `offset` (skipping leading whitespace), capped at 24 characters; null at end of file.
    private static string? TokenAt(string buffer, int offset) {
        while ((offset < buffer.Length) && char.IsWhiteSpace(c: buffer[offset])) { offset++; }
        if (offset >= buffer.Length) {
            return null;
        }

        var lexeme = SourceLexemes.End(offset: offset, source: buffer);
        int end;

        if (lexeme > offset) {
            end = lexeme;
        } else if (IdentifierSpelling.IsPart(character: buffer[offset]) || (buffer[offset] == IdentifierSpelling.Sigil)) {
            end = (offset + 1);
            while ((end < buffer.Length) && IdentifierSpelling.IsPart(character: buffer[end])) { end++; }
        } else {
            end = (offset + 1);
        }

        return buffer.Substring(length: Math.Min(val1: (end - offset), val2: 24), startIndex: offset);
    }
    private static string DescribeTokenAt(ParseContext context) =>
        (TokenAt(buffer: context.Scanner.Buffer, offset: context.Scanner.Cursor.Offset) is { } token
            ? $"'{token}'"
            : "end of file");
    // The text for a statement the parser stopped on without a syntax fault of its own: the exception says what it
    // hit, since the author can only act on the statement by simplifying it and reporting the defect.
    private static string UnreadableStatementReason(Exception fault) => DiagnosticText.Compose(
        fix: "This is a defect in the compiler. Simplify the statement to read the rest of the document, and report it with the statement that triggers it",
        problem: $"The parser stopped on an internal error ({fault.GetType().Name}: {fault.Message}) while reading this statement"
    );
    private static PuckParseException CreateException(ParseContext context, string message) {
        var offset = context.Scanner.Cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: offset);
        return new PuckParseException(message, offset, line, col);
    }
}
