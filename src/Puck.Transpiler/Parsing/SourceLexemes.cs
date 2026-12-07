using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;

namespace Puck.Transpiler.Parsing;

/// <summary>Lexical ranges shared by the parser, formatter and editor.</summary>
public static class SourceLexemes {
    private const int SourceLimit = 64_000_000;
    internal enum Kind { None, LineComment, BlockComment, Backquoted, String }
    internal readonly record struct Segment(int Start, int End, bool Hole);
    internal readonly record struct ListItem(int Start, int End, int SeparatorStart, int SeparatorEnd) {
        public bool HasSeparator => SeparatorEnd > SeparatorStart;
    }
    internal sealed record DelimitedList(int Open, IReadOnlyList<ListItem> Items, int Close);
    internal readonly record struct Token(Kind Kind, int Start, int End, bool Closed, int Fence = 0, Segment[]? Segments = null) {
        public bool IsComment => Kind is Kind.LineComment or Kind.BlockComment;
        public bool Interpolated => Segments is not null;
    }

    internal sealed class Index {
        private readonly Dictionary<int, Token> m_tokens = [];
        private readonly List<Token> m_comments = [];
        private readonly Dictionary<int, int> m_closes = [];
        private readonly Dictionary<int, int> m_triviaStarts = [];

        public Index(string source) {
            Source = source;
            if (source.Length > SourceLimit) {
                throw Fault(0, "The source exceeds 64 million characters. Split it into imported files.", PuckDiagnosticCodes.EvaluationLimit);
            }
            ScanRegion(source, 0, this, depth: 0, hole: false, singleLine: false);
        }

        public string Source { get; }
        public Dictionary<int, DelimitedList> Lists { get; } = [];
        public IReadOnlyList<Token> Comments => m_comments;
        public bool HasComment(int start, int end) => m_comments.Exists(token => token.Start >= start && token.End <= end);
        public Token At(int offset) => m_tokens.TryGetValue(offset, out var token) ? token : default;
        public int Close(int open) => m_closes.TryGetValue(open, out var close) ? close : -1;
        public int TriviaStart(int end) => m_triviaStarts.TryGetValue(end, out var start) ? start : end;
        public void Trivia(int start, int end) => m_triviaStarts[end] = start;

        public IEnumerable<Token> QuotedAndComments(int from, int to) {
            for (var index = from; index < to;) {
                var token = At(index);
                if (token.Kind == Kind.None) {
                    index++;
                } else {
                    yield return token;
                    index = token.End;
                }
            }
        }

        public int SkipTrivia(int offset, bool sameLine = false) => SourceLexemes.SkipTrivia(Source, offset, sameLine, this);

        public bool HasLineBreak(int start, int end) => Source.AsSpan(start, end - start).IndexOfAny('\r', '\n') >= 0;

        public int Find(int from, int to, char target, bool skipGroups = false) {
            for (var index = Math.Max(0, from); index < Math.Min(to, Source.Length);) {
                var token = At(index);
                if (token.Kind != Kind.None) {
                    index = token.End;
                } else if (Source[index] == target) {
                    return index;
                } else if (skipGroups && Close(index) is var close && close >= 0) {
                    index = close + 1;
                } else {
                    index++;
                }
            }
            return -1;
        }

        public SourceSpan Span(int start, int end) => SourceLexemes.Span(Source, start, end);

        public PuckParseException Fault(int start, string message, string code = PuckDiagnosticCodes.Syntax, int length = 1) {
            var span = Span(start, start + length);
            return new PuckParseException(message, start, span.Line, span.Column) { Code = code, Length = length };
        }

        public void Record(Token token) {
            if (token.IsComment && !m_tokens.ContainsKey(token.Start)) { m_comments.Add(token); }
            m_tokens[token.Start] = token;
            if (token is { Kind: Kind.BlockComment, Closed: false }) {
                throw Fault(token.Start, "A block comment opened with '/*' needs a closing '*/'.", PuckDiagnosticCodes.UnclosedComment, 2);
            }
        }

