using System.Diagnostics;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>No failure costs a player their world (spec/release.md §4): who may run one, and what may take the place of its checkpoint.</summary>
public static partial class StubLaws {
    static readonly byte[] GoOn = "the worlds may end"u8.ToArray();

    /// <summary>A node that says how many worlds it was given and the start of the first one's checkpoint, is ready, and ends once <see cref="GoOn"/> is in the store.</summary>
    static string Runner(int k) => $$"""
          let line = stack(64)
          let words: ptr = "release {{k}}: worlds 0 from "
          for i in 0..25 { store(u8, line + i, load(u8, words + i)) }
          let n = u64(load(u32, boot + 88) & 7)
          store(u8, line + 18, u8(48 + n))
          for i in 0..4 {
            let v = load(u8, boot + 96 + n * 168 + i)
            let high = v >> 4
            let low = v & 15
            store(u8, line + 25 + u64(i) * 2, if high < 10 then 48 + high else 87 + high)
            store(u8, line + 26 + u64(i) * 2, if low < 10 then 48 + low else 87 + low)
          }
          host.log(line, 33)
          host.ready()
          let name = stack(32)
          {{string.Join("\n  ", Digest.Of(GoOn).Bytes.ToArray().Select((v, i) => $"store(u8, name + {i}, {v})"))}}
          let length = stack(8)
          let word = stack(8)
          store(u32, word, 0)
          while host.object(name, length) == null bound 4294967295 { let woken = host.wait(word, 0, 10000000) }
          return 0
        """;

