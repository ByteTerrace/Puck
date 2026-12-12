using Parlot.Fluent;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Parsing;

public static partial class PuckParser {
    private static bool TryMatchStabilizeKeyword(ParseContext context) =>
        TryMatchKeywordFollowedByName(admitted: NameForms.Identifier | NameForms.String | NameForms.Interpolated, context: context, keyword: "stabilize");
    private static bool TryMatchWorkflowKeyword(ParseContext context) =>
        TryMatchKeywordFollowedByName(admitted: NameForms.Identifier | NameForms.String | NameForms.Interpolated, context: context, keyword: "workflow");
    private static StabilizeGroupNode ParseStabilizeBlock(ParseContext context, int startOffset, int line, int col, DiagnosticBag? diagnostics) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        if (!TryReadName(admitted: NameForms.Identifier | NameForms.String | NameForms.Interpolated, context: context, spelling: out var nameSpelling, text: out var rawName)) {
            throw CreateException(context: context, message: "Expected a group name after 'stabilize'");
        }
        var nameExpression = (nameSpelling.Expression as InterpolatedStringNode);
        var name = ((nameExpression is null) ? rawName : string.Empty);

        var (maxPasses, undo, untilCondition) = ParseGroupHeader(context: context, diagnostics: diagnostics, keyword: "stabilize", name: name, passes: true);
        var statements = ParseRuleScopeStatementsBlock(
            blockKind: "stabilize",
            context: context,
            diagnostics: diagnostics,
            name: name
        );

        var len = (cursor.Offset - startOffset);

