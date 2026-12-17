using Puck.Assets;

namespace Puck.Launcher.Release;

/// <summary>Fetches a channel tree's content-addressed objects through an <see cref="IReleaseSource"/>, which is trusted
/// for transport only: every object is checked against the pin and length that named it before a caller keeps it. The
/// installer's stager and <c>puck channel caches fetch</c> both take objects this way, many at a time.</summary>
public static class ReleaseObjectFetch {
    /// <summary>How many objects a caller fetches at once. A channel's objects are small immutable files served from an
    /// edge cache (a player build's mesh store alone is thousands of them), so one at a time spends the fetch on round
    /// trips; a bounded handful keeps the connection pool and the memory held by objects in flight small.</summary>
    public const int Parallelism = 16;

    /// <summary>How many times an object whose bytes do not match its pin is fetched before it is refused: a transfer can
    /// damage it once, and a host that holds a damaged copy sends the same one again.</summary>
    public const int Attempts = 2;

    /// <summary>Fetches one object and checks it against its pin and length.</summary>
    /// <param name="source">The source to fetch through.</param>
    /// <param name="pin">The object's content pin.</param>
    /// <param name="length">The object's exact length.</param>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    /// <param name="received">Told each change in the bytes received as they arrive: what a transfer started over loses is
    /// taken back.</param>
    /// <returns>The object's bytes, or <see langword="null"/> with why the source could not supply them: it lacks the
    /// object, or the bytes it sent do not match the pin.</returns>
    public static async Task<(byte[]? Content, string? Refusal)> TryFetchAsync(IReleaseSource source, ContentPin pin, long length, CancellationToken cancellationToken, Action<long>? received = null) {
        ArgumentNullException.ThrowIfNull(argument: source);
        var refusal = "could not be fetched";

        for (var attempt = 0; (attempt < Attempts); attempt++) {
            using var buffer = new CountingBuffer(changed: received);

            if (!await source.TryGetFileAsync(cancellationToken: cancellationToken, destination: buffer, length: length, pin: pin).ConfigureAwait(continueOnCapturedContext: false)) {
                return (null, "could not be fetched");
            }

            var content = buffer.ToArray();
            var actual = ContentPin.Compute(content: content);

            if ((content.LongLength == length) && (actual == pin)) { return (content, null); }
            received?.Invoke(obj: -content.LongLength);
            refusal = $"was fetched as {content.LongLength} bytes with hash {actual}, not {length} bytes with hash {pin}";
        }
        return (null, refusal);
    }

    /// <summary>Fetches one object into a file and checks it against its pin and length, holding none of it in memory: how the
    /// installer takes every object, the largest of which is the engine's image of hundreds of megabytes. The file is
    /// flushed to the disk before it is answered for.</summary>
    /// <param name="source">The source to fetch through.</param>
    /// <param name="pin">The object's content pin.</param>
    /// <param name="length">The object's exact length.</param>
    /// <param name="path">The file to write; it is replaced, and deleted when the fetch fails.</param>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    /// <param name="received">Told each change in the bytes received as they arrive.</param>
    /// <returns><see langword="null"/> when the file holds the object, or why the source could not supply it.</returns>
    public static async Task<string?> TryFetchToFileAsync(IReleaseSource source, ContentPin pin, long length, string path, CancellationToken cancellationToken, Action<long>? received = null) {
        ArgumentNullException.ThrowIfNull(argument: source);
        var refusal = "could not be fetched";

        try {
            for (var attempt = 0; (attempt < Attempts); attempt++) {
                await using var file = new FileStream(options: new FileStreamOptions { Access = FileAccess.ReadWrite, BufferSize = (1 << 16), Mode = FileMode.Create, Options = FileOptions.Asynchronous, Share = FileShare.None }, path: path);

                if (!await source.TryGetFileAsync(cancellationToken: cancellationToken, destination: new CountingStream(changed: received, inner: file), length: length, pin: pin).ConfigureAwait(continueOnCapturedContext: false)) {
                    return "could not be fetched";
                }
                await file.FlushAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                file.Position = 0;
                var actual = ContentPin.Compute(content: file);

                if ((file.Length == length) && (actual == pin)) {
                    file.Flush(flushToDisk: true);
                    path = string.Empty;
                    return null;
                }
                received?.Invoke(obj: -file.Length);
                refusal = $"was fetched as {file.Length} bytes with hash {actual}, not {length} bytes with hash {pin}";
            }
            return refusal;
        } finally {
            if (path.Length > 0) { File.Delete(path: path); }
        }
    }

    // A derived memory stream passes every other write through the array overload, so each byte is counted once.
    // A file the bytes go into, counting each change once: every write overload goes straight to the file's own.
    private sealed class CountingStream(FileStream inner, Action<long>? changed) : Stream {
        public override bool CanRead => false;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken: cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset: offset, origin: origin);
        public override void SetLength(long value) { changed?.Invoke(obj: (value - inner.Length)); inner.SetLength(value: value); }
        public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer: buffer, count: count, offset: offset); changed?.Invoke(obj: count); }
        public override void Write(ReadOnlySpan<byte> buffer) { inner.Write(buffer: buffer); changed?.Invoke(obj: buffer.Length); }
        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) { await inner.WriteAsync(buffer: buffer.AsMemory(length: count, start: offset), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false); changed?.Invoke(obj: count); }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) { await inner.WriteAsync(buffer: buffer, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false); changed?.Invoke(obj: buffer.Length); }
    }
    private sealed class CountingBuffer(Action<long>? changed) : MemoryStream {
        public override void Write(byte[] buffer, int offset, int count) { base.Write(buffer: buffer, count: count, offset: offset); changed?.Invoke(obj: count); }
        public override void SetLength(long value) { changed?.Invoke(obj: (value - Length)); base.SetLength(value: value); }
    }
}
