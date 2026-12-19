using System.Collections.Concurrent;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

// Two copies of the game on one store (spec/release.md §4): each replaces the install record, and neither may lose what the other wrote.
public static partial class StubLaws {
    static Digest Named(string text) => Digest.Of(Encoding.ASCII.GetBytes(text));

    // What another copy writes into the record while this one downloads an update, or while it opens the manifest before it makes
    // its worlds, is there afterwards: the checkpoint of a game that ended, and the world that copy made first.
    public static void CopiesRecord() => CopiesRecordAsync().GetAwaiter().GetResult();

    static async Task CopiesRecordAsync() {
        var a = StubA;
        var (world, old, newer) = (Named("a world"), Named("an old checkpoint"), Named("the newer checkpoint"));
        var line = $"world slice {new string('1', 32)} {world}\n";
        await using (var channel = new TestChannel()) {
            channel.Release(1, a.Bytes);
            var store = StoreAt("copies-update", channel, a, $"{line}checkpoint {world} {old}\n");
            var install = Path.Combine(store, "install");
            var second = channel.Release(2, a.Bytes);
            channel.Requested = path => {
                if (path == $"/o/{second.Objects[0].Hash}") {
                    File.WriteAllText(install, InstallRecord.Sealed(File.ReadAllText(install).Replace(old.ToString(), newer.ToString(), StringComparison.Ordinal)));
                }
            };
            Says(await Task.Run(() => Run("run", store)), 0, $"accepted head 2 {second.Name}\nrelease 2\n", "the update");
            var r = RecordOf(store);
            Assert.Equal((2ul, second.Name, newer), (r.Sequence, r.Manifest, r.Checkpoints.Single().Checkpoint), "the release this copy installed, and the checkpoint the other kept");
        }
        await using (var channel = new TestChannel()) {
            var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
            channel.Release(1, a.Bytes, worlds: [("slice", plan)]);
            var store = StoreAt("copies-world", channel, a);
            var install = Path.Combine(store, "install");
            File.Delete(Path.Combine(store, "objects", channel.Head!.Name.ToString()));       // so this copy asks for it, between reading the record and making its world
            channel.Requested = path => {
                if (path.StartsWith("/o/", StringComparison.Ordinal)) {
                    File.WriteAllText(install, (RecordOf(store) with { Worlds = new[] { new InstalledWorld("slice", new string('1', 32), world) }, Checkpoints = new[] { new InstalledCheckpoint(world, newer) } }).Text);
                }
            };
            Says(await Task.Run(() => Run("run", store)), 0, "release 1\n", "the first launch");
            var r = RecordOf(store);
            Assert.Equal((world, newer), (r.Worlds.Single().World, r.Checkpoints.Single().Checkpoint), "the world the other copy made, and its checkpoint");
        }
    }

    // A node that says each world it was given and the checkpoint it resumes after, eight digits of each, and ends.
    const string Teller = """
          let n = min(load(u32, boot + 88), 8)
          let line = stack(64)
          for w in 0..n bound 8 {
            Put8(line = line, from = boot + 96 + u64(w) * 168 + 32)
            store(u8, line + 8, 32)
            Put8(line = line + 9, from = boot + 96 + u64(n) * 168 + u64(w) * 64)
            host.log(text = line, length = 17)
          }
          return 0
        }
        fn Put8(line: ptr, from: ptr) {
          for i in 0..4 {
            let v = load(u8, from + i)
            let high = v >> 4
            let low = v & 15
            store(u8, line + u64(i) * 2, if high < 10 then 48 + high else 87 + high)
            store(u8, line + u64(i) * 2 + 1, if low < 10 then 48 + low else 87 + low)
          }
        """;

    // Every single byte of a record with two worlds of three checkpoints each: changed into its neighbour, taken out, doubled, or the last one there is.
    // Whatever else a launch does with such a record, it never begins a world that had a line, and since the record says itself whether it is whole
    // (its last line), none starts anything or writes to it.
    public static void RecordEveryByte() => RecordEveryByteAsync().GetAwaiter().GetResult();

