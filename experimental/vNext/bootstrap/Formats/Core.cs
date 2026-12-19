using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Puck.Formats;

/// <summary>
/// A refusal: bytes or a request a spec rule rejects. <see cref="Code"/> is the rule's code (spec/README.md,
/// "Refusals"); the message states the problem and its fix.
/// </summary>
public sealed class Refusal(string code, string message) : Exception($"{code}: {message}") {
    public string Code { get; } = code;
    public string Text { get; } = message;
    /// <summary>What the rule was applied to, as data for a tool's fix: an <c>instance/field</c> path, where there is one.</summary>
    public string? Path { get; init; }
    /// <summary>The key the rule misses there, where there is one.</summary>
    public string? Key { get; init; }
}

/// <summary>A SHA-256 digest: 32 bytes, compared by value, printed as 64 lowercase hex digits.</summary>
public readonly struct Digest : IEquatable<Digest>, IComparable<Digest> {
    public const int Size = 32;
    readonly byte[]? bytes;

    public Digest(ReadOnlySpan<byte> value) {
        if (value.Length != Size) {
            throw new ArgumentException($"a digest is {Size} bytes, not {value.Length}");
        }
        bytes = value.ToArray();
    }

    public static Digest Zero { get; } = new(new byte[Size]);
    public ReadOnlySpan<byte> Bytes => bytes ?? Zero.bytes!;
    public bool IsZero => Bytes.IndexOfAnyExcept((byte)0) < 0;

    public static Digest Of(ReadOnlySpan<byte> data) => new(SHA256.HashData(data));

    /// <summary>Parses 64 lowercase hex digits; anything else is refused with <paramref name="code"/>.</summary>
    public static Digest Parse(string hex, string code, string what) {
        if (hex.Length != 2 * Size || !Hex.IsLower(hex)) {
            throw new Refusal(code, $"{what} '{Clip(hex)}' is not 64 lowercase hex digits; write the SHA-256 as 64 characters 0-9a-f");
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
/// What XXH3 gives for some bytes: 16 bytes in canonical order, compared by value, printed as 32 lowercase hex digits. It says whether two
/// machines of ours hold the same bytes, and it is no <see cref="Digest"/>: whoever chooses the bytes can make two with one fingerprint, so
/// nothing is named, fetched or signed by one.
/// </summary>
public readonly record struct Fingerprint(ulong High, ulong Low) {
    public const int Size = 16;

    public static Fingerprint Read(ReadOnlySpan<byte> value) => value.Length == Size ? new(BinaryPrimitives.ReadUInt64BigEndian(value), BinaryPrimitives.ReadUInt64BigEndian(value[8..]))
        : throw new ArgumentException($"a fingerprint is {Size} bytes, not {value.Length}");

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

    /// <summary>
    /// Reads a hex vector file: pairs of hex digits separated by whitespace, with <c>#</c> starting a comment that
    /// runs to the end of the line (spec/vectors/README.md).
    /// </summary>
    public static byte[] ReadVector(string text) {
        var digits = new StringBuilder();
        foreach (var raw in text.Split('\n')) {
            var line = raw;
            var hash = line.IndexOf('#');
            if (hash >= 0) {
                line = line[..hash];
            }
            foreach (var c in line) {
                if (!char.IsWhiteSpace(c)) {
                    digits.Append(c);
                }
            }
        }
        if (digits.Length % 2 != 0) {
            throw new FormatException("a hex vector holds an odd number of digits");
        }
        return Convert.FromHexString(digits.ToString());
    }
}

/// <summary>Hashing as the spec writes it: SHA-256 over concatenated fields, each domain tag ASCII then one zero byte.</summary>
public static class Hash {
    public static byte[] Tag(string domain) {
        var bytes = new byte[domain.Length + 1];
        Encoding.ASCII.GetBytes(domain, bytes);
        return bytes;
    }

    /// <summary>SHA-256 of <c>tag(domain) ‖ body</c>.</summary>
    public static Digest Tagged(string domain, ReadOnlySpan<byte> body) {
        var w = new ByteWriter();
        w.Bytes(Tag(domain));
        w.Bytes(body);
        return Digest.Of(w.ToArray());
    }
}

/// <summary>Little-endian writer for the spec's binary formats.</summary>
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
    public ByteWriter Bytes(ReadOnlySpan<byte> b) { foreach (var x in b) { buffer.Add(x); } return this; }
    public ByteWriter Ascii(string s) => Bytes(Encoding.ASCII.GetBytes(s));

    /// <summary>A string as the binary formats hold it: u16 byte length, then UTF-8, no terminator.</summary>
    public ByteWriter Str(string s) {
        var b = Encoding.UTF8.GetBytes(s);
        U16(b.Length);
        return Bytes(b);
    }

    public ByteWriter AlignTo(int alignment) => Zeros(Pad(buffer.Count, alignment));
    public static int Pad(int at, int alignment) => (alignment - at % alignment) % alignment;

    /// <summary>Overwrites four bytes already written (a size or offset known only later).</summary>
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
/// Little-endian reader. Every read past the end is refused with the format's truncation code; every check a
/// format makes (reserved zero, sorted, in range) is refused with its own code through <see cref="Require"/>.
/// </summary>
public ref struct ByteReader(ReadOnlySpan<byte> data, string truncatedCode, string format) {
    readonly ReadOnlySpan<byte> data = data;
    public int Position { get; set; }
    public readonly int Length => data.Length;
    public readonly int Remaining => data.Length - Position;
    public readonly ReadOnlySpan<byte> Data => data;

    ReadOnlySpan<byte> Take(int n, string what) {
        if (n < 0 || n > data.Length - Position) {
            throw new Refusal(truncatedCode, $"{format} ends inside {what} at byte {Position} of {data.Length}; the bytes are truncated or a count is wrong: rewrite them with the format's writer");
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

    /// <summary>Reads a u16-length UTF-8 string; invalid UTF-8 is refused with <paramref name="code"/>.</summary>
    public string Str(string what, string code) {
        var n = U16(what);
        var b = Take(n, what);
        try {
            return new UTF8Encoding(false, true).GetString(b);
        } catch (DecoderFallbackException) {
            throw new Refusal(code, $"{what} is not valid UTF-8; write names as UTF-8");
        }
    }

    /// <summary>Requires <paramref name="n"/> zero bytes (padding or reserved).</summary>
    public void Zeros(int n, string what, string code) {
        var s = Take(n, what);
        if (s.IndexOfAnyExcept((byte)0) >= 0) {
            throw new Refusal(code, $"{what} at byte {Position - n} must be zero; reserved and padding bytes are always zero, so write zeros there");
        }
    }

    public void AlignTo(int alignment, string what, string code) => Zeros(ByteWriter.Pad(Position, alignment), what, code);

    public readonly void End(string code) {
        if (Position != data.Length) {
            throw new Refusal(code, $"{format} has {data.Length - Position} bytes after its end at byte {Position}; nothing may follow the last table, so remove them");
        }
    }
}

public static class Require {
    public static void That(bool condition, string code, string text) {
        if (!condition) {
            throw new Refusal(code, text);
        }
    }
}