    static Process Started(string store) =>
        Process.Start(new ProcessStartInfo(Selector) { ArgumentList = { store }, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;

    /// <summary>
    /// The game started twice on one store: the world runs in the first copy alone. The second says so, starts nothing and changes nothing,
    /// and a trial of a new stub that found no world free is neither lost nor counted: the first launch that can run the world makes it.
    /// </summary>
    [Law("stub/copies-one-world", Slow = true)]
    public static void CopiesOneWorld() => CopiesOneWorldAsync().GetAwaiter().GetResult();

    static async Task CopiesOneWorldAsync() {
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
        channel.Release(1, a.Bytes, Runner(1), worlds: [("slice", plan)]);
        var store = StoreAt("copies-one-world", channel, a);
        var install = Path.Combine(store, "install");
        const string fresh = "release 1: worlds 1 from 00000000";
        using var first = Started(store);
        try {
            Assert.True(Said(first, l => l == fresh).Contains(fresh), "the first copy runs the world");
            var id = Hex(RecordOf(store).Worlds.Single().World)[..8];
            var busy = $"world slice {id}: another copy of the game is running it, so it does not start here\n";
            var before = File.ReadAllText(install);
            Says(await Task.Run(() => Select(store)), 3, busy, "the second copy");
            Assert.Equal(before, File.ReadAllText(install), "the record after the second copy");
            var second = channel.Release(2, b.Bytes, Runner(2), worlds: [("slice", plan)]);
            Says(await Task.Run(() => Select(store)), 3, $"accepted head 2 {second.Name}\nstaged stub {b.Hex}; restarting into it\n{busy}", "a second copy that stages a new stub");
            var r = RecordOf(store);
            Assert.Equal((a.Hex, b.Hex, 0), (r.Active.ToString(), r.Trial.ToString(), r.Attempts), "the trial still has its one attempt");
        } finally {
            Killed(first);
        }
        Put(store, GoOn);
        Says(Promoted(await Task.Run(() => Select(store)), b.Hex), 0, "release 2: worlds 1 from 00000000\n", "the launch after the first copy was killed makes the trial");
    }

    /// <summary>A replay keeps no checkpoint, so it takes no world: it runs while another process holds the very world its recording is of.</summary>
    [Law("stub/copies-replay", Slow = true)]
    public static void CopiesReplay() {
        var (store, _, _) = PlayStore("copies-replay", WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b")));
        Says(Run("run", store), 0, Ran2, "the first launch makes the world");
        var world = RecordOf(store).Worlds.Single().World;
        var recording = Recorded(world, 3);
        Put(store, recording);
        using var held = new FileStream(Path.Combine(store, "worlds", Hex(world)), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Says(Run("run", store), 3, $"world slice {Hex(world)[..8]}: another copy of the game is running it, so it does not start here\n", "a plain launch while the world is held");
        Says(Run("run", store, "--play", "slice", Hex(Digest.Of(recording))), 0, Ran2, "a replay of the same world");
    }

    /// <summary>A world's checkpoint is read once the world is this copy's alone: the one another copy kept as it ended, meanwhile, is the one it resumes after.</summary>
    [Law("stub/copies-ended", Slow = true)]
    public static void CopiesEnded() => CopiesEndedAsync().GetAwaiter().GetResult();

    static async Task CopiesEndedAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
        channel.Release(1, a.Bytes, Runner(1), worlds: [("slice", plan)]);
        var (world, old, newer) = (Named("a world"), Named("an old checkpoint"), Named("the newer checkpoint"));
        var store = StoreAt("copies-ended", channel, a, $"world slice {new string('1', 32)} {world}\ncheckpoint {world} {old}\n");
        Put(store, GoOn);
        var install = Path.Combine(store, "install");
        File.Delete(Path.Combine(store, "objects", channel.Head!.Name.ToString()));           // so this copy asks for it after it read the record
        channel.Answer = (path, _, _) => {
            if (path.StartsWith("/o/", StringComparison.Ordinal)) {
                File.WriteAllText(install, InstallRecord.Sealed(File.ReadAllText(install).Replace(old.ToString(), newer.ToString(), StringComparison.Ordinal)));
            }
            return Task.FromResult(false);
        };
        Says(await Task.Run(() => Run("run", store)), 0, $"release 1: worlds 1 from {Hex(newer)[..8]}\n", "the launch while the other copy ends");
    }

    /// <summary>
    /// What a run's checkpoint does to the world's line (spec/release.md §4): it takes the place of the one the run resumed from, which stays as the
    /// older; a newer one that the run could not use is set aside; one already there is looked at again as it leaves, and the log says whether
    /// it was whole; and a run that resumed from neither, or began at genesis beside a checkpoint, changes nothing (REL34).
    /// </summary>
    [Law("stub/checkpoint-continues", Slow = true)]
    public static void CheckpointContinues() {
        var world = Named("a world");
        var names = "DNOAX".ToDictionary(k => k, k => Digest.Of(KeptAt(world, k).Checkpoint));
        InstalledCheckpoint? Line(string kept) => kept.Length == 0 ? null : new(world, names[kept[0]]) {
            Older = kept.Length > 1 && kept[1] != '-' ? names[kept[1]] : Digest.Zero,
            Aside = kept.Length > 2 ? names[kept[2]] : Digest.Zero,
        };
        var zero = new string('0', 64);
        var id = Hex(world)[..8];
        foreach (var (before, from, whole, after, says) in new[] {
            ("", "", "", "D", ""), ("N", "N", "", "DN", ""), ("NO", "N", "", "DN", ""), ("N-A", "N", "", "DNA", ""), ("NOA", "N", "", "DNA", ""),
            ("NO", "O", "", "DON", ""), ("NOA", "O", "", "DON", "it is still damaged or missing"), ("NOA", "O", "A", "DON", "it is whole after all: the store still has it"),
            ("N", "", "", "N", "refused REL34: "), ("NO", "", "", "NO", "refused REL34: "), ("NO", "X", "", "NO", "refused REL34: "), ("NOA", "A", "", "NOA", "refused REL34: "), ("", "X", "", "", "refused REL34: "),
        }) {
            var what = $"{before} resumed from {(from.Length == 0 ? "genesis" : from)}{(whole.Length == 0 ? "" : $", {whole} whole")}";
            var store = Path.Combine(Fresh("checkpoint-continues"), "store");
            Directory.CreateDirectory(store);
            var record = InstallRecord.Parse(InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {Named("a stub")}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {zero}\nsequence 1\nworld slice {new string('1', 32)} {world}\n{Line(before)?.Line}"));
            File.WriteAllText(Path.Combine(store, "install"), record.Text);
            foreach (var k in whole) {
                Put(store, KeptAt(world, k).Checkpoint);
                Put(store, KeptAt(world, k).Snapshot);
            }
            var image = ImageOf(Compile($$"""
                module Keeps
                const world: [u8; 32] = ({{Table(world)}})
                const from: [u8; 32] = ({{Table(from.Length == 0 ? Digest.Zero : names[from[0]])}})
                const digest: [u8; 32] = ({{Table(names['D'])}})
                export fn run(host: Host, arena: ptr, boot: ptr) -> u32 { return 10 + min(host.checkpoint(address(world), address(from), address(digest)), 9) }
                """), "Keeps");
            var plan = NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0).Encode();
            Put(store, image);
            Put(store, plan);
            var ran = Run("plan", store, Hex(Digest.Of(plan)));
            Assert.Equal((record with { Checkpoints = Line(after) is { } l ? new[] { l } : Seq<InstalledCheckpoint>.Empty }).Text, RecordOf(store).Text, $"{what}: the record; it said {ran.Output}");
            Assert.Equal(says.StartsWith("refused", StringComparison.Ordinal) ? 13 : 10, ran.Exit, $"{what}: what the node hears");
            Assert.True(says.Length == 0 ? ran.Output.Length == 0 : ran.Output.Contains(says, StringComparison.Ordinal) && ran.Output.Contains($" of world {id}", StringComparison.Ordinal), $"{what}: it says so: {ran.Output}");
        }
    }

    /// <summary>A checkpoint line the stub cannot read is a world whose checkpoint is not known: the launch is refused (REL17), never begun at genesis.</summary>
    [Law("stub/checkpoint-unreadable", Slow = true)]
    public static void CheckpointUnreadable() => CheckpointUnreadableAsync().GetAwaiter().GetResult();

    static async Task CheckpointUnreadableAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, Runner(1), worlds: OneWorld);
        var (world, kept) = (Named("a world"), Named("a checkpoint").ToString());
        foreach (var wrong in new[] { kept.ToUpperInvariant(), kept[..^1], $"{kept} ", $"{kept} {kept[..^1]}g", new string('0', 64) }) {
            var store = StoreAt("checkpoint-unreadable", channel, a, $"world slice {new string('1', 32)} {world}\ncheckpoint {world} {wrong}\n");
            Put(store, GoOn);
            var before = File.ReadAllText(Path.Combine(store, "install"));
            var ran = await Task.Run(() => Run("run", store));
            Assert.True(ran.Exit == 1 && ran.Output.StartsWith("refused REL17: ", StringComparison.Ordinal), $"'{wrong}' is refused; exit {ran.Exit}: {ran.Output}");
            Assert.Equal(before, File.ReadAllText(Path.Combine(store, "install")), "the record stays");
        }
    }
}
