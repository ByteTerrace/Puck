using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>
/// The channel server (spec/channel.md, choice 15): HTTP/1.1 over System.Net.Sockets, for developer machines only. It
/// holds a <see cref="Store"/> and serves its objects by hash (GET with ranges, HEAD, PUT re-hashed), each channel's
/// head (a long-poll by If-None-Match and Prefer: wait, RFC 9110 §13 and RFC 7240 §4.3; a compare-and-swap by If-Match,
/// RFC 9110 §13.1.1), signed build associations and reports. It is not trusted: nodes verify what it serves. It still
/// refuses to make a head of any manifest that does not parse, is not its parent's successor, names products it lacks or
/// fails release.md §3 step 2 under <paramref name="root"/>, so a channel's history holds only verifiable releases. A
/// channel's head is the record heads/<channel> (the manifest's name; the manifest is an object), a build association
/// builds/<build_key>, report n reports/<channel>/n, each written atomically.
/// </summary>
public sealed partial class ChannelServer(Store store, string root, Func<ulong> now, long maxObject = 1L << 32) : IAsyncDisposable {
    /// <summary>The largest text body (manifest, association, report) the server reads.</summary>
    public const int MaxText = 1 << 20;
    /// <summary>The longest wait a long-poll is held, in seconds (spec/channel.md §2).</summary>
    public const int MaxWait = 25;

    /// <summary>How long a connection the server ends is still read, so that its last answer arrives (spec/channel.md §1).</summary>
    static readonly TimeSpan Linger = TimeSpan.FromSeconds(5);

    static readonly (string, string) Closing = ("Connection", "close");
    static readonly (string, string) Plain = ("Content-Type", "text/plain; charset=us-ascii");
    static readonly (string, string) Octet = ("Content-Type", "application/octet-stream");
    static readonly (string, string) Immutable = ("Cache-Control", "public, max-age=31536000, immutable");
    static readonly Dictionary<int, string> Reasons = new() {
        [200] = "OK", [201] = "Created", [204] = "No Content", [206] = "Partial Content", [304] = "Not Modified", [400] = "Bad Request",
        [404] = "Not Found", [405] = "Method Not Allowed", [409] = "Conflict", [411] = "Length Required", [412] = "Precondition Failed",
        [413] = "Content Too Large", [416] = "Range Not Satisfiable", [422] = "Unprocessable Content", [428] = "Precondition Required",
        [431] = "Request Header Fields Too Large", [501] = "Not Implemented",
    };

    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim publishing = new(1, 1);
    readonly SemaphoreSlim reporting = new(1, 1);
    readonly Lock gate = new();
    readonly Dictionary<string, Signal> heads = [];
    readonly Dictionary<string, Signal> reports = [];
    readonly List<Task> connections = [];
    TcpListener? listener;
    Task? accepting;

    public Store Store => store;

    public IPEndPoint Start(IPEndPoint at) {
        listener = new TcpListener(at);
        listener.Start();
        accepting = Accept();
        return (IPEndPoint)listener.LocalEndpoint;
    }

    async Task Accept() {
        while (!stop.IsCancellationRequested) {
            TcpClient client;
            try {
                client = await listener!.AcceptTcpClientAsync(stop.Token);
            } catch (Exception) when (stop.IsCancellationRequested) {
                return;
            }
            lock (gate) {
                connections.RemoveAll(t => t.IsCompleted);
                connections.Add(Serve(client));
            }
        }
    }

    async Task Serve(TcpClient client) {
        using var _ = client;
        client.NoDelay = true;
        await using var c = new HttpConnection(client.GetStream());
        try {
            while (await c.ReadHeadAsync(stop.Token) is { } request) {
                if (!await Handle(c, request)) {
                    break;
                }
            }
        } catch (Refusal r) when (r.Code.StartsWith("CHN", StringComparison.Ordinal)) {
            // The message itself is refused: answer, then close, since its framing can no longer be trusted.
            var status = r.Code switch {
                "CHN07" => 431,
                "CHN04" => c.LastHead.Contains("\r\ntransfer-encoding:", StringComparison.OrdinalIgnoreCase) ? 501 : 411,
                _ => 400,
            };
            await Quietly(Text(c, status, r.Message, Closing));
        } catch (Exception) {
            return;  // The peer went away or the server stopped: the connection ends.
        }
        await Quietly(End(client));
    }

