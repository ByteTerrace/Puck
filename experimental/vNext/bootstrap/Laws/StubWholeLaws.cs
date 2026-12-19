using System.Collections.Concurrent;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>An install record that is not as it was written starts nothing (spec/release.md §4).</summary>
public static partial class StubLaws {
    /// <summary>
    /// A program can make a correct last line for a record that no writer should have made, and a reader that passes over a line it does not know
    /// begins a world again. Each such record is refused by the stub, the selector and Formats, and stays as it is. A channel's name and a server's
    /// address are not here: the launchers take what Formats refuses, find no head with it, and play on.
    /// </summary>
    [Law("stub/record-resealed", Slow = true)]
    public static void RecordResealed() => RecordResealedAsync().GetAwaiter().GetResult();

    static async Task RecordResealedAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, Keeper(1), worlds: OneWorld);
        var store = PlayedStore("resealed", channel, a);
        var path = Path.Combine(store, "install");
        var good = RecordOf(store) with { Server = null };
        var head = good.Text[..good.Text.IndexOf("world ", StringComparison.Ordinal)];
        var world = good.Worlds.Single();
        var line = world.Line;
        var save = good.Checkpoints.Single().Line;
        var other = new InstalledWorld("z", world.Nonce, Named("another world"));
        var saves = new[] { save, new InstalledCheckpoint(other.World, Named("another save")).Line }.OrderDescending(StringComparer.Ordinal);
        var many = string.Concat(Enumerable.Range(0, 121).Select(i => new InstalledWorld($"w{i:D3}", world.Nonce, Named($"world {i}")).Line));
        var failures = new List<string>();
        foreach (var (what, body) in new[] {
            ("misspelt checkpoint", head + line + "x" + save[1..]),
            ("indented checkpoint", head + line + " " + save),
            ("unknown world key", head + "x" + line[1..]),
            ("duplicate identity", head + line + (other with { World = world.World }).Line + save + save),
            ("shared identity", head + line + (other with { World = world.World }).Line + save),
            ("duplicate nonce", head + line + (world with { World = other.World }).Line + save),
            ("unsorted worlds", head + other.Line + line + save),
            ("unsorted checkpoints", head + line + other.Line + string.Concat(saves)),
            ("world after save", head + line + save + other.Line),
            ("121 worlds", head + many),
            ("long family", head + (world with { Family = new string('a', 65) }).Line + save),
            ("extra sequence", head + "sequence 2\n" + line + save),
            ("no trial", head.Replace("attempts 0", "attempts 1") + line + save),
            ("overflowing attempts", head.Replace("attempts 0", "attempts 4294967296") + line + save),
        }) {
            var text = InstallRecord.Sealed(body);
            try {
                InstallRecord.Parse(text);
                failures.Add($"{what}: Formats accepted");
            } catch (Refusal) { }
            foreach (var selector in new[] { false, true }) {
                File.WriteAllText(path, text);
                var ran = selector ? Select(store) : Run("run", store);
                var after = File.ReadAllText(path);
                if (ran.Exit != 1 || !ran.Output.StartsWith("refused REL17", StringComparison.Ordinal) || text != after) {
                    var genesis = after.Contains(Hex(Digest.Of(KeptAt(world.World, 1).Checkpoint)), StringComparison.Ordinal);
                    failures.Add($"{what}: {(selector ? "selector" : "stub")} exit {ran.Exit}, rewritten {text != after}, saved tick 1 {genesis}");
                }
            }
        }
        File.WriteAllText(path, good.Text);
        Says(Select(store), 0, "release 1\n", "restored after tick 5");
        Assert.Equal(6UL, KeptTick(store), "the next checkpoint");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Law("stub/record-open", Slow = true)]
    public static void RecordOpen() => RecordOpenAsync().GetAwaiter().GetResult();

    static async Task RecordOpenAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, Teller, worlds: OneWorld);
        var id = Named("played");
        var saved = Named("saved");
        var store = StoreAt("record-open", channel, a, $"world slice {new string('1', 32)} {id}\ncheckpoint {id} {saved}\n");
        var install = Path.Combine(store, "install");
        var whole = File.ReadAllText(install);
        var failures = new List<string>();
        Ran Reinstall() => Select("install", store, channel.At, "test", a.Hex);
        if (Windows) {
            // A scanner denies reading but permits replacement. The file must never be taken for absent.
            using (Hold(install, FileShare.Delete)) {
                foreach (var ran in new[] { Run("run", store), Select(store), Reinstall() }) {
                    if (ran.Exit != 1 || !ran.Output.Contains("OS error 32", StringComparison.Ordinal) || ran.Output.Contains("no install record", StringComparison.Ordinal)) {
                        failures.Add($"held: {ran.Exit} {ran.Output}");
                    }
                }
            }
            Assert.Equal(whole, File.ReadAllText(install), "no replacement while unreadable");
        }
        foreach (var bytes in new[] { "", whole[..^72], whole[..^2], new string('x', 53385) }) {
            File.WriteAllText(install, bytes);
            foreach (var ran in new[] { Run("run", store), Select(store), Reinstall() }) {
                if (ran.Exit != 1 || !ran.Output.Contains("refused REL17", StringComparison.Ordinal)) {
                    failures.Add($"{bytes.Length} bytes: {ran.Exit} {ran.Output}");
                }
                Assert.Equal(bytes, File.ReadAllText(install), "no replacement of an invalid record");
            }
        }
        File.WriteAllText(install, whole);
        Says(Select(store), 0, $"{Hex(id)[..8]} {Hex(saved)[..8]}\n", "after restoring the record");
        File.Delete(install);
        Assert.Equal(1, Select(store).Exit, "a launch alone cannot recreate the file");
        Assert.Equal(0, Reinstall().Exit, "an explicit install on a genuinely empty path");
        Assert.Equal(0, RecordOf(store).Worlds.Count, "no identities without a copy");
        Assert.True(failures.Count == 0, string.Join("", failures));
    }

    /// <summary>A node that says each world it was given and the checkpoint it resumes after, eight digits of each, and ends.</summary>
    const string Teller = """
          let n = min(load(u32, boot + 88), 8)
          let line = stack(64)
          for w in 0..n bound 8 {
            Put8(line, boot + 96 + u64(w) * 168 + 32)
            store(u8, line + 8, 32)
            Put8(line + 9, boot + 96 + u64(n) * 168 + u64(w) * 64)
            host.log(line, 17)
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

    /// <summary>
    /// Every single byte of a record with two worlds of three checkpoints each: changed into its neighbour, taken out, doubled, or the last one there is.
    /// Whatever else a launch does with such a record, it never begins a world that had a line, and since the record says itself whether it is whole
    /// (its last line), none starts anything or writes to it.
    /// </summary>
    [Law("stub/record-every-byte", Slow = true)]
    public static void RecordEveryByte() => RecordEveryByteAsync().GetAwaiter().GetResult();

    static async Task RecordEveryByteAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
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
            if (told.Any(l => !right.ContainsKey(l[..8]) || l[9..] == "00000000")) {
                begun.Enqueue($"{c.What}: {string.Join(", ", told)}");
            }
            if (ran.Exit != 1 || !ran.Output.StartsWith("refused REL17: ", StringComparison.Ordinal) && !ran.Output.StartsWith("refused: ", StringComparison.Ordinal)) {
                started.Enqueue($"{c.What}: exit {ran.Exit}: {ran.Output.ReplaceLineEndings(" | ")}");
            }
            if (!File.ReadAllBytes(install).AsSpan().SequenceEqual(c.Bytes)) {
                written.Enqueue(c.What);
            }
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
