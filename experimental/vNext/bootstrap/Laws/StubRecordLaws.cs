using System.Diagnostics;
using System.Text;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Named records replaced while another program reads them (spec/release.md §4). Windows replaces a file under a reader that
/// shares its deletion and refuses under one that does not; each law holds the record open itself, so neither case is a
/// matter of timing. Linux replaces it under any reader.
/// </summary>
public static partial class StubLaws {
    static FileStream Hold(string path, FileShare share) => new(path, FileMode.Open, FileAccess.Read, share);

    // Ready, then asleep until the quit rings.
    const string ReadyThenAsleep = """
          host.ready()
          host.log("ready", 5)
          let quit = host.quit()
          let bell = stack(8)
          store(u32, bell, 0)
          store(ptr, quit + 8, bell)
          while load(u32, quit) == 0 bound 4294967295 {
            let rung = load(u32, bell)
            if load(u32, quit) == 0 { let woken = host.wait(bell, rung, 18446744073709551615) }
          }
          store(ptr, quit + 8, null)
          return 0
        """;

    /// <summary>
    /// A trial's promotion under a reader of the install record: at once under one that shares deletion; under one that does
    /// not, refused in the log by REL23 and made once the reader lets go, though the node sleeps; and with a reader that
    /// never lets go the stub still ends when asked, says REL23 again and leaves the record whole.
    /// </summary>
    [Law("stub/promote-held", Slow = true)]
    public static void PromoteHeld() => PromoteHeldAsync().GetAwaiter().GetResult();

    static async Task PromoteHeldAsync() {
        var (a, b) = (StubA, StubB);
        foreach (var (name, share, release) in new[] {
            ("shared", FileShare.Read | FileShare.Delete, false), ("let-go", FileShare.Read, true), ("kept", FileShare.Read, false),
        }) {
            var (store, _, server, _) = await Installed($"promote-held-{name}", ReadyThenAsleep, a.Hex, b.Hex, a, b);
            await using (server) {
                var install = Path.Combine(store, "install");
                var before = InstallRecord.Sealed(File.ReadAllText(install).Replace("attempts 0", "attempts 2", StringComparison.Ordinal));
                File.WriteAllText(install, before);
                using var held = Hold(install, share);
                using var p = Start("run", store, "--trial");
                try {
                    var said = Said(p, l => l == "ready");
                    Assert.True(said.Contains("ready"), $"{name}: the node runs; it said:\n{string.Join('\n', said)}");
                    var blocked = Windows && !share.HasFlag(FileShare.Delete);
                    static bool Refused(string l) => l.StartsWith("refused REL23: ", StringComparison.Ordinal);
                    void Promoted(string when) => Assert.True(SpinWait.SpinUntil(() => RecordOf(store).Active.ToString() == b.Hex, 5000), $"{name}: promoted within 5 s {when}");
                    if (blocked) {
                        said = Said(p, Refused);
                        Assert.True(said.Any(Refused), $"{name}: REL23 is logged; it said:\n{string.Join('\n', said)}");
                        Assert.Equal(a.Hex, RecordOf(store).Active.ToString(), $"{name}: the active stub while the record is held");
                    } else {
                        Promoted("under the reader");
                    }
                    Assert.Equal(before, new StreamReader(held).ReadToEnd(), $"{name}: the reader reads the record it opened");
                    if (release) {
                        held.Dispose();
                        Promoted("of the reader's end");
                    }
                    var ending = Stopwatch.StartNew();
                    var rest = Quit(p);
                    Assert.True(ending.Elapsed < TimeSpan.FromSeconds(5), $"{name}: the stub ends in {ending.Elapsed.TotalSeconds:0.0} s, within Windows' 5 s for a closing program");
                    var lost = blocked && !release;
                    Assert.Equal(lost ? 1 : 0, rest.Count(l => Refused(l) && l.EndsWith("the next launch runs the active stub", StringComparison.Ordinal)), $"{name}: the last refusal:\n{string.Join('\n', rest)}");
                    using (var now = new StreamReader(Hold(install, FileShare.ReadWrite | FileShare.Delete))) {
                        if (lost) {
                            Assert.Equal(before, now.ReadToEnd(), $"{name}: the record is as it was");
                        } else {
                            var r = InstallRecord.Parse(now.ReadToEnd());
                            Assert.Equal((b.Hex, a.Hex, Digest.Zero, 0), (r.Active.ToString(), r.Previous.ToString(), r.Trial, r.Attempts), $"{name}: the trial is active, the old stub previous");
                        }
                    }
                } finally {
                    Killed(p);
                }
                Assert.Equal(0, Directory.GetFiles(Path.Combine(store, "tmp")).Length, $"{name}: nothing left in tmp");
            }
        }
    }