    /// <summary>
    /// Ends a connection in stages (RFC 9112 §9.6): closing it over bytes not read sends a reset, which can destroy the
    /// answer before the peer reads it. So the server closes its own side, and reads on until the peer closes or the time is up.
    /// </summary>
    async Task End(TcpClient client) {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(Linger);
        var stream = client.GetStream();  // before the shutdown: after it the client counts as disconnected and gives none
        client.Client.Shutdown(SocketShutdown.Send);
        await stream.CopyToAsync(Stream.Null, limit.Token);
    }

    static async Task Quietly(Task send) {
        try {
            await send;
        } catch (Exception) {
            // the peer may already have gone
        }
    }

    /// <summary>Answers one request; false when the connection must close (a body left unread).</summary>
    async Task<bool> Handle(HttpConnection c, HttpMessage request) {
        var length = request.ContentLength ?? 0;
        if (!request.IsRequest) {
            await Text(c, 400, "the channel takes requests, not responses", Closing);
            return false;
        }
        ChannelRoute.Route route;
        try {
            route = ChannelRoute.Of(request);
        } catch (Refusal r) {
            await Discard(c, length);
            if (r.Code == "CHN06") {
                await Text(c, 405, r.Message, ("Allow", r.Text[(r.Text.LastIndexOf("; use ", StringComparison.Ordinal) + 6)..]));
            } else {
                await Text(c, 404, r.Message);
            }
            return true;
        }
        var keep = route.Endpoint switch {
            "head" when request.Method == "GET" => await GetHead(c, request, route.Key, length),
            "head" => await PutHead(c, request, route.Key, length),
            "object" => await Object(c, request, Digest.Parse(route.Key, "CHN05", "object"), length),
            "build" => await Build(c, request, Digest.Parse(route.Key, "CHN05", "build_key"), length),
            _ => await Reports(c, request, route.Key, length),
        };
        return keep && !string.Equals(request.Header("Connection"), "close", StringComparison.OrdinalIgnoreCase);
    }

    // §2: the head, and its long-poll.
    async Task<bool> GetHead(HttpConnection c, HttpMessage request, string channel, long length) {
        await Discard(c, length);
        var tag = request.Header("If-None-Match");
        var wait = Wait(request);
        var deadline = Environment.TickCount64 + 1000L * wait;
        var signal = SignalOf(heads, channel);
        while (true) {
            var next = signal.Next;
            var head = HeadOf(channel);
            if (head is null) {
                await Text(c, 404, $"channel {channel} has no head; publish its first manifest with If-None-Match: *");
                return true;
            }
            if (tag != Tag(head.Name)) {
                await Reply(c, 200, [Plain, ("ETag", Tag(head.Name))], Ascii(head.Text));
                return true;
            }
            var left = deadline - Environment.TickCount64;
            if (left <= 0) {
                await Bare(c, 304, [("ETag", Tag(head.Name)), .. wait > 0 ? [("Preference-Applied", $"wait={wait}")] : Array.Empty<(string, string)>()]);
                return true;
            }
            await Task.WhenAny(next, Task.Delay(TimeSpan.FromMilliseconds(left), stop.Token));
        }
    }

