namespace Puck.Compiler;

/// <summary>
/// What the C# of the compiler still knows of the language's words beside the front end in Puck: the keywords that no
/// declaration may be named after, the words that begin an item, how tightly each operator binds, and where the digits of a number end.
/// They are asked of <c>src/compiler/grammar.puck</c> once its tables hold text.
/// </summary>
public static class Tokens {
    /// <summary>Keywords forbidden as declaration names because expressions or statements begin or continue with them.</summary>
    public static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) {
        "let", "var", "if", "then", "else", "for", "in", "while", "bound", "unbounded", "return", "break", "continue",
        "true", "false", "null", "not", "and", "or", "old", "match",
    };


    /// <summary>The words that begin an item of a module.</summary>
    internal static readonly string[] Items = ["import", "input", "state", "random", "const", "struct", "enum", "flags", "begin", "tick", "migrate", "script", "fn", "positional", "export", "foreign", "cell", "entry", "pass", "example", "property", "workload"];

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