    /// <summary>
    /// The tick thread touches no file for a promotion: what ready, wait and quiescent can reach, through every call in the
    /// stub, is named here in full, and none of it opens, reads, writes or renames anything. (ready starts the promoter, which
    /// is an address and no call.)
    /// </summary>
    [Law("stub/ready-no-files")]
    public static void ReadyNoFiles() {
        NoFiles(ExecutablePlatform.Windows, ["CloseHandle", "CreateThread", "GetCurrentThreadId", "GetLastError", "RtlDeleteFunctionTable", "Sleep", "VirtualAlloc", "VirtualFree", "WaitOnAddress"], "CreateFileA");
        // syscall: gettid and futex, the only numbers os.thread_id and os.wait_u32 give it
        NoFiles(ExecutablePlatform.Linux, ["__errno_location", "madvise", "mmap", "mprotect", "munmap", "nanosleep", "pthread_attr_init", "pthread_attr_setstacksize", "pthread_create", "pthread_detach", "syscall"], "open");
    }

    static void NoFiles(ExecutablePlatform platform, string[] free, string opens) {
        var c = new Compiler.Session().Compile([.. StubFiles(platform).Select(f => new Compiler.Source(Path.GetRelativePath(Src, f).Replace('\\', '/'), File.ReadAllText(f)))], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        // Every foreign function the body reaches, with the calls that lead there.
        Dictionary<string, string> Reached(string function) {
            var (seen, found) = (new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
            void Walk(string module, string name, string path) {
                if (!seen.Add($"{module}.{name}")) {
                    return;
                }
                var pir = c.Modules[module].Pir!;
                foreach (var instruction in Pir.Rewrite.All(pir.Functions.Single(f => f.Name == name).Body)) {
                    Assert.True(instruction is not Pir.CallPointer, $"{path} calls through a pointer, which this law cannot follow");
                    if (instruction is not Pir.Call call) {
                        continue;
                    }
                    if (pir.Functions.Any(f => f.Name == call.Callee)) {
                        Walk(module, call.Callee, $"{path} > {call.Callee}");
                    } else if (pir.Externals.SingleOrDefault(e => e.Name == call.Callee) is { } e) {
                        if (c.Modules.ContainsKey(e.Library)) {
                            Walk(e.Library, e.Symbol, $"{path} > {e.Library}.{e.Symbol}");
                        } else {
                            found.TryAdd(e.Symbol, path);
                        }
                    }
                }
            }
            Walk("Host", function, function);
            return found;
        }
        var others = new List<string>();
        foreach (var function in new[] { "ready", "wait", "quiescent" }) {
            var reached = Reached(function);
            Console.WriteLine($"{platform}: {function} reaches {string.Join(", ", reached.Keys.Order(StringComparer.Ordinal))}");
            others.AddRange(reached.Where(r => !free.Contains(r.Key)).Select(r => $"{r.Key} by {r.Value}"));
        }
        Assert.True(others.Count == 0, $"{platform}: a file call, or one this law must learn is none: {string.Join("; ", others)}");
        var writer = Reached("promoter");
        Assert.True(writer.ContainsKey(opens), $"the walk sees the promoter's file calls: {string.Join(", ", writer.Keys)}");
    }

    /// <summary>
    /// What the promotion costs the thread that called ready, with the record free and held: ready itself, and 200 waits of
    /// 1 ms beside the promoter's tries. A record; the bar is that ready returns long before the half second a held record costs.
    /// </summary>
    [Law("stub/ready-time", Alone = true, Slow = true)]
    public static void ReadyTime() => ReadyTimeAsync().GetAwaiter().GetResult();

    static async Task ReadyTimeAsync() {
        var (a, b) = (StubA, StubB);
        // run's body, then a function whose last brace is the one Installed puts after run's.
        const string run = """
              let word = stack(8)
              store(u32, word, 0)
              let before = host.now_ns()
              host.ready()
              let after = host.now_ns()
              say(host, wrap(after - before))
              for i in 0..200 {
                let from = host.now_ns()
                let woken = host.wait(word, 0, 1000000)
                let to = host.now_ns()
                say(host, wrap(to - from))
              }
              return 0
            }
            fn say(host: Host, value: u64) {
              let text = stack(20)
              var rest = value
              for i in 0..20 {
                store(u8, text + (19 - u64(i)), u8(48 + rest % 10))
                rest = rest / 10
              }
              host.log(text, 20)
            """;
        foreach (var held in new[] { false, true }) {
            var (store, _, server, _) = await Installed("ready-time", run, a.Hex, b.Hex, a, b);
            await using (server) {
                var install = Path.Combine(store, "install");
                File.WriteAllText(install, InstallRecord.Sealed(File.ReadAllText(install).Replace("attempts 0", "attempts 2", StringComparison.Ordinal)));
                using var reader = held ? Hold(install, FileShare.Read) : null;
                var ran = Run("run", store, "--trial");
                Assert.Equal(0, ran.Exit, $"the node ends: {ran.Output[..Math.Min(400, ran.Output.Length)]}");
                var ns = ran.Output.Split('\n').Where(l => l.Length > 0 && l.All(char.IsAsciiDigit)).Select(double.Parse).ToArray();
                Assert.Equal(201, ns.Length, "ready's time and each wait's");
                var waits = ns[1..].Order().ToArray();
                Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"the record {(held ? "held" : "free")}: ready {ns[0] / 1e3:0.0} us; 1 ms waits: median {waits[100] / 1e6:0.000} ms, p99 {waits[198] / 1e6:0.000}, longest {waits[^1] / 1e6:0.000}"));
                Assert.Equal(Windows && held, ran.Output.Contains("refused REL23: ", StringComparison.Ordinal), "the promoter was refused only under the reader");
                Assert.True(ns[0] < 100e6, $"ready took {ns[0] / 1e6:0.0} ms");
            }
        }
    }

