namespace Puck.Formats;

/// <summary>
/// What one value is. Its name says what it is and then its bits, and is the same in the language, in PIR, in signatures and in layouts. The numbers are
/// those that layout descriptors write (spec/layout.md §4), whose other numbers are no values; a layout has no <c>ptr</c>.
/// </summary>
public enum Kind : byte { Bool = 1, U8, I8, U16, I16, U32, I32, U64, I64, Fixed64, Fixed32, Snorm16, Float16, Float32, U128 = 22, I128, Unit64 = 25, Ptr = 255 }

public static class Kinds {
    static readonly Dictionary<string, Kind> Names = Enum.GetValues<Kind>().ToDictionary(k => k.Name, StringComparer.Ordinal);

    /// <summary>The kind of a name, or null.</summary>
    public static Kind? Named(string name) => Names.TryGetValue(name, out var k) ? k : null;

    /// <summary>The kind and the lanes of a name, such as <c>u32</c>, or <c>u32x4</c> for four of them; null where it is none.</summary>
    public static (Kind Kind, int Lanes)? Parse(string name) => Named(name) is { } one ? (one, 1)
        : name.Length > 2 && name[^2] == 'x' && name[^1] is >= '2' and <= '4' && Named(name[..^2]) is { } k and not Kind.Ptr ? (k, name[^1] - '0') : null;

    extension(Kind k) {
        public string Name => k.ToString().ToLowerInvariant();
        /// <summary>The bytes of one, which are its alignment too.</summary>
        public int Size => k switch {
            Kind.Bool or Kind.U8 or Kind.I8 => 1, Kind.U16 or Kind.I16 or Kind.Snorm16 or Kind.Float16 => 2, Kind.U32 or Kind.I32 or Kind.Fixed32 or Kind.Float32 => 4,
            Kind.U128 or Kind.I128 => 16, _ => 8,
        };
        public bool IsFloat => k is Kind.Float16 or Kind.Float32;
        public bool IsFixed => k is Kind.Fixed64 or Kind.Fixed32 or Kind.Unit64;
        /// <summary>Whether it is a whole number.</summary>
        public bool IsInt => k is >= Kind.U8 and <= Kind.I64 or Kind.U128 or Kind.I128;
        /// <summary>Whether it is a whole number that may be below zero.</summary>
        public bool IsSigned => k is Kind.I8 or Kind.I16 or Kind.I32 or Kind.I64 or Kind.I128;
    }
}
