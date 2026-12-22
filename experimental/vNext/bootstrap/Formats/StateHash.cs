namespace Puck.Formats;

/// <summary>Computes the 128-bit state fingerprint over arena blocks of 4 KiB, of which the last can be shorter. Used only for comparison, never as a content address.</summary>
public static class StateHash {
    public const int BlockSize = 4096;
    /// <summary>The bytes of an arena are a multiple of this many.</summary>
    public const int Line = 64;

    /// <summary>Writes the fingerprint of an arena: <c>src/std/hashing/fingerprints.puck</c>, which the compiler sets when it is loaded.</summary>
    public delegate Fingerprint Hasher(Digest world, ulong tick, Digest simPlan, ReadOnlySpan<byte> arena);
    public static Hasher? Hashes { get; set; }

    /// <summary>Computes the state fingerprint over <paramref name="arena"/>, whose size must be a positive multiple of <see cref="Line"/>.</summary>
    public static Fingerprint Compute(Digest world, ulong tick, Digest simPlan, ReadOnlySpan<byte> arena) =>
        arena.Length % Line != 0 || arena.Length == 0 ? throw new ArgumentException($"Invalid arena size `{arena.Length}`. Expected a positive multiple of {Line} bytes.")
        : LayoutDescriptor.Given(Hashes)(world, tick, simPlan, arena);
}

/// <summary>Validates restored block or snapshot bytes against a <see cref="LayoutDescriptor"/>, by <c>src/std/layouts.puck</c>, which the node loads a state with.</summary>
public static class Restore {
    /// <summary>Finds what is wrong with a value of a layout: the number of a <c>Layouts.Wrong</c>, or 0, where it lies and the keys that lead to it.</summary>
    public delegate (int Wrong, int At, string Path) Finder(byte[] layout, ReadOnlySpan<byte> value);
    /// <summary>Clears each name in a value whose place lies beyond its pool.</summary>
    public delegate void Forgetter(byte[] layout, Span<byte> value);
    public static Finder? Finds { get; set; }
    public static Forgetter? Forgets { get; set; }

    /// <summary>What each <c>Layouts.Wrong</c> says.</summary>
    static readonly string[] Reasons = [
        "", "it has another size than the layout", "nonzero padding byte, or a byte in a free pool slot", "a number that its type does not have",
        "value outside the declared range", "unknown variant value", "a name of a place that its pool does not have", "a pool slot is taken beyond the capacity",
        "an occupied pool slot has generation zero", "a pool in a slot has a number that its pool has not made", "what the struct says of its members does not hold",
    ];

    public static void Check(LayoutDescriptor d, ReadOnlySpan<byte> block) {
        var (wrong, at, path) = LayoutDescriptor.Given(Finds)(d.Text, block);
        if (wrong == 0) return;
        throw new Refusal("LAY10", $"{(path.Length > 0 ? $"Field `{path}`: l" : "L")}ayout mismatch at byte {at}, {Reasons[wrong]}. Check the bytes against the layout.") {
            At = (at, Reasons[wrong]), Path = path.Length > 0 ? path : null,
        };
    }

    /// <summary>Clears each name in an otherwise valid block whose place lies beyond its pool.</summary>
    public static void Forget(LayoutDescriptor d, Span<byte> block) => LayoutDescriptor.Given(Forgets)(d.Text, block);

    /// <summary>Returns whether <paramref name="bytes"/> are a value of <paramref name="type"/>.</summary>
    public static bool Fits(LayoutRule rule, LType type, ReadOnlySpan<byte> bytes) {
        var alone = new LayoutDescriptor(rule, new StructType(new Field("value", type)));
        Span<byte> value = new byte[alone.Size];
        bytes.CopyTo(value);
        return LayoutDescriptor.Given(Finds)(alone.Text, value).Wrong == 0;
    }
}

/// <summary>What a present slot takes: a 64-byte header followed by the previous state, padding to 8 bytes and the current state (<c>src/std/presentslots.puck</c>).</summary>
public static class PresentSlot {
    public static int Size(int presentSize) => 64 + (presentSize + 7) / 8 * 8 + presentSize;

    /// <summary>Returns the slot stride in the present region: <see cref="Size"/> rounded up to a 64-byte boundary.</summary>
    public static int Stride(int presentSize) => (Size(presentSize) + 63) / 64 * 64;

    /// <summary>Returns the total present-region size in bytes: a 64-byte header holding the <c>latest</c> word followed by three slots.</summary>
    public static int Region(int presentSize) => 64 + 3 * Stride(presentSize);
}
