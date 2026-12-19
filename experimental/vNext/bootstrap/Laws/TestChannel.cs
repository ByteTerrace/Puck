using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Puck.Channel;
using Puck.Compiler;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

// A loopback channel that lets the other copy update the store during a request.
sealed class TestChannel : IAsyncDisposable {
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource ended = new();
    readonly Task accepting;
    readonly ConcurrentDictionary<string, byte[]> objects = new();

    public Action<string>? Requested { get; set; }

    public Manifest? Head { get; set; }
    public string At { get; }
    public IEnumerable<byte[]> Objects => objects.Values;

    public TestChannel() {
        listener.Start();
        At = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        accepting = Accept();
    }

    void Put(byte[] bytes) {
        var name = Digest.Of(bytes);
        objects[name.ToString()] = bytes;
    }

    // Release k: a node whose run is given (it says "release k" when none is), this machine's stub, and the worlds given.
    public Manifest Release(int k, byte[] stub, string? run = null, (string Family, byte[] Plan)[]? worlds = null, string globals = "", Certificate? cert = null) {
        cert ??= Releases.Cert;
        run ??= $"  host.log(\"release {k}\", {($"release {k}").Length})\n  return 0";
        var image = StubLaws.ImageOf(StubLaws.Compile($"module Rel{k}\n{globals}\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 {{\n{run}\n}}\n"), $"Rel{k}");
        var code = new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) };
        var (mine, os) = OperatingSystem.IsWindows() ? ("win", PlanOs.Windows) : ("linux", PlanOs.Linux);
        var node = StubLaws.NodePlan(code, 0, os).Encode();
        var release = new Release([(mine, stub)], [(mine, node)], worlds ?? [], [image]);
        foreach (var b in (byte[][])[stub, node, image, .. (worlds ?? []).Select(w => w.Plan), Encoding.ASCII.GetBytes(cert.Text)]) Put(b);
        var composed = new Publisher(new ChannelClient("127.0.0.1", 1), "test", cert, Releases.SignerSecret).Compose(release, Head);
        Head = Signatures.Sign(composed, cert, Releases.SignerSecret);
        Put(Encoding.ASCII.GetBytes(Head.Text));
        return Head;
    }

    async Task Accept() {
        while (!ended.IsCancellationRequested) {
            TcpClient client;
            try {
                client = await listener.AcceptTcpClientAsync(ended.Token);
            } catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) {
                return;
            }
            _ = Task.Run(() => Serve(client));
        }
    }

    async Task Serve(TcpClient client) {
        using (client) {
            try {
                var stream = client.GetStream();
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
                    if (await stream.ReadAsync(one, ended.Token) != 1) return;
                    head.Append((char)one[0]);
                }
                var path = head.ToString().Split(' ')[1];
                Requested?.Invoke(path);
                if (path == "/c/test/head" && Head is { } h) {
                    await Respond(stream, head.ToString().Contains($"\"{h.Name}\"", StringComparison.Ordinal) ? 304 : 200, Encoding.ASCII.GetBytes(h.Text), $"ETag: \"{h.Name}\"\r\n");
                } else if (path.StartsWith("/o/", StringComparison.Ordinal) && objects.TryGetValue(path[3..], out var bytes)) {
                    await Respond(stream, 200, bytes);
                } else {
                    await Respond(stream, 404, []);
                }
            } catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) {
                // The stub went away, or the law ended: either is the law's to judge.
            }
        }
    }

    static async Task Respond(NetworkStream stream, int status, byte[] body, string headers = "") {
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\n{headers}{(status == 304 ? "" : $"Content-Length: {body.Length}\r\n")}\r\n"));
        if (status != 304) await stream.WriteAsync(body);
    }

    public async ValueTask DisposeAsync() {
        await ended.CancelAsync();
        listener.Stop();
        await accepting;
        ended.Dispose();
    }
}

public static class Releases {
    // Public test scalars (spec/release.md, example of a signing input).
    public static byte[] RootSecret { get; } = TestKey("puck.test.root");
    public static byte[] SignerSecret { get; } = TestKey("puck.test.signer");
    public static string Root { get; } = Signatures.PublicKey(RootSecret);
    public static Certificate Cert { get; } = Signatures.Sign(
        new Certificate(Signatures.PublicKey(SignerSecret), new[] { "main", "test" }, 1830297600, Root, P384Signature.PlaceholderHex), RootSecret);
    static byte[] TestKey(string name) => System.Security.Cryptography.SHA384.HashData(Hash.Tag(name + ".ecdsa"));
}
