namespace Puck.Formats;

/// <summary>
/// Identifies a scalar value type shared across Puck source, PIR, signatures, and layout descriptors.
/// </summary>
/// <remarks>
/// Numeric values match the type codes stored in layout descriptors. <see cref="Ptr"/> is never valid in a layout, nor is <see cref="Open"/>, a type
/// that a function leaves open. That one counts as a byte while the function is checked, since members and elements keep their order at any size.
/// </remarks>
public enum Kind : byte { Bool = 1, U8, I8, U16, I16, U32, I32, U64, I64, Fixed64, Fixed32, Snorm16, Float16, Float32, U128 = 22, I128, Unit64 = 25, U256 = 28, I256, Open = 254, Ptr = 255 }

public static class Kinds {
    static readonly Dictionary<string, Kind> Names = Enum.GetValues<Kind>().Where(k => k != Kind.Open).ToDictionary(k => k.Name, StringComparer.Ordinal);

    /// <summary>Returns the <see cref="Kind"/> for <paramref name="name"/>, or <see langword="null"/> if unrecognized.</summary>
    public static Kind? Named(string name) => Names.TryGetValue(name, out var k) ? k : null;

    /// <summary>Parses a scalar or vector type name (such as <c>u32</c> or <c>u32x4</c>), returning <see langword="null"/> if invalid or a vector of <see cref="Kind.Ptr"/>.</summary>
    public static (Kind Kind, int Lanes)? Parse(string name) => Named(name) is { } one ? (one, 1)
        : name.Length > 2 && name[^2] == 'x' && name[^1] is >= '2' and <= '4' && Named(name[..^2]) is { } k and not Kind.Ptr ? (k, name[^1] - '0') : null;

    extension(Kind k) {
        public string Name => k.ToString().ToLowerInvariant();
        /// <summary>Gets the size of one scalar value, in bytes.</summary>
        public int Size => k switch {
            Kind.Bool or Kind.U8 or Kind.I8 or Kind.Open => 1, Kind.U16 or Kind.I16 or Kind.Snorm16 or Kind.Float16 => 2, Kind.U32 or Kind.I32 or Kind.Fixed32 or Kind.Float32 => 4,
            Kind.U64 or Kind.I64 or Kind.Fixed64 or Kind.Unit64 or Kind.Ptr => 8, Kind.U128 or Kind.I128 => 16, Kind.U256 or Kind.I256 => 32,
        };
        /// <summary>Gets whether a value is four words of 64 bits, the lowest first. Such a number is one in a layout, and never one value of PIR.</summary>
        public bool IsWide => k is Kind.U256 or Kind.I256;
        /// <summary>Gets the alignment of one scalar value, in bytes. Wide numbers are read word by word.</summary>
        public int Align => k.IsWide ? 8 : k.Size;
        public bool IsFloat => k is Kind.Float16 or Kind.Float32;
        public bool IsFixed => k is Kind.Fixed64 or Kind.Fixed32 or Kind.Unit64;
        /// <summary>Gets whether the kind is an integer type.</summary>
        public bool IsInt => k is >= Kind.U8 and <= Kind.I64 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256;
        /// <summary>Gets whether the kind is a signed integer type.</summary>
        public bool IsSigned => k is Kind.I8 or Kind.I16 or Kind.I32 or Kind.I64 or Kind.I128 or Kind.I256;
    }
}
