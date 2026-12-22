using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Crypto;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Manages a local installation of the worlds that one <c>puckc run</c> plays together. Only the launcher writes saves.</summary>
public static partial class LocalPlayer {
    static bool Windows => OperatingSystem.IsWindows();

    internal static Identity IdentityOf(string family, string dice) =>
        new(Digest.Of(EcdsaP384.TestRoot), default, family, dice.PadRight(32, '0'));

    public static IEnumerable<string> StubSources(string home) {
        var src = Path.Combine(home, "src");
        var stub = Path.Combine(src, "stub");
        return new[] { Path.Combine(src, "std"), stub, Path.Combine(stub, Windows ? "win" : "linux") }
            .SelectMany(dir => Directory.GetFiles(dir, "*.puck")).Order(StringComparer.Ordinal)
            .Where(f => Path.GetFileName(f) != "root.puck").Append(Path.Combine(stub, "test-root", "root.puck"));
    }

    /// <summary>Compiles the local node sources, optionally substituting <c>Headless()</c> for the platform module.</summary>
    /// <param name="swap">Transforms each source before compiling (for example, to override detected CPU features in recording builds).</param>
    public static Compiled Node(string home, bool headless, Func<Source, Source>? swap = null) => new Session().Compile(NodeSources(home, headless, swap), true);

    static Source[] NodeSources(string home, bool headless, Func<Source, Source>? swap = null) {
        Source Read(string file) {
            var s = Files.Read(home, file);
            if (headless && s.Path == "src/node/scheduler.puck")
                return new Source(s.Path, s.Text.Replace("\n  Win()\n", "\n  Headless()\n", StringComparison.Ordinal)
                    .Replace("\n  Linux()\n", "\n  Headless()\n", StringComparison.Ordinal));
            return s;
        }
        return [.. Files.Find(new[] { "node", "std", "os", "gpu" }.Select(d => Path.Combine(home, "src", d))).Select(Read).Select(s => swap?.Invoke(s) ?? s)];
    }