    // §3: publishing a head by compare-and-swap.
    async Task<bool> PutHead(HttpConnection c, HttpMessage request, string channel, long length) {
        if (await TextBody(c, length) is not { } body) {
            return false;
        }
        await publishing.WaitAsync(stop.Token);
        try {
            var m = Manifest.Parse(Encoding.Latin1.GetString(body));
            if (m.Channel != channel) {
                await Text(c, 422, $"the manifest is for channel {m.Channel}, not {channel}; PUT it to /c/{m.Channel}/head");
                return true;
            }
            var current = HeadOf(channel);
            var etag = current is null ? Array.Empty<(string, string)>() : [("ETag", Tag(current.Name))];
            if (request.Header("If-None-Match") == "*") {
                if (current is not null) {
                    await Reply(c, 412, etag);
                    return true;
                }
            } else if (request.Header("If-Match") is { } parent) {
                if (current is null || parent != Tag(current.Name)) {
                    await Reply(c, 412, etag);
                    return true;
                }
            } else {
                await Text(c, 428, "publish a head with If-Match: \"<the parent's name>\", or If-None-Match: * for the channel's first manifest");
                return true;
            }
            if (current is null ? m.Sequence != 1 : m.Follows(current.Name, current.Sequence) != Manifest.Outcome.Accept) {
                await Text(c, 422, current is null
                    ? $"the channel's first manifest is sequence 1, not {m.Sequence}; publish sequence 1 with a zero parent"
                    : $"head {m.Sequence} is not the successor of the current head {current.Sequence} ({current.Name}); publish sequence {current.Sequence + 1} with that parent");
                return true;
            }
            var products = m.Stubs.Concat(m.Nodes).Concat(m.Worlds).Select(r => (r.Hash, r.Size)).Concat(m.Objects.Select(o => (o.Hash, o.Size))).ToList();
            if (Missing(products.Select(p => p.Hash).Append(m.Signer)) is { Length: > 0 } missing) {
                await Text(c, 409, missing);
                return true;
            }
            foreach (var (hash, size) in products) {
                if (store.Length(hash) != (long)size) {
                    await Text(c, 422, $"object {hash} is {store.Length(hash)} bytes, but the manifest says {size}; list each product with its size");
                    return true;
                }
            }
            Signatures.Verify(m, Certificate.Parse(Encoding.Latin1.GetString(store.Read(m.Signer)!)), root, now());
            await store.PutAsync(body, stop.Token);
            store.WriteRecord($"heads/{channel}", Ascii($"{m.Name}\n"), replace: true);
            SignalOf(heads, channel).Fire();
            await Reply(c, current is null ? 201 : 200, [("ETag", Tag(m.Name))]);  // a first head is created (RFC 9110 §9.3.4)
            return true;
        } catch (Refusal r) when (r.Code.StartsWith("REL", StringComparison.Ordinal)) {
            // Parsing, the parent walk (REL15/REL16) and signature checks all refuse the submitted manifest.
            await Text(c, 422, r.Message);
            return true;
        } finally {
            publishing.Release();
        }
    }

    // §4: objects by hash.
    async Task<bool> Object(HttpConnection c, HttpMessage request, Digest name, long length) {
        if (request.Method == "PUT") {
            if (length > maxObject) {
                await Text(c, 413, $"the object is {length} bytes, over this channel's {maxObject}-byte limit", Closing);
                return false;
            }
            var result = await store.PutAsync(name, c.Body(length), length, stop.Token);
            await (result switch {
                PutResult.Mismatch => Text(c, 422, "the bytes hash to another name; push the bytes that hash to the name in the path"),
                PutResult.Stored => Reply(c, 201, []),
                _ => Reply(c, 200, []),
            });
            return true;
        }
        await Discard(c, length);
        await using var file = store.Open(name);
        if (file is null) {
            await (request.Method == "HEAD" ? Reply(c, 404, []) : Text(c, 404, $"object {name} is not in this channel's store"));
            return true;
        }
        var size = file.Length;
        if (request.Method == "HEAD") {
            await Reply(c, 200, [Octet, ("Content-Length", Number(size))]);
            return true;
        }
        if (RangeOf(request.Header("Range")) is var (first, last)) {
            if (first >= size) {
                await Reply(c, 416, [("Content-Range", $"bytes */{size}")]);
                return true;
            }
            var end = Math.Min(last ?? size - 1, size - 1);
            file.Seek(first, SeekOrigin.Begin);
            await c.WriteAsync(HttpMessage.Response(206, Reasons[206], [Octet, ("ETag", Tag(name)), Immutable, ("Content-Range", $"bytes {first}-{end}/{size}"), ("Content-Length", Number(end - first + 1))]), file, end - first + 1, stop.Token);
            return true;
        }
        await c.WriteAsync(HttpMessage.Response(200, Reasons[200], [Octet, ("ETag", Tag(name)), Immutable, ("Content-Length", Number(size))]), file, size, stop.Token);
        return true;
    }

