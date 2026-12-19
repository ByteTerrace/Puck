using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>A store whose files another program or the disk has damaged (spec/channel.md §4): what can be fetched again is, and the launch goes on.</summary>
public static partial class StubLaws {
    /// <summary>
    /// Each object a launch opens, damaged in each way a disk or a kill leaves one (a changed byte, cut short, empty, gone), is
    /// fetched again by the launch that meets it, though the channel has no new head; so is one the node asks host.fetch for, and
    /// one a later head needs.
    /// </summary>
    [Law("stub/damaged-objects", Slow = true)]
    public static void DamagedObjects() => DamagedObjectsAsync().GetAwaiter().GetResult();

    static async Task DamagedObjectsAsync() {
        var a = StubA;
        var asset = Encoding.ASCII.GetBytes("an object the node asks for");
        await using var channel = new HostileChannel();
        var first = channel.Release(1, a.Bytes, $$"""
              let name = stack(32)
              {{string.Join("\n  ", Digest.Of(asset).Bytes.ToArray().Select((b, i) => $"store(u8, name + {i}, {b})"))}}
              let length = stack(8)
              if host.fetch(name) == 0 and host.object(name, length) != null { host.log("release 1", 9) }
              return 0
            """, [asset]);
        var store = StoreAt("damaged", channel, a);
        string File_(string hex) => Path.Combine(store, "objects", hex);
        var names = Directory.GetFiles(Path.Combine(store, "objects")).Select(f => Path.GetFileName(f)!).ToArray();
        var stub = Hex(Digest.Of(a.Bytes));
        var certificate = Hex(Digest.Of(Encoding.ASCII.GetBytes(Releases.Cert.Text)));
        Says(Run("run", store), 0, "release 1\n", "the whole store");
        var ways = new (string What, Action<string> Do)[] {
            ("a changed byte", f => { var b = File.ReadAllBytes(f); b[b.Length / 2] ^= 1; File.WriteAllBytes(f, b); }),
            ("cut short", f => File.WriteAllBytes(f, File.ReadAllBytes(f)[..^1])),
            ("empty", f => File.WriteAllBytes(f, [])),
            ("gone", File.Delete),
        };
        var opened = 0;
        foreach (var name in names.Where(n => n != stub && n != certificate)) {       // a launch with no update opens neither
            opened++;
            var whole = File.ReadAllBytes(File_(name));
            foreach (var (what, damage) in ways) {
                damage(File_(name));
                Says(await Task.Run(() => Run("run", store)), 0, "release 1\n", $"object {name[..8]}, {what}");
                Assert.Bytes(whole, File.ReadAllBytes(File_(name)), $"object {name[..8]}, {what}: fetched again");
            }
        }
        Assert.Equal(4, opened, "the manifest, the node's plan, its image and the asset");
        // A later head needs the certificate and the stub it has in common with the installed one.
        foreach (var name in new[] { stub, certificate }) {
            ways[0].Do(File_(name));
        }
        var second = channel.Release(2, a.Bytes);
        Says(await Task.Run(() => Run("run", store)), 0, $"accepted head 2 {second.Name}\nrelease 2\n", "the next head over a damaged certificate and stub");
        Assert.True(first.Name != second.Name, "two releases");
    }

    /// <summary>
    /// A file another program has open to itself for a moment (a scanner, a backup) is waited for, as a record's writers wait: the
    /// record, the stub, and each object the launch opens. It is neither missing nor damaged, so nothing is fetched or repaired.
    /// </summary>
    [Law("stub/held-reads", Slow = true)]
    public static void HeldReads() => HeldReadsAsync().GetAwaiter().GetResult();

