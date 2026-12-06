using Parlot.Fluent;
using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Parsing;

public static partial class PuckParser {
    // `rules` opens a scope only when followed by a name (and not ':' or '['), so `rules:` or `rules [` parses as property.
    private static bool TryMatchRuleScopeKeyword(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;

        if (TryMatchKeyword(context: context, keyword: "rules") && SkipSpacesOnLine(context: context)) {
            if (TryReadName(admitted: NameForms.Identifier | NameForms.String | NameForms.Interpolated, context: context, spelling: out _, text: out _)) {
                SkipSpacesOnLine(context: context);

                if (!cursor.Eof && (cursor.Current != ':') && (cursor.Current != '[')) {
                    cursor.ResetPosition(position: saved);

                    return TryMatchKeyword(context: context, keyword: "rules");
                }
            }
        }

        cursor.ResetPosition(position: saved);

        return false;
    }
    private static RuleScopeNode ParseRuleScopeBlock(ParseContext context, int startOffset, int line, int col, DiagnosticBag? diagnostics) {
        using var locals = ExpressionSpelling.WithLocals(locals: DeclaredLocals(
            buffer: context.Scanner.Buffer,
            offset: context.Scanner.Cursor.Offset
        ));
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        ExpressionNode? nameExpression = null;
        if (!TryReadName(admitted: NameForms.Identifier | NameForms.String | NameForms.Interpolated, context: context, spelling: out var nameSpelling, text: out var name)) {
            var (nLine, nCol) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: cursor.Offset);
            diagnostics?.ReportError(
                code: PuckDiagnosticCodes.RuleNameMissing,
                message: DiagnosticText.Compose(example: "'rules \"doors\" { ... }'", fix: "Name the group with a name or a quoted string", problem: "A 'rules' group has no name"),
                span: new SourceSpan(cursor.Offset, 1, nLine, nCol)
            );
            name = string.Empty;
        } else if (nameSpelling.Expression is InterpolatedStringNode interpolated) {
            nameExpression = interpolated;
            name = string.Empty;
        }

        WhenStatementNode? headerWhen = null;

        SkipWhiteSpace(context: context);

        if (TryMatchKeyword(context: context, keyword: "when")) {
            var whenStart = cursor.Offset;

            var (whenLine, whenCol) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: whenStart);
            headerWhen = ParseWhenStatement(
                col: whenCol,
                context: context,
                diagnostics: diagnostics,
                line: whenLine,
                startOffset: whenStart
            );
            SkipWhiteSpace(context: context);
        }

        var statements = ParseRuleScopeStatementsBlock(
            blockKind: "rules scope",
            context: context,
            diagnostics: diagnostics,
            name: name
        );

        var len = (cursor.Offset - startOffset);

        return new RuleScopeNode(
            Column: col,
            HeaderWhen: headerWhen,
            Length: len,
            Line: line,
            Name: name,
            NameExpression: nameExpression,
            Offset: startOffset,
            Statements: statements
        );
    }
    private static StatementNode? ParseRuleScopeBodyStatement(ParseContext context, DiagnosticBag? diagnostics) {
        var cursor = context.Scanner.Cursor;
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        if (TryMatchRuleScopeKeyword(context: context)) {
            return ParseRuleScopeBlock(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchStabilizeKeyword(context: context)) {
            return ParseStabilizeBlock(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchWorkflowKeyword(context: context)) {
            return ParseWorkflowBlock(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchDeriveKeyword(context: context)) {
            return ParseDerivedState(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        if (TryMatchKeyword(context: context, keyword: "rule")) {
            return ParseRuleBlock(col: col, context: context, diagnostics: diagnostics, line: line, startOffset: startOffset);
        }

        // A compile-time `for` stamps member rules; `for each` is the pool iteration an effect statement spells.
        var beforeFor = cursor.Position;

        if (TryMatchKeyword(context: context, keyword: "for")) {
            SkipWhiteSpace(context: context);
            if (!TryMatchKeyword(context: context, keyword: "each")) {
                return ParseForStatement(
                    body: static (bodyContext, bodyDiagnostics) => ParseRuleScopeBodyStatement(context: bodyContext, diagnostics: bodyDiagnostics),
                    col: col,
                    context: context,
                    diagnostics: diagnostics,
                    line: line,
                    startOffset: startOffset
                );
            }
            cursor.ResetPosition(position: beforeFor);
        }

        var opening = BodyKeywordAt(context: context);

        if (TryMatchBodyKeyword(context: context, keyword: "when", opening: opening)) {
            return ParseWhenStatement(
                col: col,
                context: context,
                diagnostics: diagnostics,
                line: line,
                startOffset: startOffset
            );
        }

        if (TryMatchBodyKeyword(context: context, keyword: "local", opening: opening)) {
            return ParseLocalStatement(
                col: col,
                context: context,
                diagnostics: diagnostics,
                line: line,
                startOffset: startOffset
            );
        }

        if (ParseEffectStatement(context: context, diagnostics: diagnostics) is { } eff) {
            return eff;
        }

        if (TryParseGenericProperty(context: context, diagnostics: diagnostics) is { } prop) {
            return prop;
        }

        throw CreateException(context: context, message: DiagnosticText.Compose(
            fix: "A 'rules' scope holds 'rule', 'rule template' and 'let' statements only",
            problem: "Unexpected statement inside a 'rules' scope"
        ));
    }
    private static List<StatementNode> ParseRuleScopeStatementsBlock(
        string blockKind,
        ParseContext context,
        DiagnosticBag? diagnostics,
        string name
    ) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        if (!TryConsume(c: '{', context: context)) {
            throw CreateException(context: context, message: $"Expected '{{' starting body for {blockKind} '{name}'");
        }

        var statements = new List<StatementNode>();

        SkipWhiteSpace(context: context);
        while (!cursor.Eof && (cursor.Current != '}')) {
            var stmt = RecoverBodyStatement(
                context: context,
                diagnostics: diagnostics,
                parse: static (bodyContext, bodyDiagnostics, _, _, _) => ParseRuleScopeBodyStatement(context: bodyContext, diagnostics: bodyDiagnostics)
            );

            if (stmt is not null) {
                statements.Add(item: stmt);
            }
            ConsumeSeparator(context: context);
            SkipWhiteSpace(context: context);
        }

        if (!TryConsume(c: '}', context: context)) {
            throw CreateException(context: context, message: $"Expected '}}' closing body for {blockKind} '{name}'");
        }

        return statements;
    }
}
