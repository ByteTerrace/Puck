using Parlot.Fluent;
using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;

namespace Puck.Transpiler.Parsing;

// The opaque-span operand scanner (§1.2 of the sugar wave) and the row-reference reader (§2.2) built on it. Both
// hand raw text to Puck.State.ExpressionSpelling.TryParse rather than re-implementing any part of its grammar
// (AGENTS.md rule 7): the scanner assigns no meaning to the characters it passes over, only tracking bracket/backquote depth
// and the handful of stop conditions §1.2 names.
public static partial class PuckParser {
    private static string ScanOperandSpan(ParseContext context, IReadOnlySet<string>? stopKeywords) {
        var cursor = context.Scanner.Cursor;
        var tokens = Tokens(context);
        var source = tokens.Source;
        SkipWhiteSpace(context);
        var start = cursor.Offset;
        var end = start;

        while (!cursor.Eof) {
            var offset = cursor.Offset;
            var next = tokens.SkipTrivia(offset);
            if (next != offset) {
                if (tokens.HasLineBreak(offset, next) && !EndsWithOperator(source.AsSpan(start, end - start))) { break; }
                cursor.Advance(next - offset);
                continue;
            }
            if (cursor.Current is ')' or ']' or ',' or ';' or '{' or '}') { break; }
            if (stopKeywords is not null && MatchingWordAt(source, offset, stopKeywords) is not null) { break; }
            var token = tokens.At(offset);
            if (token.Kind != SourceLexemes.Kind.None) {
                cursor.Advance(token.End - offset);
            } else if (cursor.Current is '(' or '[' && tokens.Close(offset) is var close && close >= 0) {
                cursor.Advance(close + 1 - offset);
            } else {
                cursor.Advance();
            }
            end = cursor.Offset;
        }

        cursor.ResetPosition(new Parlot.TextPosition(end, 0, 0));
        return source[start..end];
    }
    private static bool EndsWithOperator(ReadOnlySpan<char> text) {
        text = text.TrimEnd();
        if (text.IsEmpty) { return false; }
        foreach (var row in ExpressionOperators.Infix) {
            if (Matches(candidate: text, symbol: row.Symbol!)) { return true; }
        }
        return (Matches(candidate: text, symbol: ExpressionOperators.Find(operation: ExpressionOp.Not)!.Symbol!) || (text[^1] is '~' or '?' or ':'));

        static bool Matches(ReadOnlySpan<char> candidate, string symbol) {
            if (!candidate.EndsWith(comparisonType: StringComparison.Ordinal, value: symbol)) { return false; }
            var before = ((candidate.Length - symbol.Length) - 1);

            return (!IdentifierSpelling.IsStart(character: symbol[0]) || (before < 0) ||
                !(IdentifierSpelling.IsNameCharacter(character: candidate[before]) || (candidate[before] is '.' or ':')));
        }
    }
    private static OperandExpressionNode ValidatedOperand(ParseContext context, string text, SourceSpan span, DiagnosticBag? diagnostics) =>
        ValidateOperand(diagnostics: diagnostics, operand: CreateOperand(context, text, span));
    // Reports an operand's refusal once, here, and returns the operand marked as reported when it was.
    private static OperandExpressionNode ValidateOperand(OperandExpressionNode operand, DiagnosticBag? diagnostics) {
        var respelled = ExpressionSpelling.ToSourceDialect(text: operand.Text);

        if (!string.Equals(a: respelled, b: operand.Text, comparisonType: StringComparison.Ordinal)) {
            diagnostics?.ReportError(code: PuckDiagnosticCodes.OperandColonChannel,
                message: DiagnosticText.Compose(fix: $"Write it as '{respelled}'", problem: $"'{operand.Text}' spells a reserved channel with colons"), span: operand.Span);
        } else if ((operand.Syntax is null) && !operand.SyntaxErrorReported && (diagnostics is not null)) {
            diagnostics.ReportError(code: PuckDiagnosticCodes.OperandParse,
                message: $"'{operand.Text}' {operand.SyntaxError}", span: operand.Span);

            return (operand with { SyntaxErrorReported = true });
        }

        return operand;
    }
    /// <summary>Reads a row reference span — a name (extended for reserved <c>$</c>-channels and a folded
    /// <c>$zones[...]</c> selector, §9-A8) followed by zero or more immediately adjacent, balanced <c>[...]</c>
    /// groups — without resolving or validating it. Used where the caller must look ahead (e.g. to see whether
    /// '=' or '+=' follows) before committing to a row-reference interpretation, so no diagnostic is reported on a
    /// span the caller ends up abandoning.</summary>
    private static bool TryReadRowRefSpanRaw(ParseContext context, out string text, out SourceSpan span) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        var start = cursor.Offset;

        var (line, col) = GetLineAndColumn(
            buffer: context.Scanner.Buffer,
            offset: start
        );

        // A row named by an interpolated string (`$"hand{s}"`) is a target as the literal name is.
        var interpolated = ((cursor.Current == '$') && (cursor.PeekNext() == '"'));

