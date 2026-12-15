using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using Puck.Assets;
using Puck.Maths;

namespace Puck.Networking;

/// <summary>A stable transport-level refusal name. Every decoder over untrusted bytes returns one of these rather
/// than throwing: a malformed peer is a refusal, never an invariant violation.</summary>
public enum WireRefusal : byte {
    /// <summary>No refusal.</summary>
    None = 0,

    /// <summary>The frame length prefix is missing, impossible, or disagrees with the bytes that followed.</summary>
    FrameLengthInvalid,

    /// <summary>The frame's kind byte is not declared by the protocol.</summary>
    FrameKindUnknown,

    /// <summary>The frame or a nested payload exceeds its declared hard cap.</summary>
    PayloadTooLarge,

    /// <summary>A read ran past the end of the payload.</summary>
    PayloadTruncated,

    /// <summary>The payload carries bytes after its canonical leaf.</summary>
    PayloadTrailingBytes,

    /// <summary>The payload decoded but does not satisfy a structural rule of its message.</summary>
    PayloadMalformed,

    /// <summary>A declared element count lies outside the bound its message admits.</summary>
    CountOutOfRange,

    /// <summary>An enum lane carries no declared wire value.</summary>
    EnumValueUnknown,

    /// <summary>A length-prefixed string exceeds the bytes its field admits.</summary>
    StringTooLong,

    /// <summary>The peer closed the connection where a frame was required.</summary>
    ConnectionClosed,

    /// <summary>The persistent lane to this peer is not carrying traffic; the request was not sent or its answer was
    /// lost with the connection.</summary>
    LaneUnavailable,

    /// <summary>The lane's per-request deadline expired once the request write began — no response arrived, or the
    /// write itself never completed; the detail says which.</summary>
    RequestTimedOut,

    /// <summary>The peer runs a build whose wire identity differs from this one's
    /// (<see cref="Peers.PeerRefusal.IdentityMismatch"/>); the detail names both. No reconnect can change it, so the
    /// request was not sent and the peer is not dialed again.</summary>
    IdentityMismatch,
}
/// <summary>One named transport refusal plus narration suitable for a console or error frame.</summary>
/// <param name="Refusal">The stable refusal name.</param>
/// <param name="Detail">The human-readable detail.</param>
public readonly record struct WireFailure(WireRefusal Refusal, string Detail) {
    /// <summary>Gets a value indicating whether this failure names a refusal.</summary>
    public bool IsRefusal => (Refusal != WireRefusal.None);

    /// <summary>Formats the stable name beside its detail.</summary>
    /// <returns>The refusal narration.</returns>
    public override string ToString() => (IsRefusal
        ? $"{Refusal}: {Detail}"
        : "ok"
    );
}

/// <summary>Reads one item of a composite leaf — an array element or an optional value — from the reader it is
/// handed, advancing that same reader.</summary>
/// <typeparam name="T">The item type.</typeparam>
/// <param name="reader">The reader, positioned at the item.</param>
/// <returns>The item.</returns>
public delegate T WireReadItem<T>(ref WireReader reader);

