using Parlot.Fluent;
using Puck.State;
using Puck.Transpiler.Ast;

namespace Puck.Transpiler.Parsing;

// The string forms, following C#'s: `"…"` is the plain literal, `"""…"""` is raw (no escapes, optionally
// multi-line with the closing fence setting the indent to strip), and a `$` prefix turns either into an
// interpolation whose `{…}` holes are ordinary expressions. A plain `"…"` never interpolates, so every string
// written before this reads exactly as it did.
public static partial class PuckParser {
    /// <summary>The spellings a name read admits. A read takes the first form the text actually starts with, and
    /// fails without consuming anything when that form is not among the admitted ones.</summary>
    [Flags]
    private enum NameForms {
        /// <summary>A bare name, by <see cref="IdentifierSpelling.ScanName"/>.</summary>
        Identifier = 1,
        /// <summary>A quoted string, plain or raw.</summary>
        String = 2,
        /// <summary>A <c>$"…"</c> string, whose holes read as expressions.</summary>
        Interpolated = 4,
        /// <summary>A reserved-channel name, on <c>ExpressionSpelling</c>'s own terms.</summary>
        Extended = 8,
    }
    /// <summary>How a name was written, for a printer that must write it back the same way.</summary>
    /// <param name="Quoted">Whether the name arrived as a quoted string rather than as a bare word.</param>
    /// <param name="Expression">The node a quoted or interpolated read also yields, or <see langword="null"/>.</param>
    /// <param name="Written">The quoted or interpolated name exactly as written, or <see langword="null"/> for a bare
    /// name.</param>
    private readonly record struct NameSpelling(bool Quoted, ExpressionNode? Expression, string? Written = null) {
        /// <summary>Returns what a diagnostic calls the name: an interpolated name as written, since its value is known
        /// only at lowering, and any other name by its decoded text.</summary>
        /// <param name="text">The decoded name the read returned.</param>
        /// <returns>The name to show.</returns>
        public string Shown(string text) => (((Expression is InterpolatedStringNode) && (Written is { } written)) ? written : text);
    }

