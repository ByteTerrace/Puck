using Parlot.Fluent;
using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Parsing;

public static partial class PuckParser {
    private enum ListSeparators { Comma, Array, Object }

    private static List<T> ReadList<T>(ParseContext context, char opening, char closing, string owner, ListSeparators separators, Func<int, T> readItem, bool opened = false) {
        var cursor = context.Scanner.Cursor;
        var open = cursor.Offset - 1;
        if (!opened) {
            SkipWhiteSpace(context);
            open = cursor.Offset;
            if (!TryConsume(context, opening)) {
                throw CreateException(context, $"Expected '{opening}' opening {owner}");
            }
        }

        var tokens = Tokens(context);
        var puck = (PuckParseContext)context;
        var previous = puck.LineSeparatedItems;
        var items = new List<T>();
        var ranges = new List<SourceLexemes.ListItem>();
        var close = tokens.Close(open);
        var reports = puck.Bag?.Reported;
        puck.LineSeparatedItems = separators != ListSeparators.Comma;
        try {
            SkipWhiteSpace(context);
            while (!cursor.Eof && cursor.Current != closing) {
                var start = cursor.Offset;
                items.Add(readItem(items.Count));
                SkipWhiteSpace(context);
                var end = tokens.TriviaStart(cursor.Offset);
                var separator = cursor.Offset;
                var hasSeparator = cursor.Current == ',' ||
                    (cursor.Current == ';' && (separators == ListSeparators.Object || items[^1] is Ast.LetNode));
                var separatorEnd = separator;
                if (hasSeparator) {
                    cursor.Advance();
                    separatorEnd = cursor.Offset;
                    SkipWhiteSpace(context);
                } else if (!cursor.Eof && cursor.Current != closing && separators == ListSeparators.Comma && cursor.Offset < close) {
                    ReportListError(context, tokens.Fault(end, $"Expected ',' between items in {owner}.", PuckDiagnosticCodes.MissingSeparator));
                } else if (cursor.Current != closing && (separators == ListSeparators.Comma || cursor.Offset == start || cursor.Current is ')' or ']' or '}')) {
                    break;
                }
                ranges.Add(new SourceLexemes.ListItem(start, end, separator, separatorEnd));
            }
            var actualClose = cursor.Offset;
            if (!TryConsume(context, closing)) {
                throw CreateException(context, $"Expected '{closing}' closing {owner}");
            }
            tokens.Lists[open] = new SourceLexemes.DelimitedList(open, ranges, actualClose);
            if (puck.Bag?.Reported != reports) {
                puck.Bag?.MarkRefused(tokens.Span(open, cursor.Offset));
            }
            return items;
        } catch (PuckParseException) {
            if (close >= cursor.Offset) { cursor.Advance(close + 1 - cursor.Offset); }
            throw;
        } finally {
            puck.LineSeparatedItems = previous;
        }
    }

    private static bool BreaksListItem(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var tokens = Tokens(context);
        return ((PuckParseContext)context).LineSeparatedItems &&
            cursor.Current is '-' or '(' or '[' &&
            tokens.HasLineBreak(tokens.TriviaStart(cursor.Offset), cursor.Offset);
    }

    private static Ast.ExpressionNode ReadNestedExpression(ParseContext context) {
        var puck = (PuckParseContext)context;
        var previous = puck.LineSeparatedItems;
        puck.LineSeparatedItems = false;
        try {
            return ParseExpression(context);
        } finally {
            puck.LineSeparatedItems = previous;
        }
    }

    private static string ReadBinder(ParseContext context, string owner, Dictionary<string, SourceSpan> binders) {
        SkipWhiteSpace(context);
        var start = context.Scanner.Cursor.Offset;
        if (!TryReadName(context, NameForms.Identifier, out var name, out _)) {
            throw CreateException(context, $"Expected a parameter name in {owner}");
        }
        var tokens = Tokens(context);
        var span = tokens.Span(start, context.Scanner.Cursor.Offset);
        if (!binders.TryAdd(name, span)) {
            var first = binders[name];
            ReportListError(context, tokens.Fault(start, $"'{name}' is declared twice in {owner}. The first declaration is at line {first.Line}, column {first.Column}.", PuckDiagnosticCodes.DuplicateBinder, span.Length));
        }
        return name;
    }

    private static List<string> ReadLambdaBinders(ParseContext context) {
        var binders = new Dictionary<string, SourceSpan>(StringComparer.Ordinal);
        return ReadList(context, '(', ')', "lambda parameters", ListSeparators.Comma, _ => ReadBinder(context, "lambda parameters", binders));
    }

    private static void ReportListError(ParseContext context, PuckParseException fault) {
        var bag = ((PuckParseContext)context).Bag;
        if (bag is null) { throw fault; }
        bag.ReportError(fault.Code, fault.Reason, new SourceSpan(fault.Offset, fault.Length, fault.Line, fault.Column));
    }
}