/// <summary>A bounded, forward-only reader over one already-framed payload. Every read is checked against the
/// remaining span; the first underflow latches a refusal and every later read is inert, so a leaf decoder reads its
/// whole shape and asks once — at <see cref="TryFinish"/> — whether the bytes were honest.</summary>
public ref struct WireReader {
    private readonly ReadOnlySpan<byte> m_bytes;

    private int m_offset;
    private WireFailure m_failure;

    /// <summary>Initializes a reader over one payload.</summary>
    /// <param name="bytes">The payload bytes.</param>
    public WireReader(ReadOnlySpan<byte> bytes) {
        m_bytes = bytes;
        m_offset = 0;
        m_failure = default;
    }

    /// <summary>Gets a value indicating whether a refusal has latched.</summary>
    public readonly bool Failed => m_failure.IsRefusal;
    /// <summary>Gets the latched refusal, if any.</summary>
    public readonly WireFailure Failure => m_failure;
    /// <summary>Gets the count of bytes not yet consumed.</summary>
    public readonly int Remaining => (m_bytes.Length - m_offset);

    private ReadOnlySpan<byte> Take(int count) {
        if (
            Failed ||
            (count < 0)
        ) {
            return default;
        }

        if (count > Remaining) {
            Fail(
                refusal: WireRefusal.PayloadTruncated,
                detail: $"{count} bytes were required; {Remaining} remain"
            );

            return default;
        }

        var slice = m_bytes.Slice(
            length: count,
            start: m_offset
        );

        m_offset += count;

        return slice;
    }

    /// <summary>Latches a refusal. The first one wins, so the narration names the original cause.</summary>
    /// <param name="refusal">The refusal name.</param>
    /// <param name="detail">The refusal detail.</param>
    public void Fail(WireRefusal refusal, string detail) {
        if (!Failed) {
            m_failure = new WireFailure(
                Detail: detail,
                Refusal: refusal
            );
        }
    }
    /// <summary>Reads a declared-count array, the exact mirror of <see cref="WireWriter.WriteArray"/>: a count bounded
    /// to <c>0..<paramref name="maximum"/></c>, then that many items. The item loop stops at the first latched
    /// refusal, so a hostile count never drives more than one failed read.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="readItem">The reader of one element.</param>
    /// <param name="maximum">The largest admitted count.</param>
    /// <returns>The elements, or an empty array for a zero count or a latched refusal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="readItem"/> is <see langword="null"/>.</exception>
    public T[] ReadArray<T>(string field, WireReadItem<T> readItem, int maximum) {
        ArgumentNullException.ThrowIfNull(argument: readItem);

        var count = ReadCount(
            field: field,
            maximum: maximum,
            minimum: 0
        );

        if (count == 0) {
            return [];
        }

        var items = new T[count];

        for (var index = 0; ((index < count) && !Failed); index++) {
            items[index] = readItem(reader: ref this);
        }

        return items;
    }
    /// <summary>Reads a bounded length-prefixed byte block.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maxBytes">The hard cap on the block.</param>
    /// <returns>The block, or empty once a refusal has latched.</returns>
    public byte[] ReadBlock(string field, int maxBytes) {
        var length = ReadInt32();

        if (Failed) {
            return [];
        }

        if (
            (length < 0) ||
            (length > maxBytes)
        ) {
            Fail(
                detail: $"{field} declares {length} bytes; cap is {maxBytes}",
                refusal: WireRefusal.PayloadTooLarge
            );

            return [];
        }

        var slice = Take(count: length);

        return ((length == 0)
            ? []
            : (slice.IsEmpty
                ? []
                : slice.ToArray()
        ));
    }
    /// <summary>Reads one boolean, refusing any value other than 0 or 1.</summary>
    /// <returns>The boolean.</returns>
    public bool ReadBoolean() {
        var value = ReadByte();

        if (value > 1) {
            Fail(
                detail: $"boolean lane carries {value}, which is neither 0 nor 1",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        return (value == 1);
    }
    /// <summary>Reads one GUID from its 16 little-endian bytes, the mirror of <see cref="LittleEndianWriter.WriteGuid"/>.</summary>
    /// <returns>The GUID, or <see cref="Guid.Empty"/> once a refusal has latched.</returns>
    public Guid ReadGuid() {
        var slice = Take(count: 16);

        return (slice.IsEmpty
            ? Guid.Empty
            : new Guid(
                b: slice,
                bigEndian: false
            )
        );
    }
    /// <summary>Reads one byte.</summary>
    /// <returns>The byte, or zero once a refusal has latched.</returns>
    public byte ReadByte() {
        var slice = Take(count: sizeof(byte));

        return (slice.IsEmpty
            ? (byte)0
            : slice[0]
        );
    }
    /// <summary>Reads a declared element count and refuses one outside its message's bound. This is the bound that
    /// stands between an untrusted prefix and an allocation sized by it.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="minimum">The smallest admitted count.</param>
    /// <param name="maximum">The largest admitted count.</param>
    /// <param name="count16">Whether the declared count is an unsigned 16-bit integer.</param>
    /// <returns>The count, clamped to <paramref name="minimum"/> once a refusal has latched.</returns>
    public int ReadCount(string field, int minimum, int maximum, bool count16 = false) {
        var value = count16 ? ReadUInt16() : ReadInt32();

        if (Failed) {
            return minimum;
        }

        if (
            (value < minimum) ||
            (value > maximum)
        ) {
            Fail(
                detail: $"{field} is {value}; the admitted range is {minimum}..{maximum}",
                refusal: WireRefusal.CountOutOfRange
            );

            return minimum;
        }

        return value;
    }
    /// <summary>Reads a declared element count, refusing one above its cap or one whose elements could not fit in the
    /// bytes that remain, before anything is allocated for them.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maximum">The largest admitted count.</param>
    /// <param name="minimumItemBytes">The fewest bytes one element can take on the wire.</param>
    /// <param name="count16">Whether the declared count is an unsigned 16-bit integer.</param>
    /// <returns>The count, or zero once a refusal has latched.</returns>
    public int ReadFittingCount(string field, int maximum, int minimumItemBytes, bool count16 = false) {
        var count = ReadCount(field: field, maximum: maximum, minimum: 0, count16: count16);

        if (!Failed && (((long)count * minimumItemBytes) > Remaining)) {
            Fail(
                detail: $"{field} declares {count} elements of at least {minimumItemBytes} bytes; {Remaining} remain",
                refusal: WireRefusal.PayloadTruncated
            );
            return 0;
        }
        return count;
    }
    /// <summary>Reads a declared count of booleans packed eight to a byte, refusing one above its cap or one whose
    /// bytes could not fit in what remains, before anything is allocated for them.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maximum">The largest admitted count.</param>
    /// <param name="count16">Whether the declared count is an unsigned 16-bit integer.</param>
    /// <returns>The count, or zero once a refusal has latched.</returns>
    public int ReadFittingBitCount(string field, int maximum, bool count16 = false) {
        var count = ReadCount(field: field, maximum: maximum, minimum: 0, count16: count16);

        if (!Failed && (((count + 7L) >> 3) > Remaining)) {
            Fail(
                detail: $"{field} declares {count} packed flags; {Remaining} bytes remain",
                refusal: WireRefusal.PayloadTruncated
            );
            return 0;
        }
        return count;
    }
    /// <summary>Reads one byte of packed flags, refusing a set bit at or above <paramref name="count"/>: an unused bit
    /// has one spelling, zero.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="count">How many low bits the byte carries, from 1 to 8.</param>
    /// <returns>The byte, or zero once a refusal has latched.</returns>
    public byte ReadBits(string field, int count) {
        var value = ReadByte();

        if ((count < 8) && ((value >> count) != 0)) {
            Fail(detail: $"{field} sets a bit above its {count} flags", refusal: WireRefusal.PayloadMalformed);
            return 0;
        }
        return value;
    }
    /// <summary>Reads one signed 64-bit value written by <see cref="WireWriter.WriteZigZag"/>: its zigzag fold as a
    /// minimal LEB128, refusing a padded or overlong spelling.</summary>
    /// <returns>The value, or zero once a refusal has latched.</returns>
    public long ReadZigZag() {
        if (Failed) {
            return 0L;
        }
        if (!Leb128.TryRead(data: m_bytes, maxBits: 64, offset: ref m_offset, requireMinimal: true, value: out var folded)) {
            Fail(detail: "a variable-width value is truncated or not minimally spelled", refusal: WireRefusal.PayloadMalformed);
            return 0L;
        }
        return folded.ZigZagDecode<long, ulong>();
    }
    /// <summary>Reads one non-negative count written by <see cref="WireWriter.WriteVarCount"/>: a minimal LEB128,
    /// refusing a padded or overlong spelling or a value above its cap.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maximum">The largest admitted value.</param>
    /// <returns>The value, or zero once a refusal has latched.</returns>
    public int ReadVarCount(string field, int maximum) {
        if (Failed) {
            return 0;
        }
        if (!Leb128.TryRead(data: m_bytes, maxBits: 32, offset: ref m_offset, requireMinimal: true, value: out var value)) {
            Fail(detail: $"{field} is truncated or not minimally spelled", refusal: WireRefusal.PayloadMalformed);
            return 0;
        }
        if (value > (ulong)Math.Max(val1: 0, val2: maximum)) {
            Fail(detail: $"{field} {value} exceeds {maximum}", refusal: WireRefusal.PayloadTooLarge);
            return 0;
        }
        return (int)value;
    }
    /// <summary>Reads one little-endian double-precision float. Presentation-only lanes carry it; simulation values
    /// never do.</summary>
    /// <returns>The value, or zero once a refusal has latched.</returns>
    public double ReadDouble() {
        var slice = Take(count: sizeof(double));

        return (slice.IsEmpty
            ? 0D
            : BinaryPrimitives.ReadDoubleLittleEndian(source: slice)
        );
    }
    /// <summary>Reads one presentation quaternion, refusing a non-finite lane. The exact mirror of
    /// <see cref="ReadFiniteVector"/> for the four-lane shape <see cref="WireWriter.WriteQuaternion"/> writes.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <returns>The value.</returns>
    public Quaternion ReadFiniteQuaternion(string field) {
        var x = ReadSingle();
        var y = ReadSingle();
        var z = ReadSingle();
        var w = ReadSingle();
        var value = new Quaternion(
            w: w,
            x: x,
            y: y,
            z: z
        );

        if (!VectorFunctions.IsFinite(rotation: value)) {
            Fail(
                detail: $"{field} is not finite",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        return value;
    }
    /// <summary>Reads one presentation vector, refusing a non-finite lane.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <returns>The value.</returns>
    public Vector3 ReadFiniteVector(string field) {
        var value = new Vector3(
            x: ReadSingle(),
            y: ReadSingle(),
            z: ReadSingle()
        );

        if (!VectorFunctions.IsFinite(vector: value)) {
            Fail(
                detail: $"{field} is not finite",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        return value;
    }
    /// <summary>Reads one fixed-point scalar.</summary>
    /// <returns>The value.</returns>
    public FixedQ4816 ReadFixed() => new(Value: ReadInt64());
    /// <summary>Reads one fixed-point quaternion.</summary>
    /// <returns>The value.</returns>
    public FixedQuaternion ReadFixedQuaternion() => new(
        X: ReadFixed(),
        Y: ReadFixed(),
        Z: ReadFixed(),
        W: ReadFixed()
    );
    /// <summary>Reads one fixed-point vector.</summary>
    /// <returns>The value.</returns>
    public FixedVector3 ReadFixedVector() => new(
        X: ReadFixed(),
        Y: ReadFixed(),
        Z: ReadFixed()
    );
    /// <summary>Reads one little-endian signed 32-bit integer.</summary>
    /// <returns>The value.</returns>
    public int ReadInt32() {
        var slice = Take(count: sizeof(int));

        return (slice.IsEmpty
            ? 0
            : BinaryPrimitives.ReadInt32LittleEndian(source: slice)
        );
    }
    /// <summary>Reads one little-endian signed 64-bit integer.</summary>
    /// <returns>The value.</returns>
    public long ReadInt64() {
        var slice = Take(count: sizeof(long));

        return (slice.IsEmpty
            ? 0L
            : BinaryPrimitives.ReadInt64LittleEndian(source: slice)
        );
    }
    /// <summary>Reads a nullable fixed-point scalar behind its presence bit.</summary>
    /// <returns>The value, or <see langword="null"/>.</returns>
    public FixedQ4816? ReadNullableFixed() =>
        (ReadBoolean()
            ? ReadFixed()
            : null
        );
    /// <summary>Reads a nullable UTF-8 string behind its presence bit.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maxBytes">The hard cap on the encoded byte count.</param>
    /// <returns>The string, or <see langword="null"/>.</returns>
    public string? ReadNullableString(string field, int maxBytes = WireLimits.MaxStringBytes) =>
        (ReadBoolean()
            ? ReadString(
                field: field,
                maxBytes: maxBytes
            )
            : null
        );
    /// <summary>Reads an optional value behind its presence bit, the exact mirror of
    /// <see cref="WireWriter.WriteOptional"/>.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="readValue">The reader of the value, called only when the presence bit is set.</param>
    /// <returns>The value, or <see langword="null"/> when the presence bit is clear.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="readValue"/> is <see langword="null"/>.</exception>
    public T? ReadOptional<T>(WireReadItem<T> readValue) where T : struct {
        ArgumentNullException.ThrowIfNull(argument: readValue);

        return (ReadBoolean()
            ? readValue(reader: ref this)
            : null
        );
    }
    /// <summary>Reads an optional reference behind its presence bit, the exact mirror of
    /// <see cref="WireWriter.WriteOptionalClass"/>.</summary>
    /// <typeparam name="T">The reference type.</typeparam>
    /// <param name="readValue">The reader of the value, called only when the presence bit is set.</param>
    /// <returns>The value, or <see langword="null"/> when the presence bit is clear.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="readValue"/> is <see langword="null"/>.</exception>
    public T? ReadOptionalClass<T>(WireReadItem<T> readValue) where T : class {
        ArgumentNullException.ThrowIfNull(argument: readValue);

        return (ReadBoolean()
            ? readValue(reader: ref this)
            : null
        );
    }
    /// <summary>Reads a required non-blank UTF-8 string.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maxBytes">The hard cap on the encoded byte count.</param>
    /// <returns>The string.</returns>
    public string ReadRequiredString(string field, int maxBytes = WireLimits.MaxStringBytes) {
        var value = ReadString(
            field: field,
            maxBytes: maxBytes
        );

        if (string.IsNullOrWhiteSpace(value: value)) {
            Fail(
                detail: $"{field} is required and carries no text",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        return value;
    }
    /// <summary>Reads a fixed-width run of bytes a fixed-size codec of another layer decodes, with no length prefix.</summary>
    /// <param name="count">The number of bytes.</param>
    /// <returns>The bytes, aliasing the reader's input; empty once a refusal has latched, which this latches when fewer
    /// than <paramref name="count"/> remain.</returns>
    public ReadOnlySpan<byte> ReadFixedBytes(int count) => Take(count: count);
    /// <summary>Reads whatever bytes remain, refusing a block larger than its cap.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maxBytes">The hard cap on the block.</param>
    /// <returns>The remaining bytes.</returns>
    public byte[] ReadRest(string field, int maxBytes) {
        if (Failed) {
            return [];
        }

        if (Remaining > maxBytes) {
            Fail(
                refusal: WireRefusal.PayloadTooLarge,
                detail: $"{field} carries {Remaining} bytes; cap is {maxBytes}"
            );

            return [];
        }

        return Take(count: Remaining).ToArray();
    }
    /// <summary>Reads one little-endian single-precision float. Presentation-only lanes (material color, blend
    /// seconds) carry float; simulation values never do.</summary>
    /// <returns>The value.</returns>
    public float ReadSingle() {
        var slice = Take(count: sizeof(float));

        return (slice.IsEmpty
            ? 0F
            : BinaryPrimitives.ReadSingleLittleEndian(source: slice)
        );
    }
    /// <summary>Reads one UTF-8 string carried behind a 16-bit byte-length prefix. The bytes are validated as UTF-8
    /// before they are decoded, so a malformed sequence is a <see cref="WireRefusal.PayloadMalformed"/> refusal and
    /// never an exception.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maxBytes">The hard cap on the encoded byte count.</param>
    /// <returns>The string, or empty once a refusal has latched.</returns>
    public string ReadString(string field, int maxBytes = WireLimits.MaxStringBytes) {
        var length = ((Take(count: sizeof(ushort)) is { IsEmpty: false } prefix)
            ? BinaryPrimitives.ReadUInt16LittleEndian(source: prefix)
            : 0
        );

        if (length > maxBytes) {
            Fail(
                detail: $"{field} declares {length} bytes; cap is {maxBytes}",
                refusal: WireRefusal.StringTooLong
            );

            return string.Empty;
        }

        var slice = Take(count: length);

        if (
            (length == 0) ||
            slice.IsEmpty
        ) {
            return string.Empty;
        }

        if (!Utf8.IsValid(value: slice)) {
            Fail(
                detail: $"{field} carries bytes that do not decode as UTF-8",
                refusal: WireRefusal.PayloadMalformed
            );

            return string.Empty;
        }

        return Encoding.UTF8.GetString(bytes: slice);
    }
    /// <summary>Reads one string <see cref="WireWriter.WriteUtf16String"/> wrote: its UTF-16 code units exactly,
    /// isolated surrogates included.</summary>
    /// <param name="field">The field name used in the refusal narration.</param>
    /// <param name="maxBytes">The hard cap on the encoded byte count.</param>
    /// <returns>The string, or empty once a refusal has latched.</returns>
    public string ReadUtf16String(string field, int maxBytes) {
        var length = ReadInt32();

        if (!Failed && ((length < 0) || (length > maxBytes) || ((length & 1) != 0))) {
            Fail(detail: $"{field} declares {length} bytes, not a whole number of UTF-16 code units within its {maxBytes}-byte cap", refusal: WireRefusal.PayloadMalformed);
        }
        if (Failed || (length == 0)) { return string.Empty; }

        var slice = Take(count: length);

        if (slice.IsEmpty) { return string.Empty; }
        if (BitConverter.IsLittleEndian) { return new string(value: MemoryMarshal.Cast<byte, char>(span: slice)); }

        var characters = new char[(length / sizeof(char))];

        for (var index = 0; (index < characters.Length); index++) {
            characters[index] = ((char)BinaryPrimitives.ReadUInt16LittleEndian(source: slice[(index * sizeof(char))..]));
        }
        return new string(value: characters);
    }
    /// <summary>Reads one signed byte.</summary>
    /// <returns>The value, or zero once a refusal has latched.</returns>
    public sbyte ReadSByte() => unchecked((sbyte)ReadByte());
    /// <summary>Reads one little-endian signed 16-bit integer.</summary>
    /// <returns>The value, or zero once a refusal has latched.</returns>
    public short ReadInt16() => unchecked((short)ReadUInt16());
    /// <summary>Reads one little-endian unsigned 16-bit integer.</summary>
    /// <returns>The value, or zero once a refusal has latched.</returns>
    public ushort ReadUInt16() {
        var slice = Take(count: sizeof(ushort));

        return (slice.IsEmpty
            ? (ushort)0
            : BinaryPrimitives.ReadUInt16LittleEndian(source: slice)
        );
    }
    /// <summary>Reads one unsigned 128-bit integer as two little-endian 64-bit halves, low half first — the exact
    /// mirror of <see cref="WireWriter.WriteUInt128"/>.</summary>
    /// <returns>The value, or zero once a refusal has latched.</returns>
    public UInt128 ReadUInt128() {
        var low = ReadUInt64();
        var high = ReadUInt64();

        return new UInt128(
            lower: low,
            upper: high
        );
    }
    /// <summary>Reads one little-endian unsigned 32-bit integer.</summary>
    /// <returns>The value.</returns>
    public uint ReadUInt32() {
        var slice = Take(count: sizeof(uint));

        return (slice.IsEmpty
            ? 0U
            : BinaryPrimitives.ReadUInt32LittleEndian(source: slice)
        );
    }
    /// <summary>Reads one little-endian unsigned 64-bit integer.</summary>
    /// <returns>The value.</returns>
    public ulong ReadUInt64() {
        var slice = Take(count: sizeof(ulong));

        return (slice.IsEmpty
            ? 0UL
            : BinaryPrimitives.ReadUInt64LittleEndian(source: slice)
        );
    }
    /// <summary>Completes the read: succeeds only when nothing refused and nothing is left over.</summary>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the payload decoded exactly.</returns>
    public bool TryFinish(out WireFailure failure) {
        if (
            !Failed &&
            (Remaining != 0)
        ) {
            Fail(
                refusal: WireRefusal.PayloadTrailingBytes,
                detail: $"{Remaining} bytes follow the canonical leaf"
            );
        }

        failure = m_failure;

        return !Failed;
    }
}
/// <summary>The representation bounds every wire reader and writer shares.</summary>
public static class WireLimits {
    /// <summary>The hard cap on a serialized world document carried inside one message: the most a reader allocates
    /// for one on an untrusted peer's word. A whole definition travels as one message, so a world whose compact
    /// document passes this cannot be handed to a peer at all.</summary>
    public const int MaxDocumentBytes = ((64 * 1024) * 1024);
    /// <summary>The default hard cap on one length-prefixed string's encoded bytes. Every wire string in this
    /// repository is a name, an authority spelling, or a refusal sentence.</summary>
    public const int MaxStringBytes = (16 * 1024);
}
/// <summary>A growable little-endian writer producing one canonical leaf. It is the exact mirror of
/// <see cref="WireReader"/>; an encoder and its decoder are read side by side. The buffer and the scalar encodings
/// are <see cref="LittleEndianWriter"/>'s; this adds the wire's framed forms (counted arrays, length-prefixed blocks
/// and strings, presence-bit optionals, fixed-point and presentation values). The written bytes are reachable two
/// ways: <see cref="LittleEndianWriter.ToArray"/> copies them out for anything stored or queued, and
/// <see cref="LittleEndianWriter.WrittenMemory"/> / <see cref="LittleEndianWriter.WrittenSpan"/> alias the writer's own
/// buffer for immediate consumption, such as handing to <see cref="WireFrame.WriteAsync"/>.</summary>
public sealed class WireWriter : LittleEndianWriter {
    /// <summary>Initializes a writer.</summary>
    /// <param name="capacity">The initial buffer size. The default holds a typical signed peer message without a
    /// resize.</param>
    public WireWriter(int capacity = 512) : base(capacity: Math.Max(
        val1: capacity,
        val2: 16
    )) { }

    /// <summary>Writes one little-endian signed 16-bit integer.</summary>
    /// <param name="value">The value.</param>
    public void WriteInt16(short value) => WriteUInt16(unchecked((ushort)value));

    /// <summary>Writes a declared-count array: the 32-bit count, then each item through
    /// <paramref name="writeItem"/>.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The elements, in wire order.</param>
    /// <param name="writeItem">The writer of one element.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> or <paramref name="writeItem"/> is
    /// <see langword="null"/>.</exception>
    public void WriteArray<T>(IReadOnlyList<T> items, Action<WireWriter, T> writeItem) {
        ArgumentNullException.ThrowIfNull(argument: items);
        ArgumentNullException.ThrowIfNull(argument: writeItem);

        // An array or a list is walked as a span: reading either through the interface costs two interface calls an
        // item, which is most of what a mostly-empty fixed-size array costs to write.
        if (items is T[] array) {
            WriteItems(items: new ReadOnlySpan<T>(array: array), writeItem: writeItem);

            return;
        }
        if (items is List<T> list) {
            WriteItems(items: CollectionsMarshal.AsSpan(list: list), writeItem: writeItem);

            return;
        }

        WriteArrayCount(count: items.Count);

        // Indexed, never enumerated: an interface enumerator allocates on every call.
        for (var index = 0; (index < items.Count); index++) {
            writeItem(
                this,
                items[index]
            );
        }
    }
    /// <summary>Writes a declared-count array from a span: the 32-bit count, then each item through
    /// <paramref name="writeItem"/>, the same bytes <see cref="WriteArray"/> writes for the same items.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The elements, in wire order.</param>
    /// <param name="writeItem">The writer of one element; it must not change the collection the span views.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writeItem"/> is <see langword="null"/>.</exception>
    public void WriteItems<T>(ReadOnlySpan<T> items, Action<WireWriter, T> writeItem) {
        ArgumentNullException.ThrowIfNull(argument: writeItem);

        WriteArrayCount(count: items.Length);
        foreach (var item in items) {
            writeItem(
                this,
                item
            );
        }
    }
    /// <summary>Writes contiguous booleans in wire order, each as the single 0/1 byte <see cref="LittleEndianWriter.WriteBoolean"/>
    /// writes, without a count prefix.</summary>
    /// <param name="values">The values.</param>
    public void WriteBooleans(ReadOnlySpan<bool> values) {
        var bytes = Reserve(count: values.Length);

        for (var index = 0; (index < values.Length); index++) {
            bytes[index] = ((byte)(values[index] ? 1 : 0));
        }
    }
    /// <summary>Writes a declared-count array's count alone, for a caller that then writes exactly that many items
    /// itself in the form <see cref="WriteArray"/> would.</summary>
    /// <param name="count">The item count.</param>
    public void WriteArrayCount(int count) => WriteInt32(value: count);
    /// <summary>Writes a length-prefixed byte block.</summary>
    /// <param name="value">The block.</param>
    public void WriteBlock(ReadOnlySpan<byte> value) {
        WriteInt32(value: value.Length);
        WriteBytes(value: value);
    }
    /// <summary>Opens a length-prefixed block whose bytes are written in place after it, the same bytes
    /// <see cref="WriteBlock"/> writes for them: a leaf encodes once, into this writer, rather than into an array the
    /// block then copies.</summary>
    /// <returns>The block's start, which <see cref="EndBlock"/> takes.</returns>
    public int BeginBlock() {
        var start = Length;

        WriteInt32(value: 0);
        return start;
    }
    /// <summary>Closes a block <see cref="BeginBlock"/> opened, writing its length.</summary>
    /// <param name="start">The block's start.</param>
    public void EndBlock(int start) => PatchInt32(offset: start, value: (Length - start - sizeof(int)));
    /// <summary>Writes one fixed-point scalar.</summary>
    /// <param name="value">The value.</param>
    public void WriteFixed(FixedQ4816 value) => WriteInt64(value: value.Value);
    /// <summary>Writes one fixed-point quaternion.</summary>
    /// <param name="value">The value.</param>
    public void WriteFixedQuaternion(FixedQuaternion value) {
        WriteFixed(value: value.X);
        WriteFixed(value: value.Y);
        WriteFixed(value: value.Z);
        WriteFixed(value: value.W);
    }
    /// <summary>Writes one fixed-point vector.</summary>
    /// <param name="value">The value.</param>
    public void WriteFixedVector(FixedVector3 value) {
        WriteFixed(value: value.X);
        WriteFixed(value: value.Y);
        WriteFixed(value: value.Z);
    }
    /// <summary>Writes contiguous signed 64-bit lanes in wire order, without a count prefix.</summary>
    /// <param name="values">The lanes.</param>
    public void WriteInt64s(ReadOnlySpan<long> values) {
        var bytes = Reserve(count: checked((values.Length * sizeof(long))));

        if (BitConverter.IsLittleEndian) {
            MemoryMarshal.AsBytes(span: values).CopyTo(destination: bytes);
        } else {
            for (var index = 0; (index < values.Length); index++) {
                BinaryPrimitives.WriteInt64LittleEndian(destination: bytes.Slice(length: sizeof(long), start: (index * sizeof(long))), value: values[index]);
            }
        }
    }
    /// <summary>Writes a nullable fixed-point scalar behind its presence bit.</summary>
    /// <param name="value">The value.</param>
    public void WriteNullableFixed(FixedQ4816? value) {
        WriteBoolean(value: value.HasValue);

        if (value is { } present) {
            WriteFixed(value: present);
        }
    }
    /// <summary>Writes a nullable string behind its presence bit.</summary>
    /// <param name="value">The value.</param>
    public void WriteNullableString(string? value) {
        WriteBoolean(value: (value is not null));

        if (value is not null) {
            WriteString(value: value);
        }
    }
    /// <summary>Writes an optional value behind its presence bit: the bit alone for <see langword="null"/>, the bit
    /// then the value through <paramref name="writeValue"/> otherwise.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    /// <param name="writeValue">The writer of a present value.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writeValue"/> is <see langword="null"/>.</exception>
    public void WriteOptional<T>(T? value, Action<WireWriter, T> writeValue) where T : struct {
        ArgumentNullException.ThrowIfNull(argument: writeValue);

        WriteBoolean(value: value.HasValue);

        if (value is { } present) {
            writeValue(
                this,
                present
            );
        }
    }
    /// <summary>Writes an optional reference behind its presence bit: the bit alone for <see langword="null"/>, the
    /// bit then the value through <paramref name="writeValue"/> otherwise.</summary>
    /// <typeparam name="T">The reference type.</typeparam>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    /// <param name="writeValue">The writer of a present value.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writeValue"/> is <see langword="null"/>.</exception>
    public void WriteOptionalClass<T>(T? value, Action<WireWriter, T> writeValue) where T : class {
        ArgumentNullException.ThrowIfNull(argument: writeValue);

        WriteBoolean(value: (value is not null));

        if (value is not null) {
            writeValue(
                this,
                value
            );
        }
    }
    /// <summary>Writes one presentation quaternion.</summary>
    /// <param name="value">The value.</param>
    public void WriteQuaternion(Quaternion value) {
        WriteSingle(value: value.X);
        WriteSingle(value: value.Y);
        WriteSingle(value: value.Z);
        WriteSingle(value: value.W);
    }
    /// <summary>Writes one UTF-8 string behind a 16-bit byte-length prefix, encoding straight into the buffer with
    /// no temporary array. The cap is a caller bug, not a peer refusal — every wire string in this repository is a
    /// name, an authority spelling, or a refusal sentence — so it throws rather than latching.</summary>
    /// <param name="value">The value; <see langword="null"/> writes an empty string.</param>
    /// <exception cref="ArgumentException">The encoded string exceeds <see cref="WireLimits.MaxStringBytes"/>.</exception>
    public void WriteString(string? value) {
        var text = (value ?? string.Empty);
        var byteCount = Encoding.UTF8.GetByteCount(s: text);

        if (byteCount > WireLimits.MaxStringBytes) {
            throw new ArgumentException(
                message: $"a wire string of {byteCount} bytes exceeds the {WireLimits.MaxStringBytes}-byte field cap",
                paramName: nameof(value)
            );
        }

        // The prefix is reserved before the payload span is taken: Reserve may resize, and a span taken across a
        // resize would point at the buffer that was just abandoned.
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: Reserve(count: sizeof(ushort)),
            value: ((ushort)byteCount)
        );
        _ = Encoding.UTF8.GetBytes(
            bytes: Reserve(count: byteCount),
            chars: text
        );
    }
    /// <summary>Writes one string as its UTF-16 code units, little-endian, behind a 32-bit byte-length prefix: the form
    /// for text that may hold an isolated surrogate, which UTF-8 cannot carry, so the value reads back exactly.</summary>
    /// <param name="value">The value; <see langword="null"/> writes an empty string.</param>
    public void WriteUtf16String(string? value) {
        var text = (value ?? string.Empty).AsSpan();
        var byteCount = checked(text.Length * sizeof(char));

        WriteInt32(value: byteCount);
        var bytes = Reserve(count: byteCount);

        for (var index = 0; (index < text.Length); index++) {
            BinaryPrimitives.WriteUInt16LittleEndian(destination: bytes[(index * sizeof(char))..], value: text[index]);
        }
    }
    /// <summary>Writes one unsigned 128-bit integer as two little-endian 64-bit halves, low half first. Both halves
    /// are written explicitly: a single 64-bit lane would drop every bit above 63.</summary>
    /// <param name="value">The value.</param>
    public void WriteUInt128(UInt128 value) {
        WriteUInt64(value: ((ulong)value));
        WriteUInt64(value: ((ulong)(value >> 64)));
    }
    /// <summary>Writes one signed 64-bit value at a width that grows with its magnitude: its zigzag fold, so small
    /// values of either sign are small, as a minimal LEB128 (<see cref="WireReader.ReadZigZag"/>). An exact difference
    /// travels in this form.</summary>
    /// <param name="value">The value.</param>
    [SkipLocalsInit]
    public void WriteZigZag(long value) {
        Span<byte> spelling = stackalloc byte[Leb128.MaxByteCount];

        WriteBytes(value: spelling[..Leb128.Write(destination: spelling, value: value.ZigZagEncode<long, ulong>())]);
    }
    /// <summary>Writes one non-negative count or index at a width that grows with its magnitude: a minimal LEB128
    /// (<see cref="WireReader.ReadVarCount"/>), one byte below 128.</summary>
    /// <param name="value">The value, zero or more.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative.</exception>
    [SkipLocalsInit]
    public void WriteVarCount(int value) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: value);
        Span<byte> spelling = stackalloc byte[Leb128.MaxByteCount];

        WriteBytes(value: spelling[..Leb128.Write(destination: spelling, value: (ulong)value)]);
    }
    /// <summary>Writes one presentation vector.</summary>
    /// <param name="value">The value.</param>
    public void WriteVector(Vector3 value) {
        WriteSingle(value: value.X);
        WriteSingle(value: value.Y);
        WriteSingle(value: value.Z);
    }
}
/// <summary>One frame read off a stream: the kind and body, or the named reason there is none.</summary>
/// <param name="Kind">The frame's kind byte.</param>
/// <param name="Body">The frame body, excluding the prefix and kind byte. It is a slice over the frame's own read
/// buffer, not a copy; that buffer is allocated fresh per frame and never reused, so the slice is safe to keep for as
/// long as the caller likes. Empty when <see cref="Ok"/> is <see langword="false"/>.</param>
/// <param name="Failure">The named refusal when <see cref="Ok"/> is <see langword="false"/>.</param>
public readonly record struct WireFrameRead(byte Kind, ReadOnlyMemory<byte> Body, WireFailure Failure) {
    /// <summary>Gets a value indicating whether a frame was read.</summary>
    public bool Ok => !Failure.IsRefusal;

    /// <summary>Creates a refused read.</summary>
    /// <param name="refusal">The refusal name.</param>
    /// <param name="detail">The refusal detail.</param>
    /// <returns>The refused read.</returns>
    public static WireFrameRead Refused(WireRefusal refusal, string detail) =>
        new(
            Kind: 0,
            Body: ReadOnlyMemory<byte>.Empty,
            Failure: new WireFailure(
                Detail: detail,
                Refusal: refusal
            )
        );
}
/// <summary>The one framing discipline every socket shares: <c>[u32 following][u8 kind][payload]</c>,
/// little-endian, where <c>following</c> counts the kind byte plus the payload and never its own prefix — the exact
/// grammar <see cref="FrameCodec"/> already defines for submissions. A reader is given the cap its caller
/// admits, so an oversized length is refused by name before anything is allocated for it.</summary>
public static class WireFrame {
    /// <summary>The fixed prefix size (length prefix plus kind byte).</summary>
    public const int PrefixBytes = FrameCodec.PrefixBytes;

    /// <summary><see cref="TryReadPrefixedBodyAsync"/>'s outcome — which head step the read stopped at, so each
    /// caller can spell out its own refusal wording (or, for <see cref="PrefixEof"/>, a silent close) from a stable
    /// discriminant rather than re-deriving it from <c>Following</c>/body-length arithmetic.</summary>
    internal enum PrefixedBodyOutcome {
        /// <summary>The prefix and following bytes both arrived; <c>Following</c>/<c>Body</c> are populated.</summary>
        Ok,
        /// <summary>The peer disconnected before the 4-byte length prefix completed — a clean close, never a
        /// mid-frame truncation.</summary>
        PrefixEof,
        /// <summary>The declared length exceeds the caller's cap; <c>Following</c> carries the declared value.</summary>
        OverCap,
        /// <summary>The peer disconnected after declaring a length but before the following bytes completed.</summary>
        BodyEof,
    }

    /// <summary>Reads the <c>[u32 following-length][following bytes]</c> head shared by every stream reader on this
    /// grammar: an exact little-endian length prefix, an over-cap refusal, then exactly <c>Following</c> more bytes
    /// (skipped when it is zero). What counts as an EOF-before-any-frame vs. a truncated frame, what the cap itself
    /// is, and what a zero length or an over-cap length means to the caller are read-head-adjacent but
    /// caller-specific policy — this reads only the length and the bytes it declares.</summary>
    /// <remarks>
    /// The over-cap check runs BEFORE the body buffer is allocated, and that ordering is an invariant: the consumers
    /// of this head admit caps of 16 MiB and 32 MiB, so an attacker-declared length may cost at most the cap, never
    /// the four-byte prefix's full range. The prefix itself is read into a pooled scratch array, sliced to exactly
    /// <c>sizeof(uint)</c> because <see cref="HandshakeWireFormat.TryReadExactAsync"/> fills the whole memory it is
    /// given and a rented array is at least 16 bytes. Exactly one buffer of <paramref name="leadingBytes"/> plus
    /// <c>Following</c> bytes is allocated per frame and never reused, which is what lets a caller hand slices of it
    /// out (<see cref="WireFrameRead.Body"/>) without a copy.
    /// </remarks>
    /// <param name="stream">The connection stream.</param>
    /// <param name="cap">The hard cap on the declared length, already reduced for any prefix bytes the caller does
    /// not count against it.</param>
    /// <param name="leadingBytes">The count of bytes left unwritten at the front of the returned buffer for the caller
    /// to back-patch (four for a caller that keeps the length prefix in its buffer; zero otherwise). The body is read
    /// into the buffer from this offset.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The outcome, the declared length (valid whenever the outcome is not <see cref="PrefixedBodyOutcome.PrefixEof"/>),
    /// and the buffer (populated only on <see cref="PrefixedBodyOutcome.Ok"/>): <paramref name="leadingBytes"/>
    /// untouched bytes, then the following bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="leadingBytes"/> is negative.</exception>
    internal static async Task<(PrefixedBodyOutcome Outcome, uint Following, byte[] Body)> TryReadPrefixedBodyAsync(Stream stream, uint cap, int leadingBytes, CancellationToken ct) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: leadingBytes);

        uint following;
        var scratch = ArrayPool<byte>.Shared.Rent(minimumLength: sizeof(uint));

        try {
            if (!await HandshakeWireFormat.TryReadExactAsync(
                buffer: scratch.AsMemory(
                    length: sizeof(uint),
                    start: 0
                ),
                ct: ct,
                stream: stream
            ).ConfigureAwait(continueOnCapturedContext: false)) {
                return (PrefixedBodyOutcome.PrefixEof, 0, []);
            }

            following = BinaryPrimitives.ReadUInt32LittleEndian(source: scratch);
        } finally {
            ArrayPool<byte>.Shared.Return(array: scratch);
        }

        if (following > cap) {
            return (PrefixedBodyOutcome.OverCap, following, []);
        }

        var buffer = new byte[checked((leadingBytes + ((int)following)))];

        if (
            (following > 0) &&
            !await HandshakeWireFormat.TryReadExactAsync(
            buffer: buffer.AsMemory(start: leadingBytes),
            ct: ct,
            stream: stream
        ).ConfigureAwait(continueOnCapturedContext: false)
        ) {
            return (PrefixedBodyOutcome.BodyEof, following, []);
        }

        return (PrefixedBodyOutcome.Ok, following, buffer);
    }

    /// <summary>Reads exactly one frame. The returned <see cref="WireFrameRead.Body"/> is a slice over the frame's
    /// own freshly allocated buffer, never a copy; an over-cap length is refused by name before that buffer exists.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="maxFrameBytes">The hard cap on prefix plus body bytes.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The frame, or a named refusal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    public static async Task<WireFrameRead> ReadAsync(Stream stream, int maxFrameBytes, CancellationToken ct) {
        ArgumentNullException.ThrowIfNull(argument: stream);

        var cap = ((uint)Math.Max(
            val1: 0,
            val2: (maxFrameBytes - sizeof(uint))
        ));

        var (outcome, following, frame) = await TryReadPrefixedBodyAsync(
            cap: cap,
            ct: ct,
            leadingBytes: 0,
            stream: stream
        ).ConfigureAwait(continueOnCapturedContext: false);

        switch (outcome) {
            case PrefixedBodyOutcome.PrefixEof:
                return WireFrameRead.Refused(
                    detail: "the peer closed before a frame prefix arrived",
                    refusal: WireRefusal.ConnectionClosed
                );
            case PrefixedBodyOutcome.OverCap:
                return WireFrameRead.Refused(
                    detail: $"prefix declares {following} following bytes; the admitted range is 1..{cap}",
                    refusal: WireRefusal.FrameLengthInvalid
                );
            case PrefixedBodyOutcome.BodyEof:
                return WireFrameRead.Refused(
                    detail: $"the peer closed inside a {following}-byte frame",
                    refusal: WireRefusal.ConnectionClosed
                );
        }

        if (following < sizeof(byte)) {
            return WireFrameRead.Refused(
                detail: $"prefix declares {following} following bytes; the admitted range is 1..{cap}",
                refusal: WireRefusal.FrameLengthInvalid
            );
        }

        return new WireFrameRead(
            Kind: frame[0],
            Body: frame.AsMemory(start: 1),
            Failure: default
        );
    }
    /// <summary>Writes one framed kind/body pair and flushes it: one joined buffer (<see cref="FrameCodec.Join"/>),
    /// one write, one flush. The body is consumed before this returns, so a <see cref="LittleEndianWriter.WrittenMemory"/>
    /// may be passed directly without copying it out first.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="kind">The frame kind.</param>
    /// <param name="body">The frame body.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The write task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    public static async Task WriteAsync(Stream stream, byte kind, ReadOnlyMemory<byte> body, CancellationToken ct) {
        ArgumentNullException.ThrowIfNull(argument: stream);

        var frame = FrameCodec.Join(
            kind: kind,
            payload: body.Span
        );

        await stream.WriteAsync(
            buffer: frame,
            cancellationToken: ct
        ).ConfigureAwait(continueOnCapturedContext: false);
        await stream.FlushAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false);
    }
}
