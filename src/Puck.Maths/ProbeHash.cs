using System.IO.Hashing;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Puck.Maths;

/// <summary>
/// A 64-bit deterministic probe accumulator: a small, allocation-free way to fold a sequence of integer values and spans
/// into one stable digest. It is the canonical state probe a determinism or replay check compares per tick, and the
/// 64-bit checksum a deterministic pass folds its output into. The same value sequence yields the same hash on every
/// machine: an integer is folded as its value, never its memory layout, and a span is hashed as little-endian bytes.
/// </summary>
/// <remarks>
/// <para>
/// The hashing rule has one algorithm per purpose. This type is the deterministic probe: not a persisted identity or a
/// cache key (those are 128 bits, <see cref="IdentityKeyBuilder"/>), not a trust boundary (SHA-256), not an in-memory
/// table's hash (<see cref="HashCode"/>) and not an order-free aggregate (<see cref="MultisetDigest"/>).
/// </para>
/// <para>
/// An integer is folded with one <see cref="InvertibleBitMix.Mix64"/> step. A span is hashed in one call with
/// <see cref="XxHash3"/> seeded with the running state, so a long span costs one vectorized pass instead of a dependent
/// multiply per byte. A default-constructed instance is not primed: start from <see cref="Create"/>.
/// </para>
/// </remarks>
public struct ProbeHash {
    // The digest of the empty sequence: the SplitMix64 golden-ratio constant, so an empty probe is not zero.
    private const ulong Basis = SplitMix64.GoldenGamma;

    private ulong m_hash;

    /// <summary>Folds one byte into the hash.</summary>
    /// <param name="value">The byte to fold.</param>
    public void Add(byte value) => Add(value: ((ulong)value));
    /// <summary>Folds a byte span into the hash, in one <see cref="XxHash3"/> pass seeded with the running state. The
    /// span's length is part of the fold, so two adjacent spans never read as their concatenation.</summary>
    /// <param name="values">The bytes to fold.</param>
    public void Add(ReadOnlySpan<byte> values) =>
        m_hash = unchecked((ulong)XxHash3.HashToUInt64(seed: ((long)m_hash), source: values));
    /// <summary>Folds a 32-bit value into the hash.</summary>
    /// <param name="value">The value to fold.</param>
    public void Add(uint value) => Add(value: ((ulong)value));
    /// <summary>Folds a 64-bit value into the hash.</summary>
    /// <param name="value">The value to fold.</param>
    public void Add(ulong value) =>
        m_hash = InvertibleBitMix.Mix64(value: unchecked(((m_hash ^ value) + SplitMix64.GoldenGamma)));
    /// <summary>Folds a signed 64-bit value's bit pattern into the hash.</summary>
    /// <param name="value">The value to fold.</param>
    public void Add(long value) =>
        Add(value: unchecked((ulong)value));
    /// <summary>Folds a single-precision value's bit pattern into the hash as its 32-bit word, so every distinct bit
    /// pattern folds distinctly: zero and negative zero differ, and so do distinct NaNs. A value that feeds simulation
    /// state is never a float.</summary>
    /// <param name="value">The value to fold.</param>
    public void AddBits(float value) =>
        Add(value: BitConverter.SingleToUInt32Bits(value: value));
    /// <summary>Folds a vector's component bit patterns (<see cref="AddBits(float)"/>), X, Y, then Z.</summary>
    /// <param name="value">The vector to fold.</param>
    public void AddBits(Vector3 value) {
        AddBits(value: value.X); AddBits(value: value.Y); AddBits(value: value.Z);
    }
    /// <summary>Folds a vector's component bit patterns (<see cref="AddBits(float)"/>), X, Y, Z, then W.</summary>
    /// <param name="value">The vector to fold.</param>
    public void AddBits(Vector4 value) {
        AddBits(value: value.X); AddBits(value: value.Y); AddBits(value: value.Z); AddBits(value: value.W);
    }
    /// <summary>Folds a quaternion's component bit patterns (<see cref="AddBits(float)"/>), X, Y, Z, then W.</summary>
    /// <param name="value">The quaternion to fold.</param>
    public void AddBits(Quaternion value) {
        AddBits(value: value.X); AddBits(value: value.Y); AddBits(value: value.Z); AddBits(value: value.W);
    }
    /// <summary>Folds a matrix's element bit patterns (<see cref="AddBits(float)"/>) in row-major order, M11 through
    /// M44.</summary>
    /// <param name="value">The matrix to fold.</param>
    public void AddBits(in Matrix4x4 value) {
        for (var row = 0; (row < 4); row++) {
            for (var column = 0; (column < 4); column++) {
                AddBits(value: value[row, column]);
            }
        }
    }
    /// <summary>Folds a nullable string into the hash, prefixing with its length or <see cref="uint.MaxValue"/> for null.</summary>
    /// <param name="value">The string to fold, or <see langword="null"/>.</param>
    public void Add(string? value) {
        if (value is null) {
            Add(value: uint.MaxValue);

            return;
        }

        Add(value: ((uint)value.Length));
        Add(values: value.AsSpan());
    }
    /// <summary>Folds UTF-16 chars as little-endian bytes in one pass. The span's length is part of the fold.</summary>
    /// <param name="values">The chars to fold.</param>
    public void Add(ReadOnlySpan<char> values) {
        if (BitConverter.IsLittleEndian) {
            Add(values: MemoryMarshal.AsBytes(span: values));

            return;
        }

        Add(value: ((uint)values.Length));
        foreach (var character in values) {
            Add(value: ((uint)character));
        }
    }
    /// <summary>Computes the 64-bit probe hash of a byte span in one <see cref="XxHash3"/> call.</summary>
    /// <param name="values">The bytes to hash.</param>
    /// <returns>The hash value.</returns>
    public static ulong Compute(ReadOnlySpan<byte> values) =>
        XxHash3.HashToUInt64(source: values);
    /// <summary>Folds a sequence of unsigned integers as individual values, in order.</summary>
    /// <param name="values">The integer values to fold.</param>
    /// <returns>The hash value.</returns>
    public static ulong FoldValues(ReadOnlySpan<ulong> values) {
        var hash = Create();
        foreach (var value in values) { hash.Add(value); }
        return hash.Value;
    }
    /// <summary>Computes the 64-bit probe hash of a UTF-16 char span, as its little-endian bytes in one
    /// <see cref="XxHash3"/> call.</summary>
    /// <param name="values">The chars to hash.</param>
    /// <returns>The hash value.</returns>
    public static ulong Compute(ReadOnlySpan<char> values) {
        if (BitConverter.IsLittleEndian) {
            return Compute(values: MemoryMarshal.AsBytes(span: values));
        }

        var hash = Create();

        hash.Add(values: values);

        return hash.Value;
    }
    /// <summary>Creates an accumulator primed with the empty sequence's state.</summary>
    /// <returns>A ready-to-fold accumulator.</returns>
    public static ProbeHash Create() =>
        new() { m_hash = Basis, };
    /// <summary>Creates an accumulator that continues from a digest an earlier accumulator produced, so its next fold
    /// extends that sequence.</summary>
    /// <param name="value">The digest to continue from: a <see cref="Value"/> read earlier, or the digest of the
    /// empty sequence from <see cref="Create"/>.</param>
    /// <returns>An accumulator whose <see cref="Value"/> is <paramref name="value"/>.</returns>
    public static ProbeHash Resume(ulong value) =>
        new() { m_hash = value, };

    /// <summary>Gets the current 64-bit hash value.</summary>
    public readonly ulong Value => m_hash;
}