    /// <summary>Reads a name in whichever of its spellings <paramref name="admitted"/> allows: a bare identifier, a
    /// reserved-channel name, a quoted string (plain or raw), or a <c>$"…"</c> interpolation.</summary>
    /// <param name="context">The parse context.</param>
    /// <param name="admitted">The spellings this position accepts.</param>
    /// <param name="text">The decoded name. An interpolated name is carried by <paramref name="spelling"/>.</param>
    /// <param name="spelling">How the name was written.</param>
    /// <returns><see langword="true"/> when a name was read.</returns>
    private static bool TryReadName(ParseContext context, NameForms admitted, out string text, out NameSpelling spelling) {
        SkipWhiteSpace(context: context);

        var cursor = context.Scanner.Cursor;
        var buffer = context.Scanner.Buffer;

        text = string.Empty;
        spelling = default;

        if (cursor.Eof) {
            return false;
        }

        var startOffset = cursor.Offset;
        var tokens = Tokens(context);
        if (tokens.At(startOffset) is { Kind: SourceLexemes.Kind.String } token) {
            if ((admitted & (token.Interpolated ? NameForms.Interpolated : NameForms.String)) == 0) {
                return false;
            }
            if (!token.Closed) {
                cursor.Advance(token.End - token.Start);
                throw tokens.Fault(token.Start, token.Interpolated
                    ? "An interpolated string or its expression is missing a closing delimiter."
                    : "A string literal is missing its closing quote.");
            }

            var span = tokens.Span(token.Start, token.End);
            var raw = token.Fence == 3;
            var content = token.Start + token.Fence + (token.Interpolated ? 1 : 0);
            var end = token.End - token.Fence;
            var layout = raw ? RawStringLayout.For(buffer, content, end) : default;
            if (token.Segments is { } segments) {
                var parts = new List<InterpolationSegment>(segments.Length);
                foreach (var segment in segments) {
                    cursor.Advance(segment.Start - cursor.Offset);
                    if (segment.Hole) {
                        cursor.Advance();
                        try {
                            var expression = ReadNestedExpression(context);
                            SkipWhiteSpace(context);
                            if (cursor.Offset != segment.End - 1) {
                                throw CreateException(context, "Expected '}' after the interpolated expression");
                            }
                            parts.Add(new InterpolationSegment.Hole(expression));
                        } catch (PuckParseException) {
                            if (cursor.Offset < token.End) { cursor.Advance(token.End - cursor.Offset); }
                            throw;
                        }
                    } else {
                        parts.Add(new InterpolationSegment.Literal(LiteralText(segment.Start, segment.End)));
                    }
                }
                spelling = new NameSpelling(true, new InterpolatedStringNode(parts, span.Offset, span.Length, span.Line, span.Column) { RawFenced = raw }, buffer[token.Start..token.End]);
            } else {
                text = LiteralText(content, end);
                spelling = new NameSpelling(true, new LiteralExpressionNode(text, null, span.Offset, span.Length, span.Line, span.Column) { RawFenced = raw });
            }
            cursor.Advance(token.End - cursor.Offset);
            return true;

            string LiteralText(int from, int to) => layout.Indent is null
                ? PuckStrings.Decode(tokens, from, to, token.Interpolated, raw)
                : layout.Decode(tokens, from, to, token.Interpolated);
        }

        // The reserved-channel walk is ExpressionSpelling's own — `:name` continuations, signed `:-N` segments, and
        // a folded `$zones[...]` group — never a copy of it, and it subsumes the plain identifier it starts from.
        if ((admitted & NameForms.Extended) != 0) {
            var length = ExpressionSpelling.ScanBareName(
                start: startOffset,
                text: buffer
            );

            if (length == 0) {
                return false;
            }

            text = buffer[startOffset..(startOffset + length)];
            cursor.Advance(count: length);

            return true;
        }

        if ((admitted & NameForms.Identifier) == 0) {
            return false;
        }

        var nameLength = IdentifierSpelling.ScanName(
            start: startOffset,
            text: buffer
        );

        if (nameLength == 0) {
            return false;
        }

        cursor.Advance(count: nameLength);
        text = buffer.Substring(
            length: nameLength,
            startIndex: startOffset
        );

        return true;
    }
    // Raw indentation is removed only from literal ranges. Expressions keep the original source and offsets.
    private readonly record struct RawStringLayout(int Start, int End, string? Indent) {
        public static RawStringLayout For(string source, int from, int to) {
            var first = source.IndexOf('\n', from, to - from);
            if (first < 0 || !source.AsSpan(from, first - from).IsWhiteSpace()) { return default; }
            var last = source.LastIndexOf('\n', to - 1, to - from);
            var indent = source[(last + 1)..to];
            if (!indent.AsSpan().IsWhiteSpace()) { return default; }
            var end = last > first && source[last - 1] == '\r' ? last - 1 : last;
            return new RawStringLayout(first + 1, Math.Max(first + 1, end), indent);
        }

        public string Decode(SourceLexemes.Index tokens, int from, int to, bool interpolated) {
            var source = tokens.Source;
            var builder = new System.Text.StringBuilder();
            for (var index = Math.Max(from, Start); index < Math.Min(to, End);) {
                var lineEnd = source.IndexOf('\n', index, to - index);
                if (lineEnd < 0) { lineEnd = to; }
                var contentEnd = lineEnd > index && source[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
                var line = source.AsSpan(index, contentEnd - index);
                if (source[index - 1] == '\n') {
                    var trimmed = line.StartsWith(Indent, StringComparison.Ordinal) ? line[Indent!.Length..] : line.TrimStart();
                    index += line.Length - trimmed.Length;
                }
                builder.Append(PuckStrings.Decode(tokens, index, Math.Min(contentEnd, End), interpolated, raw: true));
                if (lineEnd < to && lineEnd < End) { builder.Append('\n'); }
                index = lineEnd + 1;
            }
            return builder.ToString();
        }
    }
}
