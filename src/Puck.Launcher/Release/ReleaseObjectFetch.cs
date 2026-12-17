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

    private sealed class CountingBuffer(Action<long>? changed) : MemoryStream {
        public override void Write(byte[] buffer, int offset, int count) { base.Write(buffer: buffer, count: count, offset: offset); changed?.Invoke(obj: count); }
        public override void Write(ReadOnlySpan<byte> buffer) { base.Write(buffer: buffer); changed?.Invoke(obj: buffer.Length); }
        public override void SetLength(long value) { changed?.Invoke(obj: (value - Length)); base.SetLength(value: value); }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) { Write(buffer: buffer, count: count, offset: offset); return Task.CompletedTask; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) { Write(buffer: buffer.Span); return ValueTask.CompletedTask; }
    }
}