    // §5: build associations, immutable.
    async Task<bool> Build(HttpConnection c, HttpMessage request, Digest key, long length) {
        var record = $"builds/{key}";
        if (request.Method == "GET") {
            await Discard(c, length);
            await (store.ReadRecord(record) is { } text ? Reply(c, 200, [Plain], text) : Text(c, 404, $"no build association for {key}"));
            return true;
        }
        if (await TextBody(c, length) is not { } body) {
            return false;
        }
        if (request.Header("If-None-Match") != "*") {
            await Text(c, 428, "publish a build association with If-None-Match: *; associations are immutable");
            return true;
        }
        BuildAssociation b;
        try {
            b = BuildAssociation.Parse(Encoding.Latin1.GetString(body));
        } catch (Refusal r) {
            await Text(c, 422, r.Message);
            return true;
        }
        if (b.Key != key) {
            await Text(c, 422, $"the association is for build_key {b.Key}, not {key}; PUT it to /d/{b.Key}");
            return true;
        }
        if (store.ReadRecord(record) is not null) {
            await Reply(c, 412, []);
            return true;
        }
        if (Missing(new[] { b.Image.Hash, b.Interface.Hash }.Concat(b.Shaders.Select(s => s.Hash)).Append(b.Signer)) is { Length: > 0 } missing) {
            await Text(c, 409, missing);
            return true;
        }
        try {
            Signatures.Verify(b, Certificate.Parse(Encoding.Latin1.GetString(store.Read(b.Signer)!)), root, now());
        } catch (Refusal r) {
            await Text(c, 422, r.Message);
            return true;
        }
        await (store.WriteRecord(record, body, replace: false) ? Reply(c, 201, []) : Reply(c, 412, []));
        return true;
    }

    // §6: reports, numbered in arrival order.
    async Task<bool> Reports(HttpConnection c, HttpMessage request, string channel, long length) {
        var rest = request.Target[(3 + channel.Length)..];
        if (request.Method == "POST") {
            if (rest.Length > 0) {
                await Discard(c, length);
                await Text(c, 405, $"POST is not allowed on {request.Target}; use GET", ("Allow", "GET"));
                return true;
            }
            if (await TextBody(c, length) is not { } body) {
                return false;
            }
            try {
                Report.Decode(Encoding.Latin1.GetString(body));
            } catch (Refusal r) {
                await Text(c, 422, r.Message);
                return true;
            }
            await reporting.WaitAsync(stop.Token);
            int n;
            try {
                n = ReportCount(channel) + 1;
                store.WriteRecord($"reports/{channel}/{n}", body, replace: false);
            } finally {
                reporting.Release();
            }
            SignalOf(reports, channel).Fire();
            await Reply(c, 201, [("Location", $"/r/{channel}/{n}")]);
            return true;
        }
        await Discard(c, length);
        if (rest.StartsWith('/')) {
            await (store.ReadRecord($"reports/{channel}/{rest[1..]}") is { } one ? Reply(c, 200, [Plain], one) : Text(c, 404, $"channel {channel} has no report {rest[1..]}"));
            return true;
        }
        var after = rest.Length == 0 ? 0 : int.Parse(rest["?after=".Length..], CultureInfo.InvariantCulture);
        var wait = Wait(request);
        var deadline = Environment.TickCount64 + 1000L * wait;
        var signal = SignalOf(reports, channel);
        while (true) {
            var next = signal.Next;
            var count = ReportCount(channel);
            if (count > after) {
                var all = new List<byte>();
                for (var n = after + 1; n <= count; n++) {
                    var one = store.ReadRecord($"reports/{channel}/{n}")!;
                    all.AddRange(Ascii($"report {n} {one.Length}\n"));
                    all.AddRange(one);
                }
                await Reply(c, 200, [Plain], [.. all]);
                return true;
            }
            var left = deadline - Environment.TickCount64;
            if (left <= 0) {
                await Bare(c, 204, wait > 0 ? [("Preference-Applied", $"wait={wait}")] : []);
                return true;
            }
            await Task.WhenAny(next, Task.Delay(TimeSpan.FromMilliseconds(left), stop.Token));
        }
    }

