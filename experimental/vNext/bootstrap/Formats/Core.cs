using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Puck.Formats;

/// <summary>
/// Represents a refusal of bytes or a request that fails a format or specification rule.
/// </summary>
/// <remarks>
/// <see cref="Code"/> identifies the violated rule; <see cref="Text"/> states the failure and may suggest a next action.
/// </remarks>
public sealed class Refusal(string code, string message) : Exception($"{code}: {message}") {
    public string Code { get; } = code;
    public string Text { get; } = message;
    /// <summary>Gets the target path for a tool fix (for example <c>instance/field</c>), or <see langword="null"/>.</summary>
    public string? Path { get; init; }
    /// <summary>Gets the missing key at <see cref="Path"/>, or <see langword="null"/>.</summary>
    public string? Key { get; init; }
    /// <summary>Gets the byte offset of an invalid value and the reason, for callers that report it in their own message.</summary>
    public (int Offset, string Reason)? At { get; init; }
    /// <summary>Gets the HTTP methods that the requested path accepts, if the request used another one.</summary>
    public Seq<string>? Allowed { get; init; }
}

/// <summary>Represents a 32-byte SHA-256 content digest, compared by value and formatted as 64 lowercase hex digits.</summary>
public readonly struct Digest : IEquatable<Digest>, IComparable<Digest> {
    public const int Size = 32;
    readonly byte[]? bytes;

    public Digest(ReadOnlySpan<byte> value) {
        if (value.Length != Size) {
            throw new ArgumentException($"Expected a {Size}-byte content digest, found byte count `{value.Length}`");
        }
        bytes = value.ToArray();
    }

    public static Digest Zero { get; } = new(new byte[Size]);
    public ReadOnlySpan<byte> Bytes => bytes ?? Zero.bytes!;
    public bool IsZero => Bytes.IndexOfAnyExcept((byte)0) < 0;

    public static Digest Of(ReadOnlySpan<byte> data) => new(SHA256.HashData(data));

    /// <summary>Parses 64 lowercase hex digits into a <see cref="Digest"/>, throwing <see cref="Refusal"/> with <paramref name="code"/> otherwise.</summary>
    public static Digest Parse(string hex, string code, string what) {
        if (hex.Length != 2 * Size || !Hex.IsLower(hex)) {
            throw new Refusal(code, $"Expected 64 lowercase hex digits for {what}, found `{Clip(hex)}`. Provide a lowercase SHA-256 digest (`0-9`, `a-f`).");
        }
        return new Digest(Convert.FromHexString(hex));
    }

    static string Clip(string s) => s.Length <= 80 ? s : s[..77] + "...";
    public bool Equals(Digest other) => Bytes.SequenceEqual(other.Bytes);
    public override bool Equals(object? obj) => obj is Digest d && Equals(d);
    public override int GetHashCode() => BinaryPrimitives.ReadInt32LittleEndian(Bytes);
    public int CompareTo(Digest other) => Bytes.SequenceCompareTo(other.Bytes);
    public static bool operator ==(Digest a, Digest b) => a.Equals(b);
    public static bool operator !=(Digest a, Digest b) => !a.Equals(b);
    public override string ToString() => Convert.ToHexStringLower(Bytes);
}

/// <summary>
/// Represents a 16-byte XXH3-128 fingerprint in big-endian canonical order, formatted as 32 lowercase hex digits.
/// </summary>
/// <remarks>
/// Used only to compare bytes between cooperating machines. It is not collision-resistant and must not replace
/// <see cref="Digest"/> for naming, fetching, or signing.
/// </remarks>
public readonly record struct Fingerprint(ulong High, ulong Low) {
    public const int Size = 16;

    public static Fingerprint Read(ReadOnlySpan<byte> value) => value.Length == Size ? new(BinaryPrimitives.ReadUInt64BigEndian(value), BinaryPrimitives.ReadUInt64BigEndian(value[8..]))
        : throw new ArgumentException($"Expected a {Size}-byte fingerprint, found byte count `{value.Length}`");

    public byte[] Bytes {
        get {
            var bytes = new byte[Size];
            BinaryPrimitives.WriteUInt64BigEndian(bytes, High);
            BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(8), Low);
            return bytes;
        }
    }

    public override string ToString() => $"{High:x16}{Low:x16}";
}