    static async Task HeldReadsAsync() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: a Linux program cannot keep another from reading a file");
        }
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("held-reads", channel, a);
        Says(Select(store), 0, "release 1\n", "nothing held");
        var certificate = Hex(Digest.Of(Encoding.ASCII.GetBytes(Releases.Cert.Text)));
        var files = Directory.GetFiles(Path.Combine(store, "objects")).Where(f => Path.GetFileName(f) != a.Hex && Path.GetFileName(f) != certificate)
            .Append(Path.Combine(store, "install")).Append(StubFile(store, a.Hex)).ToArray();
        Assert.Equal(5, files.Length, "the manifest, the node's plan, its image, the record and the stub");
        foreach (var file in files) {
            var before = channel.Requests.Count;
            using var held = Hold(file, FileShare.None);
            var run = Task.Run(() => Select(store));
            await Task.Delay(250);
            Assert.True(!run.IsCompleted, $"the launch waits for {Path.GetRelativePath(store, file)}: {(run.IsCompleted ? run.Result.Output : "")}");
            held.Dispose();
            Says(await run, 0, "release 1\n", $"{Path.GetRelativePath(store, file)} held for 250 ms");
            Assert.Equal(before + 1, channel.Requests.Count, "only the head is asked for");
        }
    }

    /// <summary>
    /// What a node hears of an object (spec/abi.md §5, fetch): 0 there, or given by the channel; 1 nobody has it; 2 the store's copy is damaged and
    /// the channel has no other, or gives wrong bytes; 3 the channel does not answer; 4 the store has it and cannot read it now, for another
    /// program holds the file or a part of it. One that is only held is not asked for, nor written again.
    /// </summary>
    [Law("stub/fetch-answers", Slow = true)]
    public static void FetchAnswers() => FetchAnswersAsync().GetAwaiter().GetResult();

    static async Task FetchAnswersAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        byte[][] objects = [.. new[] { "there", "given", "missing", "damaged", "wrong", "silent", "held", "held in part" }.Select(Encoding.ASCII.GetBytes)];
        var names = objects.Select(o => Digest.Of(o)).ToArray();
        channel.Release(1, a.Bytes, $$"""
              let name = stack(32)
              let line = stack(8)
              {{string.Concat(names.Select((n, k) => string.Concat(n.Bytes.ToArray().Select((v, i) => $"store(u8, name + {i}, {v})\n  ")) + $"store(u8, line + {k}, u8(48 + (host.fetch(name) & 7)))\n  "))}}
              host.log(line, 8)
              return 0
            """);
        var store = StoreAt("fetch-answers", channel, a);
        string Object(int k) => Path.Combine(store, "objects", Hex(names[k]));
        foreach (var k in new[] { 0, 3, 6, 7 }) {
            Put(store, objects[k]);
        }
        File.WriteAllText(Object(3), "damagep");
        channel.Put(objects[1]);
        channel.Answer = async (path, stream, _) => {
            if (path == $"/o/{names[4]}") {
                await HostileChannel.Respond(stream, 200, "wronp"u8.ToArray());
                return true;
            }
            return path == $"/o/{names[5]}";                           // the connection just ends
        };
        using var held = Windows ? Hold(Object(6), FileShare.None) : null;
        using var part = Windows ? new FileStream(Object(7), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite) : null;
        if (OperatingSystem.IsWindows()) {
            part!.Lock(4, 1);
        }
        Says(await Task.Run(() => Run("run", store)), 0, Windows ? "00122344\n" : "00122300\n", "there, given, missing, damaged, wrong, silent, held, held in part");
        Assert.True(!channel.Requests.Any(r => r == $"/o/{names[6]}" || r == $"/o/{names[7]}"), "an object that is only held is not asked for");
    }

    /// <summary>
    /// A stub whose bytes are its name's but which Linux may not execute, as a kill between its name and its mode once left it, or a copy of
    /// the store on a disk that keeps no modes: the launch makes it executable and runs it, and does not end 127 without a word each time.
    /// </summary>
    [Law("stub/not-executable", Slow = true)]
    public static void NotExecutable() => NotExecutableAsync().GetAwaiter().GetResult();

    static async Task NotExecutableAsync() {
        if (OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Windows programs have no mode that says they may be executed");
        }
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("not-executable", channel, a);
        File.SetUnixFileMode(StubFile(store, a.Hex), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Says(Select(store), 0, "release 1\n", "the launch");
        // What Linux will not start at all, here for its bytes and elsewhere for a disk mounted noexec, is said.
        var other = Encoding.ASCII.GetBytes("no program");
        var hex = Hex(Digest.Of(other));
        PutStub(store, (hex, other));
        var install = Path.Combine(store, "install");
        File.WriteAllText(install, InstallRecord.Sealed(File.ReadAllText(install).Replace($"active {a.Hex}", $"active {hex}", StringComparison.Ordinal)));
        Says(Select(store), 255, $"could not start stub {StubFile(store, hex)}; its disk may be mounted noexec, or keep no program's mode\n", "a stub that is no program");
    }

    /// <summary>
    /// A first install into a directory that is not there yet is in the store from its first write: another copy started meanwhile does not
    /// take what it is writing for what a killed writer left.
    /// </summary>
    [Law("stub/install-beside", Slow = true)]
    public static void InstallBeside() => InstallBesideAsync().GetAwaiter().GetResult();

    static async Task InstallBesideAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var (half, rest) = (new TaskCompletionSource(), new TaskCompletionSource());
        channel.Answer = async (path, stream, end) => {
            if (path != "/o/" + a.Hex || half.Task.IsCompleted) {
                return false;
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {a.Bytes.Length}\r\n\r\n"), end);
            await stream.WriteAsync(a.Bytes.AsMemory(0, a.Bytes.Length / 2), end);
            half.SetResult();
            await rest.Task;
            await stream.WriteAsync(a.Bytes.AsMemory(a.Bytes.Length / 2), end);
            return true;
        };
        var store = Path.Combine(Fresh("install-beside"), "store");
        var install = Task.Run(() => Select("install", store, channel.At, "test", a.Hex));
        await half.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Says(await Task.Run(() => Select(store)), 1, "refused: there is no install record in the store\n", "a copy started beside the install");
        rest.SetResult();
        var ran = await install;
        Assert.True(ran.Exit == 0, $"the install goes on; exit {ran.Exit}: {ran.Output}");
        Says(Select(store), 0, "release 1\n", "the launch after it");
    }

    /// <summary>
    /// The active stub missing or damaged under stubs/, as a first install killed before it placed it leaves it, or a disk: the selector
    /// places it again from the store's object, or from the channel when that is damaged too; with neither it runs the previous stub, and
    /// only with none of them refuses. A staged stub is placed again the same way before its trial.
    /// </summary>
    [Law("stub/damaged-stub", Slow = true)]
    public static void DamagedStub() => DamagedStubAsync().GetAwaiter().GetResult();

    static async Task DamagedStubAsync() {
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        channel.Release(1, b.Bytes, ReadyThen(1));
        var store = StoreAt("damaged-stub", channel, b);
        PutStub(store, a);
        var install = Path.Combine(store, "install");
        var zero = new string('0', 64);
        File.WriteAllText(install, InstallRecord.Sealed(File.ReadAllText(install).Replace($"previous {zero}", $"previous {a.Hex}", StringComparison.Ordinal)));
        var (placed, kept) = (StubFile(store, b.Hex), Path.Combine(store, "objects", b.Hex));
        void Flip(string file) {
            var bytes = File.ReadAllBytes(file);
            bytes[bytes.Length / 2] ^= 1;
            File.WriteAllBytes(file, bytes);
        }
        var again = $"placed the stub {b.Hex} again\n";
        foreach (var (what, harm) in new (string, Action)[] {
            ("a changed byte", () => Flip(placed)), ("gone, as a kill in the first install leaves it", () => Directory.Delete(Path.Combine(store, "stubs", b.Hex), true)),
            ("its object damaged too", () => { Flip(placed); Flip(kept); }), ("its object gone too", () => { File.Delete(placed); File.Delete(kept); }),
        }) {
            harm();
            Says(await Task.Run(() => Select(store)), 0, $"{again}release 1\n", what);
            Assert.Bytes(b.Bytes, File.ReadAllBytes(placed), $"{what}: the stub placed again");
            Says(await Task.Run(() => Select(store)), 0, "release 1\n", $"{what}: the launch after it");
        }
        // A trial whose staged stub was damaged before its launch.
        var record = File.ReadAllText(install);
        File.WriteAllText(install, InstallRecord.Sealed(record.Replace($"active {b.Hex}", $"active {a.Hex}", StringComparison.Ordinal).Replace($"previous {a.Hex}", $"previous {zero}", StringComparison.Ordinal).Replace($"trial {zero}", $"trial {b.Hex}", StringComparison.Ordinal)));
        Flip(placed);
        Says(Promoted(await Task.Run(() => Select(store)), b.Hex), 0, $"{again}release 1\n", "a staged stub");
        Assert.Equal(record, File.ReadAllText(install), "the staged stub is active, the other previous");
        // Nothing to place it from.
        channel.Answer = async (_, stream, _) => { await HostileChannel.Respond(stream, 404, []); return true; };
        foreach (var file in new[] { placed, kept }) {
            File.Delete(file);
        }
        var ran = await Task.Run(() => Select(store));
        Assert.True(ran.Exit == 0 && ran.Output.StartsWith($"the active stub {b.Hex} is missing or damaged, and the channel does not give it; running the previous one\n", StringComparison.Ordinal) && ran.Output.EndsWith("release 1\n", StringComparison.Ordinal), $"the previous stub: exit {ran.Exit}: {ran.Output}");
        Assert.Equal(record, File.ReadAllText(install), "the record still names the active stub, for a launch that can place it");
        File.Delete(StubFile(store, a.Hex));
        File.Delete(Path.Combine(store, "objects", a.Hex));
        Says(await Task.Run(() => Select(store)), 1, $"refused: the active stub {b.Hex} is missing or damaged, and the channel does not give it\n", "no stub at all");
    }
}
