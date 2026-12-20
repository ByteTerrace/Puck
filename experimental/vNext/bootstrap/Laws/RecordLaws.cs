using System.Collections.Concurrent;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

// Concurrent stub updates on one store (spec/release.md §4): neither copy may lose the other's install record updates.
public static partial class StubLaws {
    static Digest Named(string text) => Digest.Of(Encoding.ASCII.GetBytes(text));
    static Identity Cave(string family, char digit) => new(Named("a federation"), default, family, new string(digit, 32));

    // Concurrent record updates written during download or manifest fetch must survive this copy's write.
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
                $"full world table: expected replay REL33, next exit 0 and release sequence 1:\n{replay.Output}\nnext launch: {next.Output}");
        }
        await using (var channel = new TestChannel()) {
            var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
            channel.Release(1, a.Bytes, worlds: [("slice", plan)]);
            var store = StoreAt("copies-long", channel, a);
            var files = InstallRecord.Files(store);
            File.AppendAllText(files[1], "x");
            Says(Run("run", store), 0, "release 1\n", "making a world beside an overlong copy");
            File.Delete(files[0]); // discard copy 0 and inspect the previously overlong copy alone
            Assert.Equal("slice", InstallRecord.Of(store).Worlds.Single().Of.Family, "expected repaired copy 1 to contain the slice world");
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
                $"conflicting records with equal record number must fail with REL17, got {split.Exit}: {split.Output}");
            File.WriteAllBytes(file, (other with { Number = old.Number + 1 }).Encode());
            if (OperatingSystem.IsWindows()) {
                using var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                held.Lock(16, 1);
                var ran = Run("run", store);
                Assert.True(ran.Exit == 1 && ran.Output.Contains("cannot read the install record", StringComparison.Ordinal),
                    $"locked newer copy must exit 1 and report an unreadable install record, got {ran.Exit}: {ran.Output}");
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
            Assert.Equal((2ul, second.Name, theirs), (now.Sequence, now.Manifest, now.Worlds.Single()), "updated release must preserve checkpoint written by concurrent copy");
        }
        foreach (var advance in new[] { 1ul, 0ul }) { // concurrent update or same-number backup
            await using var channel = new TestChannel();
            var plan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
            channel.Release(1, a.Bytes, worlds: [("slice", plan)]);
            var store = StoreAt($"copies-world-{advance}", channel, a);
            File.Delete(Path.Combine(store, "objects", channel.Head!.Name.ToString()));       // force fetch between reading the record and creating the world
            channel.Requested = path => {
                if (path.StartsWith("/o/", StringComparison.Ordinal) && InstallRecord.Of(store) is var r) (r with { Number = r.Number + advance, Worlds = new[] { theirs } }).Write(store);
            };
            Says(await Task.Run(() => Run("run", store)), 0, "release 1\n", "the first launch");
            Assert.Equal(theirs, InstallRecord.Of(store).Worlds.Single(), "must preserve world and checkpoint written by concurrent copy");
        }
    }

    // Log the first 8 hex digits of the nonce and checkpoint for up to 8 boot worlds, then return 0.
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

    // Flip a bit and separately delete, duplicate or truncate at sampled offsets. With one damaged copy,
    // require the expected boot log. With both, expect exit 1, REL17 and the saves path. Preserve both files.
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
        Assert.Equal(right, Told(Run("run", stores.First())), "expected nonce and checkpoint prefixes for both boot worlds");
        // Test the header, first world, trailing digest and intervening byte offsets divisible by 101.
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
            Assert.True(stores.TryTake(out var store), "no free test store available for worker");
            Damage(store!, c.Copies);
            var ran = Run("run", store!.Replace('\\', '/'));
            if (c.Runs ? ran.Exit != 0 || Told(ran) != right : !Refused(ran, store)) wrong.Enqueue($"{c.What}: exit {ran.Exit}: {ran.Output.ReplaceLineEndings(" | ")}");
            if (!Lies(store, c.Copies)) wrong.Enqueue($"{c.What}: the record was written");
            stores.Add(store);
            return ValueTask.CompletedTask;
        });
        Console.WriteLine($"stub/record-every-byte: {cases.Length} launches over {whole.Length}-byte record, {wrong.Count} failures");
        Assert.True(wrong.IsEmpty, $"{wrong.Count} failures, first 4: {string.Join("; ", wrong.Take(4))}");
        // With saves present, refuse two damaged copies, no record or even one newer version. Preserve the files.
        var last = stores.First().Replace('\\', '/');
        var newer = whole[..^32];
        newer[14]++;
        newer = [.. newer, .. Digest.Of(newer).Bytes];
        foreach (var (what, copies, says) in new[] { ("both damaged", cases[^1].Copies, "saves"), ("none", null, "saves"), ("a newer one", [whole, newer], "newer Puck"), ("a newer one", [newer, newer], "newer Puck") }) {
            foreach (var (by, args) in new[] { ("the selector", new[] { last }), ("an install", ["install", last, channel.At, "test", a.Hex]) }) {
                if (copies is null) foreach (var file in InstallRecord.Files(last)) File.Delete(file);
                else Damage(last, copies);
                var ran = Select(args);
                Assert.True(ran.Exit == 1 && ran.Output.Contains($"refused REL17: ", StringComparison.Ordinal) && ran.Output.Contains(says, StringComparison.Ordinal), $"{by} with {what} record must fail with REL17 mentioning '{says}'; exit {ran.Exit}: {ran.Output}");
                Assert.True(copies is null ? !InstallRecord.Files(last).Any(File.Exists) : Lies(last, copies), $"{by} must not modify {what} record");
            }
        }
        // Restoring one valid copy must restore the expected boot log for both worlds.
        Damage(last, [whole, []]);
        Assert.Equal(right, Told(Run("run", last)), "expected both boot entries after restoring one copy");
    }
}
