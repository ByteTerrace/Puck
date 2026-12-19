using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The stub's update against a channel that fails or lies (spec/release.md §3): whatever the network does, the launch runs a
/// whole, verified release, in a bounded time.
/// </summary>
public static partial class StubLaws {
    /// <summary>A store installed at the channel's head as it is now, with the server in its record and this machine's stub under stubs/.</summary>
    static string StoreAt(string name, HostileChannel channel, (string Hex, byte[] Bytes) stub, string more = "") {
        var store = Path.Combine(Fresh(name), "store");
        foreach (var b in channel.Objects) {
            Put(store, b);
        }
        PutStub(store, stub);
        var zero = new string('0', 64);
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed($"puck-install 1\nchannel test\nserver {channel.At}\nactive {stub.Hex}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {channel.Head!.Name}\nsequence {channel.Head.Sequence}\n{more}"));
        return store;
    }

    static string StubFile(string store, string hex) => Path.Combine(store, "stubs", hex, Windows ? "puck.exe" : "puck");

    static void PutStub(string store, (string Hex, byte[] Bytes) stub) {
        var path = StubFile(store, stub.Hex);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, stub.Bytes);
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    static (Ran Ran, TimeSpan Took) Timed(params string[] args) {
        var watch = Stopwatch.StartNew();
        var ran = Run(args);
        return (ran, watch.Elapsed);
    }

    /// <summary>
    /// A channel that takes the connection and goes silent, before its answer or inside an object, and one that gives an object a
    /// byte at a time, hold a launch for no more than the stub's patience: it then runs the installed release, and the record and the
    /// store are as they were.
    /// </summary>
    [Law("stub/silent-channel", Slow = true)]
    public static void SilentChannel() => SilentChannelAsync().GetAwaiter().GetResult();

    static async Task SilentChannelAsync() {
        var a = StubA;
        async Task One(string what, Func<string, NetworkStream, CancellationToken, Task<bool>> answer) {
            await using var channel = new HostileChannel();
            channel.Release(1, a.Bytes);
            var store = StoreAt("silent-" + what, channel, a);
            var before = File.ReadAllText(Path.Combine(store, "install"));
            channel.Release(2, a.Bytes);
            channel.Answer = answer;
            var (ran, took) = await Task.Run(() => Timed("run", store));
            Console.WriteLine($"{what}: {took.TotalSeconds:0.0} s: {ran.Output.TrimEnd().Replace("\n", " | ", StringComparison.Ordinal)}");
            Assert.True(ran.Exit == 0 && ran.Output.EndsWith("running the installed release\nrelease 1\n", StringComparison.Ordinal), $"{what}: the installed release runs; exit {ran.Exit}: {ran.Output}");
            Assert.True(took < TimeSpan.FromSeconds(15), $"{what}: the launch took {took.TotalSeconds:0.0} s");
            Assert.Equal(before, File.ReadAllText(Path.Combine(store, "install")), $"{what}: the record");
            Assert.True(!Directory.Exists(Path.Combine(store, "tmp")) || Directory.GetFiles(Path.Combine(store, "tmp")).Length == 0, $"{what}: nothing left in tmp");
        }
        async Task Silence(CancellationToken end) => await Task.Delay(Timeout.Infinite, end);
        await Task.WhenAll(
            One("no-answer", async (_, _, end) => { await Silence(end); return true; }),
            One("half-an-object", async (path, stream, end) => {
                if (!path.StartsWith("/o/", StringComparison.Ordinal)) {
                    return false;
                }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 1000\r\n\r\nhalf"u8.ToArray(), end);
                await Silence(end);
                return true;
            }),
            One("a-trickle", async (path, stream, end) => {
                if (!path.StartsWith("/o/", StringComparison.Ordinal)) {
                    return false;
                }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 1000000\r\n\r\n"u8.ToArray(), end);
                while (true) {
                    await stream.WriteAsync("x"u8.ToArray(), end);
                    Thread.Sleep(20);
                }
            }));
    }

    /// <summary>
    /// A channel that says an object is longer than the manifest does, and goes on sending, gets no more of the disk than the head's own
    /// line allows (PKM20); nor does one that gives a certificate without end, which no line sizes.
    /// </summary>
    [Law("stub/lying-length", Slow = true)]
    public static void LyingLength() => LyingLengthAsync().GetAwaiter().GetResult();

    static async Task LyingLengthAsync() {
        var a = StubA;
        foreach (var what in new[] { "object", "certificate" }) {
            await using var channel = new HostileChannel();
            channel.Release(1, a.Bytes);
            var store = StoreAt("lying-" + what, channel, a);
            channel.Release(2, a.Bytes);
            var certificate = "/o/" + Digest.Of(Encoding.ASCII.GetBytes(Releases.Cert.Text));
            if (what == "certificate") {
                File.Delete(Path.Combine(store, "objects", certificate[3..]));
            }
            long sent = 0;
            channel.Answer = async (path, stream, end) => {
                if (!path.StartsWith("/o/", StringComparison.Ordinal)) {
                    return false;
                }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 1099511627776\r\n\r\n"u8.ToArray(), end);
                var part = new byte[1 << 16];
                for (; sent < 256 << 20; sent += part.Length) {       // no further: this machine's disk is real
                    await stream.WriteAsync(part, end);
                }
                return true;
            };
            var (ran, took) = await Task.Run(() => Timed("run", store));
            Console.WriteLine($"{what}: the stub took at most {sent >> 10} KiB in {took.TotalSeconds:0.0} s: {ran.Output.TrimEnd().Replace("\n", " | ", StringComparison.Ordinal)}");
            Assert.True(ran.Exit == 0 && ran.Output == "refused PKM20; running the installed release\nrelease 1\n", $"{what}: refused, and the installed release runs; exit {ran.Exit}: {ran.Output}");
            Assert.True(sent < 16 << 20, $"{what}: the stub took {sent >> 20} MiB");
        }
    }

    /// <summary>Ranges that never advance (a 206 whose last byte is before its first, and no bytes) end the fetch at the first of them.</summary>
    [Law("stub/range-stands-still", Slow = true)]
    public static void RangeStandsStill() => RangeStandsStillAsync().GetAwaiter().GetResult();

    static async Task RangeStandsStillAsync() {
        await using var channel = new HostileChannel();
        var asked = 0;
        channel.Answer = async (_, stream, _) => {
            var first = Interlocked.Increment(ref asked) == 1;
            if (asked > 200) {
                return false;                                         // 404: the loop has been shown
            }
            await HostileChannel.Respond(stream, 206, first ? new byte[100] : [], $"Content-Range: bytes {(first ? "0-99" : "100-99")}/1000\r\n");
            return true;
        };
        var store = Path.Combine(Fresh("range-still"), "store");
        var ran = await Task.Run(() => Run("fetch", store, channel.At, new string('a', 64), "100"));
        Says(ran, 1, "refused: the 206's Content-Range is not the range asked for\n", "a range that stands still");
        Assert.Equal(2, asked, "the requests made");
    }

    [System.Runtime.InteropServices.LibraryImport("ntdll.dll")]
    private static partial int NtSuspendProcess(nint process);

    [System.Runtime.InteropServices.LibraryImport("ntdll.dll")]
    private static partial int NtResumeProcess(nint process);

    static void Suspend(Process p, bool suspend) {
        if (OperatingSystem.IsWindows()) {
            Assert.Equal(0, suspend ? NtSuspendProcess(p.Handle) : NtResumeProcess(p.Handle), "Windows suspends and resumes the process");
            return;
        }
        using var kill = Process.Start("kill", [suspend ? "-STOP" : "-CONT", p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        kill.WaitForExit();
    }

    /// <summary>
    /// A stub suspended in the middle of a download for longer than its patience, as a machine that sleeps suspends it, goes on when it is
    /// resumed and makes the update: the time it did not run is not time it waited.
    /// </summary>
    [Law("stub/suspended-download", Slow = true)]
    public static void SuspendedDownload() => SuspendedDownloadAsync().GetAwaiter().GetResult();

    static async Task SuspendedDownloadAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("suspended", channel, a);
        var second = channel.Release(2, a.Bytes);
        var (half, rest) = (new TaskCompletionSource(), new TaskCompletionSource());
        var node = second.Nodes[0].Hash.ToString();
        var bytes = channel.Objects.Single(b => Digest.Of(b).ToString() == node);
        channel.Answer = async (path, stream, end) => {
            if (path != "/o/" + node) {
                return false;
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {bytes.Length}\r\n\r\n"), end);
            await stream.WriteAsync(bytes.AsMemory(0, bytes.Length / 2), end);
            half.SetResult();
            await rest.Task;
            await stream.WriteAsync(bytes.AsMemory(bytes.Length / 2), end);
            return true;
        };
        using var p = Start("run", store);
        try {
            await half.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await Task.Delay(100);
            Suspend(p, true);
            await Task.Delay(12_000);
            Suspend(p, false);
            await Task.Delay(500);
            rest.SetResult();
            var output = await p.StandardOutput.ReadToEndAsync();
            p.WaitForExit();
            Says(new Ran(p.ExitCode, output), 0, $"accepted head 2 {second.Name}\nrelease 2\n", "the update after 12 s suspended");
        } finally {
            Killed(p);
        }
    }

    /// <summary>
    /// The longest head there is, 1 MiB of object lines and the most worlds a head lists, under a signature nobody made, is read and refused (REL14) in no more than
    /// the time its bytes take, for a stub reads it whole before it can know who signed it; and one whose object is a role's too is refused.
    /// </summary>
    [Law("stub/longest-head", Alone = true, Slow = true)]
    public static void LongestHead() => LongestHeadAsync().GetAwaiter().GetResult();

    static async Task LongestHeadAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("longest", channel, a);
        var next = channel.Release(2, a.Bytes);
        Digest Name(string kind, int i) => Digest.Of(Encoding.ASCII.GetBytes($"{kind} {i}"));
        var worlds = Enumerable.Range(0, Manifest.MostWorlds).Select(i => new Role($"w{i:d5}", Name("world", i), 1)).ToArray();
        var objects = Enumerable.Range(0, 14_000).Select(i => new Product(Name("object", i), 1)).ToList();
        foreach (var (what, also, says) in new[] { ("every product once", (Digest?)null, "refused REL14"), ("a world's plan among the objects", worlds[^1].Hash, "refused REL06") }) {
            var listed = also is { } again ? [.. objects, new Product(again, 1)] : objects;
            var head = Encoding.ASCII.GetBytes((next with { Worlds = worlds, Objects = listed.OrderBy(o => o.Hash.ToString(), StringComparer.Ordinal).ToArray() }).Text);
            Assert.True(head.Length is > 1_000_000 and <= 1 << 20, $"a head of {head.Length} bytes");
            channel.Answer = async (path, stream, _) => {
                if (path != "/c/test/head") {
                    return false;
                }
                await HostileChannel.Respond(stream, 200, head);
                return true;
            };
            var (ran, took) = await Task.Run(() => Timed("run", store));
            Console.WriteLine($"{what}: {head.Length} bytes, {took.TotalMilliseconds:0} ms");
            Says(ran, 0, $"{says}; running the installed release\nrelease 1\n", what);
            Assert.True(took < TimeSpan.FromSeconds(1), $"{what}: the launch took {took.TotalSeconds:0.0} s");
        }
    }
}
