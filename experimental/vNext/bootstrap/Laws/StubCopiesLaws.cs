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
}
