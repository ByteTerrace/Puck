using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Two copies of the game on one store (spec/release.md §4): each replaces the install record, and neither may lose what the other wrote.</summary>
public static partial class StubLaws {
    static Digest Named(string text) => Digest.Of(Encoding.ASCII.GetBytes(text));

    /// <summary>
    /// What another copy writes into the record while this one downloads an update, or while it opens the manifest before it makes
    /// its worlds, is there afterwards: the checkpoint of a game that ended, and the world that copy made first.
    /// </summary>
    [Law("stub/copies-record", Slow = true)]
    public static void CopiesRecord() => CopiesRecordAsync().GetAwaiter().GetResult();

    static async Task CopiesRecordAsync() {
        var a = StubA;
        var (world, old, newer) = (Named("a world"), Named("an old checkpoint"), Named("the newer checkpoint"));
        var line = $"world slice {new string('1', 32)} {world}\n";
        await using (var channel = new HostileChannel()) {
            channel.Release(1, a.Bytes);
            var store = StoreAt("copies-update", channel, a, $"{line}checkpoint {world} {old}\n");
            var install = Path.Combine(store, "install");
            var second = channel.Release(2, a.Bytes);
            channel.Answer = (path, _, _) => {
                if (path == $"/o/{second.Objects[0].Hash}") {
                    File.WriteAllText(install, InstallRecord.Sealed(File.ReadAllText(install).Replace(old.ToString(), newer.ToString(), StringComparison.Ordinal)));
                }
                return Task.FromResult(false);
            };
            Says(await Task.Run(() => Run("run", store)), 0, $"accepted head 2 {second.Name}\nrelease 2\n", "the update");
            var r = RecordOf(store);
            Assert.Equal((2ul, second.Name, newer), (r.Sequence, r.Manifest, r.Checkpoints.Single().Checkpoint), "the release this copy installed, and the checkpoint the other kept");
        }
        await using (var channel = new HostileChannel()) {
            var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
            channel.Release(1, a.Bytes, worlds: [("slice", plan)]);
            var store = StoreAt("copies-world", channel, a);
            var install = Path.Combine(store, "install");
            File.Delete(Path.Combine(store, "objects", channel.Head!.Name.ToString()));       // so this copy asks for it, between reading the record and making its world
            channel.Answer = (path, _, _) => {
                if (path.StartsWith("/o/", StringComparison.Ordinal)) {
                    File.WriteAllText(install, (RecordOf(store) with { Worlds = new[] { new InstalledWorld("slice", new string('1', 32), world) }, Checkpoints = new[] { new InstalledCheckpoint(world, newer) } }).Text);
                }
                return Task.FromResult(false);
            };
            Says(await Task.Run(() => Run("run", store)), 0, "release 1\n", "the first launch");
            var r = RecordOf(store);
            Assert.Equal((world, newer), (r.Worlds.Single().World, r.Checkpoints.Single().Checkpoint), "the world the other copy made, and its checkpoint");
        }
    }

    /// <summary>
    /// Two processes that each replace their own world's checkpoint line, over and over at the same time, both find their last one kept. A third holds the
    /// record for longer than anyone waits, so some saves are refused (REL23), as a busy disk refuses them too: a copy goes on from the last save that was
    /// kept, as the node does, and tries again. A line of the other that went missing would have its next save refused for good (REL34).
    /// </summary>
    [Law("stub/copies-checkpoint", Slow = true)]
    public static void CopiesCheckpoint() {
        const int rounds = 100;
        var store = Path.Combine(Fresh("copies-checkpoint"), "store");
        var worlds = new[] { Named("world one"), Named("world two") };
        var zero = new string('0', 64);
        Directory.CreateDirectory(store);
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {Named("a stub")}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {zero}\nsequence 1\n"
            + string.Concat(worlds.Select((w, i) => $"world slice {new string((char)('1' + i), 32)} {w}\n"))));
        var plans = worlds.Select((w, k) => {
            var image = ImageOf(Compile($$"""
                module Copy{{k}}
                const world: [u8; 32] = ({{Table(w)}})
                export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
                  let digest = stack(32)
                  let from = stack(32)
                  for i in 0..32 {
                    store(u8, digest + i, 0)
                    store(u8, from + i, 0)
                  }
                  for i in 1..{{rounds + 1}} {
                    store(u8, digest, u8(i & 255))
                    var tries: u32 = 0
                    while load(u8, from) != u8(i & 255) and tries < 60 bound 60 {
                      if host.checkpoint(address(world), from, digest) == 0 { store(u8, from, u8(i & 255)) }
                      tries = tries + 1
                    }
                  }
                  return 0
                }
                """), $"Copy{k}");
            var plan = NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0).Encode();
            Put(store, image);
            Put(store, plan);
            return Hex(Digest.Of(plan));
        }).ToArray();
        var copies = plans.Select(p => Task.Run(() => Run("plan", store, p))).ToArray();
        Assert.True(SpinWait.SpinUntil(() => RecordOf(store).Checkpoints.Count == 2, 20_000), "both copies save");
        FileStream? held = null;
        Assert.True(SpinWait.SpinUntil(() => {
            try {
                held = new FileStream(Path.Combine(store, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            } catch (IOException) {
                // a copy has it
            }
            return held is not null;
        }, 20_000), "the record's lock is had between two saves");
        using (held) {
            Thread.Sleep(1500);
        }
        foreach (var copy in copies) {
            var (exit, said) = copy.GetAwaiter().GetResult();
            Assert.Equal(0, exit, $"a copy ends well; it said:\n{said}");
            var lines = said.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(lines.Length > 0 && lines.All(l => l.StartsWith("refused REL23", StringComparison.Ordinal)), $"it is refused while the record is held, and for that alone; it said:\n{said}");
        }
        var last = $"{rounds:x2}{new string('0', 62)}";
        Assert.Equal($"{last} {last}", string.Join(' ', RecordOf(store).Checkpoints.Select(c => c.Checkpoint)), "each world's last checkpoint");
    }
}
