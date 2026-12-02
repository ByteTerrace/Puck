namespace Puck.Maths;

/// <summary>A destination that takes bytes a piece at a time, such as a running hash.</summary>
public interface IByteSink {
    /// <summary>Takes the next bytes of the message.</summary>
    /// <param name="content">The bytes to take.</param>
    void Append(ReadOnlySpan<byte> content);
}

/// <summary>
/// Encodes text as UTF-8 into a bounded buffer and hands each filled piece to a <see cref="IByteSink"/>, so a hash over
/// a long text or a <see cref="System.Text.StringBuilder"/> never stands a byte array of the whole text in memory.
/// </summary>
public static class Utf8Chunks {
    /// <summary>Encodes characters a buffer at a time into a sink.</summary>
    /// <typeparam name="TSink">The sink type; a struct sink is used without boxing.</typeparam>
    /// <param name="sink">The sink that takes each filled piece of the buffer.</param>
    /// <param name="chars">The characters to encode; a surrogate pair split between two calls is carried by <paramref name="encoder"/>.</param>
    /// <param name="encoder">The encoder that carries state between calls of one message.</param>
    /// <param name="buffer">The scratch bytes each piece is encoded into; at least four bytes long.</param>
    /// <param name="flush"><see langword="true"/> on the last call of a message, which ends a pending surrogate.</param>
    public static void Append<TSink>(TSink sink, ReadOnlySpan<char> chars, System.Text.Encoder encoder, Span<byte> buffer, bool flush) where TSink : IByteSink {
        bool completed;

        do {
            encoder.Convert(
                bytes: buffer,
                bytesUsed: out var bytesUsed,
                chars: chars,
                charsUsed: out var charsUsed,
                completed: out completed,
                flush: flush
            );
            sink.Append(content: buffer[..bytesUsed]);
            chars = chars[charsUsed..];
        } while (!completed);
    }
}
