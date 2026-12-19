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
}
