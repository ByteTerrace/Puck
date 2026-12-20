using System.Net.Sockets;
using System.Text;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>Represents a complete HTTP response with parsed headers and body bytes.</summary>
public sealed record Response(HttpMessage Head, byte[] Body) {
    public int Status => Head.Status;
    public string Text => Encoding.ASCII.GetString(Body);
    public string? ETag => Head.Header("ETag");
}

/// <summary>Reports the outcome of fetching an object (matching <c>host.fetch</c> return codes).</summary>
public enum FetchResult { Present = 0, Absent = 1, Mismatch = 2 }

/// <summary>
/// Connects to one channel server over a persistent HTTP/1.1 connection, reconnecting after errors.
/// </summary>
/// <remarks>
/// Treats the server as untrusted: objects are persisted only when their SHA-256 matches the requested digest.
/// </remarks>
public sealed class ChannelClient(string host, int port) : IAsyncDisposable {
    TcpClient? tcp;
    HttpConnection? connection;

    public string Authority => $"{host}:{port}";

    public HttpMessage Request(string method, string target, IEnumerable<(string, string)>? headers = null, byte[]? body = null) =>
        HttpMessage.Request(method, target, [("Host", Authority), .. headers ?? []], body);

    public async Task<Response> SendAsync(HttpMessage request, CancellationToken cancel = default) {
        var c = await Open(cancel);
        // A response with Connection: close may arrive before the request body finishes sending (RFC 9112 §9.5); read it instead of failing the write.
        var sending = c.WriteAsync(request, cancel);
        try {
            var head = await c.ReadHeadAsync(cancel) ?? throw new IOException($"{Authority} closed the connection");
            var body = await c.ReadBodyAsync(BodyLength(request, head), cancel);
            if (string.Equals(head.Header("Connection"), "close", StringComparison.OrdinalIgnoreCase)) {
                await Drop();
            } else {
                await sending;
            }
            return new Response(head, body);
        } catch {
            await Drop();
            throw;
        } finally {
            await sending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public Task<Response> SendAsync(string method, string target, IEnumerable<(string, string)>? headers = null, byte[]? body = null, CancellationToken cancel = default) =>
        SendAsync(Request(method, target, headers, body), cancel);

    /// <summary>Streams object <paramref name="name"/> into <paramref name="store"/>, storing it only if its SHA-256 matches <paramref name="name"/>.</summary>
    public async Task<FetchResult> FetchAsync(Digest name, Store store, CancellationToken cancel = default) {
        if (store.Has(name)) {
            return FetchResult.Present;
        }
        var c = await Open(cancel);
        try {
            var request = Request("GET", $"/o/{name}");
            await c.WriteAsync(request, cancel);
            var head = await c.ReadHeadAsync(cancel) ?? throw new IOException($"{Authority} closed the connection");
            var length = BodyLength(request, head);
            if (head.Status != 200) {
                await c.ReadBodyAsync(length, cancel);
                return FetchResult.Absent;
            }
            return await store.PutAsync(name, c.Body(length), length, cancel) == PutResult.Mismatch ? FetchResult.Mismatch : FetchResult.Present;
        } catch {
            await Drop();
            throw;
        }
    }

    static long BodyLength(HttpMessage request, HttpMessage response) =>
        request.Method == "HEAD" || response.Status is 204 or 304 || response.Status < 200 ? 0 : response.ContentLength ?? 0;

    async Task<HttpConnection> Open(CancellationToken cancel) {
        if (connection is not null) {
            return connection;
        }
        tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(host, port, cancel);
        connection = new HttpConnection(tcp.GetStream());
        return connection;
    }

    async Task Drop() {
        if (connection is not null) {
            await connection.DisposeAsync();
        }
        tcp?.Dispose();
        (connection, tcp) = (null, null);
    }

    public async ValueTask DisposeAsync() => await Drop();
}
