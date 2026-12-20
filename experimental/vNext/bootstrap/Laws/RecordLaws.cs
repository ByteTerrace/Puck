using System.Collections.Concurrent;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

// Two copies of the game on one store (spec/release.md §4): each replaces the install record, and neither may lose what the other wrote.
public static partial class StubLaws {
    static Digest Named(string text) => Digest.Of(Encoding.ASCII.GetBytes(text));
    static Identity Cave(string family, char digit) => new(Named("a federation"), default, family, new string(digit, 32));

    // What another copy writes into the record while this one downloads an update, or while it opens the manifest before it makes
    // its worlds, is there afterwards: the checkpoint of a game that ended, and the world that copy made first.
    public static void CopiesRecord() => CopiesRecordAsync().GetAwaiter().GetResult();

    static async Task CopiesRecordAsync() {
        var a = StubA;
        var mine = new InstallRecord.World(Cave("slice", '1'), Named("an old checkpoint"));
        var theirs = mine with { Newer = Named("the newer checkpoint"), Older = mine.Newer };
        await using (var channel = new TestChannel()) {
            var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
            channel.Release(1, a.Bytes, worlds: [("cave000", plan)]);
            var store = StoreAt("copies-full", channel, a);
            var full = Enumerable.Range(0, 120).Select(i => new InstallRecord.World(Cave($"cave{i:D3}", '1'))).ToArray();
            (InstallRecord.Of(store) with { Worlds = full }).Write(store);
            channel.Release(2, a.Bytes, worlds: [("slice", plan)]);
            var tape = new Recording(mine.Of, new[] { TickInput.Empty(1) }).Encode();
            var name = Digest.Of(tape).ToString();
            File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(store, "saves")).FullName, name), tape);
            var replay = Run("run", store, "--play", "slice", name);
            var next = Select(store);
            Assert.True(replay.Output.Contains("REL33", StringComparison.Ordinal) && next.Exit == 0 && InstallRecord.Of(store).Sequence == 1,
                $"a replay cannot install a release with no room for its world: {replay.Output}next launch: {next.Output}");
        }
        await using (var channel = new TestChannel()) {
            var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
            channel.Release(1, a.Bytes, worlds: [("slice", plan)]);
            var store = StoreAt("copies-long", channel, a);
            var files = InstallRecord.Files(store);
            File.AppendAllText(files[1], "x");
            Says(Run("run", store), 0, "release 1\n", "making a world beside an overlong copy");
            File.Delete(files[0]); // lose the second write, leaving only the copy flushed first
            Assert.Equal("slice", InstallRecord.Of(store).Worlds.Single().Of.Family, "the first write repaired the overlong copy");
        }
        await using (var channel = new TestChannel()) {
            var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
            channel.Release(1, a.Bytes, Teller, worlds: [("slice", plan)]);
            var store = StoreAt("copies-held", channel, a);
            var old = InstallRecord.Of(store) with { Server = "", Worlds = new[] { mine } };
            old.Write(store);
            var file = InstallRecord.Files(store)[1];
            var other = old with { Worlds = new[] { theirs } };
            File.WriteAllBytes(file, other.Encode());
            var split = Run("run", store);
            Assert.True(split.Exit == 1 && split.Output.Contains("REL17", StringComparison.Ordinal),
                $"two different records with the same number give no winner, got {split.Exit}: {split.Output}");
            File.WriteAllBytes(file, (other with { Number = old.Number + 1 }).Encode());
            if (OperatingSystem.IsWindows()) {
                using var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                held.Lock(16, 1);
                var ran = Run("run", store);
                Assert.True(ran.Exit == 1 && ran.Output.Contains("cannot read the install record", StringComparison.Ordinal),
                    $"a lock inside the newer copy must not start the older checkpoint, got {ran.Exit}: {ran.Output}");
            }
            Says(Run("run", store), 0, $"11111111 {Hex(theirs.Newer)[..8]}\n", "the readable newer copy wins");
        }
        await using (var channel = new TestChannel()) {
            channel.Release(1, a.Bytes);
            var store = StoreAt("copies-update", channel, a);
            (InstallRecord.Of(store) with { Worlds = new[] { mine } }).Write(store);
            var second = channel.Release(2, a.Bytes);
            channel.Requested = path => {
                if (path == $"/o/{second.Objects[0].Hash}" && InstallRecord.Of(store) is var r) (r with { Number = r.Number + 1, Worlds = new[] { theirs } }).Write(store);
            };
            Says(await Task.Run(() => Run("run", store)), 0, $"accepted head 2 {second.Name}\nrelease 2\n", "the update");
            var now = InstallRecord.Of(store);
            Assert.Equal((2ul, second.Name, theirs), (now.Sequence, now.Manifest, now.Worlds.Single()), "the release this copy installed, and the checkpoint the other kept");
        }
        foreach (var advance in new[] { 1ul, 0ul }) { // another change, or a backup with the same number
            await using var channel = new TestChannel();
            var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
            channel.Release(1, a.Bytes, worlds: [("slice", plan)]);
            var store = StoreAt($"copies-world-{advance}", channel, a);
            File.Delete(Path.Combine(store, "objects", channel.Head!.Name.ToString()));       // so this copy asks for it, between reading the record and making its world
            channel.Requested = path => {
                if (path.StartsWith("/o/", StringComparison.Ordinal) && InstallRecord.Of(store) is var r) (r with { Number = r.Number + advance, Worlds = new[] { theirs } }).Write(store);
            };
            Says(await Task.Run(() => Run("run", store)), 0, "release 1\n", "the first launch");
            Assert.Equal(theirs, InstallRecord.Of(store).Worlds.Single(), "the world the other copy made, and its checkpoint");
        }
    }

    // A node that says each world it was given, by its nonce, and the checkpoint it resumes after, eight digits of each, and ends.
    const string Teller = """
          let n = min(load(u32, boot + 88), 8)
          let line = stack(64)
          for w in 0..n bound 8 {
            Put8(line = line, from = boot + 104 + u64(w) * 280 + 192)
            store(u8, line + 8, 32)
            Put8(line = line + 9, from = boot + 104 + u64(w) * 280 + 208)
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

    // The bytes of a record of two worlds, one by one: each changed into its neighbour and then taken out, doubled, or the last one there is. Where one of
    // the two copies is so, the game goes on as if nothing were wrong. Where both are, nothing starts, no world begins that the record had, nothing is
    // written, and the player hears that the saves are there and where.
    public static void RecordEveryByte() => RecordEveryByteAsync().GetAwaiter().GetResult();

    static async Task RecordEveryByteAsync() {
        var a = StubA;
        await using var channel = new TestChannel();
        var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
        channel.Release(1, a.Bytes, Teller, worlds: [("cave", plan), ("slice", plan)]);
        var worlds = new[] { Cave("cave", '1'), Cave("slice", '2') }.Select(w => new InstallRecord.World(w, Named($"{w.Family}: newer"), Named($"{w.Family}: older"), Named($"{w.Family}: aside"))).ToArray();
        var stores = new ConcurrentBag<string>(Enumerable.Range(0, Math.Min(Environment.ProcessorCount, 8)).Select(i => {
            var made = StoreAt($"record-every-byte-{i}", channel, a);
            (InstallRecord.Of(made) with { Server = "", Worlds = worlds }).Write(made);
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(made, "saves")).FullName, "a save"), "");
            return made;
        }));
        var whole = File.ReadAllBytes(InstallRecord.Files(stores.First())[0]);
        var right = string.Join('\n', worlds.Select(w => $"{w.Of.Nonce[..8]} {Hex(w.Newer)[..8]}").Order()) + "\n";
        string Told(Ran ran) => string.Join('\n', ran.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order()) + "\n";
        Assert.Equal(right, Told(Run("run", stores.First())), "the record as it is runs both worlds from their checkpoints");
        // All of the header and the first world, the digest, and one in a hundred of what lies between.
        var places = Enumerable.Range(0, whole.Length).Where(i => i < InstallRecord.HeaderSize + 240 || i >= whole.Length - 32 || i % 101 == 0);
        var cases = places.SelectMany(i => new (string What, byte[] Bytes)[] {
            ($"byte {i} changed", [.. whole[..i], (byte)(whole[i] ^ 1), .. whole[(i + 1)..]]),
            (i % 3) switch {
                0 => ($"byte {i} taken out", [.. whole[..i], .. whole[(i + 1)..]]),
                1 => ($"byte {i} doubled", [.. whole[..i], whole[i], .. whole[i..]]),
                _ => ($"cut after {i} bytes", whole[..i]),
            },
        }).SelectMany((c, k) => new[] { (What: $"{c.What} in one copy", Copies: k % 2 == 0 ? new[] { c.Bytes, whole } : [whole, c.Bytes], Runs: true), ($"{c.What} in both", [c.Bytes, c.Bytes], false) }).ToArray();
        var wrong = new ConcurrentQueue<string>();
        bool Lies(string store, byte[][] copies) => InstallRecord.Files(store).Zip(copies).All(c => File.ReadAllBytes(c.First).AsSpan().SequenceEqual(c.Second));
        void Damage(string store, byte[][] copies) {
            foreach (var (file, bytes) in InstallRecord.Files(store).Zip(copies)) File.WriteAllBytes(file, bytes);
        }
        bool Refused(Ran ran, string store) => ran.Exit == 1 && ran.Output.StartsWith("refused REL17: ", StringComparison.Ordinal) && ran.Output.Contains($"{store.Replace('\\', '/')}/saves", StringComparison.Ordinal);
        await Parallel.ForEachAsync(cases, new ParallelOptions { MaxDegreeOfParallelism = stores.Count }, (c, _) => {
            Assert.True(stores.TryTake(out var store), "a store for each");
            Damage(store!, c.Copies);
            var ran = Run("run", store!.Replace('\\', '/'));
            if (c.Runs ? ran.Exit != 0 || Told(ran) != right : !Refused(ran, store)) wrong.Enqueue($"{c.What}: exit {ran.Exit}: {ran.Output.ReplaceLineEndings(" | ")}");
            if (!Lies(store, c.Copies)) wrong.Enqueue($"{c.What}: the record was written");
            stores.Add(store);
            return ValueTask.CompletedTask;
        });
        Console.WriteLine($"stub/record-every-byte: {cases.Length} launches over a damaged record of {whole.Length} bytes, {wrong.Count} of them wrong");
        Assert.True(wrong.IsEmpty, $"{wrong.Count} are wrong, such as {string.Join("; ", wrong.Take(4))}");
        // The selector stands before the stub, and an install over such a record is no way round it, nor over one that a newer Puck wrote, even in one copy.
        var last = stores.First().Replace('\\', '/');
        var newer = whole[..^32];
        newer[14]++;
        newer = [.. newer, .. Digest.Of(newer).Bytes];
        foreach (var (what, copies, says) in new[] { ("both damaged", cases[^1].Copies, "saves"), ("none", null, "saves"), ("a newer one", [whole, newer], "newer Puck"), ("a newer one", [newer, newer], "newer Puck") }) {
            foreach (var (by, args) in new[] { ("the selector", new[] { last }), ("an install", ["install", last, channel.At, "test", a.Hex]) }) {
                if (copies is null) foreach (var file in InstallRecord.Files(last)) File.Delete(file);
                else Damage(last, copies);
                var ran = Select(args);
                Assert.True(ran.Exit == 1 && ran.Output.Contains($"refused REL17: ", StringComparison.Ordinal) && ran.Output.Contains(says, StringComparison.Ordinal), $"{by} over a record with {what} is refused; exit {ran.Exit}: {ran.Output}");
                Assert.True(copies is null ? !InstallRecord.Files(last).Any(File.Exists) : Lies(last, copies), $"{by} leaves the record with {what} as it lies there");
            }
        }
        // One copy put back is all it takes: both worlds go on from their checkpoints.
        Damage(last, [whole, []]);
        Assert.Equal(right, Told(Run("run", last)), "the launch once a copy of the record is back");
    }
}
