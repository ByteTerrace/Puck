using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Puck.Channel;
using Puck.Compiler;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// A channel server that does what a law tells it: it serves the releases composed on it as spec/channel.md says, unless
/// <see cref="Answer"/> takes a request and answers it as a failing or a lying server would. One request per connection, as the stub asks.
/// </summary>
sealed class HostileChannel : IAsyncDisposable {
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource ended = new();
    readonly Task accepting;
    readonly ConcurrentDictionary<string, byte[]> objects = new();

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>When each of them came (Stopwatch's clock).</summary>
    public ConcurrentQueue<long> Times { get; } = new();

    /// <summary>Takes a request's path and the stream to answer on, and says whether it did; else the server answers honestly.</summary>
    public Func<string, NetworkStream, CancellationToken, Task<bool>>? Answer { get; set; }

    public Manifest? Head { get; set; }
    public string At { get; }
    public IEnumerable<byte[]> Objects => objects.Values;

    public HostileChannel() {
        listener.Start();
        At = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        accepting = Accept();
    }

    public Digest Put(byte[] bytes) {
        var name = Digest.Of(bytes);
        objects[name.ToString()] = bytes;
        return name;
    }

    /// <summary>Release k: a node whose run is given (it says "release k" when none is), this machine's stub, and the worlds given.</summary>
    public Manifest Release(int k, byte[] stub, string? run = null, IEnumerable<byte[]>? more = null, (string Family, byte[] Plan)[]? worlds = null, string globals = "") {
        run ??= $"  host.log(\"release {k}\", {($"release {k}").Length})\n  return 0";
        var image = StubLaws.ImageOf(StubLaws.Compile($"module Rel{k}\n{globals}\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 {{\n{run}\n}}\n"), $"Rel{k}");
        var code = new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) };
        var (mine, os) = OperatingSystem.IsWindows() ? ("win", PlanOs.Windows) : ("linux", PlanOs.Linux);
        var node = StubLaws.NodePlan(code, 0, os).Encode();
        var release = new Release([(mine, stub)], [(mine, node)], worlds ?? [], [image, .. more ?? []]);
        foreach (var b in (byte[][])[stub, node, image, .. more ?? [], .. (worlds ?? []).Select(w => w.Plan), Encoding.ASCII.GetBytes(Releases.Cert.Text)]) {
            Put(b);
        }
        var composed = new Publisher(new ChannelClient("127.0.0.1", 1), "test", Releases.Cert, Releases.SignerSecret).Compose(release, Head);
        Head = Signatures.Sign(composed, Releases.Cert, Releases.SignerSecret);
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
                    if (await stream.ReadAsync(one, ended.Token) != 1) {
                        return;
                    }
                    head.Append((char)one[0]);
                }
                var path = head.ToString().Split(' ')[1];
                Times.Enqueue(System.Diagnostics.Stopwatch.GetTimestamp());
                Requests.Enqueue(path);
                if (Answer is { } answer && await answer(path, stream, ended.Token)) {
                    return;
                }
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

    public static async Task Respond(NetworkStream stream, int status, byte[] body, string headers = "") {
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\n{headers}{(status == 304 ? "" : $"Content-Length: {body.Length}\r\n")}\r\n"));
        if (status != 304) {
            await stream.WriteAsync(body);
        }
    }

    public async ValueTask DisposeAsync() {
        await ended.CancelAsync();
        listener.Stop();
        await accepting;
        ended.Dispose();
    }
}