public static class Hex {
    public static bool IsLower(string s) {
        foreach (var c in s) {
            if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) {
                return false;
            }
        }
        return true;
    }
}

/// <summary>Computes domain-separated SHA-256 digests with an ASCII tag terminated by one zero byte.</summary>
public static class Hash {
    public static byte[] Tag(string domain) {
        var bytes = new byte[domain.Length + 1];
        Encoding.ASCII.GetBytes(domain, bytes);
        return bytes;
    }

    /// <summary>Returns the SHA-256 digest of <c>tag(domain) ‖ body</c>.</summary>
    public static Digest Tagged(string domain, ReadOnlySpan<byte> body) {
        var w = new ByteWriter();
        w.Bytes(Tag(domain));
        w.Bytes(body);
        return Digest.Of(w.ToArray());
    }
}

/// <summary>Writes binary format fields in little-endian byte order.</summary>
public sealed class ByteWriter {
    readonly List<byte> buffer = [];
    public int Length => buffer.Count;

    public ByteWriter U8(int v) { buffer.Add(checked((byte)v)); return this; }
    public ByteWriter U16(int v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, checked((ushort)v)); return Bytes(b); }
    public ByteWriter U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return Bytes(b); }
    public ByteWriter U32(int v) => U32(checked((uint)v));
    public ByteWriter I32(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); return Bytes(b); }
    public ByteWriter U64(ulong v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); return Bytes(b); }
    public ByteWriter I64(long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(b, v); return Bytes(b); }
    public ByteWriter F32(float v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, v); return Bytes(b); }
    public ByteWriter D(Digest d) => Bytes(d.Bytes);
    public ByteWriter F(Fingerprint f) => Bytes(f.Bytes);
    public ByteWriter Zeros(int n) { for (var i = 0; i < n; i++) { buffer.Add(0); } return this; }
    public ByteWriter Bytes(ReadOnlySpan<byte> b) { buffer.AddRange(b); return this; }
    public ByteWriter Ascii(string s) => Bytes(Encoding.ASCII.GetBytes(s));

    /// <summary>Writes a UTF-8 string prefixed by its <c>u16</c> byte length, with no null terminator.</summary>
    public ByteWriter Str(string s) {
        var b = Encoding.UTF8.GetBytes(s);
        U16(b.Length);
        return Bytes(b);
    }

    public ByteWriter AlignTo(int alignment) => Zeros(Pad(buffer.Count, alignment));
    public static int Pad(int at, int alignment) => (alignment - at % alignment) % alignment;

    /// <summary>Overwrites a previously written 4-byte little-endian <see cref="uint"/> at byte offset <paramref name="at"/>.</summary>
    public void PatchU32(int at, uint v) {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        for (var i = 0; i < 4; i++) {
            buffer[at + i] = b[i];
        }
    }

    public byte[] ToArray() => [.. buffer];
}

