using Parlot.Fluent;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Parsing;

public static partial class PuckParser {
    private static OperandExpressionNode CreateOperand(ParseContext context, string text, SourceSpan span, DocumentValueForm form = DocumentValueForm.Expression) =>
        ParseOperand(context, Tokens(context).SkipTrivia(span.Offset), text, form, span);

    /// <summary>Creates an operand from its text, with the interpolated strings the text holds parsed as its
    /// atoms.</summary>
    /// <param name="text">The operand text, trimmed.</param>
    /// <param name="form">Which grammar the vocabulary reads the text in.</param>
    /// <param name="offset">The character offset within the source text.</param>
    /// <param name="length">The character length of the node span.</param>
    /// <param name="line">The 1-based line number in source text.</param>
    /// <param name="column">The 1-based column number in source text.</param>
    /// <returns>The operand.</returns>
    /// <exception cref="PuckParseException">An interpolated string inside <paramref name="text"/> is
    /// malformed.</exception>
    public static OperandExpressionNode CreateOperand(string text, DocumentValueForm form, int offset = 0, int length = 0, int line = 1, int column = 1) {
        ArgumentNullException.ThrowIfNull(argument: text);
        return ParseOperand(CreateContext(text), 0, text, form, new SourceSpan(offset, length, line, column));
    }

    private static OperandExpressionNode ParseOperand(ParseContext context, int start, string text, DocumentValueForm form, SourceSpan span) {
        var tokens = Tokens(context);
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;
        var diagnostics = ((PuckParseContext)context).Bag;
        var reports = diagnostics?.Reported;
        var atoms = new List<OperandAtom>();
        char[]? withoutComments = null;
        try {
            for (var open = tokens.Find(start, start + text.Length, '('); open >= 0; open = tokens.Find(open + 1, start + text.Length, '(')) {
                var close = tokens.Close(open);
                if (close < 0 || close >= start + text.Length) { continue; }
                var after = tokens.SkipTrivia(close + 1);
                if (after >= start + text.Length || !tokens.Source.AsSpan(after).StartsWith("=>")) { continue; }
                cursor.ResetPosition(new Parlot.TextPosition(open, 0, 0));
                ReadLambdaBinders(context);
            }
            foreach (var token in tokens.QuotedAndComments(start, start + text.Length)) {
                var index = token.Start;
                if (token is { Kind: SourceLexemes.Kind.String, Interpolated: true }) {
                    cursor.ResetPosition(new Parlot.TextPosition(index, 0, 0));
                    TryReadName(context, NameForms.Interpolated, out _, out var name);
                    atoms.Add(new OperandAtom(Start: index - start, Length: token.End - index, Value: (InterpolatedStringNode)name.Expression!));
                } else if (token.IsComment) {
                    withoutComments ??= text.ToCharArray();
                    for (var character = index - start; character < token.End - start; character++) {
                        if (withoutComments[character] is not ('\r' or '\n')) { withoutComments[character] = ' '; }
                    }
                }
            }
        } finally {
            cursor.ResetPosition(saved);
        }

        Syntax.TryParseSyntax(
            text: withoutComments is null ? text : new string(withoutComments),
            atoms: [.. atoms.Select(selector: static atom => new Syntax.SourceAtomSpan(atom.Start, atom.Length))],
            syntax: out var syntax,
            error: out var error
        );

        return new OperandExpressionNode(
            Atoms: atoms,
            Column: span.Column,
            Form: form,
            Length: span.Length,
            Line: span.Line,
            Offset: span.Offset,
            Text: text
        ) { Syntax = syntax, SyntaxError = error, SyntaxErrorReported = reports != diagnostics?.Reported };
    }
    /// <summary>Returns operand text with every atom replaced by <paramref name="replace"/>'s result.</summary>
    /// <param name="operand">The operand.</param>
    /// <param name="replace">Returns the text that stands where an atom stood.</param>
    /// <returns>The text with no atom left in it.</returns>
    public static string ReplaceAtoms(OperandExpressionNode operand, Func<OperandAtom, string> replace) {
        ArgumentNullException.ThrowIfNull(argument: operand);
        ArgumentNullException.ThrowIfNull(argument: replace);

        if (operand.Atoms.Count == 0) {
            return operand.Text;
        }

        var into = new System.Text.StringBuilder(capacity: operand.Text.Length);
        var from = 0;

        foreach (var atom in operand.Atoms) {
            into.Append(value: operand.Text, startIndex: from, count: (atom.Start - from));
            into.Append(value: replace(arg: atom));
            from = (atom.Start + atom.Length);
        }

        return into.Append(value: operand.Text, startIndex: from, count: (operand.Text.Length - from)).ToString();
    }

    private static (int Start, int Length)[] ScanAtomSpans(string text) =>
        [.. new SourceLexemes.Index(text).QuotedAndComments(0, text.Length)
            .Where(static token => token is { Kind: SourceLexemes.Kind.String, Interpolated: true })
            .Select(static token => (token.Start, token.End - token.Start))];

    // Where the string literal that opens at the offset closes, or -1 when none opens there or it never closes.
    private static int StringLiteralEnd(string buffer, int offset) {
        var quote = (((buffer[offset] == '$') && ((offset + 1) < buffer.Length)) ? (offset + 1) : offset);

        if (buffer[quote] != '"') {
            return -1;
        }
        return SourceLexemes.End(buffer, offset);
    }
}
