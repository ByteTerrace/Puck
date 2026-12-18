using System.Text;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>
/// One HTTP/1.1 connection (spec/channel.md §1, RFC 9112), for the server and the client alike. Each message's head is
/// parsed by <see cref="HttpMessage.DecodeHead"/> (bootstrap/Formats/Http.cs, the one reader).
/// The body then follows by its Content-Length, read into memory for texts or streamed for objects.
/// </summary>
public sealed class HttpConnection(Stream stream) : IAsyncDisposable {
    readonly byte[] buffer = new byte[1 << 16];
    int start;
    int end;

    /// <summary>The bytes of the last head read, decoded or refused.</summary>
    public string LastHead { get; private set; } = "";

    /// <summary>The next message's head, or null when the peer closed the connection between messages.</summary>
    public async Task<HttpMessage?> ReadHeadAsync(CancellationToken cancel) {
        while (true) {
            var at = buffer.AsSpan(start, end - start).IndexOf("\r\n\r\n"u8);
            if (at >= 0) {
                var head = buffer.AsSpan(start, at + 4);
                LastHead = Encoding.ASCII.GetString(head);
                var message = HttpMessage.DecodeHead(head, out var consumed);
                start += consumed;
                return message;
            }
            if (end - start > HttpMessage.MaxHeaderBlock) {
                LastHead = Encoding.ASCII.GetString(buffer, start, end - start);
                HttpMessage.DecodeHead(buffer.AsSpan(start, end - start), out _);  // refuses: CHN07
            }
            if (start > 0) {
                Buffer.BlockCopy(buffer, start, buffer, 0, end - start);
                (end, start) = (end - start, 0);
            }
            var n = await stream.ReadAsync(buffer.AsMemory(end), cancel);
            if (n == 0) {
                if (end == start) {
                    return null;
                }
                LastHead = Encoding.ASCII.GetString(buffer, start, end - start);
                HttpMessage.DecodeHead(buffer.AsSpan(start, end - start), out _);  // refuses: CHN01 or CHN07
            }
            end += n;
        }
    }

    public async ValueTask<int> ReadAsync(Memory<byte> into, CancellationToken cancel) {
        if (end > start) {
            var n = Math.Min(into.Length, end - start);
            buffer.AsMemory(start, n).CopyTo(into);
            start += n;
            return n;
        }
        return await stream.ReadAsync(into, cancel);
    }

    public async Task<byte[]> ReadBodyAsync(long length, CancellationToken cancel) {
        var body = new byte[length];
        for (var at = 0; at < body.Length;) {
            var n = await ReadAsync(body.AsMemory(at), cancel);
            if (n == 0) {
                throw new Refusal("CHN01", "the message ends inside its body; read until the blank line and then Content-Length bytes");
            }
            at += n;
        }
        return body;
    }

    /// <summary>The next <paramref name="length"/> bytes as a stream, for an object's body.</summary>
    public Stream Body(long length) => new BodyStream(this, length);

    public async Task WriteAsync(HttpMessage message, CancellationToken cancel) {
        await stream.WriteAsync(message.Encode(), cancel);
        await stream.FlushAsync(cancel);
    }

    /// <summary>Writes a head whose body is the next <paramref name="length"/> bytes of <paramref name="source"/>.</summary>
    public async Task WriteAsync(HttpMessage head, Stream source, long length, CancellationToken cancel) {
        await stream.WriteAsync(head.Encode(), cancel);
        var chunk = new byte[1 << 16];
        for (var left = length; left > 0;) {
            var n = await source.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, left)), cancel);
            if (n == 0) {
                throw new EndOfStreamException("the object ended before its length");
            }
            await stream.WriteAsync(chunk.AsMemory(0, n), cancel);
            left -= n;
        }
        await stream.FlushAsync(cancel);
    }

    public ValueTask DisposeAsync() => stream.DisposeAsync();

    sealed class BodyStream(HttpConnection connection, long size) : Stream {
        readonly long total = size;
        long left = size;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => total;
        public override long Position { get => total - left; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            if (left == 0) {
                return 0;
            }
            var n = await connection.ReadAsync(buffer[..(int)Math.Min(buffer.Length, left)], cancellationToken);
            left -= n;
            return n;
        }
    }
}
