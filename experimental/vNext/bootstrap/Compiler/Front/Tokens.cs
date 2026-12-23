using Puck.Formats;

namespace Puck.Compiler;

public enum TokenKind : byte {
    End, Name, Number, String, Unknown,
    OpenParen, CloseParen, OpenBrace, CloseBrace, OpenBracket, CloseBracket,
    Comma, Colon, Semicolon, Dot, Range, Inclusive, Ellipsis, Arrow, At, Question,
    Assign, Equal, NotEqual, Less, LessEqual, Greater, GreaterEqual, ShiftLeft, ShiftRight,
    Plus, Minus, Star, Slash, Percent, Ampersand, Pipe, Caret, Tilde,
}

/// <summary>A token together with the length of its leading trivia (whitespace, line endings, and comments).</summary>
public readonly record struct Token(TokenKind Kind, int Start, int Length, int Trivia) {
    public int End => Start + Length;
    public Span Span => new(Start, End);
}

/// <summary>
/// What the C# of the compiler asks about the language's words: the keywords that no declaration may be named after and the
/// words that begin an item, which the front end in Puck answers from its table, and one thing that it still knows by itself:
/// where the digits of a number end.
/// </summary>
public static class Tokens {
    /// <summary>Keywords forbidden as declaration names because expressions or statements begin or continue with them, as <c>Grammar.reserved</c> in <c>src/compiler</c> lists them.</summary>
    public static HashSet<string> Reserved => reserved.Value;
    static readonly Lazy<HashSet<string>> reserved = new(() => new(Front.Keywords(0), StringComparer.Ordinal));

    /// <summary>The words that begin an item of a module: <c>Grammar.items</c>.</summary>
    internal static string[] Items => items.Value;
    static readonly Lazy<string[]> items = new(() => Front.Keywords(1));

    /// <summary>Built-in call names and their usual argument counts.</summary>
    internal static readonly Dictionary<string, int> BuiltIns = new(StringComparer.Ordinal) {
        ["unit_vector"] = 1,
        ["clamp"] = 3, ["min"] = 2, ["max"] = 2, ["abs"] = 1, ["sqrt"] = 1, ["isqrt"] = 1, ["raw"] = 1, ["from_raw"] = 1, ["unit_from_raw"] = 1, ["round"] = 1, ["floor"] = 1, ["wrap"] = 1, ["sat"] = 1,
        ["latest"] = 1, ["shown"] = 1, ["shown_now"] = 1, ["shown_before"] = 1, ["corner"] = 1, ["load"] = 2, ["store"] = 3, ["stack"] = 1, ["address"] = 1, ["length"] = 1, ["size"] = 1,
        ["atomic_exchange"] = 3, ["atomic_add"] = 3, ["atomic_compare_exchange"] = 4, ["mul_wide"] = 2, ["clmul"] = 2, ["crc32"] = 2, ["add_carry"] = 3, ["sub_borrow"] = 3,
        ["sin_turns"] = 1, ["cos_turns"] = 1, ["angle_turns"] = 1, ["fract"] = 1, ["smoothstep"] = 3, ["pow"] = 2, ["exp"] = 1,
        ["next_random"] = 1, ["random_at"] = 2, ["hash"] = 1, ["rotl"] = 2, ["rotr"] = 2, ["deposit"] = 2, ["extract"] = 2, ["bits"] = 1, ["greatest"] = 1, ["least"] = 1, ["bswap"] = 1, ["popcount"] = 1, ["lzcnt"] = 1, ["tzcnt"] = 1,
        ["sha256_rnds2"] = 3, ["sha256_msg1"] = 2, ["sha256_msg2"] = 2, ["cpuid"] = 2, ["xcr0"] = 0, ["view_from_pointer"] = 3,
        ["room"] = 2,
    };

    /// <summary>Gets all built-in language keywords, types, and intrinsic names allowed in backticks in doc comments.</summary>
    internal static HashSet<string> Language => language ??= new([.. Reserved, .. Items, .. PlainNames(), .. BuiltIns.Keys, "Host", "State", "none", "timeless", "screen_size"], StringComparer.Ordinal);
    static HashSet<string>? language;

    static IEnumerable<string> PlainNames() {
        foreach (var k in Enum.GetValues<Kind>().Where(k => k is not (Kind.Snorm16 or Kind.Float16 or Kind.Open))) {
            yield return k.Name;
            for (var n = 2; n <= 4 && k != Kind.Ptr && !k.IsWide; n++) {
                yield return $"{k.Name}x{n}";
            }
        }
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
}