        public void Pair(int open, int close) => m_closes[open] = close;
    }

    /// <summary>Returns the source span between two offsets.</summary>
    /// <param name="source">The source text.</param>
    /// <param name="start">The inclusive start offset.</param>
    /// <param name="end">The exclusive end offset.</param>
    /// <returns>The span with the parser's line and column coordinates.</returns>
    public static SourceSpan Span(string source, int start, int end) {
        var (line, column) = PuckParser.GetLineAndColumn(source, start);
        return new SourceSpan(start, end - start, line, column);
    }

    /// <summary>Returns the offset after the whitespace and comments at an offset.</summary>
    /// <param name="source">The source text.</param>
    /// <param name="offset">The start offset.</param>
    /// <returns>The next non-trivia offset, or the end of the source.</returns>
    public static int SkipTrivia(string source, int offset) => SkipTrivia(source, offset, false, null);

    private static int SkipTrivia(string source, int offset, bool sameLine, Index? tokens) {
        while (offset < source.Length) {
            if (char.IsWhiteSpace(source[offset])) {
                if (sameLine && source[offset] is '\r' or '\n') { break; }
                offset++;
            } else if ((tokens?.At(offset) ?? ReadComment(source, offset)) is { IsComment: true } comment) {
                if (sameLine && (comment.Kind == Kind.LineComment || source.AsSpan(offset, comment.End - offset).IndexOfAny('\r', '\n') >= 0)) { break; }
                offset = comment.End;
            } else {
                break;
            }
        }
        return offset;
    }

    /// <summary>Trims trailing whitespace and comments from a syntax span.</summary>
    public static SourceSpan ContentSpan(string source, SourceSpan span) => ContentSpan(source, span, null);

    internal static SourceSpan ContentSpan(string source, SourceSpan span, Index? tokens) {
        var start = Math.Clamp(span.Offset, 0, source.Length);
        var end = Math.Clamp(span.Offset + span.Length, start, source.Length);
        var last = start;
        for (var index = start; index < end;) {
            var token = tokens is null ? Read(source, index, null, 0) : tokens.At(index);
            if (token.Kind != Kind.None) {
                if (!token.IsComment) { last = Math.Min(token.End, end); }
                index = token.End;
            } else {
                if (!char.IsWhiteSpace(source[index])) { last = index + 1; }
                index++;
            }
        }
        return span with { Offset = start, Length = last - start };
    }

    /// <summary>Finds the exclusive end of a string, backquoted name or comment at an offset.</summary>
    public static int End(string source, int offset) {
        var token = Read(source, offset, null, 0);
        return token.Kind == Kind.None ? offset : token.End;
    }

    internal static Token ReadComment(string source, int offset) {
        if (offset + 1 >= source.Length || source[offset] != '/') { return default; }
        if (source[offset + 1] == '/') {
            var end = offset + 2;
            while (end < source.Length && source[end] is not ('\r' or '\n')) { end++; }
            return new Token(Kind.LineComment, offset, end, true);
        }
        if (source[offset + 1] != '*') { return default; }
        var close = source.IndexOf("*/", offset + 2, StringComparison.Ordinal);
        return new Token(Kind.BlockComment, offset, close < 0 ? source.Length : close + 2, close >= 0);
    }