    static async Task RecordEveryByteAsync() {
        var a = StubA;
        await using var channel = new TestChannel();
        var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
        channel.Release(1, a.Bytes, Teller, worlds: [("cave", plan), ("slice", plan)]);
        var worlds = new[] { ("cave", "world c"), ("slice", "world s") }.Select((w, i) => new InstalledWorld(w.Item1, new string((char)('1' + i), 32), Named(w.Item2))).ToArray();
        var checkpoints = worlds.Select(w => new InstalledCheckpoint(w.World, Named($"{w.Family}: newer")) { Older = Named($"{w.Family}: older"), Aside = Named($"{w.Family}: aside") }).OrderBy(c => Hex(c.World), StringComparer.Ordinal).ToArray();
        var stores = new ConcurrentBag<string>(Enumerable.Range(0, Math.Min(Environment.ProcessorCount, 8)).Select(i => {
            var store = StoreAt($"record-every-byte-{i}", channel, a);
            File.WriteAllText(Path.Combine(store, "install"), (RecordOf(store) with { Server = null, Worlds = worlds, Checkpoints = checkpoints }).Text);
            return store;
        }));
        var whole = File.ReadAllBytes(Path.Combine(stores.First(), "install"));
        var right = worlds.ToDictionary(w => Hex(w.World)[..8], w => Hex(Named($"{w.Family}: newer"))[..8]);
        var fine = Run("run", stores.First());
        Assert.Equal(string.Join(' ', right.Select(p => $"{p.Key} {p.Value}").Order()), string.Join(' ', fine.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order()), $"the record as it is runs both worlds from their checkpoints; exit {fine.Exit}");
        var cases = Enumerable.Range(0, whole.Length).SelectMany(i => new (string What, byte[] Bytes)[] {
            ($"byte {i} changed", [.. whole[..i], (byte)(whole[i] ^ 1), .. whole[(i + 1)..]]), ($"byte {i} taken out", [.. whole[..i], .. whole[(i + 1)..]]),
            ($"byte {i} doubled", [.. whole[..i], whole[i], .. whole[i..]]), ($"cut after {i} bytes", whole[..i]),
        }).ToArray();
        var (begun, started, written) = (new ConcurrentQueue<string>(), new ConcurrentQueue<string>(), new ConcurrentQueue<string>());
        await Parallel.ForEachAsync(cases, new ParallelOptions { MaxDegreeOfParallelism = stores.Count }, (c, _) => {
            Assert.True(stores.TryTake(out var store), "a store for each");
            var install = Path.Combine(store!, "install");
            File.WriteAllBytes(install, c.Bytes);
            var ran = Run("run", store!);
            var told = ran.Output.Split('\n').Where(l => l.Length == 17 && l[8] == ' ').ToArray();
            if (told.Any(l => !right.ContainsKey(l[..8]) || l[9..] == "00000000")) begun.Enqueue($"{c.What}: {string.Join(", ", told)}");
            if (ran.Exit != 1 || !ran.Output.StartsWith("refused REL17: ", StringComparison.Ordinal) && !ran.Output.StartsWith("refused: ", StringComparison.Ordinal)) {
                started.Enqueue($"{c.What}: exit {ran.Exit}: {ran.Output.ReplaceLineEndings(" | ")}");
            }
            if (!File.ReadAllBytes(install).AsSpan().SequenceEqual(c.Bytes)) written.Enqueue(c.What);
            stores.Add(store!);
            return ValueTask.CompletedTask;
        });
        Console.WriteLine($"stub/record-every-byte: {cases.Length} damaged records of {whole.Length} bytes: {begun.Count} launches began a world that had a line, {started.Count} started something or said another thing, {written.Count} wrote a new record");
        // The selector stands before the stub, and an install over a damaged record is no way round it.
        var last = stores.First();
        foreach (var c in cases.Where((_, i) => i % 97 == 0).Append(cases[^1])) {
            File.WriteAllBytes(Path.Combine(last, "install"), c.Bytes);
            foreach (var (what, ran) in new[] { ("the selector", Select(last)), ("an install", Select("install", last, channel.At, "test", a.Hex)) }) {
                Assert.True(ran.Exit == 1 && ran.Output.Contains("refused", StringComparison.Ordinal) && !ran.Output.Contains("release 1", StringComparison.Ordinal), $"{what} over a record with {c.What} is refused; exit {ran.Exit}: {ran.Output}");
                Assert.True(File.ReadAllBytes(Path.Combine(last, "install")).AsSpan().SequenceEqual(c.Bytes), $"{what} leaves a record with {c.What} as it lies there");
            }
        }
        // The record put back is all it takes: both worlds go on from their checkpoints.
        File.WriteAllBytes(Path.Combine(last, "install"), whole);
        Assert.Equal(fine.Output, Run("run", last).Output, "the launch once a copy of the record is back");
        Assert.True(begun.IsEmpty, $"{begun.Count} launches began a world that had a line, such as {string.Join("; ", begun.Take(4))}");
        Assert.True(started.IsEmpty, $"{started.Count} are not refused as a record that is not whole, such as {string.Join("; ", started.Take(4))}");
        Assert.True(written.IsEmpty, $"{written.Count} records were written anew, such as {string.Join("; ", written.Take(4))}");
    }
}
