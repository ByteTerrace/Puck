using System.Buffers;
using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Maths;

/// <summary>
/// Builds a 128-bit persisted identity: a cache key, a content address a store derives again on a miss, a bake or
/// artifact identity. It streams with <see cref="XxHash128"/>, so an input that arrives in pieces (a file, a list of
/// parts, a text built a chunk at a time) is hashed without joining it.
/// </summary>
/// <remarks>
/// <para>
/// The key identifies and detects accidental damage; it does not resist an adversary who chooses colliding inputs, so a
/// signature, an attestation, a private-draw HMAC or a release's integrity stays SHA-256 or HMAC. A probe or replay
/// hash that stays in the process is <see cref="ProbeHash"/>. A part that must not run into its neighbour is appended
/// with <see cref="AppendFramed(ReadOnlySpan{byte})"/> or <see cref="AppendFramed(ReadOnlySpan{char})"/>, which prefix
/// its length; plain appends concatenate.
/// </para>
/// <para>
/// Text is hashed as its UTF-8 bytes, a bounded chunk at a time, so the key of a text equals the key of its encoding and
/// no array of the whole text is built.
/// </para>
/// </remarks>
public sealed class IdentityKeyBuilder : IByteSink {
    /// <summary>The length, in bytes, of a key.</summary>
    public const int SizeInBytes = 16;
    /// <summary>The length, in characters, of a key written as lowercase hexadecimal digits.</summary>
    public const int HexLength = (2 * SizeInBytes);

    private const int StackBytes = 512;
    // The bytes one chunk of a longer text is encoded into before it is hashed.
    private const int ChunkBytes = (64 << 10);

    private readonly XxHash128 m_hash = new();

    /// <summary>Gets the 128-bit key of bytes in one call.</summary>
    /// <param name="content">The bytes to hash.</param>
    /// <returns>The key.</returns>
    public static UInt128 Of(ReadOnlySpan<byte> content) =>
        XxHash128.HashToUInt128(source: content);
    /// <summary>Writes the key of bytes in one call, as a builder that appended only them writes it
    /// (<see cref="KeyTo(Span{byte})"/>).</summary>
    /// <param name="content">The bytes to hash.</param>
    /// <param name="destination">The destination, at least <see cref="SizeInBytes"/> bytes long; written most significant byte first.</param>
    public static void KeyTo(ReadOnlySpan<byte> content, Span<byte> destination) =>
        BinaryPrimitives.WriteUInt128BigEndian(destination: destination, value: Of(content: content));
    /// <summary>Gets the key of bytes as <see cref="HexLength"/> lowercase hexadecimal digits.</summary>
    /// <param name="content">The bytes to hash.</param>
    /// <returns>The hexadecimal key.</returns>
    public static string HexOf(ReadOnlySpan<byte> content) =>
        Hex(key: Of(content: content));
    /// <summary>Gets the key of a stream's remaining bytes as <see cref="HexLength"/> lowercase hexadecimal digits.</summary>
    /// <param name="content">The stream to hash, read from its current position to its end.</param>
    /// <returns>The hexadecimal key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    public static string HexOf(Stream content) {
        ArgumentNullException.ThrowIfNull(argument: content);

        var builder = new IdentityKeyBuilder();

        builder.Append(content: content);

