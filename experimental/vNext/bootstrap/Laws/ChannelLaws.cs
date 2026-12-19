using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Puck.Channel;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The channel over loopback (spec/channel.md): the puck-channel server and its client and publisher on 127.0.0.1,
/// every endpoint, the long-poll, compare-and-swap, a tampered object, ranges, build associations, reports, the
/// message refusals (sent as the spec's own refusal vectors) and a restart on the same store.
/// </summary>
public static class ChannelLaws {
    const ulong Now = 1_800_000_000;
    static readonly (string, string) Plain = ("Content-Type", "text/plain; charset=us-ascii");
    static readonly (string, string) Octet = ("Content-Type", "application/octet-stream");

    static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);
    static string Tag(Digest d) => $"\"{d}\"";

    [Law("channel/stream-length")]
    public static void StreamLength() {
        // The store and HTTP transport stream objects up to 4 GiB. No body is allocated for a header.
        var wire = "PUT /o/" + Digest.Of([1]) + " HTTP/1.1\r\nHost: localhost\r\nContent-Length: 4294967296\r\n\r\n";
        using var stream = new MemoryStream(Ascii(wire));
        var connection = new HttpConnection(stream);
        var head = connection.ReadHeadAsync(default).GetAwaiter().GetResult()!;
        Assert.Equal(1L << 32, head.ContentLength, "4 GiB upload header");
        Assert.Equal(0, head.Body.Length, "reading a head does not allocate its declared body");
        Assert.Refuses("CHN01", () => HttpMessage.Decode(Ascii(wire)), "a whole message still needs its declared body");
    }

    static Release R(int n) => new(
        [("linux", Ascii($"stub linux {n}")), ("win", Ascii($"stub win {n}"))],
        [("linux", Ascii($"node linux {n}")), ("win", Ascii($"node win {n}"))],
        [("slice", Ascii($"world slice {n}"))],
        [Ascii($"shader {n}"), Ascii("a layout every release shares")]);

    sealed class Loop(string name) : IAsyncDisposable {
        public string Dir { get; } = Fresh(name);
        public ChannelServer Server { get; private set; } = null!;
        public int Port { get; private set; }
        readonly List<ChannelClient> clients = [];

        static string Fresh(string name) {
            var dir = Path.Combine(AppContext.BaseDirectory, "channel", name);
            if (Directory.Exists(dir)) {
                Directory.Delete(dir, recursive: true);
            }
            return dir;
        }

        public Loop Start() {
            Server = new ChannelServer(new Store(Dir), Releases.Root, () => Now);
            Port = Server.Start(new IPEndPoint(IPAddress.Loopback, 0)).Port;
            return this;
        }

        public async Task Restart() {
            await Server.DisposeAsync();
            Start();
        }

        public ChannelClient Client() {
            var c = new ChannelClient("127.0.0.1", Port);
            clients.Add(c);
            return c;
        }

        public Publisher Publisher(ChannelClient c) => new(c, "test", Releases.Cert, Releases.SignerSecret);

        public async ValueTask DisposeAsync() {
            foreach (var c in clients) {
                await c.DisposeAsync();
            }
            await Server.DisposeAsync();
        }
    }

    static void Run(string name, Func<Loop, Task> body) {
        Task.Run(async () => {
            await using var loop = new Loop(name).Start();
            await body(loop).WaitAsync(TimeSpan.FromSeconds(60));
        }).GetAwaiter().GetResult();
    }

    [Law("channel/head-long-poll")]
    public static void HeadLongPoll() => Run("long-poll", async loop => {
        var client = loop.Client();
        var publisher = loop.Publisher(client);
        Assert.Equal(404, (await client.SendAsync("GET", "/c/test/head")).Status, "a channel with no head");
        var m1 = await publisher.PublishAsync(R(1));
        var head = await client.SendAsync("GET", "/c/test/head");
        Assert.Equal((200, Tag(m1.Name), m1.Text), (head.Status, head.ETag, head.Text), "the head, its name as the ETag");
        Assert.Equal("text/plain; charset=us-ascii", head.Head.Header("Content-Type"), "a text body");
        var poller = loop.Client();
        var clock = Stopwatch.StartNew();
        var poll = poller.SendAsync("GET", "/c/test/head", [("If-None-Match", Tag(m1.Name)), ("Prefer", "wait=25")]);
        await Task.Delay(300);
        Assert.True(!poll.IsCompleted, "the long-poll holds while the head is the one it names");
        var m2 = await publisher.PublishAsync(R(2));
        var woke = await poll.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((200, Tag(m2.Name), m2.Text), (woke.Status, woke.ETag, woke.Text), "the long-poll wakes with the new head");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"woken in {clock.ElapsedMilliseconds} ms, not after its wait");
        clock.Restart();
        var idle = await poller.SendAsync("GET", "/c/test/head", [("If-None-Match", Tag(m2.Name)), ("Prefer", "wait=1")]);
        Assert.Equal((304, Tag(m2.Name), "wait=1"), (idle.Status, idle.ETag, idle.Head.Header("Preference-Applied")), "an unchanged head after the wait: 304 (RFC 7240 §4.3)");
        Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(0.9) && idle.Body.Length == 0, $"304 after {clock.ElapsedMilliseconds} ms with no body");
        var now = await poller.SendAsync("GET", "/c/test/head", [("If-None-Match", Tag(m2.Name))]);
        Assert.Equal(304, now.Status, "a conditional GET without Prefer answers at once");
        var capped = poller.SendAsync("GET", "/c/test/head", [("If-None-Match", Tag(m2.Name)), ("Prefer", "wait=600")]);
        var m3 = await publisher.PublishAsync(R(3));
        Assert.Equal(Tag(m3.Name), (await capped).ETag, "a wait over 25 s is held too, and woken");
    });

    [Law("channel/compare-and-swap")]
    public static void CompareAndSwap() => Run("cas", async loop => {
        var client = loop.Client();
        var publisher = loop.Publisher(client);
        var m1 = await publisher.PublishAsync(R(1));
        var m2 = await publisher.PublishAsync(R(2));
        Assert.True(m2.Parent == m1.Name && m2.Sequence == 2, "the publisher composes on the head");
        var first = Signatures.Sign(new Publisher(client, "main", Releases.Cert, Releases.SignerSecret).Compose(R(1), null), Releases.Cert, Releases.SignerSecret);
        var created = await client.SendAsync("PUT", "/c/main/head", [Plain, ("If-None-Match", "*")], Ascii(first.Text));
        Assert.Equal((201, Tag(first.Name)), (created.Status, created.ETag), "a channel's first head is created: 201 (RFC 9110 §9.3.4)");
        Task<Response> Put(Manifest m, params (string, string)[] condition) => client.SendAsync("PUT", "/c/test/head", [Plain, .. condition], Ascii(m.Text));
        var rival = Signatures.Sign(publisher.Compose(R(9), m1), Releases.Cert, Releases.SignerSecret);
        var stale = await Put(rival, ("If-Match", Tag(m1.Name)));
        Assert.Equal((412, Tag(m2.Name)), (stale.Status, stale.ETag), "a stale parent is refused with the current head's ETag");
        // With the correct HTTP precondition, the signed body must still follow this exact parent.
        var fork = Signatures.Sign(publisher.Compose(R(3), m2) with { Parent = m1.Name }, Releases.Cert, Releases.SignerSecret);
        foreach (var (body, code) in new[] { (fork, "REL15"), (m1, "REL16") }) {
            var conflict = await Put(body, ("If-Match", Tag(m2.Name)));
            Assert.True(conflict.Status == 422 && conflict.Text.StartsWith(code, StringComparison.Ordinal), $"expected 422 {code} for {body.Sequence} on 2");
        }
        Assert.Equal(Tag(m2.Name), (await client.SendAsync("GET", "/c/test/head")).ETag, "the head did not move");
        Assert.Equal(412, (await Put(m1, ("If-None-Match", "*"))).Status, "a first manifest when the channel has a head");
        Assert.Equal(428, (await Put(rival)).Status, "a PUT with no precondition (RFC 6585 §3)");
        var skip = Signatures.Sign(publisher.Compose(R(9), m2) with { Sequence = 4 }, Releases.Cert, Releases.SignerSecret);
        var skipped = await Put(skip, ("If-Match", Tag(m2.Name)));
        Assert.True(skipped.Status == 422 && skipped.Text.Contains("successor", StringComparison.Ordinal), $"sequence 4 on sequence 2 is not the parent's successor: {skipped.Status} {skipped.Text}");
        var m3 = Signatures.Sign(publisher.Compose(R(3), m2), Releases.Cert, Releases.SignerSecret);
        var forged = await Put(m3 with { Signature = m2.Signature }, ("If-Match", Tag(m2.Name)));
        Assert.True(forged.Status is 409 or 422, "a forged signature never becomes the head");
        var missing = await Put(m3, ("If-Match", Tag(m2.Name)));
        var lacks = new[] { "stub linux 3", "stub win 3", "node linux 3", "node win 3", "world slice 3", "shader 3" }.Select(s => Digest.Of(Ascii(s)).ToString()).Order(StringComparer.Ordinal);
        Assert.Equal((409, string.Join('\n', lacks) + "\n"), (missing.Status, missing.Text), "a closure the server lacks: 409 with the missing hashes, one per line");
        foreach (var bytes in new[] { "stub linux 3", "stub win 3", "node linux 3", "node win 3", "world slice 3", "shader 3" }.Select(Ascii)) {
            Assert.Equal(201, (await client.SendAsync("PUT", $"/o/{Digest.Of(bytes)}", [Octet], bytes)).Status, "pushing a missing object");
        }
        var refused = await Put(m3 with { Signature = m2.Signature }, ("If-Match", Tag(m2.Name)));
        Assert.True(refused.Status == 422 && refused.Text.StartsWith("REL14", StringComparison.Ordinal), $"another manifest's signature: {refused.Status} {refused.Text}");
        var swapped = await Put(m3, ("If-Match", Tag(m2.Name)));
        Assert.Equal((200, Tag(m3.Name)), (swapped.Status, swapped.ETag), "the swap on the right parent");
        Assert.Equal(0, swapped.Body.Length, "the swap's 200 has no body");
        var again = await Put(m3, ("If-Match", Tag(m2.Name)));
        Assert.Equal((412, Tag(m3.Name)), (again.Status, again.ETag), "a retried swap that already landed reads as 412 with its own name");
    });

    [Law("channel/tamper")]
    public static void Tamper() => Run("tamper", async loop => {
        var client = loop.Client();
        var bytes = Ascii("an object of the slice");
        var name = Digest.Of(bytes);
        var wrong = await client.SendAsync("PUT", $"/o/{name}", [Octet], Ascii("an object of the slicE"));
        Assert.True(wrong.Status == 422 && wrong.Text.Contains("hash to another name", StringComparison.Ordinal), $"bytes that do not hash to the path's name: {wrong.Status} {wrong.Text}");
        Assert.Equal(404, (await client.SendAsync("HEAD", $"/o/{name}")).Status, "the refused bytes were not stored");
        Assert.Equal(201, (await client.SendAsync("PUT", $"/o/{name}", [Octet], bytes)).Status, "the right bytes are stored");
        Assert.Equal(200, (await client.SendAsync("PUT", $"/o/{name}", [Octet], bytes)).Status, "and are then present");
        File.WriteAllBytes(loop.Server.Store.PathOf(name), Ascii("an object of the slicE"));  // the server's disk is altered
        var local = new Store(Path.Combine(loop.Dir, "..", "tamper-client"));
        File.Delete(local.PathOf(name));
        Assert.Equal(FetchResult.Mismatch, await client.FetchAsync(name, local), "the client refuses bytes that do not hash to their name");
        Assert.True(!local.Has(name) && !Directory.EnumerateFiles(Path.Combine(local.Root, "tmp")).Any(), "and keeps nothing, not even its temporary file");
        File.WriteAllBytes(loop.Server.Store.PathOf(name), bytes);
        Assert.Equal(FetchResult.Present, await client.FetchAsync(name, local), "the true bytes are fetched");
        Assert.Bytes(bytes, local.Read(name), "and stored under their name");
        Assert.Equal(FetchResult.Absent, await client.FetchAsync(Digest.Of(Ascii("never pushed")), local), "an object the channel lacks");
    });

    [Law("channel/range")]
    public static void Range() => Run("range", async loop => {
        var client = loop.Client();
        var bytes = Enumerable.Range(0, 1000).Select(i => (byte)(i * 7)).ToArray();
        var name = Digest.Of(bytes);
        Assert.Equal(201, (await client.SendAsync("PUT", $"/o/{name}", [Octet], bytes)).Status, "stored");
        var whole = await client.SendAsync("GET", $"/o/{name}");
        Assert.Equal((200, Tag(name), "public, max-age=31536000, immutable"), (whole.Status, whole.ETag, whole.Head.Header("Cache-Control")), "the whole object, immutable (RFC 8246)");
        Assert.Bytes(bytes, whole.Body, "its bytes");
        var head = await client.SendAsync("HEAD", $"/o/{name}");
        Assert.Equal((200, "1000", 0), (head.Status, head.Head.Header("Content-Length"), head.Body.Length), "HEAD: the length and no body");
        var first = await client.SendAsync("GET", $"/o/{name}", [("Range", "bytes=0-127")]);
        Assert.Equal((206, "bytes 0-127/1000"), (first.Status, first.Head.Header("Content-Range")), "a range (RFC 9110 §14)");
        Assert.Bytes(bytes.AsSpan(0, 128), first.Body, "the range's bytes");
        var tail = await client.SendAsync("GET", $"/o/{name}", [("Range", "bytes=990-2000")]);
        Assert.Equal((206, "bytes 990-999/1000"), (tail.Status, tail.Head.Header("Content-Range")), "a last byte past the end is the end");
        Assert.Bytes(bytes.AsSpan(990), tail.Body, "the tail's bytes");
        var beyond = await client.SendAsync("GET", $"/o/{name}", [("Range", "bytes=1000-1001")]);
        Assert.Equal((416, "bytes */1000"), (beyond.Status, beyond.Head.Header("Content-Range")), "an unsatisfiable range");
        Assert.Equal(404, (await client.SendAsync("GET", $"/o/{Digest.Of([1])}")).Status, "an absent object");
        Assert.Equal(404, (await client.SendAsync("HEAD", $"/o/{Digest.Of([1])}")).Status, "HEAD on an absent object");
    });

    [Law("channel/builds")]
    public static void Builds() => Run("builds", async loop => {
        var client = loop.Client();
        foreach (var bytes in new[] { Ascii(Releases.Cert.Text), Ascii("an image"), Ascii("an interface") }) {
            await client.SendAsync("PUT", $"/o/{Digest.Of(bytes)}", [Octet], bytes);
        }
        var key = Digest.Of(Ascii("a build_key"));
        var unsigned = new BuildAssociation("test", key, new Product(Digest.Of(Ascii("an image")), 8), new Product(Digest.Of(Ascii("an interface")), 12), Seq<Product>.Empty, Releases.Cert.Name, P384Signature.PlaceholderHex);
        var b = Signatures.Sign(unsigned, Releases.Cert, Releases.SignerSecret);
        Assert.Equal(404, (await client.SendAsync("GET", $"/d/{key}")).Status, "no association yet");
        Assert.Equal(428, (await client.SendAsync("PUT", $"/d/{key}", [Plain], Ascii(b.Text))).Status, "publishing needs If-None-Match: *");
        var forged = await client.SendAsync("PUT", $"/d/{key}", [Plain, ("If-None-Match", "*")], Ascii(unsigned.Text));
        Assert.True(forged.Status == 422 && forged.Text.StartsWith("REL14", StringComparison.Ordinal), $"an unsigned association: {forged.Status} {forged.Text}");
        Assert.Equal(422, (await client.SendAsync("PUT", $"/d/{Digest.Of([2])}", [Plain, ("If-None-Match", "*")], Ascii(b.Text))).Status, "an association under another build_key's path");
        Assert.Equal(201, (await client.SendAsync("PUT", $"/d/{key}", [Plain, ("If-None-Match", "*")], Ascii(b.Text))).Status, "published");
        var got = await client.SendAsync("GET", $"/d/{key}");
        Assert.Equal((200, b.Text), (got.Status, got.Text), "fetched");
        Signatures.Verify(BuildAssociation.Parse(got.Text), Releases.Cert, Releases.Root, Now);
        Assert.Equal(412, (await client.SendAsync("PUT", $"/d/{key}", [Plain, ("If-None-Match", "*")], Ascii(b.Text))).Status, "associations are immutable");
        var lacking = Signatures.Sign(unsigned with { Key = Digest.Of([3]), Image = new Product(Digest.Of([4]), 1) }, Releases.Cert, Releases.SignerSecret);
        var missing = await client.SendAsync("PUT", $"/d/{Digest.Of([3])}", [Plain, ("If-None-Match", "*")], Ascii(lacking.Text));
        Assert.Equal((409, Digest.Of([4]) + "\n"), (missing.Status, missing.Text), "outputs the server lacks");
    });

    static string ReportText(int n) => new Report(Slice.World, Digest.Of([2]), 0, Releases.Second.Name, Digest.Of([(byte)n]), true, (ulong)(300 + n), "").Text(P384Signature.Placeholder());

    [Law("channel/reports")]
    public static void Reports() => Run("reports", async loop => {
        var client = loop.Client();
        Assert.Equal(204, (await client.SendAsync("GET", "/r/test?after=0")).Status, "no reports yet");
        for (var n = 1; n <= 2; n++) {
            var posted = await client.SendAsync("POST", "/r/test", [Plain], Ascii(ReportText(n)));
            Assert.Equal((201, $"/r/test/{n}"), (posted.Status, posted.Head.Header("Location")), $"report {n}, numbered in arrival order");
        }
        Assert.Equal((200, ReportText(1)), ((await client.SendAsync("GET", "/r/test/1")).Status, (await client.SendAsync("GET", "/r/test/1")).Text), "one report by number");
        Assert.Equal(404, (await client.SendAsync("GET", "/r/test/3")).Status, "a report not yet posted");
        var list = await client.SendAsync("GET", "/r/test?after=0");
        Assert.Equal($"report 1 {ReportText(1).Length}\n{ReportText(1)}report 2 {ReportText(2).Length}\n{ReportText(2)}", list.Text, "every report after 0, framed by number and length");
        Assert.Equal(list.Text, (await client.SendAsync("GET", "/r/test")).Text, "the bare path is after=0");
        var clock = Stopwatch.StartNew();
        var none = await client.SendAsync("GET", "/r/test?after=2", [("Prefer", "wait=1")]);
        Assert.True(none.Status == 204 && clock.Elapsed >= TimeSpan.FromSeconds(0.9), $"none newer after the wait: 204 after {clock.ElapsedMilliseconds} ms");
        var waiter = loop.Client();
        var wait = waiter.SendAsync("GET", "/r/test?after=2", [("Prefer", "wait=25")]);
        await Task.Delay(200);
        await client.SendAsync("POST", "/r/test", [Plain], Ascii(ReportText(3)));
        var woke = await wait.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal($"report 3 {ReportText(3).Length}\n{ReportText(3)}", woke.Text, "a waiting reader is woken by the next report");
        var bad = await client.SendAsync("POST", "/r/test", [Plain], Ascii("puck-report 2\n"));
        Assert.True(bad.Status == 422 && bad.Text.StartsWith("INP12", StringComparison.Ordinal), $"a text that is not a report: {bad.Status} {bad.Text}");
        await loop.Restart();
        var after = loop.Client();
        Assert.Equal("/r/test/4", (await after.SendAsync("POST", "/r/test", [Plain], Ascii(ReportText(4)))).Head.Header("Location"), "numbering continues after a restart on the same store");
    });

    [Law("channel/restart")]
    public static void Restart() => Run("restart", async loop => {
        var m1 = await loop.Publisher(loop.Client()).PublishAsync(R(1));
        await loop.Restart();
        var client = loop.Client();
        Assert.Equal(Tag(m1.Name), (await client.SendAsync("GET", "/c/test/head")).ETag, "the head survives a restart");
        var m2 = await loop.Publisher(client).PublishAsync(R(2));
        Assert.Equal(m1.Name, m2.Parent, "and the next release follows it");
        var stored = await client.SendAsync("GET", $"/o/{m1.Name}");
        Assert.Bytes(Ascii(m1.Text), stored.Body, "a manifest is an object too, so a node can walk parents back (release.md §3)");
    });

    /// <summary>The spec's own refusal vectors (spec/vectors/channel/refuse-*.hex), sent as raw bytes.</summary>
    [Law("channel/stream-limit")]
    public static void StreamLimit() => Run("stream-limit", async loop => {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, loop.Port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Ascii($"PUT /o/{Digest.Of([1])} HTTP/1.1\r\nHost: localhost\r\nContent-Length: 4294967297\r\n\r\n"));
        var reply = HttpMessage.Decode(await ReadAll(stream));
        Assert.Equal(413, reply.Status, "4 GiB plus one byte reaches the server's object limit without sending a body");
    });

    [Law("channel/refusals")]
    public static void Refusals() => Run("refusals", async loop => {
        foreach (var (vector, status, header) in new[] {
            ("refuse-truncated", 400, ""), ("refuse-version", 400, ""), ("refuse-header", 400, ""), ("refuse-chunked", 501, ""),
            ("refuse-path", 404, ""), ("refuse-method", 405, "Allow: GET, HEAD, PUT"), ("refuse-large", 431, ""),
        }) {
            var bytes = Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, "channel", vector + ".hex")));
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, loop.Port);
            var stream = tcp.GetStream();
            await stream.WriteAsync(bytes);
            tcp.Client.Shutdown(SocketShutdown.Send);
            var reply = Encoding.ASCII.GetString(await ReadAll(stream));
            Assert.True(reply.StartsWith($"HTTP/1.1 {status} ", StringComparison.Ordinal), $"{vector}: expected {status}, got '{reply.Split("\r\n")[0]}'");
            Assert.True(header == "" || reply.Contains("\r\n" + header + "\r\n", StringComparison.Ordinal), $"{vector}: the response carries '{header}'");
        }
        var client = loop.Client();
        Assert.Equal(405, (await client.SendAsync("POST", "/r/test/1", [Plain], [])).Status, "POST to a numbered report");
        Assert.Equal(413, (await client.SendAsync("PUT", "/c/test/head", [Plain], new byte[ChannelServer.MaxText + 1])).Status, "a manifest over the text limit");
    });

    /// <summary>
    /// A body refused unread is still being sent: the server says it will close, ends its side and goes on taking the rest, so
    /// that a reset never destroys the answer (RFC 9112 §9.6). Each round sends on long after the answer.
    /// </summary>
    [Law("channel/refused-body-keeps-its-answer")]
    public static void RefusedBody() => Run("refused-body", async loop => {
        var body = new byte[ChannelServer.MaxText + 1];
        foreach (var request in new[] { "PUT /c/test/head", "POST /r/test" }) {
            using var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync(IPAddress.Loopback, loop.Port);
            var stream = tcp.GetStream();
            await stream.WriteAsync(Ascii($"{request} HTTP/1.1\r\nHost: x\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\n\r\n"));
            for (var at = 0; at < body.Length; at += 1 << 18) {
                await stream.WriteAsync(body.AsMemory(at, Math.Min(1 << 18, body.Length - at)));
                await Task.Delay(30);
            }
            var reply = Encoding.ASCII.GetString(await ReadAll(stream));
            Assert.True(reply.StartsWith("HTTP/1.1 413 ", StringComparison.Ordinal) && reply.Contains("\r\nConnection: close\r\n", StringComparison.Ordinal), $"{request}: expected 413 and Connection: close, got '{reply}'");
        }
        var client = loop.Client();
        for (var round = 0; round < 50; round++) {
            Assert.Equal(413, (await client.SendAsync("PUT", "/c/test/head", [Plain], body)).Status, $"round {round}: a manifest over the text limit");
            Assert.Equal(404, (await client.SendAsync("GET", "/c/test/head")).Status, $"round {round}: the next request opens a new connection");
        }
    });

    /// <summary>An answer that comes while the body is going out is the answer, even from a server that takes no more of it (RFC 9112 §9.5).</summary>
    [Law("channel/answer-while-sending")]
    public static void AnswerWhileSending() => Task.Run(async () => {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await using var client = new ChannelClient("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        var sending = client.SendAsync("PUT", "/c/test/head", [Plain], new byte[32 << 20]);
        using var peer = await listener.AcceptTcpClientAsync();
        var server = new HttpConnection(peer.GetStream());
        await server.ReadHeadAsync(default);
        await server.WriteAsync(HttpMessage.Response(413, "Content Too Large", [Plain, ("Connection", "close")], Ascii("too large\n")), default);
        var reply = await sending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((413, "too large\n"), (reply.Status, Encoding.ASCII.GetString(reply.Body)), "the refusal, with most of 32 MiB never read");
    }).GetAwaiter().GetResult();

    static async Task<byte[]> ReadAll(NetworkStream stream) {
        var all = new MemoryStream();
        await stream.CopyToAsync(all).WaitAsync(TimeSpan.FromSeconds(10));
        return all.ToArray();
    }
}
