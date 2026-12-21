using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Crypto;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Manages a single-world local installation for <c>puckc run</c>. Only the launcher writes saves.</summary>
public static partial class LocalPlayer {
    static bool Windows => OperatingSystem.IsWindows();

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

    /// <summary>Installs both plans, a local manifest, and updated install records without a channel server.</summary>
    public static void Install(string root, Plan node, Plan world, InstallRecord record) {
        void Put(byte[] bytes) => Files.Put(Path.Combine(root, "objects"), bytes);
        var n = node.Encode();
        var w = world.Encode();
        Put(n);
        Put(w);
        var zero = new string('0', 64);
        var manifest = Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {(Windows ? "win" : "linux")} {node.Hash} {n.Length}\nworld {world.Family} {world.Hash} {w.Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n");
        Put(manifest);
        var bytes = (record with { Manifest = Digest.Of(manifest), Sequence = 1 }).Encode();
        foreach (var file in InstallRecord.Files(root)) Files.Whole(file, bytes);
    }

    static byte[] Save(string root, Digest name) {
        var bytes = File.ReadAllBytes(Path.Combine(root, "saves", name.ToString()));
        Require.That(Digest.Of(bytes) == name, "REL17", $"Damaged save file `{name}`; restore from backup or restart with `--fresh`");
        return bytes;
    }

    static Checkpoint? Last(string root, InstallRecord record) {
        var row = record.Worlds.SingleOrDefault();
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

    /// <summary>Returns whether a frame report meets health thresholds (mean &lt;= 25 ms, max &lt;= 100 ms, refreshes &lt;= 1.1x frames).</summary>
    static bool Smooth(string line) =>
        Report().Match(line) is { Success: true, Groups: var g } && (long.Parse(g[1].Value), long.Parse(g[2].Value), long.Parse(g[3].Value), long.Parse(g[4].Value)) is var (count, mean, longest, refreshes)
        && mean <= 25_000 && longest <= 100_000 && refreshes <= count + (count / 10);

    /// <summary>Opens the lock file that prevents a second launcher instance from using <paramref name="root"/>.</summary>
    static FileStream Alone(string family, string root) {
        var path = Path.Combine(root, "running");
        try {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        } catch (IOException) when (File.Exists(path)) {
            throw new IOException($"World `{family}` is already running from `{root}`. Close its window first.");
        }
    }

    /// <summary>Runs one world locally. Zero <paramref name="ticks"/> watches edits; otherwise advances and verifies a checkpoint after that many headless ticks.</summary>
    /// <param name="dice">Hex nonce prefix padded on the right with zeros. Null draws eight digits for a new world. On resume, any supplied prefix must reproduce the saved nonce.</param>
    /// <param name="frames">Whether to print all periodic frame reports instead of only degraded ones.</param>
    public static int Run(List<string> paths, string output, bool fresh, string? dice, ulong ticks, bool frames, Shelf shelf) {
        var home = Programs.Home() ?? Programs.Home(AppContext.BaseDirectory) ?? throw new IOException("Cannot locate the vNext checkout for the launcher and node. Run `puckc run` from the checkout.");
        var files = Files.Find(paths);
        var sourceRoot = Files.Root(files);
        var snapshot = files.ToDictionary(f => f, f => Files.Read(sourceRoot, f), StringComparer.Ordinal);
        var errors = new Diagnostics();
        var names = snapshot.Values.SelectMany(s => Parser.Parse(s, errors).Root.All(SyntaxKind.World))
            .Select(s => s.Token(TokenKind.Name, 1) is { } t ? s.TextOf(t) : "").ToArray();
        if (errors.Any) {
            foreach (var d in errors.All) Console.Error.WriteLine(d);
            return 1;
        }
        if (names.Length != 1) {
            throw new IOException(names.Length == 0 ? "No world declaration found in the input paths"
                : $"Expected 1 world declaration, found {names.Length}: {string.Join(", ", names.Take(8))}{(names.Length > 8 ? " and more" : "")}; pass one world and its modules");
        }
        if (names[0].Length is 0 or > 64) throw new IOException("World name must be 1 to 64 characters long");
        var family = names[0];
        var root = Directory.CreateDirectory(Path.Combine(output, "run", family)).FullName;
        using var exclusive = Alone(family, root);
        var exists = InstallRecord.Files(root).Any(File.Exists);
        var record = exists ? InstallRecord.Of(root) : new InstallRecord();
        Require.That(record.Channel == "test" && record.Server == "" && record.Worlds.All(w => w.Of.Family == family)
            && record.Worlds.Count <= 1, "REL17", $"Directory `{root}` is not a local store for world `{family}`; choose another `--out` directory or pass `--fresh`");
        Require.That(record.Number < ulong.MaxValue, "REL17", "Install record sequence number is exhausted; start a new store directory with `--out`");
        if (fresh || record.Worlds.Count == 0) {
            // Eight hex digits keep the starting seed short enough to repeat with --fresh --dice.
            dice ??= System.Security.Cryptography.RandomNumberGenerator.GetHexString(8, true);
            record = record with { Worlds = new InstallRecord.World[] { new(new Identity(Digest.Of(EcdsaP384.TestRoot), default, family, dice.PadRight(32, '0'))) } };
        }
        var rolled = record.Worlds[0].Of.Nonce.TrimEnd('0').PadLeft(1, '0');
        if (dice is not null && dice.TrimEnd('0').PadLeft(1, '0') != rolled) throw new IOException($"Existing world uses dice `{rolled}`; pass `--fresh --dice {dice}` to start a new world");
        var saved = Last(root, record);
        Require.That((saved?.Tick ?? 0) <= ulong.MaxValue - ticks, "NOD17", "Requested tick count would overflow `u64`; pass a smaller `--ticks` value");
        var objects = Path.Combine(root, "objects");
        var session = new Session(shelf) { Cuts = true };
        if (saved != null) session.Accept(Files.LoadPlan(objects, family, saved.Plan.ToString()));
        // Compile the node and launcher concurrently with the world. Element 0 holds the encoded node plan ahead of its artifact bytes.
        var nodeSources = NodeSources(home, ticks != 0);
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
        var world = initial.Worlds.Single(w => w.World == family);
        var (node, program) = (making.GetAwaiter().GetResult(), linking.GetAwaiter().GetResult());
        Files.Program(launcher, program, !Windows);
        foreach (var bytes in node) Files.Put(Path.Combine(root, "objects"), bytes);
        Files.Write(root, initial, "objects");
        Install(root, Plan.Decode(node[0]), world.Plan, record with {
            Active = Digest.Of(program), Number = exists ? checked(record.Number + 1) : 1
        });
        using var stop = new CancellationTokenSource();
        using var process = new Process {
            StartInfo = new ProcessStartInfo(launcher, ["run", root, "--follow", .. ticks == 0 ? Array.Empty<string>() : ["--ticks", $"{ticks}"]]) { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = ticks == 0 && !frames },
            EnableRaisingEvents = true
        };
        process.Exited += (_, _) => stop.Cancel();
        // When filtering launcher output, forward all lines except healthy frame reports.
        process.OutputDataReceived += (_, e) => { if (e.Data is { } line && !Smooth(line)) Console.WriteLine(line); };
        if (!process.Start()) throw new IOException("Failed to start the launcher executable");
        Console.WriteLine($"dice {rolled}, store {root} (same seed with --fresh --dice {rolled}, replacing the local save)");
        if (process.StartInfo.RedirectStandardOutput) process.BeginOutputReadLine();
        shelf.Write();
        if (ticks == 0) {
            session.Accept(world);
            new Serve(paths, root, Console.WriteLine, shelf, session, c => {
                if (c.Worlds.Count != 1 || c.Worlds[0].World != family) {
                    Console.Error.WriteLine($"Edit not published: keep exactly one world named `{family}` while playing.");
                    return false;
                }
                Files.Write(root, c, "objects");
                return true;
            }).Run(stop.Token, snapshot);
        }
        process.WaitForExit();
        if (process.ExitCode != 0 || ticks == 0) return process.ExitCode;
        var end = Last(root, InstallRecord.Of(root));
        if (end == null || end.Tick != checked((saved?.Tick ?? 0) + ticks) || end.Plan != world.Plan.Hash)
            throw new IOException("Could not verify a checkpoint at the requested tick with the expected plan");
        var arena = PlaySnapshot.Arena(end, Save(root, end.Snapshot));
        Require.That(StateHash.Compute(end.Of.World, end.Tick, world.Plan.SimPlan, arena) == end.State, "NOD17", "Saved state digest does not match checkpoint");
        Console.WriteLine($"{family} tick {end.Tick}, verified checkpoint in {root}");
        foreach (var b in world.Plan.Blocks.Skip(1))
            Print(b.Key, world.Layouts[b.Layout].Root, arena.Slice((int)b.Offset, (int)b.Size));
        // Report failed examples via the exit code in headless runs.
        var trials = new Trials();
        var failed = initial.Words.Count == 0 ? trials.Try(initial) : [];
        foreach (var d in failed) Console.Error.WriteLine(d);
        if (trials.Tried > 0) Console.WriteLine($"ran {trials.Tried} {(trials.Tried == 1 ? "example" : "examples")}, {(failed.Count == 0 ? "none" : failed.Count)} failed");
        return failed.Count == 0 ? 0 : 1;
    }

    static string Number(Kind kind, ReadOnlySpan<byte> bytes) {
        var n = new BigInteger(bytes[..kind.Size], !Int.Signed(kind));
        return kind == Kind.Bool ? n.IsZero ? "false" : "true" : Bounds.Spell(kind, n);
    }

    static void Print(string name, LType type, ReadOnlySpan<byte> bytes) {
        switch (type) {
            case StructType s:
                var offsets = Measure.Struct(s, LayoutRule.State).Offsets;
                for (var i = 0; i < s.Fields.Count; i++) {
                    var field = s.Fields[i];
                    Print($"{name}.{field.Name}", field.Type, bytes[offsets[i]..]);
                }
                break;
            case ArrayType a:
                var (size, align) = Measure.Of(a.Element, LayoutRule.State);
                var stride = Measure.Round(size, align);
                for (var i = 0; i < a.Count; i++) Print($"{name}[{i}]", a.Element, bytes[(i * stride)..]);
                break;
            case VecType v:
                var lanes = new string[v.Count];
                for (var i = 0; i < lanes.Length; i++) lanes[i] = Number(v.Element, bytes[(i * v.Element.Size)..]);
                Console.WriteLine($"{name} = ({string.Join(", ", lanes)})");
                break;
            case ScalarType s:
                Console.WriteLine($"{name} = {Number(s.Kind, bytes)}");
                break;
            case EnumType e:
                var value = Number(e.Whole, bytes);
                if (e.Optional && value != "0") {
                    Print(name, e.Values[1].Of!, bytes[Measure.Named(e, LayoutRule.State).Room..]);
                    break;
                }
                var present = e.Values.FirstOrDefault(v => v.Number.ToString() == value);
                Console.WriteLine($"{name} = {present?.Key ?? value}");
                if (present?.Of is { } of) Print($"{name}.{present.Key}", of, bytes[Measure.Named(e, LayoutRule.State).Room..]);
                break;
        }
    }
}