        if (!TryReadName(admitted: (interpolated ? NameForms.Interpolated : NameForms.Extended), context: context, spelling: out _, text: out _)) {
            text = string.Empty;
            span = default;
            return false;
        }

        while (!cursor.Eof) {
            if (cursor.Current == '[') {
                var depth = 0;

                do {
                    if (cursor.Current == '[') {
                        depth++;
                    } else if (cursor.Current == ']') {
                        depth--;
                    }
                    cursor.Advance();
                } while (!cursor.Eof && (depth > 0));
            } else if (cursor.Current == '.') {
                var dotPos = cursor.Position;

                cursor.Advance();
                if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out _)) {
                    cursor.ResetPosition(position: dotPos);
                    break;
                }
            } else {
                break;
            }
        }

        text = context.Scanner.Buffer[start..cursor.Offset];
        span = new SourceSpan(
            start,
            (cursor.Offset - start),
            line,
            col
        );
        return true;
    }
    /// <summary>Resolves a row-reference span read by <see cref="TryReadRowRefSpanRaw"/> through
    /// <c>ExpressionSpelling.TryParse</c>, requiring exactly one <c>State</c> token (PUCK003 otherwise; PUCK002 when
    /// the span does not even parse). The token's own <c>Name</c>/<c>Key</c> become the result — the parser never
    /// re-derives that split itself.</summary>
    private static RowRefNode ResolveRowRef(string text, SourceSpan span, DiagnosticBag? diagnostics) {
        // `row[$"…"]` computes its key at lowering, as the same atom does in a read; the row is resolved alone.
        if (
            !text.StartsWith(comparisonType: StringComparison.Ordinal, value: "$\"") &&
            (text.IndexOf(comparisonType: StringComparison.Ordinal, value: "[$\"") is var open and > 0) &&
            text.EndsWith(comparisonType: StringComparison.Ordinal, value: "\"]") &&
            (text.IndexOf(value: '[') == open)
        ) {
            var keyText = text[(open + 1)..^1];
            var row = ResolveRowRef(
                diagnostics: diagnostics,
                span: span,
                text: text[..open]
            );

            if (TryParseKeyAtom(atom: out var atom, text: keyText)) {
                return new RowRefNode(
                    row.Name,
                    keyText,
                    span.Offset,
                    span.Length,
                    span.Line,
                    span.Column,
                    KeyAtom: atom
                );
            }
        }
        // Any other target an interpolated string spells (its row, or a key that reads one, as in
        // `sealed[zone($"hand{s}", first)]`) is resolved whole as the operand it is, as the same text read is.
        if (text.Contains(comparisonType: StringComparison.Ordinal, value: "$\"") && (CreateOperand(text: text, form: DocumentValueForm.Expression) is { Syntax: { } } computed)) {
            return new RowRefNode(
                text,
                null,
                span.Offset,
                span.Length,
                span.Line,
                span.Column,
                Operand: computed with { Offset = span.Offset, Length = span.Length, Line = span.Line, Column = span.Column }
            );
        }
        if (text.Contains(value: "].")) {
            return new RowRefNode(
                text,
                null,
                span.Offset,
                span.Length,
                span.Line,
                span.Column
            );
        }
        // A name a nested module instance declares, `outer.inner.name`: the scope reads the chain through its
        // instances (DocumentScope.TryQualify), which is lowering's to resolve or refuse.
        if ((QualifiedName.Parse(text: text) is { Segments.Count: > 2 } nested) && nested.Segments.All(predicate: static part => IdentifierSpelling.IsName(text: part))) {
            return new RowRefNode(
                nested.Head,
                nested.Tail,
                span.Offset,
                span.Length,
                span.Line,
                span.Column,
                FieldAccess: true
            );
        }

        if (!ExpressionSpelling.TryParse(
            error: out var error,
            program: out var parsed,
            text: text
        )) {
            diagnostics?.ReportError(
                code: PuckDiagnosticCodes.OperandParse,
                message: $"'{text}' {error}",
                span: span
            );
            return new RowRefNode(
                text,
                null,
                span.Offset,
                span.Length,
                span.Line,
                span.Column
            );
        }
        if (parsed.Instructions is not [{ Payload: InstructionPayload.State state }]) {
            diagnostics?.ReportError(
                code: PuckDiagnosticCodes.RowReferenceExpected,
                message: DiagnosticText.Compose(example: "'state.score' or 'score[key]'", fix: "Name one state row, optionally with a key", problem: $"A single state-row reference is expected here, and '{text}' is an expression"),
                span: span
            );
            return new RowRefNode(
                text,
                null,
                span.Offset,
                span.Length,
                span.Line,
                span.Column
            );
        }
        // A dotted row reference is contextual source sugar. ExpressionSpelling preserves it as a structurally
        // typed lexical pool field so expression IR prints and parses bijectively; the world emitter still needs
        // the original two pieces here so its active binding scope can distinguish `piece.rank` from the existing
        // `row.key` spelling. Static `pool[slot].field` references took the early path above and remain indivisible.
        if ((state.Name.PoolField is { Binding: { } binding, Pool: null, Slot: null } poolField) && (state.Key is null)) {
            return new RowRefNode(
                binding,
                poolField.Field,
                span.Offset,
                span.Length,
                span.Line,
                span.Column,
                FieldAccess: true
            );
        }
        return new RowRefNode(
            state.Name.Spelling,
            state.Key?.Spelling,
            span.Offset,
            span.Length,
            span.Line,
            span.Column,
            Operand: (text.Contains(value: '[') ? CreateOperand(text: text, form: DocumentValueForm.Expression) with {
                Offset = span.Offset,
                Length = span.Length,
                Line = span.Line,
                Column = span.Column,
            } : null)
        );
    }
    // A key that does not read as one interpolated string falls back to the ordinary resolution, which reports it.
    private static bool TryParseKeyAtom(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out InterpolatedStringNode? atom) {
        try {
            atom = (ParseExpression(source: text) as InterpolatedStringNode);
        } catch (PuckParseException) {
            atom = null;
        }

        return (atom is not null);
    }
    /// <summary>Reads and eagerly resolves a row reference in the unconditional contexts (<c>remove</c>,
    /// <c>schedule</c>) where nothing else could follow the keyword. The whole operand span is
    /// captured, not just a name and its brackets, so text that is an expression rather than a row reference is
    /// named as such (PUCK003) instead of tripping a generic syntax error further along the line.</summary>
    private static bool TryReadRowRefOperand(ParseContext context, DiagnosticBag? diagnostics, IReadOnlySet<string>? stopKeywords, out RowRefNode? rowRef) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        var start = cursor.Offset;

        var (line, col) = GetLineAndColumn(
            buffer: context.Scanner.Buffer,
            offset: start
        );
        var text = ScanOperandSpan(context: context, stopKeywords: stopKeywords);

        if (text.Length == 0) {
            rowRef = null;
            return false;
        }

        rowRef = ResolveRowRef(
            text,
            new SourceSpan(
                start,
                (cursor.Offset - start),
                line,
                col
            ),
            diagnostics
        );
        return true;
    }
    private static bool TryReadBackquotedName(ParseContext context, out string name) {
        var cursor = context.Scanner.Cursor;

        if (
            cursor.Eof ||
            (cursor.Current != '`')
        ) {
            name = string.Empty;
            return false;
        }
        cursor.Advance();
        var start = cursor.Offset;

        while (
            !cursor.Eof &&
            (cursor.Current != '`')
        ) {
            cursor.Advance();
        }
        if (cursor.Eof) {
            name = string.Empty;
            return false;
        }
        name = context.Scanner.Buffer[start..cursor.Offset];
        cursor.Advance();
        return (name.Length > 0);
    }
    private static string? LongestMatchingPunctuation(string buffer, int offset, string[] candidates) {
        foreach (var candidate in candidates) {
            if (
                ((buffer.Length - offset) >= candidate.Length) &&
                (string.CompareOrdinal(
                buffer,
                offset,
                candidate,
                0,
                candidate.Length
            ) == 0)
            ) {
                return candidate;
            }
        }
        return null;
    }
    // A bare-word match at `offset`: the preceding character (when any) and the character right after the
    // candidate must both be outside a name, so "android" never spuriously matches "and".
    private static string? MatchingWordAt(string buffer, int offset, IReadOnlySet<string> candidates) {
        if (
            (offset > 0) &&
            IdentifierSpelling.IsNameCharacter(character: buffer[(offset - 1)])
        ) {
            return null;
        }
        foreach (var candidate in candidates) {
            if ((buffer.Length - offset) < candidate.Length) {
                continue;
            }
            if (string.CompareOrdinal(
                buffer,
                offset,
                candidate,
                0,
                candidate.Length
            ) != 0) {
                continue;
            }
            var after = (offset + candidate.Length);

            if (
                (after < buffer.Length) &&
                IdentifierSpelling.IsPart(character: buffer[after])
            ) {
                continue;
            }
            return candidate;
        }
        return null;
    }
    // A bare statement ends at punctuation or the next physical line after its trailing trivia.
    private static bool AtEndOfLogicalStatement(ParseContext context, int offset) {
        var tokens = Tokens(context);
        var next = tokens.SkipTrivia(offset);
        return next >= tokens.Source.Length || tokens.HasLineBreak(offset, next) || tokens.Source[next] is '}' or ';' or ',';
    }

    private static bool ContinuesOnDeeperIndentedLine(ParseContext context, int offset, int keywordColumn) {
        var tokens = Tokens(context);
        var next = tokens.SkipTrivia(offset);
        if (next >= tokens.Source.Length ||
            !(IdentifierSpelling.IsNameCharacter(tokens.Source[next]) || tokens.At(next).Kind == SourceLexemes.Kind.String)) {
            return false;
        }
        var (_, column) = GetLineAndColumn(tokens.Source, next);
        return column > keywordColumn;
    }
}
