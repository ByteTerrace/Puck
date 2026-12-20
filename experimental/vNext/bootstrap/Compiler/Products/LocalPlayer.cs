using System.Diagnostics;
using System.Numerics;
using System.Text;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>A single-world local installation. Only the launcher writes saves.</summary>
public static class LocalPlayer {
    static bool Windows => OperatingSystem.IsWindows();

    public static IEnumerable<string> StubSources(string home) {
        var src = Path.Combine(home, "src");
        var stub = Path.Combine(src, "stub");
        return new[] { Path.Combine(src, "std"), stub, Path.Combine(stub, Windows ? "win" : "linux") }
            .SelectMany(dir => Directory.GetFiles(dir, "*.puck")).Order(StringComparer.Ordinal)
            .Where(f => Path.GetFileName(f) != "root.puck").Append(Path.Combine(stub, "test-root", "root.puck"));
    }

    public static Compiled Node(string home, bool headless) => new Session().Compile(NodeSources(home, headless), true);

    static Source[] NodeSources(string home, bool headless) {
        Source Read(string file) {
            var s = Files.Read(home, file);
            if (headless && s.Path == "src/node/scheduler.puck")
                return new Source(s.Path, s.Text.Replace("\n  Win()\n", "\n  Headless()\n", StringComparison.Ordinal)
                    .Replace("\n  Linux()\n", "\n  Headless()\n", StringComparison.Ordinal));
            return s;
        }
        return [.. Files.Find(new[] { "node", "std", "os", "gpu" }.Select(d => Path.Combine(home, "src", d))).Select(Read)];
    }