    /// <summary>A world's checkpoint line under a reader: kept under one that shares deletion, else refused by REL23 and code 1.</summary>
    [Law("stub/checkpoint-held", Slow = true)]
    public static void CheckpointHeld() => CheckpointHeldAsync().GetAwaiter().GetResult();

    static async Task CheckpointHeldAsync() {
        var a = StubA;
        const string run = """
              let name = stack(32)
              let genesis = stack(32)
              for i in 0..32 {
                store(u8, name + i, 0x11)
                store(u8, genesis + i, 0)
              }
              if host.checkpoint(name, genesis, name) == 0 { host.log("kept", 4) } else { host.log("not kept", 8) }
              return 0
            """;
        var id = string.Concat(Enumerable.Repeat("11", 32));
        foreach (var share in new[] { FileShare.Read | FileShare.Delete, FileShare.Read }) {
            var (store, _, server, _) = await Installed("checkpoint-held", run, a.Hex, new string('0', 64), a);
            await using (server) {
                var install = Path.Combine(store, "install");
                var lines = File.ReadAllText(install)[..^72] + $"world slice {new string('2', 32)} {id}\n";
                var before = InstallRecord.Sealed(lines);
                File.WriteAllText(install, before);
                using var held = Hold(install, share);
                var ran = Run("run", store);
                var blocked = Windows && !share.HasFlag(FileShare.Delete);
                Assert.True(ran.Exit == 0 && ran.Output.Split('\n').Contains(blocked ? "not kept" : "kept") && ran.Output.Contains("refused REL23: ", StringComparison.Ordinal) == blocked,
                    $"the checkpoint under {share}: exit {ran.Exit}, {ran.Output}");
                Assert.Equal(blocked ? before : InstallRecord.Sealed(lines + $"checkpoint {id} {id}\n"), new StreamReader(Hold(install, FileShare.ReadWrite | FileShare.Delete)).ReadToEnd(), $"the record under {share}");
            }
        }
    }

