namespace Puck.Compiler;

static partial class Told {
    /// <summary>Full numeric type suffixes accepted on literals, such as <c>0.1fixed64</c> or <c>5u8</c>.</summary>
    internal static readonly HashSet<string> Suffixes = ["u8", "u16", "u32", "u64", "u128", "u256", "i8", "i16", "i32", "i64", "i128", "i256", "fixed32", "fixed64", "unit64", "float32"];

    /// <summary>The three quotes that open and close a multiline string.</summary>
    const string Quotes = "\"\"\"";

    /// <summary>
    /// The message and edits of a mistake that <c>Words.scan</c> reports. Where a code has several messages,
    /// <see cref="Reported.What"/> chooses as the constants <c>l002_letter</c> to <c>l010_several</c> of <c>words.puck</c> say.
    /// </summary>
    internal static (Message Problem, Edit[] Fix) Lexer(Reported r) {
        var (s, span, start, end) = (r.Source.Text, r.Span, r.Span.Start, r.Span.End);
        switch (r.Code) {
            case "L001": {
                var meant = s[start] switch { '!' => Between(s, start) ? "!=" : "not ", '\u2212' or '\u2013' => "-", '\u00D7' => "*", '\u201C' or '\u201D' => "\"", _ => "" };
                return (new($"Unexpected character `{s[start..end]}`") { Help = meant is "" ? "Remove this character." : $"Use `{meant.Trim()}` instead." },
                    [new Edit(span, meant, meant is "" ? Trust.Placeholder : meant is "!=" or "not " ? Trust.Suggestion : Trust.Fix)]);
            }
            // A character literal with a suffix: the span runs from its opening quote to the end of the suffix.
            case "L002" when r.What == 1: {
                var closed = s.LastIndexOf('\'', end - 1) + 1;
                var type = Suffixes.Contains(s[closed..end]) ? s[closed..end] : "u8";
                var typed = $"{type}({s[start..closed]})";
                return (new("Character literal cannot have a type suffix") { Help = $"Convert it explicitly, such as `{typed}`." }, [new Edit(span, typed)]);
            }
            // A number whose suffix is no type: the span is the whole number.
            case "L002": {
                var body = start + global::Puck.Compiler.Lexer.DigitsOf(s.AsSpan(start, end - start));
                // `f` is a hexadecimal digit too, so a misspelt `fixed64` or `float32` begins one character earlier.
                if (s[body - 1] == 'f' && Nearest.To(s[(body - 1)..end], Suffixes) is not null) body--;
                var near = s[body..end] is "f" ? "float32" : Nearest.To(s[body..end], Suffixes);
                return (new($"Unknown numeric type suffix `{s[body..end]}`") {
                    Help = near is null ? "Use a full type name such as `0.5fixed64`, or omit the suffix when the context determines the type." : $"Did you mean `{near}`?",
                }, [new Edit(new Span(body, end), near ?? "", near is null ? Trust.Placeholder : Trust.Suggestion)]);
            }
            // A character literal without its closing quote: A is the byte where its first character ends.
            case "L003" when r.What == 1: {
                var close = r.Chars(r.A);
                return (new("Unterminated character literal") { Help = "Close the character literal with `'` on the same line." },
                    [new Edit(Span.At(close), close == start + 2 && s[start + 1] == '\\' ? "\\'" : "'")]);
            }
            case "L003" when r.What == 2:
                return (new("Invalid multiline string delimiters") { Help = $"End the opening line with `{Quotes}` and place `{Quotes}` on a closing line." }, []);
            case "L003":
                return (new("Unterminated string literal") { Help = "Check both `\"` delimiters on this line." }, [new Edit(Span.At(end), "\"", Trust.Suggestion)]);
            // The span is the backslash and what it escapes. A is the quote of the literal that the escape stands in.
            case "L004": {
                var quote = (char)r.A;
                Message problem = r.What == 1 ? new("Invalid Unicode escape sequence") { Help = "Write a hexadecimal Unicode scalar value, such as `\\u{1B}`." }
                    : new($"Unknown escape sequence `{s[start..end]}`") {
                        Note = $"Valid escapes are `\\n`, `\\r`, `\\t`, `\\0`, `\\{quote}`, `\\\\`, and `\\u{{...}}`.",
                        Help = "Use a valid escape sequence or double the backslash (`\\\\`) for a literal backslash.",
                    };
                return (problem, [new Edit(Span.At(start), "\\", Trust.Placeholder)]);
            }
            case "L005":
                return (new($"Unescaped bidirectional control character `U+{(int)s[start]:X4}`") { Help = $"Write `\\u{{{(int)s[start]:X}}}` inside a string literal instead." }, []);
            // A is the number of spaces before the closing delimiter.
            case "L006": {
                var margin = (int)r.A;
                return (new("Expected a space in the indentation of this multiline string") {
                    Help = $"Use {margin} leading {(margin == 1 ? "space" : "spaces")} to match the closing `{Quotes}`, or leave body lines empty.",
                }, []);
            }
            case "L007":
                return (new("Lone UTF-16 surrogate cannot be encoded in UTF-8") { Help = "Remove the invalid surrogate or replace it with a valid UTF-8 character." }, []);
            // The span is the backslash and the quote after it, which is the one that does not delimit the literal.
            case "L008": {
                var c = s[start + 1];
                return (new($"`{c}` needs no escape inside `{(c == '"' ? '\'' : '"')}` delimiters") { Help = "Remove the backslash." }, [new Edit(new Span(start, start + 1), "", Trust.Fix)]);
            }
            case "L009": {
                var text = AsText(s, span);
                return (new("Character literal is outside ASCII") {
                    Note = "Non-ASCII characters take multiple UTF-8 bytes and cannot fit in a character literal.",
                    Help = $"Use a string literal and compare bytes, such as `Views.equal(a = bytes, b = {text})`.",
                }, [new Edit(span, text, Trust.Placeholder)]);
            }
            case "L010":
                return (new(r.What == 0 ? "Empty character literal" : "Character literal contains more than one character") {
                    Help = "Write a single ASCII character, or use double quotes for a string.",
                }, [new Edit(span, AsText(s, span))]);
            case "L011": {
                var escape = $"\\u{{{(int)s[start]:X}}}";
                return (new("Control character in character literal must be escaped") { Help = $"Write `{escape}` instead." }, [new Edit(span, escape, Trust.Fix)]);
            }
            default:
                throw new InvalidOperationException($"the lexer reports no `{r.Code}`");
        }
    }

    /// <summary>A character literal as a string literal: the same characters between double quotes.</summary>
    static string AsText(string s, Span literal) => "\"" + s[(literal.Start + 1)..(literal.End - 1)].Replace("\\'", "'").Replace("\"", "\\\"") + "\"";

    /// <summary>Estimates whether <c>!</c> at <paramref name="at"/> follows a value and might mean <c>!=</c>.</summary>
    static bool Between(string s, int at) {
        while (at > 0 && s[at - 1] is ' ') { at--; }
        var from = at;
        while (from > 0 && (char.IsAsciiLetterOrDigit(s[from - 1]) || s[from - 1] == '_')) { from--; }
        return at > 0 && (from == at ? s[at - 1] is ')' or ']' or '"' or '\'' : s[from..at] is not ("and" or "or" or "not" or "if" or "then" or "else" or "while" or "return" or "in" or "bound" or "match"));
    }
}