    /// <summary>Installs every plan, a local manifest, and updated install records without a channel server.</summary>
    public static void Install(string root, Plan node, IReadOnlyList<Plan> worlds, InstallRecord record) {
        void Put(byte[] bytes) => Files.Put(Path.Combine(root, "objects"), bytes);
        var n = node.Encode();
        Put(n);
        foreach (var w in worlds) Put(w.Encode());
        var zero = new string('0', 64);
        var manifest = Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {(Windows ? "win" : "linux")} {node.Hash} {n.Length}\n{string.Concat(worlds.OrderBy(w => w.Family, StringComparer.Ordinal).Select(w => $"world {w.Family} {w.Hash} {w.Encode().Length}\n"))}signer {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n");
        Put(manifest);
        var bytes = (record with { Manifest = Digest.Of(manifest), Sequence = 1 }).Encode();
        foreach (var file in InstallRecord.Files(root)) Files.Whole(file, bytes);
    }

    internal static byte[] Save(string root, Digest name) {
        var bytes = File.ReadAllBytes(Path.Combine(root, "saves", name.ToString()));
        Require.That(Digest.Of(bytes) == name, "REL17", $"Damaged save file `{name}`; restore from backup or restart with `--fresh`");
        return bytes;
    }

    internal static Checkpoint? Last(string root, InstallRecord record, string family) {
        var row = record.Worlds.SingleOrDefault(w => w.Of.Family == family);
        if (row == null || row.Newer == default) return null;
        // Prefer the newer checkpoint. With a fallback, check its snapshot digest too. Leave both pointers for the node.
        try {
            var checkpoint = Checkpoint.Decode(Save(root, row.Newer));
            if (row.Older != default) Save(root, checkpoint.Snapshot);
            return checkpoint;
        } catch (Exception e) when (row.Older != default && e is FileNotFoundException or Refusal) {
            return Checkpoint.Decode(Save(root, row.Older));
        }
    }

    [GeneratedRegex(@"^frames: (\d+) in \d+ ms, call-to-call mean (\d+) us, longest (\d+) us, (\d+) refreshes;")]
    private static partial Regex Report();

    [GeneratedRegex(@"^world (\S+) [0-9a-f]{8}: resumes after tick \d+ from checkpoint ([0-9a-f]{64})")]
    private static partial Regex Resumed();

    /// <summary>An edit that the node did not take because of a fault: in <c>migrate</c>, or in the first tick, which the line about the stop explains.</summary>
    [GeneratedRegex(@"^world (\S+) [0-9a-f]{8}: plan ([0-9a-f]{8}) refused \d+ its (`migrate`|first tick) failed: (.*)$")]
    private static partial Regex Failed();

    /// <summary>Returns whether a frame report meets health thresholds (mean &lt;= 25 ms, max &lt;= 100 ms, refreshes &lt;= 1.1x frames).</summary>
    static bool Smooth(string line) =>
        Report().Match(line) is { Success: true, Groups: var g } && (long.Parse(g[1].Value), long.Parse(g[2].Value), long.Parse(g[3].Value), long.Parse(g[4].Value)) is var (count, mean, longest, refreshes)
        && mean <= 25_000 && longest <= 100_000 && refreshes <= count + (count / 10);

    /// <summary>Opens the lock file that prevents a second launcher instance from using <paramref name="root"/>.</summary>
    static FileStream Alone(string worlds, string root) {
        var path = Path.Combine(root, "running");
        try {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        } catch (IOException) when (File.Exists(path)) {
            throw new IOException($"World `{worlds}` is already running from `{root}`. Close its window first.");
        }
    }

    /// <summary>Names the plan that each world takes, in one file, so that a running node sees all of an edit or none of it (<c>spec/abi.md §5</c>, <c>edit</c>).</summary>
    static void Edit(string root, Compiled made) {
        Files.Write(root, made, "objects", publish: false);
        Files.Whole(Path.Combine(root, "edit"), Encoding.ASCII.GetBytes(string.Concat(made.Worlds.OrderBy(w => w.World, StringComparer.Ordinal).Select(w => $"{w.World} {w.Plan.Hash}\n"))));
    }

    /// <summary>
    /// Runs the worlds of <paramref name="paths"/> together. Zero <paramref name="ticks"/> watches edits until the player quits; otherwise advances the fastest world by that many ticks.
    /// Without a window, verifies each world's checkpoint and prints its state.
    /// </summary>
    /// <param name="headless">Whether to play without a window. <paramref name="ticks"/> requires it.</param>
    /// <param name="dice">Hex nonce prefix padded on the right with zeros. Null draws eight digits for a new world. On resume, any supplied prefix must reproduce the saved nonce.</param>
    /// <param name="cores">The most cores that a tick may use, or 0 for as many as the launcher takes. They change the time and not the state.</param>
    /// <param name="frames">Whether to print all periodic frame reports instead of only degraded ones.</param>
    /// <param name="low">Whether to run the images that every processor can run, also where this one has images of its own.</param>
    public static int Run(List<string> paths, string output, bool fresh, string? dice, ulong ticks, uint cores, bool headless, bool frames, bool low, Shelf shelf) {
        var home = Programs.Home() ?? Programs.Home(AppContext.BaseDirectory) ?? throw new IOException("Cannot locate the vNext checkout for the launcher and node. Run `puckc run` from the checkout.");
        var files = Files.Find(paths);
        var sourceRoot = Files.Root(files);
        var snapshot = files.ToDictionary(f => f, f => Files.Read(sourceRoot, f), StringComparer.Ordinal);
        var errors = new Diagnostics();
        var names = snapshot.Values.SelectMany(s => Front.Parse(s, errors).Root.All(SyntaxKind.World))
            .Select(s => s.Token(TokenKind.Name, 1) is { } t ? s.TextOf(t) : "").ToArray();
        if (errors.Any) {
            foreach (var d in errors.All) Console.Error.WriteLine(d);
            return 1;
        }
        if (names.Length == 0) throw new IOException("No world declaration found in the input paths");
        if (names.Any(n => n.Length is 0 or > 64)) throw new IOException("World name must be 1 to 64 characters long");
        string[] families = [.. names.Order(StringComparer.Ordinal)];
        var root = Directory.CreateDirectory(Path.Combine(output, "run", string.Join('+', families))).FullName;
        using var exclusive = Alone(string.Join("` and `", families), root);
        var exists = InstallRecord.Files(root).Any(File.Exists);
        var record = exists ? InstallRecord.Of(root) : new InstallRecord();
        Require.That(record.Channel == "test" && record.Server == "" && (record.Worlds.Count == 0 || record.Worlds.Select(w => w.Of.Family).Order(StringComparer.Ordinal).SequenceEqual(families)),
            "REL17", $"Directory `{root}` is not a local store for world `{string.Join("` and `", families)}`; choose another `--out` directory or pass `--fresh`");
        Require.That(record.Number < ulong.MaxValue, "REL17", "Install record sequence number is exhausted; start a new store directory with `--out`");
        if (fresh || record.Worlds.Count == 0) {
            // Eight hex digits keep the starting seed short enough to repeat with --fresh --dice.
            dice ??= System.Security.Cryptography.RandomNumberGenerator.GetHexString(8, true);
            record = record with { Worlds = families.Select(f => new InstallRecord.World(IdentityOf(f, dice))).ToArray() };
        }
        var rolled = record.Worlds[0].Of.Nonce.TrimEnd('0').PadLeft(1, '0');
        if (dice is not null && dice.TrimEnd('0').PadLeft(1, '0') != rolled) throw new IOException($"Existing world uses dice `{rolled}`; pass `--fresh --dice {dice}` to start a new world");
        var saved = families.ToDictionary(f => f, f => Last(root, record, f), StringComparer.Ordinal);
        Require.That(saved.Values.All(s => (s?.Tick ?? 0) <= ulong.MaxValue - ticks), "NOD17", "Requested tick count would overflow `u64`; pass a smaller `--ticks` value");
        var objects = Path.Combine(root, "objects");
        var session = new Session(shelf) { Cuts = true };
        var runs = new Runs();
        foreach (var (family, last) in saved) {
            if (last == null) continue;
            var before = Files.LoadPlan(objects, family, last.Plan.ToString());
            session.Accept(before);
            runs.Know(before);
        }
        // Compile the node and launcher concurrently with the worlds. Element 0 holds the encoded node plan ahead of its artifact bytes.
        var nodeSources = NodeSources(home, headless);
        var making = Task.Run(() => shelf.Whole(Windows ? "node for Windows" : "node for Linux", nodeSources, () => {
            var made = new Session(shelf).Compile(nodeSources, true);
            if (!made.Succeeded) throw new IOException(string.Join('\n', made.Diagnostics));
            return made.Products.Select(p => p.Value).Prepend(made.Worlds.Single(w => w.World == (Windows ? "Windows" : "Linux")).Plan.Encode());
        }));
        var launcher = Path.Combine(root, Windows ? "puck.exe" : "puck");
        Source[] stub = [.. StubSources(home).Select(f => Files.Read(home, f))];
        var linking = Task.Run(() => shelf.Whole("launcher", stub, () =>
            Program.Link([.. stub], Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, PeSubsystem.WindowsConsole, [], launcher, shelf) == 0
                ? [File.ReadAllBytes(launcher)] : throw new IOException("Failed to link the launcher executable"))[0]);
        var initial = session.Compile([.. snapshot.Values], true);
        foreach (var d in initial.All.Concat(session.Unsaid(initial))) Console.Error.WriteLine(d);
        if (initial.All.Count != 0) return 1;
        WorldProduct[] worlds = [.. families.Select(f => initial.Worlds.Single(w => w.World == f))];
        var (node, program) = (making.GetAwaiter().GetResult(), linking.GetAwaiter().GetResult());
        var player = Plan.Decode(node[0]);
        if (names.Length > player.Budget.MaxWorlds) throw new IOException($"The node runs at most {player.Budget.MaxWorlds} worlds, and these paths declare {names.Length}: {string.Join(", ", names.Take(8))}{(names.Length > 8 ? " and more" : "")}");
        Files.Program(launcher, program, !Windows);
        foreach (var bytes in node) Files.Put(Path.Combine(root, "objects"), bytes);
        Edit(root, initial);
        Install(root, player, [.. worlds.Select(w => w.Plan)], record with {
            Active = Digest.Of(program), Number = exists ? checked(record.Number + 1) : 1
        });
        using var stop = new CancellationTokenSource();
        using var process = new Process {
            StartInfo = new ProcessStartInfo(launcher, ["run", root, "--follow", .. ticks == 0 ? Array.Empty<string>() : ["--ticks", $"{ticks}"], .. cores == 0 ? Array.Empty<string>() : ["--cores", $"{cores}"], .. low ? ["--end", "low"] : Array.Empty<string>()]) { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true },
            EnableRaisingEvents = true
        };
        process.Exited += (_, _) => stop.Cancel();
        // Ctrl+C reaches the launcher too, which saves the worlds and ends. Wait for that.
        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        // Explaining a stop waits for a save, and the lines that follow do not wait for it.
        var explaining = new System.Collections.Concurrent.ConcurrentBag<Task>();
        var stopped = new System.Collections.Concurrent.ConcurrentDictionary<string, ulong>(StringComparer.Ordinal);
        // The save that each world went on from.
        var resumed = new System.Collections.Concurrent.ConcurrentDictionary<string, Digest>(StringComparer.Ordinal);
        void Explain(string line, Why.Stopped stop) {
            stopped[stop.World] = stop.Tick;
            string[] lines;
            try {
                lines = runs.BuildOf(stop.World, stop.Plan) is var (made, world) ? [.. Why.Explained(made, world, root, stop)] : [line];
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or Refusal or InvalidOperationException) {
                lines = [line, $"  puckc could not explain this: {e.Message}"];
            }
            var others = families.Length > 1 ? $"The other worlds go on without it. " : "";
            var next = ticks == 0 ? $"Save a change, and `{stop.World}` goes on from tick {stop.Tick}." : $"Change the code and run it again, and `{stop.World}` goes on from tick {stop.Tick}.";
            Console.WriteLine(string.Join(Environment.NewLine, [.. lines, others + next]));
        }
        // Forward all lines except healthy frame reports.
        process.OutputDataReceived += (_, e) => {
            if (e.Data is not { } line) return;
            if (Why.Stopped.Read(line) is { } stop) {
                explaining.Add(Task.Run(() => Explain(line, stop)));
                return;
            }
            if (Resumed().Match(line) is { Success: true, Groups: var from }) resumed[from[1].Value] = Digest.Parse(from[2].Value, "REL17", "checkpoint");
            runs.Hear(line);
            if (Failed().Match(line) is { Success: true, Groups: var edit }) {
                if (edit[3].Value == "first tick") return;
                explaining.Add(Task.Run(() => Console.WriteLine(string.Join(Environment.NewLine, [.. runs.BuildOf(edit[1].Value, edit[2].Value) is var (made, _) ? Why.Refused(made, edit[1].Value, edit[4].Value) : [line], "Every world goes on as before. Save a change to try again."]))));
                return;
            }
            if (frames || !Smooth(line)) Console.WriteLine(line);
        };
        runs.Give(worlds);
        runs.Keep(initial);
        if (!process.Start()) throw new IOException("Failed to start the launcher executable");
        Console.WriteLine($"dice {rolled}, store {root} (same seed with --fresh --dice {rolled}, replacing the local save)");
        process.BeginOutputReadLine();
        shelf.Write();
        var latest = initial;
        if (ticks == 0) {
            new Serve(paths, root, Console.WriteLine, shelf, session, runs, c => {
                if (!c.Worlds.Select(w => w.World).Order(StringComparer.Ordinal).SequenceEqual(families)) {
                    Console.Error.WriteLine($"Edit not published: keep {(families.Length == 1 ? "exactly one world named" : "exactly the worlds")} `{string.Join("` and `", families)}` while playing.");
                    return false;
                }
                runs.Give(c.Worlds);
                runs.Keep(c);
                Edit(root, latest = c);
                return true;
            }).Run(stop.Token, snapshot);
        }
        process.WaitForExit();
        Task.WaitAll([.. explaining]);
        if (process.ExitCode != 0 || !headless) return process.ExitCode;
        var (now, behind) = (InstallRecord.Of(root), 0);
        // The save that each world went on from can be older than the newest one before the run, if the node could not use that one.
        var from = worlds.Select(world => resumed.TryGetValue(world.World, out var name) && Checkpoint.Decode(Save(root, name)) is var save
            ? (save.Tick, Files.LoadPlan(objects, world.World, save.Plan.ToString()).Plan.Rate) : (Tick: 0UL, world.Plan.Rate)).ToArray();
        // A world that stopped does not take the ticks that end the run.
        int[] going = [.. Enumerable.Range(0, worlds.Length).Where(i => !stopped.ContainsKey(worlds[i].World))];
        var played = new ulong[worlds.Length];
        if (ticks != 0 && going.Length > 0) {
            var due = Instants.Due(from);
            foreach (var (count, k) in Instants.Played([.. going.Select(i => due[i])], [.. going.Select(i => worlds[i].Plan.Rate)], ticks).Select((c, k) => (c, k))) played[going[k]] = count;
        }
        foreach (var (world, i) in worlds.Select((w, i) => (w, i))) {
            var end = Last(root, now, world.World);
            // A world that failed in its first tick has nothing to save.
            if (end == null && stopped.ContainsKey(world.World)) continue;
            if (end == null) throw new IOException($"World `{world.World}` ended before its first tick and has no save");
            if (ticks != 0 && !stopped.ContainsKey(world.World) && end.Tick != checked(from[i].Tick + played[i]))
                throw new IOException($"Could not verify a checkpoint of `{world.World}` at the requested tick");
            // An edit that the node refused leaves a world on an earlier plan.
            var last = Files.LoadPlan(objects, world.World, end.Plan.ToString());
            var arena = PlaySnapshot.Arena(end, Save(root, end.Snapshot));
            Require.That(StateHash.Compute(end.Of.World, end.Tick, last.Plan.SimPlan, arena) == end.State, "NOD17", "Saved state digest does not match checkpoint");
            Arena.CheckRestore(last.Plan, d => last.Layouts[d], arena);  // As the next start does.
            Console.WriteLine($"{world.World} tick {end.Tick}, state {end.State}, verified checkpoint in {root}");
            // A name says of which population it is by its number.
            var called = new Dictionary<ulong, string>();
            foreach (var b in last.Plan.Blocks) {
                foreach (var (pool, at, way) in Measure.Pools(last.Layouts[b.Layout].Root, LayoutRule.State)) {
                    var text = string.Concat(way.Select(x => x is string key ? $".{key}" : $"[{x}]"))[1..];
                    called.TryAdd(BinaryPrimitives.ReadUInt64LittleEndian(arena[((int)b.Offset + at + Measure.Number(pool, LayoutRule.State))..]), text);
                }
            }
            foreach (var b in last.Plan.Blocks.Skip(1))
                Print(b.Key, last.Layouts[b.Layout].Root, arena.Slice((int)b.Offset, (int)b.Size), called);
            Waiting(end.Tick);
            if (end.Plan != latest.Worlds.Single(w => w.World == world.World).Plan.Hash) {
                behind++;
                Console.Error.WriteLine($"World `{world.World}` does not run your latest edit. The line above with `refused` says why; without one, the play ended first.");
            }
        }
        if (ticks != 0 && !stopped.IsEmpty) return 1;
        if (behind > 0 || ticks == 0) return behind > 0 ? 1 : 0;  // While it watched edits, the examples ran after each.
        // Report failed examples via the exit code in headless runs.
        var trials = new Trials();
        var failed = initial.Words.Count == 0 ? trials.Try(initial) : [];
        foreach (var d in failed) Console.Error.WriteLine(d);
        if (trials.Tried > 0) Console.WriteLine($"ran {trials.Tried} {(trials.Tried == 1 ? "test" : "tests")}, {(failed.Count == 0 ? "none" : failed.Count)} failed{(trials.Said() is { } said ? $", {said}" : "")}");
        return failed.Count == 0 ? 0 : 1;
    }

    internal static string Number(Kind kind, ReadOnlySpan<byte> bytes) {
        var n = Int.Read(kind, bytes);
        return kind == Kind.Bool ? n.IsZero ? "false" : "true" : Bounds.Spell(kind, n);
    }

    /// <summary>The lines that <see cref="Print"/> wrote of the world printed last.</summary>
    static readonly List<string> printed = [];

    static void Said(string line) {
        Console.WriteLine(line);
        printed.Add(line);
    }

    /// <summary>
    /// Says of each script that has waited at a `wait until` for ten seconds of ticks at 60 a second, or more, when the run ends, since
    /// when: a condition that never holds keeps it there, and nothing else would say so.
    /// </summary>
    static void Waiting(ulong tick) {
        var due = new Dictionary<string, ulong>();
        foreach (var line in printed) {
            if (line.Split(" = ") is [var name, var value] && name.EndsWith(".due", StringComparison.Ordinal) && ulong.TryParse(value, out var n)) due[name[..^4]] = n;
        }
        foreach (var line in printed) {
            if (line.Split(" = ") is not [var name, var at] || !name.EndsWith(".at", StringComparison.Ordinal) || !at.StartsWith("until_", StringComparison.Ordinal)) continue;
            if (due.TryGetValue(name[..^3], out var since) && since > 0 && tick >= since + 600) Console.WriteLine($"{name[..^3]} has waited at `{at}` since tick {since}, {tick - since} ticks: its condition has not held since then");
        }
        printed.Clear();
    }

    static void Print(string name, LType type, ReadOnlySpan<byte> bytes, IReadOnlyDictionary<ulong, string> called) {
        switch (type) {
            case StructType s:
                var offsets = Measure.Struct(s, LayoutRule.State).Offsets;
                for (var i = 0; i < s.Fields.Count; i++) {
                    var field = s.Fields[i];
                    if (field.Key == Scripts.Rows) continue;  // Follows from the scripts, which are printed.
                    Print($"{name}.{field.Name}", field.Type, bytes[offsets[i]..], called);
                }
                break;
            case ArrayType a:
                var (size, align) = Measure.Of(a.Element, LayoutRule.State);
                var stride = Measure.Round(size, align);
                for (var i = 0; i < a.Count; i++) Print($"{name}[{i}]", a.Element, bytes[(i * stride)..], called);
                break;
            case PoolType p:
                var pool = Measure.Pool(p, LayoutRule.State);
                var living = new List<int>();
                for (var i = 0; i < p.Capacity; i++) {
                    if ((bytes[i / 8] >> (i % 8) & 1) != 0) living.Add(i);
                }
                Said($"{name}.count = {living.Count}");
                foreach (var i in living) Print($"{name}[{i}]", p.Element, bytes[(pool.Slots + (i * pool.Stride))..], called);
                break;
            case HandleType h:
                var (place, generation) = (BinaryPrimitives.ReadUInt32LittleEndian(bytes), BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]));
                Said($"{name} = {(generation == 0 ? "nobody" : $"{called.GetValueOrDefault(BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]), h.Pool)}[{place}], generation {generation}")}");
                break;
            case VecType v:
                var lanes = new string[v.Count];
                for (var i = 0; i < lanes.Length; i++) lanes[i] = Number(v.Element, bytes[(i * v.Element.Size)..]);
                Said($"{name} = ({string.Join(", ", lanes)})");
                break;
            case ScalarType s:
                Said($"{name} = {Number(s.Kind, bytes)}");
                break;
            case EnumType e:
                var value = Number(e.Whole, bytes);
                if (e.Optional && value != "0") {
                    Print(name, e.Values[1].Of!, bytes[Measure.Named(e, LayoutRule.State).Room..], called);
                    break;
                }
                var present = e.Values.FirstOrDefault(v => v.Number.ToString() == value);
                Said($"{name} = {present?.Key ?? value}");
                if (present?.Of is { } of) Print($"{name}.{present.Key}", of, bytes[Measure.Named(e, LayoutRule.State).Room..], called);
                break;
        }
    }
}