    Manifest? HeadOf(string channel) =>
        store.ReadRecord($"heads/{channel}") is { } name && store.Read(Digest.Parse(Encoding.ASCII.GetString(name).Trim(), "CHN05", "head")) is { } bytes
            ? Manifest.Parse(Encoding.Latin1.GetString(bytes))
            : null;

    int ReportCount(string channel) => store.Records($"reports/{channel}").Select(f => int.Parse(f, CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();

    string Missing(IEnumerable<Digest> names) => string.Concat(names.Where(n => !store.Has(n)).Select(n => n.ToString()).Distinct().Order(StringComparer.Ordinal).Select(n => n + "\n"));

    /// <summary>The applied wait of a Prefer header's wait preference (RFC 7240 §4.3), at most <see cref="MaxWait"/>.</summary>
    static int Wait(HttpMessage request) {
        foreach (var part in (request.Header("Prefer") ?? "").Split([',', ';'], StringSplitOptions.TrimEntries)) {
            if (part.StartsWith("wait=", StringComparison.OrdinalIgnoreCase) && int.TryParse(part[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) {
                return Math.Min(seconds, MaxWait);
            }
        }
        return 0;
    }

    [GeneratedRegex("^bytes=([0-9]{1,18})-([0-9]{0,18})$")]
    private static partial Regex RangePattern();

    /// <summary>One byte range (RFC 9110 §14.1.2), or none: a range the channel does not serve is ignored, as §14.2 allows.</summary>
    static (long First, long? Last)? RangeOf(string? header) {
        if (header is null || RangePattern().Match(header) is not { Success: true } m) {
            return null;
        }
        var first = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        long? last = m.Groups[2].Length > 0 ? long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : null;
        return last < first ? null : (first, last);
    }

    async Task<byte[]?> TextBody(HttpConnection c, long length) {
        if (length > MaxText) {
            await Text(c, 413, $"the body is {length} bytes, over the channel's {MaxText}-byte limit for texts", Closing);
            return null;
        }
        return await c.ReadBodyAsync(length, stop.Token);
    }

    async Task Discard(HttpConnection c, long length) {
        if (length > 0) {
            await c.Body(length).CopyToAsync(Stream.Null, stop.Token);
        }
    }

    Task Reply(HttpConnection c, int status, IEnumerable<(string, string)> headers, byte[]? body = null) =>
        c.WriteAsync(HttpMessage.Response(status, Reasons[status], headers, body), stop.Token);

    Task Text(HttpConnection c, int status, string text, params (string, string)[] headers) =>
        Reply(c, status, [Plain, .. headers], Ascii(text.EndsWith('\n') ? text : text + "\n"));

    /// <summary>A 204 or 304, which carry no Content-Length (RFC 9110 §8.6).</summary>
    Task Bare(HttpConnection c, int status, (string, string)[] headers) =>
        c.WriteAsync(new HttpMessage($"HTTP/1.1 {status} {Reasons[status]}", headers, []), stop.Token);

    static string Tag(Digest d) => $"\"{d}\"";
    static string Number(long n) => n.ToString(CultureInfo.InvariantCulture);
    static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    Signal SignalOf(Dictionary<string, Signal> map, string key) {
        lock (gate) {
            if (!map.TryGetValue(key, out var s)) {
                map[key] = s = new Signal();
            }
            return s;
        }
    }

    /// <summary>Wakes every waiter at once: each takes <see cref="Next"/> before it checks, so no change is missed.</summary>
    sealed class Signal {
        TaskCompletionSource next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Next => Volatile.Read(ref next).Task;
        public void Fire() => Interlocked.Exchange(ref next, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    public async ValueTask DisposeAsync() {
        await stop.CancelAsync();
        listener?.Stop();
        if (accepting is not null) {
            await accepting;
        }
        Task[] open;
        lock (gate) {
            open = [.. connections];
        }
        await Task.WhenAll(open);
        stop.Dispose();
        publishing.Dispose();
        reporting.Dispose();
    }
}
