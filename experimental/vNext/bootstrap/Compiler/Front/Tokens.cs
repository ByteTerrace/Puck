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

/// <summary>
/// What the C# of the compiler asks about the language's words: the keywords that no declaration may be named after and the
/// words that begin an item, which the front end in Puck answers from its table, and two things that it still knows by itself:
/// how tightly each operator binds, and where the digits of a number end.
/// </summary>
public static class Tokens {
    /// <summary>Keywords forbidden as declaration names because expressions or statements begin or continue with them, as the table of keywords in <c>src/compiler/grammar.puck</c> says.</summary>
    public static HashSet<string> Reserved => reserved.Value;
    static readonly Lazy<HashSet<string>> reserved = new(() => new(Front.Keywords(1), StringComparer.Ordinal));

    /// <summary>The words that begin an item of a module, from the same table.</summary>
    internal static string[] Items => items.Value;
    static readonly Lazy<string[]> items = new(() => Front.Keywords(2));

    /// <summary>Precedence level for comparison operators.</summary>
    internal const int Compares = 4;

    internal static int Precedence(TokenKind kind, string word) => kind switch {
        TokenKind.Name => word switch { "or" => 1, "and" => 2, _ => 0 },
        TokenKind.Equal or TokenKind.NotEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual => Compares,
        TokenKind.Pipe => 5,
        TokenKind.Caret => 6,
        TokenKind.Ampersand => 7,
        TokenKind.ShiftLeft or TokenKind.ShiftRight => 8,
        TokenKind.Plus or TokenKind.Minus => 9,
        TokenKind.Star or TokenKind.Slash or TokenKind.Percent => 10,
        _ => 0,
    };


    /// <summary>Returns the numeric prefix length, including any <c>0x</c> or decimal point but excluding the type suffix.</summary>
    public static int DigitsOf(ReadOnlySpan<char> number) {
        // Check suffixes first because 'f' in 'float32'/'fixed*' is also a hex digit.
        foreach (var type in Told.Suffixes) {
            if (number.EndsWith(type, StringComparison.Ordinal)) return number.Length - type.Length;
        }
        var hex = number.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var at = hex ? 2 : 0;
        while (at < number.Length && (hex ? char.IsAsciiHexDigit(number[at]) : char.IsAsciiDigit(number[at]) || number[at] == '.')) { at++; }
        return at;
    }
}
