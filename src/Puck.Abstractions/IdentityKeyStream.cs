using Puck.Maths;

namespace Puck.Abstractions;

/// <summary>
/// A write-only stream that feeds every byte written into a running <see cref="IdentityKeyBuilder"/> key and, when it
/// has one, passes the bytes on to an inner stream, so a writer keys what it produces without an entry-sized staging
/// buffer. The inner stream stays open and owned by the caller.
/// </summary>
/// <param name="inner">The stream the bytes are also written to, or <see langword="null"/> to key them and keep none.</param>
public sealed class IdentityKeyStream(Stream? inner = null) : DigestingStream(inner: inner) {
    private readonly IdentityKeyBuilder m_key = new();

    /// <summary>Gets the key of every byte written so far.</summary>
    /// <returns>The <see cref="IdentityKeyBuilder.SizeInBytes"/>-byte key, big-endian.</returns>
    public byte[] Key() {
        var key = new byte[IdentityKeyBuilder.SizeInBytes];

        m_key.KeyTo(destination: key);

        return key;
    }
    /// <inheritdoc/>
    protected override void Append(ReadOnlySpan<byte> bytes) => m_key.Append(content: bytes);
}