    private static Token Read(string source, int offset, Index? tokens, int depth) {
        if (offset >= source.Length) { return default; }
        if (source[offset] == '/') { return ReadComment(source, offset); }
        if (source[offset] == '\u0060') {
            var close = source.IndexOf('\u0060', offset + 1);
            return new Token(Kind.Backquoted, offset, close < 0 ? source.Length : close + 1, close >= 0);
        }
        var interpolated = source[offset] == '$' && offset + 1 < source.Length && source[offset + 1] == '"';
        var quote = interpolated ? offset + 1 : offset;
        if (source[quote] != '"') { return default; }
        var fence = source.AsSpan(quote).StartsWith("\"\"\"") ? 3 : 1;
        List<Segment>? segments = interpolated && tokens is not null ? [] : null;
        var start = quote + fence;
        var literal = start;
        var index = start;
        while (index < source.Length) {
            var character = source[index];
            if (character == '"' && (fence == 1 || source.AsSpan(index).StartsWith("\"\"\""))) {
                AddLiteral(index);
                return new Token(Kind.String, offset, index + fence, true, fence, interpolated ? segments?.ToArray() ?? [] : null);
            }
            if (fence == 1 && character is '\r' or '\n') { break; }
            if (fence == 1 && character == '\\') {
                if (index + 1 < source.Length && source[index + 1] is not ('\n' or '\r')) { index++; }
            } else if (interpolated && character == '{') {
                if (index + 1 < source.Length && source[index + 1] == '{') {
                    index++;
                } else {
                    AddLiteral(index);
                    var close = depth >= DocumentEvaluationBudget.DepthLimit
                        ? -1
                        : ScanRegion(source, index + 1, tokens, depth + 1, hole: true, singleLine: fence == 1);
                    if (close < 0) {
                        if (fence != 1) { index = source.Length; }
                        else {
                            while (index < source.Length && source[index] is not ('\n' or '\r')) { index++; }
                        }
                        break;
                    }
                    tokens?.Pair(index, close);
                    segments?.Add(new Segment(index, close + 1, true));
                    index = close;
                    literal = close + 1;
                }
            }
            index++;
        }
        return new Token(Kind.String, offset, index, false, fence, interpolated ? segments?.ToArray() ?? [] : null);

        void AddLiteral(int end) {
            if (literal < end) { segments?.Add(new Segment(literal, end, false)); }
        }
    }

    private static int ScanRegion(string source, int start, Index? tokens, int depth, bool hole, bool singleLine) {
        Span<int> open = stackalloc int[DocumentEvaluationBudget.DepthLimit];
        var count = 0;
        for (var index = start; index < source.Length;) {
            var character = source[index];
            if (singleLine && character is '\r' or '\n') { break; }
            if (char.IsWhiteSpace(character) || ReadComment(source, index) is { IsComment: true }) {
                var beginning = index;
                while (index < source.Length) {
                    if (char.IsWhiteSpace(source[index])) {
                        if (singleLine && source[index] is '\r' or '\n') { break; }
                        index++;
                    } else if (ReadComment(source, index) is { IsComment: true } comment) {
                        tokens?.Record(comment);
                        index = comment.End;
                    } else {
                        break;
                    }
                }
                tokens?.Trivia(beginning, index);
                if (singleLine && source.AsSpan(beginning, index - beginning).IndexOfAny('\r', '\n') >= 0) { break; }
                continue;
            }
            var token = Read(source, index, tokens, depth + count);
            if (token.Kind != Kind.None) {
                tokens?.Record(token);
                if (singleLine && source.AsSpan(index, token.End - index).IndexOfAny('\r', '\n') >= 0) { break; }
                index = token.End;
                continue;
            }
            if (Closer(character) != '\0') {
                if (depth + count >= DocumentEvaluationBudget.DepthLimit) {
                    if (tokens is not null) {
                        var limit = DocumentEvaluationBudget.DepthLimit;
                        var message = character == '('
                            ? $"Expressions nest too deeply in parentheses. Use at most {limit} nested delimiters."
                            : $"Blocks, lists and objects nest at most {limit} levels. Move inner blocks into templates or separate rows.";
                        throw tokens.Fault(index, message, PuckDiagnosticCodes.EvaluationLimit);
                    }
                    return -1;
                }
                open[count++] = index;
            } else if (character is ')' or ']' or '}') {
                var matched = count - 1;
                while (matched >= 0 && character != Closer(source[open[matched]])) { matched--; }
                if (matched >= 0) {
                    tokens?.Pair(open[matched], index);
                    count = matched;
                } else if (character == '}' && hole) {
                    return index;
                }
            }
            index++;
        }
        return -1;
    }

    private static char Closer(char opener) => opener switch { '(' => ')', '[' => ']', '{' => '}', _ => '\0' };
}