    /// <summary>
    /// What <paramref name="make"/> makes of the engine's sources, kept in the checkout's <c>out/engine</c> under its build key. It is made again when a source
    /// or the compiler is another, and when the file is damaged.
    /// </summary>
    static byte[][] Kept(string home, string name, Source[] sources, Func<IEnumerable<byte[]>> make) {
        static Digest Hash(string name, string text) => BuildKey.Source(name, Encoding.UTF8.GetBytes(text));
        var key = BuildKey.Of(Hash(name, ""), CompilerIdentity.Own, BuildKey.Target, "", sources.Select(s => (s.Path, Hash(s.Path, s.Text))));
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "out", "engine")).FullName, name);
        if (File.Exists(file)) {
            var had = new ByteReader(File.ReadAllBytes(file), "PLN01", "the kept engine");
            if (had.Length >= 2 * Digest.Size && had.D("the key") == key && had.D("the hash") == Digest.Of(had.Data[had.Position..])) {
                var parts = new byte[had.U32("the count")][];
                for (var i = 0; i < parts.Length; i++) parts[i] = had.Bytes(had.I32("a length"), "a part").ToArray();
                return parts;
            }
        }
        byte[][] made = [.. make()];
        var body = new ByteWriter().U32(made.Length);
        foreach (var part in made) body.U32(part.Length).Bytes(part);
        var bytes = body.ToArray();
        Files.Whole(file, new ByteWriter().D(key).D(Digest.Of(bytes)).Bytes(bytes).ToArray());
        return made;
    }

    // A local store has no server. The stub reads this installed manifest directly, as in a replay.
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
        Require.That(Digest.Of(bytes) == name, "REL17", $"damaged save {name}");
        return bytes;
    }

    static Checkpoint? Last(string root, InstallRecord record) {
        var row = record.Worlds.SingleOrDefault();
        if (row == null || row.Newer == default) return null;
        // Compose from the same fallback as first_plan. Leave both pointers for the node to judge.
        try {
            var checkpoint = Checkpoint.Decode(Save(root, row.Newer));
            if (row.Older != default) Save(root, checkpoint.Snapshot);
            return checkpoint;
        } catch (Exception e) when (row.Older != default && e is FileNotFoundException or Refusal) {
            return Checkpoint.Decode(Save(root, row.Older));
        }
    }

    public static int Run(List<string> paths, string output, bool fresh, ulong ticks) {
        var home = Programs.Home() ?? Programs.Home(AppContext.BaseDirectory) ?? throw new IOException("run from the vNext checkout so puckc can build the launcher and node");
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
        if (names.Length != 1 || names[0].Length is 0 or > 64) throw new IOException("give run one world with a name of 1 to 64 characters");
        var family = names[0];
        var root = Directory.CreateDirectory(Path.Combine(output, "run", family)).FullName;
        using var exclusive = new FileStream(Path.Combine(root, "running"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var exists = InstallRecord.Files(root).Any(File.Exists);
        var record = exists ? InstallRecord.Of(root) : new InstallRecord();
        Require.That(record.Channel == "test" && record.Server == "" && record.Worlds.All(w => w.Of.Family == family)
            && record.Worlds.Count <= 1, "REL17", $"not a local store for {family}");
        Require.That(record.Number < ulong.MaxValue, "REL17", "the install record number is exhausted");
        if (fresh) record = record with { Worlds = Seq<InstallRecord.World>.Empty };
        var saved = Last(root, record);
        Require.That((saved?.Tick ?? 0) <= ulong.MaxValue - ticks, "NOD17", "the requested tick would overflow");
        var objects = Path.Combine(root, "objects");
        var session = new Session();
        if (saved != null) session.Accept(Files.LoadPlan(objects, family, saved.Plan.ToString()));
        var initial = session.Compile([.. snapshot.Values], true);
        if (initial.All.Count != 0) {
            foreach (var d in initial.All) Console.Error.WriteLine(d);
            return 1;
        }
        var world = initial.Worlds.Single(w => w.World == family);
        // The node's plan is the first of its products.
        var nodeSources = NodeSources(home, ticks != 0);
        var node = Kept(home, ticks == 0 ? "node" : "node-headless", nodeSources, () => {
            var made = new Session().Compile(nodeSources, true);
            if (!made.Succeeded) throw new IOException(string.Join('\n', made.Diagnostics));
            return made.Products.Select(p => p.Value).Prepend(made.Worlds.Single(w => w.World == (Windows ? "Windows" : "Linux")).Plan.Encode());
        });
        var launcher = Path.Combine(root, Windows ? "puck.exe" : "puck");
        Source[] stub = [.. StubSources(home).Select(f => Files.Read(home, f))];
        var program = Kept(home, "launcher", stub, () =>
            Program.Link([.. stub], Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, PeSubsystem.WindowsConsole, [], launcher) == 0
                ? [File.ReadAllBytes(launcher)] : throw new IOException("the launcher does not link"))[0];
        Files.Program(launcher, program, !Windows);
        foreach (var bytes in node) Files.Put(Path.Combine(root, "objects"), bytes);
        Files.Write(root, initial, "objects");
        Install(root, Plan.Decode(node[0]), world.Plan, record with {
            Active = Digest.Of(program), Number = exists ? checked(record.Number + 1) : 1
        });
        using var stop = new CancellationTokenSource();
        using var process = new Process {
            StartInfo = new ProcessStartInfo(launcher, ["run", root, "--follow", .. ticks == 0 ? Array.Empty<string>() : ["--ticks", $"{ticks}"]]) { WorkingDirectory = root, UseShellExecute = false },
            EnableRaisingEvents = true
        };
        process.Exited += (_, _) => stop.Cancel();
        if (!process.Start()) throw new IOException("could not start the launcher");
        if (ticks == 0) {
            session.Accept(world);
            new Serve(paths, root, Console.WriteLine, session, c => {
                if (c.Worlds.Count != 1 || c.Worlds[0].World != family) {
                    Console.Error.WriteLine($"Keep world {family} while playing. The running version is unchanged.");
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
            throw new IOException("the launcher did not save the requested tick under the new plan");
        var arena = PlaySnapshot.Arena(end, Save(root, end.Snapshot));
        Require.That(StateHash.Compute(end.Of.World, end.Tick, world.Plan.SimPlan, arena) == end.State, "NOD17", "the saved state hash differs");
        Console.WriteLine($"{family} tick {end.Tick}");
        foreach (var b in world.Plan.Blocks.Skip(1))
            Print(b.Key, world.Layouts[b.Layout].Root, arena.Slice((int)b.Offset, (int)b.Size));
        return 0;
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
            case StreamType:
                Console.WriteLine($"{name}.state = {Number(Kind.U64, bytes)}");
                Console.WriteLine($"{name}.inc = {Number(Kind.U64, bytes[8..])}");
                break;
        }
    }
}
