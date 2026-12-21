using System.Globalization;
using System.Text;

namespace Puck.Compiler;

public enum TokenKind : byte {
    End, Name, Number, String, Unknown,
    OpenParen, CloseParen, OpenBrace, CloseBrace, OpenBracket, CloseBracket,
    Comma, Colon, Semicolon, Dot, Range, Inclusive, Ellipsis, Arrow, At, Question,
    Assign, Equal, NotEqual, Less, LessEqual, Greater, GreaterEqual, ShiftLeft, ShiftRight,
    Plus, Minus, Star, Slash, Percent, Ampersand, Pipe, Caret, Tilde,
}

/// <summary>A token together with the length of its leading trivia (whitespace, line endings, and comments).</summary>
public readonly record struct Token(TokenKind Kind, int Start, int Length, int Trivia, string? Value = null) {
    public int End => Start + Length;
    public Span Span => new(Start, End);
}

/// <summary>Scans a source file into tokens so every character belongs to one token or its leading trivia. Comments start with <c>//</c> and run to end of line.</summary>
public static class Lexer {
    public static Token[] Scan(Source source, Diagnostics diagnostics) {
        var s = source.Text;
        for (var at = 0; at < s.Length && !diagnostics.Full; at++) {
            if (char.IsSurrogatePair(s, at)) {
                at++;
            } else if (char.IsSurrogate(s[at])) {
                diagnostics.Add("L007", source, new Span(at, at + 1), new("Lone UTF-16 surrogate cannot be encoded in UTF-8") { Help = "Remove the invalid surrogate or replace it with a valid UTF-8 character." });
            } else if (s[at] is '\u061C' or '\u200E' or '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') {
                diagnostics.Add("L005", source, new Span(at, at + 1), new($"Unescaped bidirectional control character `U+{(int)s[at]:X4}`") { Help = $"Write `\\u{{{(int)s[at]:X}}}` inside a string literal instead." });
            }
        }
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
            var value = s[i] is '"' or '\'' ? Quoted(source, ref i, diagnostics) : null;
            var kind = value is null ? One(source, s, ref i, diagnostics) : s[start] == '"' ? TokenKind.String : TokenKind.Number;
            tokens.Add(new Token(kind, start, i - start, start - trivia, value));
        }
    }

    internal const string Quotes = "\"\"\"";

    static string Quoted(Source source, ref int i, Diagnostics diagnostics) {
        var s = source.Text;
        var start = i;
        if (s.AsSpan(i).StartsWith(Quotes, StringComparison.Ordinal)) {
            i += 3;
            return Lines(source, ref i, diagnostics);
        }
        var quote = s[i++];
        var letter = quote == '\'';
        var before = diagnostics.All.Count;
        var close = -1;
        var text = new StringBuilder();
        while (i < s.Length && s[i] != quote && s[i] is not ('\n' or '\r')) {
            // Remember the end of the first character or escape in case its closing quote is missing.
            if (letter && close < 0 && text.Length > 0 && !char.IsLowSurrogate(s[i])) close = i;
            var c = s[i++];
            if (c != '\\' || i == s.Length || s[i] is '\n' or '\r') {
                if (letter && (c < ' ' || c == 127)) {
                    var escape = $"\\u{{{(int)c:X}}}";
                    diagnostics.Add("L011", source, new Span(i - 1, i), new("Control character in character literal must be escaped") {
                        Help = $"Write `{escape}` instead.",
                    }, new Edit(new Span(i - 1, i), escape, Trust.Fix));
                }
                text.Append(c);
                continue;
            }
            var slash = i - 1;
            c = s[i++];
            if (c == 'u' && i < s.Length && s[i] == '{') {
                var digits = ++i;
                while (i < s.Length && char.IsAsciiHexDigit(s[i])) { i++; }
                if (i < s.Length && s[i] == '}' && int.TryParse(s.AsSpan(digits, i - digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) && Rune.IsValid(n)) {
                    text.Append(new Rune(n).ToString());
                    i++;
                    continue;
                }
            }
            if (c != quote && c is '"' or '\'') {
                diagnostics.Add("L008", source, new Span(slash, i), new($"`{c}` needs no escape inside `{quote}` delimiters") {
                    Help = "Remove the backslash.",
                }, new Edit(new Span(slash, slash + 1), "", Trust.Fix));
            } else if (c != quote && c is not ('n' or 'r' or 't' or '0' or '\\')) {
                diagnostics.Add("L004", source, new Span(slash, i), c == 'u' ? new("Invalid Unicode escape sequence") { Help = "Write a hexadecimal Unicode scalar value, such as `\\u{1B}`." }
                    : new($"Unknown escape sequence `\\{c}`") { Note = $"Valid escapes are `\\n`, `\\r`, `\\t`, `\\0`, `\\{quote}`, `\\\\`, and `\\u{{...}}`.", Help = "Use a valid escape sequence or double the backslash (`\\\\`) for a literal backslash." }, new Edit(Span.At(slash), "\\", Trust.Placeholder));
            }
            text.Append(c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', _ => c });
        }
        if (i < s.Length && s[i] == quote) {
            i++;
            if (letter) return Letter(source, start, ref i, text.ToString(), diagnostics, before);
        } else if (letter) {
            foreach (var d in diagnostics.All.Skip(before).ToArray()) diagnostics.Retract(d.Code, source, d.Span);
            if (close < 0) close = i;
            diagnostics.Add("L003", source, new Span(start, i), new("Unterminated character literal") {
                Help = "Close the character literal with `'` on the same line.",
            }, new Edit(Span.At(close), close == start + 2 && s[start + 1] == '\\' ? "\\'" : "'"));
            return "";
        } else {
            // A missing opening quote could make earlier L001 or L002 errors on this line spurious.
            var line = s.LastIndexOf('\n', start) + 1;
            foreach (var d in diagnostics.All.Where(d => d.Source == source && d.Span.Start >= line && d.Code is "L001" or "L002").ToList()) {
                diagnostics.Retract(d.Code, source, d.Span);
            }
            diagnostics.Add("L003", source, new Span(start, i), new("Unterminated string literal") { Help = "Check both `\"` delimiters on this line." }, new Edit(Span.At(i), "\"", Trust.Suggestion));
        }
        return text.ToString();
    }

    // Number tokens keep their source spelling and carry a character literal's decimal code point separately.
    static string Letter(Source source, int start, ref int i, string text, Diagnostics diagnostics, int before) {
        var span = new Span(start, i);
        var s = source.Text;
        if (before == diagnostics.All.Count && (text.Length != 1 || text[0] > 127)) {
            var asText = "\"" + s[(start + 1)..(i - 1)].Replace("\\'", "'").Replace("\"", "\\\"") + "\"";
            if (text.Length != 1 && !(text.Length == 2 && char.IsSurrogatePair(text, 0))) {
                diagnostics.Add("L010", source, span, new(text.Length == 0 ? "Empty character literal" : "Character literal contains more than one character") {
                    Help = "Write a single ASCII character, or use double quotes for a string.",
                }, new Edit(span, asText));
            } else {
                diagnostics.Add("L009", source, span, new("Character literal is outside ASCII") {
                    Note = "Non-ASCII characters take multiple UTF-8 bytes and cannot fit in a character literal.",
                    Help = $"Use a string literal and compare bytes, such as `Views.equal(a = bytes, b = {asText})`.",
                }, new Edit(span, asText, Trust.Placeholder));
            }
        }
        var end = i;
        while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) i++;
        if (i > end && before == diagnostics.All.Count) {
            var type = Suffixes.Contains(s[end..i]) ? s[end..i] : "u8";
            var typed = $"{type}({source.Slice(span)})";
            diagnostics.Add("L002", source, new Span(start, i), new("Character literal cannot have a type suffix") {
                Help = $"Convert it explicitly, such as `{typed}`.",
            }, new Edit(new Span(start, i), typed));
        }
        return before == diagnostics.All.Count && text.Length == 1 ? ((int)text[0]).ToString(CultureInfo.InvariantCulture) : "";
    }

    // Scan ahead to determine the closing delimiter's indentation before decoding body lines.
    static string Lines(Source source, ref int i, Diagnostics diagnostics) {
        var s = source.Text;
        var first = i;
        while (first < s.Length && s[first] == ' ') { first++; }
        if (first < s.Length && s[first] == '\r') { first++; }
        if (first < s.Length && s[first++] == '\n') {
            for (var line = first; line > 0; line = s.IndexOf('\n', line) + 1) {
                var at = line;
                while (at < s.Length && s[at] is ' ' or '\t') { at++; }
                if (!s.AsSpan(at).StartsWith(Quotes, StringComparison.Ordinal)) { continue; }
                var margin = at - line;
                var text = new StringBuilder();
                for (var from = first; from <= line;) {
                    var end = from == line ? at : s.IndexOf('\n', from);
                    var part = s.AsSpan(from, end - from);
                    if (part.EndsWith('\r')) { part = part[..^1]; }
                    var left = part[..Math.Min(margin, part.Length)];
                    if (left.IndexOfAnyExcept(' ') is >= 0 and var bad) {
                        diagnostics.Add("L006", source, new Span(from + bad, from + bad + 1), new($"Expected a space in the indentation of this multiline string") { Help = $"Use {margin} leading {(margin == 1 ? "space" : "spaces")} to match the closing `{Quotes}`, or leave body lines empty." });
                    }
                    if (from == line) { break; }
                    if (from != first) { text.Append('\n'); }
                    text.Append(part[left.Length..]);
                    from = end + 1;
                }
                i = at + 3;
                return text.ToString();
            }
        }
        diagnostics.Add("L003", source, new Span(i - 3, i), new("Invalid multiline string delimiters") { Help = $"End the opening line with `{Quotes}` and place `{Quotes}` on a closing line." });
        return "";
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
                if (Next(0, i) == '=') { i++; return TokenKind.Inclusive; }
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
        var meant = c switch { '!' => Between(s, start) ? "!=" : "not ", '\u2212' or '\u2013' => "-", '\u00D7' => "*", '\u201C' or '\u201D' => "\"", _ => "" };
        diagnostics.Add("L001", source, new Span(start, i), new($"Unexpected character `{s[start..i]}`") { Help = meant is "" ? "Remove this character." : $"Use `{meant.Trim()}` instead." }, new Edit(new Span(start, i), meant, Trust: meant is "" ? Trust.Placeholder : meant is "!=" or "not " ? Trust.Suggestion : Trust.Fix));
        return TokenKind.Unknown;
    }

    /// <summary>Estimates whether <c>!</c> at <paramref name="at"/> follows a value and might mean <c>!=</c>.</summary>
    static bool Between(string s, int at) {
        while (at > 0 && s[at - 1] is ' ') { at--; }
        var from = at;
        while (from > 0 && (char.IsAsciiLetterOrDigit(s[from - 1]) || s[from - 1] == '_')) { from--; }
        return at > 0 && (from == at ? s[at - 1] is ')' or ']' or '"' or '\'' : s[from..at] is not ("and" or "or" or "not" or "if" or "then" or "else" or "while" or "return" or "in" or "bound" or "match"));
    }

    /// <summary>Full numeric type suffixes accepted on literals, such as <c>0.1fixed64</c> or <c>5u8</c>.</summary>
    static readonly HashSet<string> Suffixes = ["u8", "u16", "u32", "u64", "u128", "u256", "i8", "i16", "i32", "i64", "i128", "i256", "fixed32", "fixed64", "unit64", "float32"];

    /// <summary>Returns the numeric prefix length, including any <c>0x</c> or decimal point but excluding the type suffix.</summary>
    public static int DigitsOf(ReadOnlySpan<char> number) {
        // Check suffixes first because 'f' in 'float32'/'fixed*' is also a hex digit.
        foreach (var type in Suffixes) {
            if (number.EndsWith(type, StringComparison.Ordinal)) return number.Length - type.Length;
        }
        var hex = number.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var at = hex ? 2 : 0;
        while (at < number.Length && (hex ? char.IsAsciiHexDigit(number[at]) : char.IsAsciiDigit(number[at]) || number[at] == '.')) { at++; }
        return at;
    }

    /// <summary>Scans decimal, fractional, or <c>0x</c> hexadecimal digits followed by an optional type suffix.</summary>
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
        while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) { i++; }
        var body = start + DigitsOf(s.AsSpan(start, i - start));
        if (i > body && !Suffixes.Contains(s[body..i])) {
            if (s[body - 1] == 'f' && Nearest.To(s[(body - 1)..i], Suffixes) is not null) body--;
            var near = s[body..i] is "f" ? "float32" : Nearest.To(s[body..i], Suffixes);
            diagnostics.Add("L002", source, new Span(start, i), new($"Unknown numeric type suffix `{s[body..i]}`") { Help = near is null ? "Use a full type name such as `0.5fixed64`, or omit the suffix when the context determines the type." : $"Did you mean `{near}`?" }, new Edit(new Span(body, i), near ?? "", near is null ? Trust.Placeholder : Trust.Suggestion));
        }
    }
}
