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
    private static readonly PuckWhiteSpaceParser WhiteSpace = new();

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

                // Strings (raw, interpolated, or regular)
                if ((c == '"') || ((c == '$') && (cursor.PeekNext() == '"'))) {
                    if (TryReadName(admitted: NameForms.Interpolated | NameForms.String, context: context, spelling: out _, text: out _)) {
                        SkipWhiteSpace(context: context);
                        continue;
                    }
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
    ) {
        ArgumentNullException.ThrowIfNull(source);

        diagnostics ??= new DiagnosticBag();
        try { SourceLexemes.Validate(source: source); } catch (PuckParseException error) {
            diagnostics.ReportError(code: error.Code, message: error.Reason, span: new SourceSpan(error.Offset, 1, error.Line, error.Column));
            return new CompilationResult<DocumentNode>(Diagnostics: diagnostics, Value: null);
        }
        var context = CreateContext(diagnostics: diagnostics, source: source, vocabulary: vocabulary);
        var schema = defaultSchema;
        string? basis = null;
        var basisSpan = SourceSpan.None;
        var schemaSpan = SourceSpan.None;
        var statements = new List<StatementNode>();
        var recovering = false;

        SkipWhiteSpace(context: context);

        while (!context.Scanner.Cursor.Eof) {
            // Peek next token to check for header schema / basis directives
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

            if (TryMatchKeyword(context: context, keyword: "basis")) {
                var basisStart = (context.Scanner.Cursor.Offset - "basis".Length);

                var (basisLine, basisCol) = GetLineAndColumn(buffer: source, offset: basisStart);
                SkipWhiteSpace(context: context);
                TryConsume(c: ':', context: context);
                TryConsume(c: '=', context: context);
                SkipWhiteSpace(context: context);
                if (TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var basisVal)) {
                    basis = basisVal;
                    basisSpan = new SourceSpan(basisStart, (context.Scanner.Cursor.Offset - basisStart), basisLine, basisCol);
                    ConsumeSeparator(context: context);
                    continue;
                }
                var (bLine, bCol) = GetLineAndColumn(buffer: source, offset: context.Scanner.Cursor.Offset);
                diagnostics.ReportError(code: PuckDiagnosticCodes.Syntax, message: "Expected string path after 'basis'", span: new SourceSpan(context.Scanner.Cursor.Offset, 1, bLine, bCol));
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
            Basis: basis,
            Statements: statements,
            Offset: 0,
            Length: source.Length,
            Line: line,
            Column: col
        ) {
            BasisSpan = ((basisSpan.Line > 0) ? basisSpan : new SourceSpan(0, source.Length, line, col)),
            SchemaSpan = schemaSpan,
        };

        try {
            return new CompilationResult<DocumentNode>(Diagnostics: diagnostics, Value: PuckSyntaxTrivia.Attach(document: doc, source: source));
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

            throw new PuckParseException(firstError.Message, offset: firstError.Span.Offset, line: firstError.Span.Line, column: firstError.Span.Column) { Code = firstError.Code };
        }
        return result.Value!;
    }
    /// <summary>Parses an expression string into an <see cref="ExpressionNode"/>.</summary>
    /// <param name="source">The expression source text.</param>
    /// <returns>The parsed expression AST.</returns>
    public static ExpressionNode ParseExpression(string source) {
        ArgumentNullException.ThrowIfNull(source);
        SourceLexemes.Validate(source: source);

        var context = CreateContext(source: source);

        SkipWhiteSpace(context: context);
        var expr = ParseExpression(context: context);

        SkipWhiteSpace(context: context);

        if (!context.Scanner.Cursor.Eof) {
            throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "Separate statements with a newline or ';', or remove the extra text",
                problem: $"Unexpected token '{context.Scanner.Cursor.Current}' after a complete expression"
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
            diagnostics.ReportError(code: ex.Code, message: ReasonOf(buffer: context.Scanner.Buffer, fault: ex), span: new SourceSpan(ex.Offset, Math.Max(val1: 1, val2: (cursor.Offset - ex.Offset)), ex.Line, ex.Column));
            SynchronizeToStatementBoundary(context: context);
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
    private static StatementNode ParseRuleBodyStatement(ParseContext context, DiagnosticBag? diagnostics) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        try {
            return ParseRuleBodyStatementCore(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        } catch (Exception ex) when ((diagnostics is not null)) {
            var (code, offset, faultLine, faultCol, message) = (((ex as PuckParseException) is { } pex)
                ? (pex.Code, pex.Offset, pex.Line, pex.Column, ReasonOf(buffer: context.Scanner.Buffer, fault: pex))
                : (PuckDiagnosticCodes.Syntax, startOffset, line, col, UnreadableStatementReason(fault: ex))
            );

            diagnostics.ReportError(code: code, message: message, span: new SourceSpan(offset, Math.Max(val1: 1, val2: (cursor.Offset - offset)), faultLine, faultCol));
            SynchronizeToStatementBoundary(context: context);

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
                Value: new FunctionExpressionNode(Body: body, Column: col, Length: functionLength, Line: line, Offset: startOffset, Parameters: parameters));
        }

        if (TryMatchStatementKeyword(context: context, keyword: "let")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var varName)) {
                throw CreateException(context: context, message: "Expected identifier after 'let'");
            }

            SkipWhiteSpace(context: context);
            var colon = false;

            if (!TryConsume(c: '=', context: context) && !(colon = TryConsume(c: ':', context: context))) {
                throw CreateException(context: context, message: $"Expected '=' or ':' after variable name '{varName}'");
            }

            // `let reach: m = 3` annotates the value's unit; `let reach: 3` is the colon spelling of `=`. Only a colon
            // takes an annotation, so `let twice = x => x * 2` is a lambda, never a unit `x`.
            var unit = (colon ? TryReadUnitAnnotation(context: context) : null);
            var valueStart = context.Scanner.Cursor.Offset;

            var (valueLine, valueColumn) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: valueStart);
            var val = ParseExpression(context: context);
            var len = (context.Scanner.Cursor.Offset - startOffset);

            if (unit is not null) {
                val = new UnitAnnotationNode(Column: valueColumn, Length: (context.Scanner.Cursor.Offset - valueStart), Line: valueLine, Offset: valueStart, Unit: unit, Value: val);
            }

            return new LetNode(Column: col, Length: len, Line: line, Name: varName, Offset: startOffset, Value: val);
        }

        if (TryMatchStatementKeyword(context: context, keyword: "for")) {
            return ParseForStatement(col: col, context: context, diagnostics: diagnostics, line: line, schema: schema, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchStatementKeyword(context: context, keyword: "if")) {
            return ParseConditionalStatement(col: col, context: context, diagnostics: diagnostics, line: line, schema: schema, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchStatementKeyword(context: context, keyword: "use")) {
            SkipWhiteSpace(context: context);
            var callStart = cursor.Offset;

            var (callLine, callColumn) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: callStart);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var moduleName)) {
                throw CreateException(context: context, message: "Expected module name after 'use'");
            }
            moduleName = ReadDottedIdentifier(context: context, expectedAfterDotMessage: "Expected module name after '.'", initialName: moduleName);
            string? alias = null;

            SkipWhiteSpace(context: context);
            if (TryMatchKeyword(context: context, keyword: "as")) {
                SkipWhiteSpace(context: context);
                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out alias)) {
                    throw CreateException(context: context, message: "Expected alias identifier after 'as'");
                }
            }
            SkipWhiteSpace(context: context);
            var invocation = ParseCallExpression(col: callColumn, context: context, functionName: moduleName, line: callLine, startOffset: callStart);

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
            var facetExplicit = (facet is "read" or "reads" or "action" or "actions" or "binding" or "bindings");

            if (!facetExplicit) {
                var exportName = ReadDottedIdentifier(context: context, expectedAfterDotMessage: "Expected export name after '.'", initialName: facet);

                names.Add(item: exportName);
                facet = "read";
                SkipWhiteSpace(context: context);
                while (TryConsume(c: ',', context: context)) {
                    SkipWhiteSpace(context: context);
                    if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var nextName)) {
                        throw CreateException(context: context, message: "Expected export name after ','");
                    }
                    nextName = ReadDottedIdentifier(context: context, expectedAfterDotMessage: "Expected export name after '.'", initialName: nextName);
                    names.Add(item: nextName);
                    SkipWhiteSpace(context: context);
                }
            }

            // A facet with zero names ends its line right after the facet word (an empty exported array
            // round-trips this way), so names crossing a newline must be told apart from the next statement: a
            // continuation line is one indented deeper than the `export` keyword's own column. Without that test a
            // bare `export action` swallows the following statement's leading token as an export name.
            if (facetExplicit && (!AtEndOfLogicalStatement(buffer: context.Scanner.Buffer, offset: context.Scanner.Cursor.Offset)
                || ContinuesOnDeeperIndentedLine(context.Scanner.Buffer, context.Scanner.Cursor.Offset, col))) {
                while (true) {
                    SkipWhiteSpace(context: context);
                    if (TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var exportName)) {
                        while (true) {
                            var beforeDot = context.Scanner.Cursor.Position;

                            SkipWhiteSpace(context: context);
                            if (!TryConsume(c: '.', context: context)) {
                                context.Scanner.Cursor.ResetPosition(position: beforeDot);
                                break;
                            }
                            SkipWhiteSpace(context: context);
                            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var member)) {
                                throw CreateException(context: context, message: "Expected export name after '.'");
                            }
                            exportName += $".{member}";
                        }
                        names.Add(item: exportName);
                    } else if ((context.Scanner.Cursor.Current == '`') && TryReadBackquotedName(context: context, name: out var backquoted)) {
                        names.Add(item: backquoted);
                    } else if (TryReadName(admitted: NameForms.String, context: context, spelling: out _, text: out var exportStr)) {
                        // An exported name is a name: one the bare form cannot carry is backquoted, never quoted.
                        diagnostics?.ReportError(
                            code: PuckDiagnosticCodes.ArgumentWrittenBare,
                            message: DiagnosticText.Compose(fix: $"Write the name bare: `{exportStr}`", problem: "An exported name is written as a quoted string"),
                            span: new SourceSpan(startOffset, (context.Scanner.Cursor.Offset - startOffset), line, col)
                        );
                        names.Add(item: exportStr);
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

            return new ExportNode(Column: col, Facet: facet, Length: len, Line: line, Names: names, Offset: startOffset) { FacetExplicit = facetExplicit };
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

            var owner = (isShade ? $"shade template '{templateName}'" : (isModule ? $"module '{templateName}'" : $"template '{templateName}'"));
            var parameters = ParseParameterList(allowModuleKinds: isModule, allowStructural: isShade, context: context, owner: owner);

            SkipWhiteSpace(context: context);
            if (cursor.Current != '{') {
                throw CreateException(context: context, message: $"Expected '{{' body for template '{templateName}'");
            }

            var body = ParseBlock(context, identifier: templateName, name: null, target: null, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics);
            var len = (cursor.Offset - startOffset);

            return new TemplateNode(Body: body, Column: col, Length: len, Line: line, Name: templateName, Offset: startOffset, Parameters: parameters) { IsModule = isModule, IsShade = isShade };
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

        if (TryMatchKeywordFollowedByName(admitted: NameForms.Identifier | NameForms.Interpolated, context: context, keyword: "table")) {
            return ParseStateTableDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchKeywordFollowedByName(admitted: NameForms.Identifier | NameForms.Interpolated, context: context, keyword: "slot")) {
            return ParseStateSlotDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchPileKeyword(context: context)) {
            return ParseStatePileDeclaration(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset, vocabulary: vocabulary);
        }

        if (TryMatchKeywordFollowedByName(admitted: NameForms.Identifier | NameForms.Interpolated, context: context, keyword: "grid")) {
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

        // Identifier or string starting token
        if (!TryReadName(admitted: NameForms.Identifier | NameForms.String, context: context, spelling: out var firstSpelling, text: out var firstId)) {
            throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "A statement starts with a keyword, a name or a block; check for a missing '}' above or a stray character",
                problem: $"Unexpected token '{cursor.Current}' where a statement begins"
            ));
        }

        // Raw position right after `firstId`, before the whitespace skip below can erase the newline a bare
        // keyword statement (§4.2's `solid` flag) depends on — see the fallback at the bottom of this method.
        var afterFirstIdPosition = cursor.Position;
        var afterFirstIdOffset = cursor.Offset;

        RefuseMisplacedConstruct(col: col, context: context, identifier: firstId, line: line, nextOffset: afterFirstIdOffset, startOffset: startOffset);

        var callee = firstId;

        if (!firstSpelling.Quoted && TryReadQualifiedCallee(callee: out var qualified, context: context, initialName: firstId)) {
            callee = qualified;
        }

        SkipWhiteSpace(context: context);

        // Check if invocation: name(...) or alias.name(...)
        if (cursor.Current == '(') {
            var callExpr = ParseCallExpression(col: col, context: context, functionName: callee, line: line, startOffset: startOffset);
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
        if ((context.Scanner.Buffer[startOffset] != '"') && AtEndOfLogicalStatement(buffer: context.Scanner.Buffer, offset: afterFirstIdOffset)) {
            cursor.ResetPosition(position: afterFirstIdPosition);

            return new FlagStatementNode(Column: col, Length: (afterFirstIdOffset - startOffset), Line: line, Name: firstId, Offset: startOffset);
        }

        // A block header whose name is an interpolation: `shape Superellipsoid $"braid-{i}" { … }`. The name is
        // not known until lowering, so it rides the node as an expression instead of a string.
        if ((cursor.Current == '$') && (cursor.PeekNext() == '"')) {
            if (TryReadName(admitted: NameForms.Interpolated | NameForms.String, context: context, spelling: out var nameSpelling, text: out _) && (nameSpelling.Expression is { } nameExpr)) {
                SkipWhiteSpace(context: context);

                if (cursor.Current == '{') {
                    var interpolated = ParseBlock(context, identifier: firstId, name: null, target: null, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics);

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
                return (ParseBlock(context, identifier: firstId, name: secondId, target: null, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics) with { IdentifierQuoted = firstSpelling.Quoted, NameQuoted = secondSpelling.Quoted });
            }

            if ((cursor.Current == '$') && (cursor.PeekNext() == '"')) {
                if (TryReadName(admitted: NameForms.Interpolated | NameForms.String, context: context, spelling: out var targetedSpelling, text: out _) && (targetedSpelling.Expression is { } targetedName)) {
                    SkipWhiteSpace(context: context);

                    if (cursor.Current == '{') {
                        var interpolated = ParseBlock(context, identifier: firstId, name: null, target: secondId, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics);

                        return (interpolated with { IdentifierQuoted = firstSpelling.Quoted, NameExpression = targetedName });
                    }
                }

                throw CreateException(context: context, message: $"Expected '{{' after an interpolated name for '{firstId} {secondId}'");
            }

            if (TryReadName(admitted: NameForms.Identifier | NameForms.String, context: context, spelling: out var thirdSpelling, text: out var thirdId)) {
                SkipWhiteSpace(context: context);
                if (cursor.Current == '{') {
                    return (ParseBlock(context, identifier: firstId, name: thirdId, target: secondId, startOffset: startOffset, line: line, col: col, diagnostics: diagnostics) with { IdentifierQuoted = firstSpelling.Quoted, NameQuoted = thirdSpelling.Quoted });
                }
            }
        }

        throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: $"Check what follows '{firstId}': a block takes a name and '{{', a property takes ':' or '='",
                problem: $"The text after '{firstId}' does not form a statement"
            ));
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
    // `if cond { … }`, with an optional `else { … }` or `else if …` tail, in document position. An `else if` is an Else
    // holding one nested ConditionalStatementNode, as a rule body's `if` chains. `body` parses one statement of each
    // branch where the `if` stands somewhere other than a document block, such as a table's cell body.
    private static ConditionalStatementNode ParseConditionalStatement(ParseContext context, int startOffset, int line, int col, DiagnosticBag? diagnostics, string? schema, IDocumentVocabulary? vocabulary, Func<ParseContext, DiagnosticBag?, StatementNode?>? body = null) {
        var cursor = context.Scanner.Cursor;
        var condition = ParseExpression(context: context);

        SkipWhiteSpace(context: context);
        var openOffset = cursor.Offset;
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
                otherwise = [ParseConditionalStatement(body: body, col: elseCol, context: context, diagnostics: diagnostics, line: elseLine, schema: schema, startOffset: elseStart, vocabulary: vocabulary)];
            } else {
                if (!TryConsume(c: '{', context: context)) {
                    throw CreateException(context: context, message: "Expected '{' or 'if' after 'else'");
                }

                otherwise = ParseBracedBody(body: body, closing: "an 'else' body", context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary);
            }
        } else {
            cursor.ResetPosition(position: savedPosition);
        }

        return new ConditionalStatementNode(condition, then, otherwise, startOffset, (cursor.Offset - startOffset), line, col) { BodyOpenOffset = openOffset };
    }
    // The statements of a compile-time body after its opening brace, through its closing one. `body` parses one statement
    // where the body stands somewhere other than a document block; null parses document statements.
    private static List<StatementNode> ParseBracedBody(ParseContext context, DiagnosticBag? diagnostics, string? schema, IDocumentVocabulary? vocabulary, string closing, Func<ParseContext, DiagnosticBag?, StatementNode?>? body = null) {
        var cursor = context.Scanner.Cursor;
        var statements = new List<StatementNode>();

        SkipWhiteSpace(context: context);
        while (!cursor.Eof && (cursor.Current != '}')) {
            if (((body is null) ? ParseStatement(context: context, diagnostics: diagnostics, schema: schema, vocabulary: vocabulary) : body(arg1: context, arg2: diagnostics)) is { } statement) {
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

        string item;
        string? index = null;

        if (cursor.Current == '(') {
            cursor.Advance();
            SkipWhiteSpace(context: context);

            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out item)) {
                throw CreateException(context: context, message: "Expected an item name after 'for ('");
            }

            SkipWhiteSpace(context: context);

            if (TryConsume(c: ',', context: context)) {
                SkipWhiteSpace(context: context);

                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out index)) {
                    throw CreateException(context: context, message: "Expected an index name after 'for (item,'");
                }
            }

            SkipWhiteSpace(context: context);

            if (!TryConsume(c: ')', context: context)) {
                throw CreateException(context: context, message: "Expected ')' closing a 'for' binding list");
            }
        } else if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out item)) {
            throw CreateException(context: context, message: "Expected an item name after 'for'");
        }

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
    private static void SynchronizeToStatementBoundary(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;
        var braceDepth = 0;
        var parenDepth = 0;
        var bracketDepth = 0;

        while (!cursor.Eof) {
            var c = cursor.Current;

            if (c == '{') {
                braceDepth++;
                cursor.Advance();
                continue;
            }
            if (c == '}') {
                if (braceDepth > 0) {
                    braceDepth--;
                    cursor.Advance();
                    continue;
                }
                // Stop at closing brace of the current block without consuming it,
                // but if we started right on it, consume it to prevent infinite loop
                if (cursor.Offset == startOffset) {
                    cursor.Advance();
                }
                break;
            }
            if (c == '(') {
                parenDepth++;
                cursor.Advance();
                continue;
            }
            if (c == ')') {
                if (parenDepth > 0) {
                    parenDepth--;
                }
                cursor.Advance();
                continue;
            }
            if (c == '[') {
                bracketDepth++;
                cursor.Advance();
                continue;
            }
            if (c == ']') {
                if (bracketDepth > 0) {
                    bracketDepth--;
                }
                cursor.Advance();
                continue;
            }

            // Check for statement delimiters when not inside nested parens/brackets
            if ((braceDepth == 0) && (parenDepth == 0) && (bracketDepth == 0)) {
                if (c == ';') {
                    cursor.Advance();
                    SkipWhiteSpace(context: context);
                    return;
                }
                if ((c == '\n') || (c == '\r')) {
                    cursor.Advance();
                    SkipWhiteSpace(context: context);
                    return;
                }
            }

            cursor.Advance();
        }
        SkipWhiteSpace(context: context);
    }
    private static ExpressionNode ParsePostfixExpression(ParseContext context, bool allowWith = true) {
        var expr = ParsePrimaryExpression(context: context);

        while (true) {
            var beforeTrivia = context.Scanner.Cursor.Offset;

            SkipWhiteSpace(context: context);

            var trivia = context.Scanner.Buffer.AsSpan(beforeTrivia, (context.Scanner.Cursor.Offset - beforeTrivia));
            var separated = (trivia.IndexOf(value: '\n') >= 0);
            var cur = context.Scanner.Cursor.Current;

            if ((cur == '.') && (context.Scanner.Cursor.PeekNext() != '.')) {
                context.Scanner.Cursor.Advance();
                SkipWhiteSpace(context: context);
                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var member)) {
                    throw CreateException(context: context, message: "Expected member identifier after '.'");
                }
                var len = (context.Scanner.Cursor.Offset - expr.Offset);

                expr = new MemberAccessExpressionNode(Target: expr, Member: member, Offset: expr.Offset, Length: len, Line: expr.Line, Column: expr.Column);
                continue;
            }

            // Index read: expr[index]. The '[' must be ADJACENT — an array's elements are newline-separated, so a
            // '[' that opens the next line is the next element, never an index on the previous one.
            if ((cur == '[') && !separated) {
                context.Scanner.Cursor.Advance();

                var index = ParseExpression(context: context);

                SkipWhiteSpace(context: context);

                if (!TryConsume(c: ']', context: context)) {
                    throw CreateException(context: context, message: "Expected ']' closing an index");
                }

                expr = new IndexExpressionNode(Target: expr, Index: index, Offset: expr.Offset, Length: (context.Scanner.Cursor.Offset - expr.Offset), Line: expr.Line, Column: expr.Column);

                continue;
            }

            // Function call on identifier expression: expr(arg1, arg2)
            if ((cur == '(') && (expr is IdentifierExpressionNode identExpr)) {
                expr = ParseCallExpression(context, identExpr.Name, identExpr.Offset, identExpr.Line, identExpr.Column);
                continue;
            }
            if ((cur == '(') && (expr is MemberAccessExpressionNode memberCall) && (QualifiedName.From(expression: memberCall) is { } qualifiedName)) {
                expr = ParseCallExpression(context, qualifiedName.ToString(), memberCall.Offset, memberCall.Line, memberCall.Column);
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
            return ((cursor.Current == '(')
                ? ParseCallExpression(col: col, context: context, functionName: quoted, line: line, startOffset: startOffset)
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
            var inner = ParseExpression(context: context);

            SkipWhiteSpace(context: context);
            if (!TryConsume(c: ')', context: context)) {
                throw CreateException(context: context, message: "Expected ')' closing parenthesized expression");
            }
            return inner with { Parenthesized = true };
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

            return new IdentifierExpressionNode(Column: col, Length: len, Line: line, Name: ident, Offset: startOffset);
        }

        throw CreateException(context: context, message: DiagnosticText.Compose(
                fix: "An expression is a number, a string, a name, a call, a list '[...]', an object '{...}' or an operator between them",
                problem: $"Unexpected token '{cursor.Current}' where an expression begins"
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
            var hexLen = (cursor.Offset - hexStart);

            if (hexLen == 0) {
                throw CreateException(context: context, message: DiagnosticText.Compose(
                    example: "0xFF",
                    fix: "Write one or more hexadecimal digits after '0x'",
                    problem: "'0x' is not followed by a hexadecimal digit"
                ));
            }
            var rawHex = context.Scanner.Buffer.Substring(length: hexLen, startIndex: hexStart).Replace(newValue: "", oldValue: "_");

            if (!long.TryParse(rawHex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hexVal)) {
                throw CreateException(context: context, message: DiagnosticText.Compose(
                    fix: "Use at most 16 hexadecimal digits",
                    problem: $"The hex literal '0x{rawHex}' has too many digits"
                ));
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

            if ((afterExponent < buffer.Length) && (buffer[afterExponent] is '+' or '-')) {
                afterExponent++;
            }
            if ((afterExponent < buffer.Length) && char.IsAsciiDigit(c: buffer[afterExponent])) {
                hasExponent = true;
                cursor.Advance(count: (afterExponent - cursor.Offset));
                while (!cursor.Eof && char.IsAsciiDigit(c: cursor.Current)) {
                    cursor.Advance();
                }
                numLength = (cursor.Offset - numStart);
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
                } else if (double.TryParse(signedNumStr, System.Globalization.CultureInfo.InvariantCulture, out var dbl)) {
                    numVal = dbl;
                } else {
                    throw CreateException(context: context, message: DiagnosticText.Compose(
                        fix: "Use a whole number that fits in a signed 64-bit integer, or write it as a decimal such as 1e19 if it is a real value",
                        problem: $"The integer '{signedNumStr}' is too large"
                    ));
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
    private static ArrayExpressionNode ParseArrayExpression(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        cursor.Advance(); // consume '['
        var elements = ParseArrayElements(context: context, terminator: ']');

        SkipWhiteSpace(context: context);
        if (!TryConsume(c: ']', context: context)) {
            throw CreateException(context: context, message: "Expected ']' closing array");
        }

        return new ArrayExpressionNode(Elements: elements, Offset: startOffset, Length: (cursor.Offset - startOffset), Line: line, Column: col);
    }
    private static List<ExpressionNode> ParseArrayElements(ParseContext context, char terminator, List<LetNode>? bindings = null) {
        var cursor = context.Scanner.Cursor;
        var elements = new List<ExpressionNode>();

        SkipWhiteSpace(context: context);

        while (!cursor.Eof && (cursor.Current != terminator)) {
            if ((bindings is not null) && (elements.Count == 0) && TryMatchStatementKeyword(context: context, keyword: "let")) {
                var letStart = (cursor.Offset - "let".Length);

                var (letLine, letCol) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: letStart);

                SkipWhiteSpace(context: context);
                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var varName)) {
                    throw CreateException(context: context, message: "Expected identifier after 'let'");
                }
                SkipWhiteSpace(context: context);
                if (!TryConsume(c: '=', context: context) && !TryConsume(c: ':', context: context)) {
                    throw CreateException(context: context, message: $"Expected '=' or ':' after variable name '{varName}'");
                }
                var val = ParseExpression(context: context);
                var letLength = ((val.Offset + val.Length) - letStart);

                bindings.Add(item: new LetNode(Column: letCol, Length: letLength, Line: letLine, Name: varName, Offset: letStart, Value: val));
                ConsumeSeparator(context: context);
                SkipWhiteSpace(context: context);
                continue;
            }

            if (TryParseForExpression(context: context, loop: out var loop)) {
                elements.Add(item: loop);
            } else {
                elements.Add(item: ParseExpression(context: context));
            }

            SkipWhiteSpace(context: context);
            if (cursor.Current == ',') {
                cursor.Advance();
                SkipWhiteSpace(context: context);
            }
        }

        return elements;
    }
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
        var body = ParseArrayElements(bindings: bindings, context: context, terminator: '}');

        SkipWhiteSpace(context: context);
        if (!TryConsume(c: '}', context: context)) {
            throw CreateException(context: context, message: "Expected '}' closing a 'for' expression");
        }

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
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        cursor.Advance(); // consume '{'
        var properties = new List<PropertyNode>();

        SkipWhiteSpace(context: context);

        while (!cursor.Eof && (cursor.Current != '}')) {
            var propStart = cursor.Offset;

            var (pLine, pCol) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: propStart);

            if (!TryReadName(admitted: NameForms.Identifier | NameForms.String, context: context, spelling: out _, text: out var propKey)) {
                throw CreateException(context: context, message: $"Expected property key inside object, got '{cursor.Current}'");
            }

            SkipWhiteSpace(context: context);
            if ((cursor.Current == ':') || (cursor.Current == '=')) {
                cursor.Advance();
                SkipWhiteSpace(context: context);

                // `key: { }` and `key: [ ]` read as `key { }` and `key [ ]`: one node, printed without the separator.
                var valExpr = cursor.Current switch {
                    '{' => ParseObjectExpression(context: context),
                    '[' => ParseArrayExpression(context: context),
                    _ => ParseMemberValue(context: context),
                };

                properties.Add(item: new PropertyNode(Name: propKey, Value: valExpr, Offset: propStart, Length: (cursor.Offset - propStart), Line: pLine, Column: pCol));
            } else if (cursor.Current == '{') {
                var nestedObj = ParseObjectExpression(context: context);

                properties.Add(item: new PropertyNode(Name: propKey, Value: nestedObj, Offset: propStart, Length: (cursor.Offset - propStart), Line: pLine, Column: pCol));
            } else if (cursor.Current == '[') {
                var nestedArr = ParseArrayExpression(context: context);

                properties.Add(item: new PropertyNode(Name: propKey, Value: nestedArr, Offset: propStart, Length: (cursor.Offset - propStart), Line: pLine, Column: pCol));
            } else {
                throw CreateException(context: context, message: $"Expected ':', '=', '{{', or '[' after property key '{propKey}'");
            }

            ConsumeSeparator(context: context);
        }

        if (!TryConsume(c: '}', context: context)) {
            throw CreateException(context: context, message: "Expected '}' closing object expression");
        }

        return new ObjectExpressionNode(Properties: properties, Offset: startOffset, Length: (cursor.Offset - startOffset), Line: line, Column: col);
    }
    private static CallExpressionNode ParseCallExpression(ParseContext context, string functionName, int startOffset, int line, int col) {
        var cursor = context.Scanner.Cursor;

        if (!TryConsume(c: '(', context: context)) {
            throw CreateException(context: context, message: $"Expected '(' after function name '{functionName}'");
        }

        var arguments = new List<ArgumentNode>();

        SkipWhiteSpace(context: context);

        while (!cursor.Eof && (cursor.Current != ')')) {
            var argStart = cursor.Offset;

            var (aLine, aCol) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: argStart);
            string? argName = null;

            // Check if named argument: name: expr
            var peekPosition = cursor.Position;

            if (TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var candidateName)) {
                SkipWhiteSpace(context: context);
                if (cursor.Current == ':') {
                    cursor.Advance();
                    argName = candidateName;
                } else {
                    // Reset to before candidateName
                    cursor.ResetPosition(position: peekPosition);
                }
            }

            var val = ParseArgumentValue(argumentName: argName, callName: functionName, context: context, positionalIndex: arguments.Count);

            arguments.Add(item: new ArgumentNode(Name: argName, Value: val, Offset: argStart, Length: (cursor.Offset - argStart), Line: aLine, Column: aCol));

            SkipWhiteSpace(context: context);
            if (cursor.Current == ',') {
                cursor.Advance();
                SkipWhiteSpace(context: context);
            } else {
                break;
            }
        }

        if (!TryConsume(c: ')', context: context)) {
            throw CreateException(context: context, message: $"Expected ')' closing call to '{functionName}'");
        }

        var totalLen = (cursor.Offset - startOffset);

        return new CallExpressionNode(Arguments: arguments, Column: col, Length: totalLen, Line: line, Name: functionName, Offset: startOffset);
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
        var parameters = new List<TemplateParameterNode>();

        SkipWhiteSpace(context: context);
        if (!TryConsume(c: '(', context: context)) {
            throw CreateException(context: context, message: $"Expected '(' opening {owner}'s parameters");
        }
        SkipWhiteSpace(context: context);
        while (!cursor.Eof && (cursor.Current != ')')) {
            var parameterStart = cursor.Offset;

            var (parameterLine, parameterColumn) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: parameterStart);
            var structural = (allowStructural && TryMatchKeyword(context: context, keyword: "structural"));

            if (structural) { SkipWhiteSpace(context: context); }
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var parameterName)) {
                throw CreateException(context: context, message: $"Expected a parameter name in {owner}");
            }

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

            parameters.Add(item: new TemplateParameterNode(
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
            });
            SkipWhiteSpace(context: context);
            if (!TryConsume(c: ',', context: context)) { break; }
            SkipWhiteSpace(context: context);
        }
        if (!TryConsume(c: ')', context: context)) {
            throw CreateException(context: context, message: $"Expected ')' closing {owner}'s parameters");
        }
        return parameters;
    }
    // `rule template name(p, q = d) { … }`: rule-body statements spliced into the rule body that calls the template.
    private static TemplateNode ParseRuleTemplate(ParseContext context, int startOffset, int line, int col, DiagnosticBag? diagnostics) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var templateName)) {
            throw CreateException(context: context, message: "Expected a name after 'rule template'");
        }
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

        return new TemplateNode(Body: body, Column: col, Length: (cursor.Offset - startOffset), Line: line, Name: templateName, Offset: startOffset, Parameters: parameters) { IsRuleBody = true };
    }
    private static bool TryMatchStatementKeyword(ParseContext context, string keyword) {
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;

        if (!TryMatchKeyword(context: context, keyword: keyword)) {
            return false;
        }

        var buffer = cursor.Buffer;
        var probe = cursor.Offset;

        while ((probe < buffer.Length) && (buffer[probe] is ' ' or '\t')) {
            probe++;
        }
        // A keyword followed by ':', '{', '[' or a lone '=' is a member named by the word, never the statement.
        if ((probe < buffer.Length) && ((buffer[probe] is ':' or '{' or '[') || ((buffer[probe] == '=') && (((probe + 1) >= buffer.Length) || (buffer[(probe + 1)] != '='))))) {
            cursor.ResetPosition(position: saved);

            return false;
        }

        return true;
    }
    private static bool TryMatchKeywordFollowedByName(ParseContext context, string keyword, NameForms admitted) {
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;

        if (TryMatchKeyword(context: context, keyword: keyword) && SkipSpacesOnLine(context: context)) {
            if (TryReadName(admitted: admitted, context: context, spelling: out _, text: out _)) {
                cursor.ResetPosition(position: saved);

                return TryMatchKeyword(context: context, keyword: keyword);
            }
        }

        cursor.ResetPosition(position: saved);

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
    private static string ReadDottedIdentifier(ParseContext context, string initialName, string expectedAfterDotMessage) {
        var result = initialName;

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
    private static void SkipWhiteSpace(ParseContext context) {
        var result = new ParseResult<TextSpan>();

        WhiteSpace.Parse(context: context, result: ref result);
    }
    private static ParseContext CreateContext(string source, IDocumentVocabulary? vocabulary = null, DiagnosticBag? diagnostics = null) {
        return new PuckParseContext(diagnostics: diagnostics, scanner: new Scanner(buffer: source), vocabulary: vocabulary) {
            WhiteSpaceParser = WhiteSpace,
        };
    }

    // The vocabulary and the bag ride the context so the expression grammar, which threads neither, can ask how a
    // call's argument is written.
    private sealed class PuckParseContext(Scanner scanner, IDocumentVocabulary? vocabulary, DiagnosticBag? diagnostics) : ParseContext(scanner) {
        public DiagnosticBag? Bag { get; } = diagnostics;
        public IDocumentVocabulary? Vocabulary { get; } = vocabulary;

        public int ExpressionDepth { get; set; }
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
            !IsWholeStringOrContainer(buffer: context.Scanner.Buffer, offset: cursor.Offset)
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

            var operand = CreateOperand(column: column, form: form, length: span.Length, line: line, offset: start, text: text);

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

        if (IsWholeStringOrContainer(buffer: context.Scanner.Buffer, offset: position.Offset)) {
            return ParseExpression(context: context);
        }

        PuckParseException? refusal = null;
        ExpressionNode? parsed = null;

        try {
            parsed = ParseExpression(context: context);

            // The compile-time grammar reads ahead for an operator, so it may already stand past a line break: it
            // read the whole member when a line ended behind it or a terminator stands in front of it.
            if (BrokeLine(buffer: context.Scanner.Buffer, offset: cursor.Offset) || EndsMemberValue(buffer: context.Scanner.Buffer, offset: cursor.Offset)) {
                return parsed;
            }
        } catch (PuckParseException error) {
            refusal = error;
        }

        var failed = cursor.Position;

        cursor.ResetPosition(position: position);

        var (line, column) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: position.Offset);
        var held = ScanOperandSpan(context: context, stopKeywords: null);

        var operand = CreateOperand(column: column, form: DocumentValueForm.Unclassified, length: (cursor.Offset - position.Offset), line: line, offset: position.Offset, text: held);

        if ((held.Length > 0) && (operand.Syntax is not null)) {
            return operand;
        }
        if (refusal is not null) {
            throw refusal;
        }

        cursor.ResetPosition(position: failed);

        return parsed!;
    }
    private static bool BrokeLine(string buffer, int offset) {
        for (var index = (offset - 1); ((index >= 0) && char.IsWhiteSpace(c: buffer[index])); index--) {
            if (buffer[index] is '\n' or '\r') {
                return true;
            }
        }

        return false;
    }
    private static bool EndsMemberValue(string buffer, int offset) {
        while ((offset < buffer.Length) && (buffer[offset] is ' ' or '\t')) {
            offset++;
        }

        return (
            (offset >= buffer.Length) ||
            (buffer[offset] is ',' or '}' or ')' or ']' or ';' or '\n' or '\r') ||
            ((buffer[offset] == '/') && ((offset + 1) < buffer.Length) && (buffer[(offset + 1)] is '/' or '*'))
        );
    }
    // A string literal is the member's whole value only when the value ends where the string closes: an
    // interpolated string with more behind it is an atom that opens an operand.
    private static bool IsWholeStringOrContainer(string buffer, int offset) => (
        (offset < buffer.Length) &&
        (
            (buffer[offset] is '"' or '[' or '{') ||
            (
                (buffer[offset] == '$') && ((offset + 1) < buffer.Length) && (buffer[(offset + 1)] == '"') &&
                (StringLiteralEnd(buffer: buffer, offset: offset) is var end) &&
                ((end < 0) || EndsMemberValue(buffer: buffer, offset: end))
            )
        )
    );

    private static readonly Puck.Abstractions.CodeDerivedTable<string, int[]> LineStartsCache = new();

    private static int[] GetLineStarts(string buffer) =>
        LineStartsCache.GetValue(key: buffer, derive: static b => {
            var starts = new List<int> { 0 };

            for (var i = 0; (i < b.Length); i++) {
                if (b[i] == '\n') {
                    starts.Add(item: (i + 1));
                }
            }

            return starts.ToArray();
        });
    private static (int Line, int Column) GetLineAndColumn(string buffer, int offset) {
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

        var index = fault.Offset;

        while ((index < buffer.Length) && char.IsWhiteSpace(c: buffer[index])) { index++; }
        if (index >= buffer.Length) {
            return $"{reason}, but the file ends here";
        }

        var end = index;

        if (char.IsLetterOrDigit(c: buffer[index]) || (buffer[index] == '_')) {
            while ((end < buffer.Length) && (char.IsLetterOrDigit(c: buffer[end]) || (buffer[end] == '_'))) { end++; }
        } else {
            end = (index + 1);
        }

        return $"{reason}, but found '{buffer.AsSpan(start: index, length: Math.Min(val1: (end - index), val2: 24))}'";
    }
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