        return new StabilizeGroupNode(
            Column: col,
            Length: len,
            Line: line,
            MaxPasses: maxPasses,
            Name: name,
            NameExpression: nameExpression,
            Offset: startOffset,
            Statements: statements,
            Undo: undo,
            UntilCondition: untilCondition
        );
    }
    private static WorkflowNode ParseWorkflowBlock(ParseContext context, int startOffset, int line, int col, DiagnosticBag? diagnostics) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        if (!TryReadName(admitted: NameForms.Identifier | NameForms.String | NameForms.Interpolated, context: context, spelling: out var nameSpelling, text: out var rawName)) {
            throw CreateException(context: context, message: "Expected a workflow name after 'workflow'");
        }
        var nameExpression = (nameSpelling.Expression as InterpolatedStringNode);
        var name = ((nameExpression is null) ? rawName : string.Empty);

        var (_, undo, untilCondition) = ParseGroupHeader(context: context, diagnostics: diagnostics, keyword: "workflow", name: name, passes: false);

        if (!TryConsume(c: '{', context: context)) {
            throw CreateException(context: context, message: $"Expected '{{' starting body for workflow '{name}'");
        }

        var steps = new List<WorkflowStepNode>();

        SkipWhiteSpace(context: context);
        while (!cursor.Eof && (cursor.Current != '}')) {
            var step = ParseWorkflowStep(context: context, diagnostics: diagnostics);

            if (step is not null) {
                steps.Add(item: step);
            }
            ConsumeSeparator(context: context);
            SkipWhiteSpace(context: context);
        }

        if (!TryConsume(c: '}', context: context)) {
            throw CreateException(context: context, message: $"Expected '}}' closing body for workflow '{name}'");
        }

        var len = (cursor.Offset - startOffset);

        return new WorkflowNode(
            Column: col,
            Length: len,
            Line: line,
            Name: name,
            NameExpression: nameExpression,
            Offset: startOffset,
            Steps: steps,
            Undo: undo,
            UntilCondition: untilCondition
        );
    }
    // A rule group's header modifiers, in any order, up to its body's brace: `undo(…)` and `until Gate` for both groups,
    // and `maxPasses(n)` (or `maxPasses: n`) where the group takes a pass ceiling. Each may be written once.
    private static (ExpressionNode? MaxPasses, ExpressionNode? Undo, PredicateNode? Until) ParseGroupHeader(ParseContext context, DiagnosticBag? diagnostics,
        string keyword, string name, bool passes) {
        var cursor = context.Scanner.Cursor;
        ExpressionNode? maxPasses = null;
        ExpressionNode? undo = null;
        PredicateNode? untilCondition = null;

        SkipWhiteSpace(context: context);
        while (!cursor.Eof && (cursor.Current != '{')) {
            if (passes && TryMatchKeyword(context: context, keyword: "maxPasses")) {
                if (maxPasses is not null) {
                    throw CreateException(context: context, message: $"A maxPasses modifier may be declared only once in {keyword} '{name}'");
                }
                SkipWhiteSpace(context: context);
                if (TryConsume(c: '(', context: context)) {
                    maxPasses = ParseExpression(context: context);
                    SkipWhiteSpace(context: context);
                    if (!TryConsume(c: ')', context: context)) {
                        throw CreateException(context: context, message: $"Expected ')' after maxPasses in {keyword} '{name}'");
                    }
                } else if (TryConsume(c: ':', context: context) || TryConsume(c: '=', context: context)) {
                    maxPasses = ParseExpression(context: context);
                }
            } else if (TryMatchKeyword(context: context, keyword: "undo")) {
                if (undo is not null) {
                    throw CreateException(context: context, message: "An undo modifier may be declared only once");
                }
                undo = ParseUndoModifier(context: context);
            } else if (TryMatchKeyword(context: context, keyword: "until")) {
                if (untilCondition is not null) {
                    throw CreateException(context: context, message: $"An until gate may be declared only once in {keyword} '{name}'");
                }
                SkipWhiteSpace(context: context);
                untilCondition = ParseGate(context: context, diagnostics: diagnostics);
            } else {
                break;
            }
            SkipWhiteSpace(context: context);
        }

        return (maxPasses, undo, untilCondition);
    }
    private static ExpressionNode ParseUndoModifier(ParseContext context) {
        SkipWhiteSpace(context: context);
        if (!TryConsume(c: '(', context: context)) {
            throw CreateException(context: context, message: "Expected '(' after undo");
        }
        var undo = ParseExpression(context: context);

        SkipWhiteSpace(context: context);
        if (!TryConsume(c: ')', context: context)) {
            throw CreateException(context: context, message: "Expected ')' after undo declaration");
        }
        return undo;
    }
    private static WorkflowStepNode? ParseWorkflowStep(ParseContext context, DiagnosticBag? diagnostics) {
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);
        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

        if (TryMatchKeyword(context: context, keyword: "repeatStep")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier | NameForms.String | NameForms.Interpolated, context: context, spelling: out var stepSpelling, text: out var rawStepName)) {
                throw CreateException(context: context, message: "Expected a step name after 'repeatStep'");
            }
            var stepNameExpression = (stepSpelling.Expression as InterpolatedStringNode);
            var stepName = ((stepNameExpression is null) ? rawStepName : string.Empty);

            PredicateNode? untilCond = null;

            SkipWhiteSpace(context: context);
            if (TryMatchKeyword(context: context, keyword: "until")) {
                SkipWhiteSpace(context: context);
                untilCond = ParseGate(context: context, diagnostics: diagnostics);
            }

            var stmts = ParseStepBody(context: context, diagnostics: diagnostics, stepName: rawStepName);
            var len = (cursor.Offset - startOffset);

            return new WorkflowStepNode(
                Column: col,
                ForEachCollection: null,
                ForEachVariable: null,
                Kind: WorkflowStepKind.Repeat,
                Length: len,
                Line: line,
                Name: stepName,
                NameExpression: stepNameExpression,
                Offset: startOffset,
                Statements: stmts,
                UntilCondition: untilCond
            );
        }

        if (TryMatchKeyword(context: context, keyword: "forEachStep")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var forEachVar)) {
                throw CreateException(context: context, message: "Expected a variable name after 'forEachStep'");
            }

            SkipWhiteSpace(context: context);
            if (!TryMatchKeyword(context: context, keyword: "in")) {
                throw CreateException(context: context, message: $"Expected 'in' after 'forEachStep {forEachVar}'");
            }

            SkipWhiteSpace(context: context);
            var collection = ParseExpression(context: context);
            var stepName = forEachVar;

            var stmts = ParseStepBody(context: context, diagnostics: diagnostics, stepName: stepName);
            var len = (cursor.Offset - startOffset);

            return new WorkflowStepNode(
                Column: col,
                ForEachCollection: collection,
                ForEachVariable: forEachVar,
                Kind: WorkflowStepKind.ForEach,
                Length: len,
                Line: line,
                Name: stepName,
                Offset: startOffset,
                Statements: stmts,
                UntilCondition: null
            );
        }

        if (TryMatchKeyword(context: context, keyword: "step")) {
            SkipWhiteSpace(context: context);
            if (!TryReadName(admitted: NameForms.Identifier | NameForms.String | NameForms.Interpolated, context: context, spelling: out var stepSpelling, text: out var rawStepName)) {
                throw CreateException(context: context, message: "Expected a step name after 'step'");
            }
            var stepNameExpression = (stepSpelling.Expression as InterpolatedStringNode);
            var stepName = ((stepNameExpression is null) ? rawStepName : string.Empty);

            SkipWhiteSpace(context: context);

            var skip = TryMatchKeyword(context: context, keyword: "skip");
            var stmts = ParseStepBody(context: context, diagnostics: diagnostics, stepName: rawStepName);
            var len = (cursor.Offset - startOffset);

            return new WorkflowStepNode(
                Column: col,
                ForEachCollection: null,
                ForEachVariable: null,
                Kind: WorkflowStepKind.Linear,
                Length: len,
                Line: line,
                Name: stepName,
                NameExpression: stepNameExpression,
                Offset: startOffset,
                Skip: skip,
                Statements: stmts,
                UntilCondition: null
            );
        }

        throw CreateException(context: context, message: $"Expected 'step', 'repeatStep', or 'forEachStep' inside workflow at offset {startOffset}");
    }
    private static List<StatementNode> ParseStepBody(ParseContext context, DiagnosticBag? diagnostics, string stepName) =>
        ParseRuleScopeStatementsBlock(
            blockKind: "step",
            context: context,
            diagnostics: diagnostics,
            name: stepName
        );
}