/// <summary>
/// Reads little-endian fields. A short read throws <see cref="Refusal"/> with the format's truncation code. Other checks use their own codes.
/// </summary>
public ref struct ByteReader(ReadOnlySpan<byte> data, string truncatedCode, string format) {
    readonly ReadOnlySpan<byte> data = data;
    public int Position { get; set; }
    public readonly int Length => data.Length;
    public readonly int Remaining => data.Length - Position;
    public readonly ReadOnlySpan<byte> Data => data;

    ReadOnlySpan<byte> Take(int n, string what) {
        if (n < 0 || n > data.Length - Position) {
            throw new Refusal(truncatedCode, $"Cannot read `{what}` in {format} at offset {Position} of {data.Length}. Byte count `{n}` is negative or exceeds the remaining size.");
        }
        var s = data.Slice(Position, n);
        Position += n;
        return s;
    }

    public byte U8(string what) => Take(1, what)[0];
    public ushort U16(string what) => BinaryPrimitives.ReadUInt16LittleEndian(Take(2, what));
    public uint U32(string what) => BinaryPrimitives.ReadUInt32LittleEndian(Take(4, what));
    public int I32(string what) => BinaryPrimitives.ReadInt32LittleEndian(Take(4, what));
    public ulong U64(string what) => BinaryPrimitives.ReadUInt64LittleEndian(Take(8, what));
    public long I64(string what) => BinaryPrimitives.ReadInt64LittleEndian(Take(8, what));
    public float F32(string what) => BinaryPrimitives.ReadSingleLittleEndian(Take(4, what));
    public Digest D(string what) => new(Take(32, what));
    public Fingerprint F(string what) => Fingerprint.Read(Take(Fingerprint.Size, what));
    public ReadOnlySpan<byte> Bytes(int n, string what) => Take(n, what);

    /// <summary>Reads a <c>u16</c>-length UTF-8 string, refusing invalid UTF-8 with <paramref name="code"/>.</summary>
    public string Str(string what, string code) {
        var n = U16(what);
        var b = Take(n, what);
        try {
            return new UTF8Encoding(false, true).GetString(b);
        } catch (DecoderFallbackException) {
            throw new Refusal(code, $"Field `{what}` is not valid UTF-8. Encode it as UTF-8.");
        }
    }

    /// <summary>Reads <paramref name="n"/> bytes and refuses any non-zero byte with <paramref name="code"/>.</summary>
    public void Zeros(int n, string what, string code) {
        var s = Take(n, what);
        if (s.IndexOfAnyExcept((byte)0) >= 0) {
            throw new Refusal(code, $"Reserved or padding field `{what}` at byte {Position - n} contains nonzero bytes. Set all {n} {(n == 1 ? "byte" : "bytes")} to zero.");
        }
    }

    public void AlignTo(int alignment, string what, string code) => Zeros(ByteWriter.Pad(Position, alignment), what, code);

    public readonly void End(string code) {
        if (Position != data.Length) {
            throw new Refusal(code, $"Unexpected trailing data in {format}: {data.Length - Position} {(data.Length - Position == 1 ? "byte remains" : "bytes remain")} at offset {Position}. Remove the trailing {(data.Length - Position == 1 ? "byte" : "bytes")}.");
        }
    }
}

public static class Require {
    public static void That(bool condition, string code, string text) {
        if (!condition) {
            throw new Refusal(code, text);
        }
    }

    /// <summary>As above, for a text with values in it, which are worked out only if <paramref name="condition"/> is false.</summary>
    public static void That(bool condition, string code, [InterpolatedStringHandlerArgument(nameof(condition))] Unless text) {
        if (!condition) {
            throw new Refusal(code, text.Text());
        }
    }
}

/// <summary>An interpolated text that is put together only if a condition is false. The compiler makes one of each <c>$"..."</c> given to it.</summary>
[InterpolatedStringHandler]
public ref struct Unless {
    DefaultInterpolatedStringHandler text;

    public Unless(int literal, int holes, bool condition, out bool wrong) {
        wrong = !condition;
        if (wrong) text = new(literal, holes);
    }

    public void AppendLiteral(string part) => text.AppendLiteral(part);
    public void AppendFormatted<T>(T value) => text.AppendFormatted(value);
    public void AppendFormatted<T>(T value, string? format) => text.AppendFormatted(value, format);
    public void AppendFormatted(ReadOnlySpan<char> value) => text.AppendFormatted(value);

    /// <summary>The text. Call it once, and only if the condition is false.</summary>
    public string Text() => text.ToStringAndClear();
}