    /// <summary>The selector's own rewrite (attempts 1) under a reader: made, and the trial promoted, or refused by REL23, and the active stub runs as the record stands.</summary>
    [Law("stub/selector-held", Slow = true)]
    public static void SelectorHeld() => SelectorHeldAsync().GetAwaiter().GetResult();

    static async Task SelectorHeldAsync() {
        var (a, b) = (StubA, StubB);
        foreach (var share in new[] { FileShare.Read | FileShare.Delete, FileShare.Read }) {
            var (store, _, server, _) = await Installed("selector-held", "  host.ready()\n  host.log(\"ran\", 3)\n  return 0", a.Hex, b.Hex, a, b);
            await using (server) {
                using var held = Hold(Path.Combine(store, "install"), share);
                var ran = Select(store);
                if (Windows && !share.HasFlag(FileShare.Delete)) {
                    void Active(Ran ran, int attempts, string what) {
                        Assert.True(ran.Exit == 0 && ran.Output.StartsWith("refused REL23: ", StringComparison.Ordinal) && ran.Output.EndsWith("; running the active stub\nran\n", StringComparison.Ordinal), $"{what}: exit {ran.Exit}, {ran.Output}");
                        Assert.Equal((a.Hex, b.Hex, attempts), (RecordOf(store).Active.ToString(), RecordOf(store).Trial.ToString(), RecordOf(store).Attempts), $"{what}: the record stays");
                    }
                    Active(ran, 0, "a trial not yet made, which keeps its one attempt");
                    held.Dispose();
                    File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed(File.ReadAllText(Path.Combine(store, "install")).Replace("attempts 0", "attempts 2", StringComparison.Ordinal)));
                    using var again = Hold(Path.Combine(store, "install"), share);
                    Active(Select(store), 2, "a trial to roll back");
                } else {
                    Says(Promoted(ran, b.Hex), 0, "ran\n", $"the selector under {share}");
                    Assert.Equal((b.Hex, 0), (RecordOf(store).Active.ToString(), RecordOf(store).Attempts), "the trial is promoted");
                }
            }
        }
    }

    /// <summary>
    /// A promotion of the largest record there is (spec/release.md §4): 120 identities of 64-byte families, a checkpoint for
    /// each, the most text a line of each kind has. The promoter's thread holds it twice on its own stack; every line is kept.
    /// </summary>
    [Law("stub/promote-full", Slow = true)]
    public static void PromoteFull() => PromoteFullAsync().GetAwaiter().GetResult();

    static InstallRecord Full(InstallRecord record) {
        var owner = Digest.Of(Convert.FromHexString(Releases.Root));
        var worlds = Enumerable.Range(0, 120).Select(i => {
            var family = "a" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture).PadLeft(63, '0');
            return new InstalledWorld(family, new string('0', 32), WorldId.Make(owner, family, new byte[16]));
        }).ToArray();
        return record with {
            Worlds = worlds,
            Checkpoints = worlds.OrderBy(w => w.World.ToString(), StringComparer.Ordinal).Select(w => new InstalledCheckpoint(w.World, Digest.Of(Encoding.ASCII.GetBytes(w.Family))) { Older = Named("older " + w.Family), Aside = Named("aside " + w.Family) }).ToArray(),
        };
    }

    static async Task PromoteFullAsync() {
        var (a, b) = (StubA, StubB);
        var (store, _, server, _) = await Installed("promote-full", ReadyThenAsleep, a.Hex, b.Hex, a, b);
        await using (server) {
            var trial = Full(RecordOf(store)) with { Attempts = 2 };
            Assert.True(trial.Text.Length > 52_000, $"a full record, {trial.Text.Length} bytes");
            File.WriteAllText(Path.Combine(store, "install"), trial.Text);
            using var p = Start("run", store, "--trial");
            try {
                var said = Said(p, l => l + "\n" == Promotion(b.Hex));
                Assert.True(said.Any(l => l + "\n" == Promotion(b.Hex)), $"promoted; it said:\n{string.Join('\n', said)}");
                Quit(p);
            } finally {
                Killed(p);
            }
            Assert.Equal(trial.Healthy().Text, RecordOf(store).Text, "the trial is active, and every world and checkpoint is kept");
        }
    }

    /// <summary>Cas.read_install refuses a record past its bounds, and Cas.replace_install one it could not read back, each saying which file and why.</summary>
    [Law("stub/record-bounds", Slow = true)]
    public static void RecordBounds() {
        var root = Path.Combine(Fresh("record-bounds-store"), "store");
        Directory.CreateDirectory(root);
        var program = LinkProgram("record-bounds", $$"""
            module RecordBounds
            import Os
            import Bytes
            import Cas
            entry(start: ptr) -> u32 {
              let record = stack(65536)
              let count = Cas.read_install("{{root.Replace('\\', '/')}}", record)
              if count != 18446744073709551615 and Cas.replace_install("{{root.Replace('\\', '/')}}", record, count, record, if count < 1000 then 60000 else count) == 0 { return 0 }
              Os.out(Cas.failure(), Bytes.length(Cas.failure(), 4096))
              return 1
            }
            """, Path.Combine(Src, "stub", "cas.puck"));
        var install = Path.Combine(root, "install");
        // The largest record there can be: each header line, 120 worlds with the longest family and their checkpoints of three names.
        static Digest Name(string what, int i) => Digest.Of(Encoding.UTF8.GetBytes($"{what} {i}"));
        var small = new InstallRecord(new string('c', 32), Name("stub", 1), Name("stub", 0), Name("stub", 2), 1, Name("manifest", 1), 1_000_000_000_000_000_000, Seq<InstalledWorld>.Empty) {
            Server = "255.255.255.255:65535", Tried = (Name("manifest", 2), 1_000_000_000_000_000_001),
        };
        var full = small with {
            Worlds = Enumerable.Range(0, 120).Select(i => new InstalledWorld($"{i:D64}", new string('0', 32), Name("world", i))).ToArray(),
            Checkpoints = Enumerable.Range(0, 120).Select(i => new InstalledCheckpoint(Name("world", i), Name("new", i)) { Older = Name("old", i), Aside = Name("aside", i) })
                .OrderBy(c => c.World.ToString(), StringComparer.Ordinal).ToArray(),
        };
        var utf8 = small with {
            Worlds = new[] {
                new InstalledWorld("a", $"{1:x32}", Name("world", 191)),
                new InstalledWorld(new string('b', 64), $"{2:x32}", Name("world", 192)),
                new InstalledWorld(new string('\u00e9', 32), $"{3:x32}", Name("world", 193)),
                new InstalledWorld("\uff01", $"{4:x32}", Name("world", 194)),
                new InstalledWorld("\U0001f30d", $"{5:x32}", Name("world", 195)),
            },
        };
        static string Lines(InstallRecord r) => r.Text[..^72];  // its last line apart
        Assert.Equal(250, Lines(full).Count(c => c == '\n'), "the lines of the largest record");
        Assert.Equal(270, Lines(full).Split('\n').Max(l => l.Length), "its longest line");
        Assert.Equal(full.Text, InstallRecord.Parse(full.Text).Text, "the largest record as Formats reads it");
        Assert.Equal(utf8.Text, InstallRecord.Parse(utf8.Text).Text, "UTF-8 families as Formats reads them");
        foreach (var (what, text, says) in new[] {
            ("the largest record", Lines(full), ""),
            ("UTF-8 families", Lines(utf8), ""),
            ("UTF-8 family too long", Lines(small with { Worlds = new[] { new InstalledWorld("a" + new string('\u00e9', 32), new string('0', 32), Name("world", 200)) } }), "/install: its lines are not an install record's"),
            ("UTF-8 worlds out of byte order", Lines(small with { Worlds = new[] { new InstalledWorld("\U0001f30d", new string('0', 32), Name("world", 201)), new InstalledWorld("\uff01", new string('0', 32), Name("world", 202)) } }), "/install: its lines are not an install record's"),
            ("251 lines", Lines(full with { Server = null }) + "server 1.2.3.4:5\nx\n", "/install: its lines are not an install record's"),
            ("a line too long", Lines(small).Replace("channel ", "channel " + new string('x', 270), StringComparison.Ordinal), "/install: its lines are not an install record's"),
            ("a last line with no end", "x\nx", "/install: it is damaged: its last line is not 'record' and the SHA-256 of the lines before it"),
            ("the most bytes", new string('x', 53_311) + "\n", "/install: its lines are not an install record's"),
            ("one byte more", new string('x', 53_312) + "\n", "/install: it is larger than an install record may be"),
            ("a write too large", Lines(small), "write install: it would be larger than an install record may be"),
        }) {
            File.WriteAllText(install, InstallRecord.Sealed(text));
            var (exit, output) = RunProgram(program);
            Assert.Equal(says.Length == 0 ? 0 : 1, exit, $"{what}: {output}");
            Assert.True(output.EndsWith(says, StringComparison.Ordinal) && (says.Length > 0 || output.Length == 0), $"{what} says why: {output}");
            Assert.Equal(InstallRecord.Sealed(text), File.ReadAllText(install), $"{what}: the record is as it was");
        }
    }

    /// <summary>
    /// Cas.write_record alone, the one way every record is written: with no file yet, over one nobody reads, under a reader that
    /// shares deletion, under one that lets go while the writer waits (it has written its temporary file), and under one that
    /// never does: refused with the OS's error after its half second, the old record whole and no temporary file left.
    /// </summary>
    [Law("stub/record-held", Slow = true)]
    public static void RecordHeld() {
        var root = Path.Combine(Fresh("record-held-store"), "store");
        Directory.CreateDirectory(root);
        var program = LinkProgram("record-held", $$"""
            module RecordHeld
            import Os
            import Bytes
            import Cas
            entry(start: ptr) -> u32 {
              if Cas.write_record("{{root.Replace('\\', '/')}}", "record", "new", 3) { return 0 }
              Os.out(Cas.failure(), Bytes.length(Cas.failure(), 4096))
              return 1
            }
            """, Path.Combine(Src, "stub", "cas.puck"));
        var (record, tmp) = (Path.Combine(root, "record"), Path.Combine(root, "tmp"));
        foreach (var (what, share, wait) in new (string, FileShare?, bool)[] {
            ("no record yet", null, false), ("nobody reads it", null, false), ("a reader that shares deletion", FileShare.Read | FileShare.Delete, false),
            ("a reader that lets go", FileShare.Read, true), ("a reader that does not", FileShare.Read, false),
        }) {
            if (what != "no record yet") {
                File.WriteAllText(record, "old");
            }
            using var held = share is { } s ? Hold(record, s) : null;
            var release = Task.Run(() => {
                if (wait) {
                    Assert.True(SpinWait.SpinUntil(() => Directory.Exists(tmp) && Directory.GetFiles(tmp).Length > 0 || !Windows, 20_000), "the writer reaches its rename");
                    Thread.Sleep(50);
                    held!.Dispose();
                }
            });
            var watch = Stopwatch.StartNew();
            var (exit, output) = RunProgram(program);
            watch.Stop();
            release.GetAwaiter().GetResult();
            var blocked = Windows && share == FileShare.Read && !wait;
            Assert.Equal(blocked ? 1 : 0, exit, $"{what}: {output}");
            using (var now = new StreamReader(Hold(record, FileShare.ReadWrite | FileShare.Delete))) {
                Assert.Equal(blocked ? "old" : "new", now.ReadToEnd(), $"{what}: the record");
            }
            Assert.Equal(0, Directory.GetFiles(tmp).Length, $"{what}: nothing left in tmp");
            if (blocked) {
                Assert.True(output.StartsWith("rename to ", StringComparison.Ordinal) && output.EndsWith("/record: OS error 32", StringComparison.Ordinal), $"it names the OS's error: {output}");
                Assert.True(watch.ElapsedMilliseconds is >= 500 and < 5000, $"it waits its half second, {watch.ElapsedMilliseconds} ms");
            }
        }
    }
}
