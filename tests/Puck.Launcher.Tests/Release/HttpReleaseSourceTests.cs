using System.Net;
using Puck.Assets;
using Puck.Launcher.Release;
using Xunit;

namespace Puck.Launcher.Tests.Release;

public sealed class HttpReleaseSourceTests {
    private sealed class UnseekableBody(byte[] content) : MemoryStream(content) {
        public override bool CanSeek => false;
        public long BytesRead { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            var read = Read(buffer: buffer.Span);
            BytesRead += read;
            return ValueTask.FromResult(result: read);
        }
    }

    private sealed class ResponseHandler(HttpContent content) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(result: new HttpResponseMessage(statusCode: HttpStatusCode.OK) { Content = content });
    }

    [Theory]
    [InlineData(4, 4, true)]
    [InlineData(4, 3, false)]
    [InlineData(4, 5, false)]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, false)]
    public async Task FileDownloadWithoutContentLength_EnforcesTheSignedLength(int length, int actualLength, bool accepted) {
        var bytes = new byte[actualLength];
        using var body = new UnseekableBody(content: bytes);
        using var client = new HttpClient(handler: new ResponseHandler(content: new StreamContent(content: body)));
        var source = new HttpReleaseSource(httpClient: client, baseUri: new Uri(uriString: "https://unused.invalid/releases/"), patience: TimeSpan.Zero);
        using var destination = new MemoryStream();

        Assert.Equal(expected: accepted, actual: await source.TryGetFileAsync(pin: ContentPin.Compute(content: bytes),
            destination: destination, length: length, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(condition: destination.Length <= length);
        Assert.True(condition: body.BytesRead <= (long)length + 1);
    }

    // A body that delivers part of itself and then loses its connection.
    private sealed class BrokenBody(byte[] content) : MemoryStream(content) {
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ((Position < Length) ? ValueTask.FromResult(result: Read(buffer: buffer.Span)) : ValueTask.FromException<int>(exception: new IOException(message: "The connection was reset.")));
    }

    private sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] answers) : HttpMessageHandler {
        public List<long?> Ranges { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Ranges.Add(item: request.Headers.Range?.Ranges.Single().From);
            return Task.FromResult(result: answers[Math.Min(val1: (Ranges.Count - 1), val2: (answers.Length - 1))](arg: request));
        }
    }

    private static HttpResponseMessage Part(byte[] whole, int from) {
        var content = new ByteArrayContent(content: whole[from..]);

        content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from: from, length: whole.Length, to: (whole.Length - 1));
        return new HttpResponseMessage(statusCode: HttpStatusCode.PartialContent) { Content = content };
    }

    // A machine that slept or lost its signal goes on from the byte it reached, also from a host that serves no ranges.
    [InlineData(true)]
    [InlineData(false)]
    [Theory]
    public async Task ABrokenDownloadGoesOnWhereItStopped(bool ranges) {
        byte[] bytes = [.. Enumerable.Range(count: 5000, start: 0).Select(selector: static value => (byte)value)];
        using var handler = new ScriptedHandler(
            _ => new HttpResponseMessage(statusCode: HttpStatusCode.OK) { Content = new StreamContent(content: new BrokenBody(content: bytes[..2000])) },
            _ => new HttpResponseMessage(statusCode: HttpStatusCode.ServiceUnavailable),
            _ => (ranges ? Part(from: 2000, whole: bytes) : new HttpResponseMessage(statusCode: HttpStatusCode.OK) { Content = new ByteArrayContent(content: bytes) })
        );
        using var client = new HttpClient(handler: handler);
        var source = new HttpReleaseSource(baseUri: new Uri(uriString: "https://unused.invalid/releases/"), httpClient: client);
        using var destination = new MemoryStream();

        Assert.True(condition: await source.TryGetFileAsync(cancellationToken: TestContext.Current.CancellationToken, destination: destination, length: bytes.Length, pin: ContentPin.Compute(content: bytes)));
        Assert.Equal(actual: destination.ToArray(), expected: bytes);
        Assert.Equal(actual: handler.Ranges, expected: [null, 2000L, 2000L]);
    }
    [Fact]
    public async Task AnObjectTheHostDoesNotHoldIsAskedForOnceAndAnUnreachableHostUntilPatienceEnds() {
        using var missing = new ScriptedHandler(static _ => new HttpResponseMessage(statusCode: HttpStatusCode.NotFound));
        using var down = new ScriptedHandler(static _ => throw new HttpRequestException(message: "No such host is known."));

        foreach (var (handler, asked) in new[] { (missing, 1), (down, 2) }) {
            using var client = new HttpClient(disposeHandler: false, handler: handler);
            var source = new HttpReleaseSource(baseUri: new Uri(uriString: "https://unused.invalid/releases/"), httpClient: client, patience: TimeSpan.FromMilliseconds(milliseconds: 400));
            using var destination = new MemoryStream();

            Assert.False(condition: await source.TryGetFileAsync(cancellationToken: TestContext.Current.CancellationToken, destination: destination, length: 4, pin: ContentPin.Compute(content: [1, 2, 3, 4])));
            Assert.Equal(actual: handler.Ranges.Count, expected: asked);
        }
    }
    [Fact]
    public async Task ManifestWithoutContentLength_IsBoundedBeforeBufferingTheBody() {
        using var body = new UnseekableBody(content: new byte[2 * ReleaseSourceReader.MaximumManifestBytes]);
        using var client = new HttpClient(handler: new ResponseHandler(content: new StreamContent(content: body)));
        var source = new HttpReleaseSource(httpClient: client, baseUri: new Uri(uriString: "https://unused.invalid/releases/"));

        var result = await source.TryGetLatestManifestAsync(channel: "stable", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: result.Found);
        Assert.Empty(collection: result.ManifestBytes);
        Assert.Contains(expectedSubstring: "byte limit", actualString: result.RefusalReason!);
        Assert.True(condition: body.BytesRead <= ReleaseSourceReader.MaximumManifestBytes + 1);
    }
}
