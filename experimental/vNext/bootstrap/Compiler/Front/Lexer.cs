namespace Puck.Compiler;

public enum TokenKind : byte {
    End, Name, Number, String, Unknown,
    OpenParen, CloseParen, OpenBrace, CloseBrace, OpenBracket, CloseBracket,
    Comma, Colon, Semicolon, Dot, Range, Ellipsis, Arrow, At, Question,
    Assign, Equal, NotEqual, Less, LessEqual, Greater, GreaterEqual, ShiftLeft, ShiftRight,
    Plus, Minus, Star, Slash, Percent, Ampersand, Pipe, Caret, Tilde,
}

/// <summary>A token with the trivia (spaces, line ends, comments) before it, so the tokens' texts are the whole file.</summary>
public readonly record struct Token(TokenKind Kind, int Start, int Length, int Trivia) {
    public int End => Start + Length;
    public Span Span => new(Start, End);
}

/// <summary>
/// The lexer: one pass, no tables, every character in exactly one token or its trivia. <c>//</c> starts a comment that
/// runs to the end of the line.
/// </summary>
public static class Lexer {
    public static Token[] Scan(Source source, Diagnostics diagnostics) {
        var s = source.Text;
        var tokens = new List<Token>(s.Length / 4 + 1);
        var i = 0;
        while (true) {
            var trivia = i;
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '\uFEFF' || (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/'))) {
                if (s[i] == '/') {
                    while (i < s.Length && s[i] != '\n') { i++; }
                } else {
                    i++;
                }
            }
            var start = i;
            if (i == s.Length) {
                tokens.Add(new Token(TokenKind.End, i, 0, i - trivia));
                return [.. tokens];
            }
            var kind = One(source, s, ref i, diagnostics);
            tokens.Add(new Token(kind, start, i - start, start - trivia));
        }
    }

    static TokenKind One(Source source, string s, ref int i, Diagnostics diagnostics) {
        var start = i;
        var c = s[i++];
        char Next(int ahead, int at) => at + ahead < s.Length ? s[at + ahead] : '\0';
        if (char.IsAsciiLetter(c) || c == '_') {
            while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) { i++; }
            return TokenKind.Name;
        }
        if (char.IsAsciiDigit(c)) {
            Number(source, s, ref i, start, diagnostics);
            return TokenKind.Number;
        }
        if (c == '"') {
            while (i < s.Length && s[i] is not ('"' or '\n' or '\r')) {
                if (s[i] == '\\' && Next(1, i) is var next and not ('\0' or '\n' or '\r')) {
                    if (next is not ('n' or 'r' or 't' or '0' or '"' or '\\') && !(next == 'x' && Next(2, i) is >= '0' and <= '7' && char.IsAsciiHexDigit(Next(3, i)))) {
                        diagnostics.Add("L004", source, new Span(i, i + 2), next == 'x' ? "\\x takes two digits, from \\x00 to \\x7f, for a text is UTF-8" : $"'\\{next}' stands for nothing; a backslash itself is '\\\\'", new Edit(Span.At(i), "\\"));
                    }
                    i++;
                }
                i++;
            }
            if (i < s.Length && s[i] == '"') {
                i++;
            } else {
                diagnostics.Add("L003", source, new Span(start, i), "the string has no closing quote on its line", new Edit(Span.At(i), "\""));
            }
            return TokenKind.String;
        }
        TokenKind Two(char second, TokenKind both, TokenKind one, ref int at) {
            if (Next(0, at) != second) {
                return one;
            }
            at++;
            return both;
        }
        switch (c) {
            case '(': return TokenKind.OpenParen;
            case ')': return TokenKind.CloseParen;
            case '{': return TokenKind.OpenBrace;
            case '}': return TokenKind.CloseBrace;
            case '[': return TokenKind.OpenBracket;
            case ']': return TokenKind.CloseBracket;
            case ',': return TokenKind.Comma;
            case ':': return TokenKind.Colon;
            case ';': return TokenKind.Semicolon;
            case '@': return TokenKind.At;
            case '?': return TokenKind.Question;
            case '+': return TokenKind.Plus;
            case '*': return TokenKind.Star;
            case '/': return TokenKind.Slash;
            case '%': return TokenKind.Percent;
            case '&': return TokenKind.Ampersand;
            case '|': return TokenKind.Pipe;
            case '^': return TokenKind.Caret;
            case '~': return TokenKind.Tilde;
            case '-': return Two('>', TokenKind.Arrow, TokenKind.Minus, ref i);
            case '=': return Two('=', TokenKind.Equal, TokenKind.Assign, ref i);
            case '.':
                if (Next(0, i) != '.') {
                    return TokenKind.Dot;
                }
                i++;
                return Two('.', TokenKind.Ellipsis, TokenKind.Range, ref i);
            case '<':
                return Next(0, i) == '<' ? Two('<', TokenKind.ShiftLeft, TokenKind.Less, ref i) : Two('=', TokenKind.LessEqual, TokenKind.Less, ref i);
            case '>':
                return Next(0, i) == '>' ? Two('>', TokenKind.ShiftRight, TokenKind.Greater, ref i) : Two('=', TokenKind.GreaterEqual, TokenKind.Greater, ref i);
            case '!' when Next(0, i) == '=':
                i++;
                return TokenKind.NotEqual;
        }
        if (char.IsHighSurrogate(c) && i < s.Length && char.IsLowSurrogate(s[i])) {
            i++;
        }
        var meant = c switch { '!' => "not ", '\u2212' or '\u2013' => "-", '\u00D7' => "*", '\u201C' or '\u201D' => "\"", _ => "" };
        diagnostics.Add("L001", source, new Span(start, i), $"'{s[start..i]}' is not part of the language", new Edit(new Span(start, i), meant));
        return TokenKind.Unknown;
    }

    /// <summary>Digits, or digits '.' digits; hexadecimal after 0x. A suffix is refused: context gives the type.</summary>
    static void Number(Source source, string s, ref int i, int start, Diagnostics diagnostics) {
        if (s[start] == '0' && i < s.Length && s[i] is 'x' or 'X' && i + 1 < s.Length && char.IsAsciiHexDigit(s[i + 1])) {
            i++;
            while (i < s.Length && char.IsAsciiHexDigit(s[i])) { i++; }
        } else {
            while (i < s.Length && char.IsAsciiDigit(s[i])) { i++; }
            if (i + 1 < s.Length && s[i] == '.' && char.IsAsciiDigit(s[i + 1])) {
                i++;
                while (i < s.Length && char.IsAsciiDigit(s[i])) { i++; }
            }
        }
        var body = i;
        while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) { i++; }
        if (i > body) {
            diagnostics.Add("L002", source, new Span(start, i), $"'{s[start..i]}' has a suffix; numbers have none, and context gives the type", new Edit(new Span(body, i), ""));
        }
    }
}