        return builder.Hex();
    }
    /// <summary>Gets the key of text's UTF-8 bytes as <see cref="HexLength"/> lowercase hexadecimal digits.</summary>
    /// <param name="text">The text to hash.</param>
    /// <returns>The hexadecimal key.</returns>
    public static string HexOfText(ReadOnlySpan<char> text) {
        var builder = new IdentityKeyBuilder();

        builder.Append(text: text);

        return builder.Hex();
    }
    /// <summary>Gets the key of the UTF-8 bytes of a <see cref="StringBuilder"/>'s text as <see cref="HexLength"/>
    /// lowercase hexadecimal digits, hashed chunk by chunk.</summary>
    /// <param name="text">The text to hash.</param>
    /// <returns>The hexadecimal key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static string HexOfText(StringBuilder text) {
        var builder = new IdentityKeyBuilder();

        builder.Append(text: text);

        return builder.Hex();
    }
    /// <summary>Writes a key as <see cref="HexLength"/> lowercase hexadecimal digits.</summary>
    /// <param name="key">The key to write.</param>
    /// <returns>The hexadecimal text, most significant digit first.</returns>
    public static string Hex(UInt128 key) =>
        key.ToString(format: "x32");

    /// <summary>Appends bytes to the key.</summary>
    /// <param name="content">The bytes to append.</param>
    public void Append(ReadOnlySpan<byte> content) =>
        m_hash.Append(source: content);
    /// <summary>Appends a stream's remaining bytes to the key.</summary>
    /// <param name="content">The stream to read from its current position to its end.</param>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    public void Append(Stream content) {
        ArgumentNullException.ThrowIfNull(argument: content);
        m_hash.Append(stream: content);
    }
    /// <summary>Appends 32-bit words as their little-endian bytes, so the key of a word buffer is the same on every host.</summary>
    /// <param name="words">The words to append.</param>
    public void Append(ReadOnlySpan<uint> words) {
        if (BitConverter.IsLittleEndian) {
            m_hash.Append(source: MemoryMarshal.AsBytes(span: words));

            return;
        }

        Span<byte> bytes = stackalloc byte[sizeof(uint)];

        foreach (var word in words) {
            BinaryPrimitives.WriteUInt32LittleEndian(destination: bytes, value: word);
            m_hash.Append(source: bytes);
        }
    }
    /// <summary>Appends a 64-bit value as its eight little-endian bytes.</summary>
    /// <param name="value">The value to append.</param>
    public void Append(ulong value) {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];

        BinaryPrimitives.WriteUInt64LittleEndian(destination: bytes, value: value);
        m_hash.Append(source: bytes);
    }
    /// <summary>Appends a signed 64-bit value as its eight little-endian bytes.</summary>
    /// <param name="value">The value to append.</param>
    public void Append(long value) =>
        Append(value: unchecked((ulong)value));
    /// <summary>Appends text as its UTF-8 bytes, a bounded chunk at a time.</summary>
    /// <param name="text">The text to append.</param>
    public void Append(ReadOnlySpan<char> text) {
        // A UTF-16 unit is at most three UTF-8 bytes, so a short text is known to fit the stack without being counted.
        if ((3L * text.Length) <= StackBytes) {
            Span<byte> bytes = stackalloc byte[StackBytes];

            m_hash.Append(source: bytes[..Encoding.UTF8.GetBytes(bytes: bytes, chars: text)]);

            return;
        }

        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: ChunkBytes);

        try {
            Utf8Chunks.Append(sink: this, chars: text, encoder: Encoding.UTF8.GetEncoder(), buffer: rented, flush: true);
        } finally {
            ArrayPool<byte>.Shared.Return(array: rented);
        }
    }
    /// <summary>Appends the text a <see cref="StringBuilder"/> holds as its UTF-8 bytes, chunk by chunk, so no string of
    /// the whole text is built. The key equals the one <see cref="Append(ReadOnlySpan{char})"/> gives for the text joined,
    /// including a surrogate pair split across two chunks.</summary>
    /// <param name="text">The text to append.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public void Append(StringBuilder text) {
        ArgumentNullException.ThrowIfNull(argument: text);

        var encoder = Encoding.UTF8.GetEncoder();
        Span<byte> buffer = stackalloc byte[StackBytes];

        foreach (var chunk in text.GetChunks()) {
            Utf8Chunks.Append(sink: this, chars: chunk.Span, encoder: encoder, buffer: buffer, flush: false);
        }
        Utf8Chunks.Append(sink: this, chars: default, encoder: encoder, buffer: buffer, flush: true);
    }
    /// <summary>Appends a part's length, then its bytes, so no two different part lists key alike.</summary>
    /// <param name="content">The bytes of the part.</param>
    public void AppendFramed(ReadOnlySpan<byte> content) {
        Append(value: ((long)content.Length));
        Append(content: content);
    }
    /// <summary>Appends a text part's UTF-16 length, then its UTF-8 bytes, so no two different part lists key alike.</summary>
    /// <param name="text">The text of the part.</param>
    public void AppendFramed(ReadOnlySpan<char> text) {
        Append(value: ((long)text.Length));
        Append(text: text);
    }
    /// <summary>Gets the key of everything appended so far; later appends extend the same key.</summary>
    /// <returns>The key.</returns>
    public UInt128 Key() =>
        m_hash.GetCurrentHashAsUInt128();

    /// <summary>Returns the current key and clears the builder for a new message.</summary>
    /// <returns>The key of the completed message.</returns>
    public UInt128 KeyAndReset() {
        var key = Key();

        m_hash.Reset();
        return key;
    }
    /// <summary>Gets the key of everything appended so far as <see cref="HexLength"/> lowercase hexadecimal digits.</summary>
    /// <returns>The hexadecimal key.</returns>
    public string Hex() =>
        Hex(key: Key());
    /// <summary>Writes the key of everything appended so far.</summary>
    /// <param name="destination">The destination, at least <see cref="SizeInBytes"/> bytes long; written most significant byte first.</param>
    public void KeyTo(Span<byte> destination) =>
        BinaryPrimitives.WriteUInt128BigEndian(destination: destination, value: Key());
}
