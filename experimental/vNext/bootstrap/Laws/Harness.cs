global using Interpreter = Puck.Compiler.Rows.Interpreter;
using System.Buffers.Binary;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static partial class FrontLaws {
    internal static Compiled Compile(string text) => new Session().Check([new Source("slice.puck", text)]);

    internal sealed record Drawn(IReadOnlyList<Diagnostic> Diagnostics, Pir.Module? Pir = null, Pir.Interpreter? Witness = null) {
        public bool Succeeded => Diagnostics.Count == 0;
    }

    // A generated module stands alone. Never supply a missing function or a message from a second checker.
    internal static Drawn Checked(string text) {
        var source = new Source("slice.puck", text);
        var said = new Diagnostics();
        using var tree = Front.Parse(source, said);
        if (said.Any) return new(said.All);
        Front.CheckResult Read(Front.Asked asked) {
            var result = Front.Checked(tree, [], asked: asked, said: said);
            if (said.Any && asked == Front.Asked.None) return result;
            if (result.Why is not null || said.Any) throw new LawFailure($"Puck stopped at {source.Position(tree.At(result.At)).Line}: {result.Why} {result.Stops}\n{string.Join('\n', said.All)}");
            return result;
        }
        var normal = Read(Front.Asked.None);
        if (said.Any) return new(said.All);
        var module = Lowering.Passed(Both.Marked(Pir.Parser.Parse(normal.Pir), normal.Marks), new Stages());
        return new(said.All, module, WitnessPrograms.Standalone(Read(Front.Asked.Witness)));
    }

    // One module per file in dependency order. A test needs its private signatures and the bodies of the
    // functions it calls, even when none of them is exported.
    internal static Compiled Modules(IEnumerable<Source> sources, bool tests = false) {
        var products = new Dictionary<string, ModuleProduct>(StringComparer.Ordinal);
        var stages = new Stages();
        foreach (var source in sources) {
            var said = new Diagnostics();
            using var tree = Front.Parse(source, said);
            if (said.Any) throw new LawFailure(string.Join('\n', said.All));
            var check = tests && !source.Standard;
            var answer = Front.Checked(tree, [.. products.Values.Select(m => m.Interface)],
                names => Bodies.Lent(names, name => products.GetValueOrDefault(name)?.Pir),
                asked: check ? Front.Asked.Tests | Front.Asked.Signatures : Front.Asked.None, said: said);
            if (said.Any || answer.Why is not null)
                throw new LawFailure($"{source.Path}: {answer.Why} {answer.Stops}\n{string.Join('\n', said.All)}");
            var pir = Lowering.Passed(Both.Marked(Pir.Parser.Parse(answer.Pir), answer.Marks), stages);
            var face = ModuleInterface.Decode(answer.Interface);
            var state = answer.Layout.Length == 0 ? new LayoutDescriptor(LayoutRule.State, new StructType()) : LayoutDescriptor.Decode(answer.Layout);
            products.Add(pir.Name, new ModuleProduct(pir.Name, face, state, Block.None, Block.None, products.Keys.ToArray()) {
                Source = source, Pir = pir, Internals = check ? ModuleInterface.Decode(answer.Signatures) : null,
                Bodies = Bodies.Of(pir, e => Builder.BodyOf(e, products))
            });
        }
        return new Compiled([], products, [], [], stages) { Interfaces = new Dictionary<string, DeclaredInterface>(), Words = [], Remarks = [] };
    }
}

public static partial class StubLaws {
    internal static void Install(string root, Plan node, Plan world) =>
        LocalPlayer.Install(root, node, [world], new InstallRecord { Active = Digest.Of("the active stub"u8) });

    // Collects this world's tick lines and up to 8 other lines. Stops at playback completion, EOF or 20 s without a line.
    internal static (List<string> Ticks, string Said) Played(string root, string id, string[] options) {
        using var p = Start(Linked.Value, ["run", root, "--play", "slice", .. options]);
        List<string> ticks = [], others = [];
        try {
            while (true) {
                var line = p.StandardOutput.ReadLineAsync();
                if (!line.Wait(TimeSpan.FromSeconds(20)) || line.Result is not { } text) break;
                (text.StartsWith($"world slice {id}: tick ", StringComparison.Ordinal) ? ticks : others).Add(text);
                if (text.Contains("its recording is played", StringComparison.Ordinal)) break;
            }
        } finally {
            if (p.HasExited) others.Add($"(stub exited with code {p.ExitCode})");
            p.Kill(true);
            p.WaitForExit(10_000);
        }
        return (ticks, string.Join(" | ", others.Take(8)));
    }

    // Seeds the store with the channel's objects, head and server address, and this machine's stub under stubs/.
    static string StoreAt(string name, TestChannel channel, (string Hex, byte[] Bytes) stub) {
        var store = Path.Combine(Fresh(name), "store");
        foreach (var b in channel.Objects) Put(store, b);
        PutStub(store, stub);
        new InstallRecord { Server = channel.At, Active = Digest.Of(stub.Bytes), Manifest = channel.Head!.Name, Sequence = channel.Head.Sequence }.Write(store);
        return store;
    }

    static string StubFile(string store, string hex) => Path.Combine(store, "stubs", hex, Windows ? "puck.exe" : "puck");

    static void PutStub(string store, (string Hex, byte[] Bytes) stub) {
        var path = StubFile(store, stub.Hex);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, stub.Bytes);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    // Stub OS disk-mutating functions, their failure return values, and path argument bindings.
    static readonly (string Head, string Name, string Refused, string Paths)[] Writes = [
        ("export fn open_new(path: ptr) -> u64 {", "create", "0", "path = path, to = null"), ("export fn open_over(path: ptr) -> u64 {", "over", "0", "path = path, to = null"),
        ("export fn write(file: u64, bytes: [u8]) -> bool {", "write", "false", "path = null, to = null"),
        ("export fn sync(file: u64) -> bool {", "sync", "false", "path = null, to = null"), ("export fn rename(from: ptr, to: ptr) -> bool {", "rename", "false", "path = from, to = to"),
        ("export fn remove(path: ptr) -> bool {", "remove", "false", "path = path, to = null"), ("export fn create_dir(path: ptr) -> bool {", "mkdir", "false", "path = path, to = null"),
        ("export fn sync_dir(path: ptr) -> bool {", "syncdir", "false", "path = path, to = null"), ("export fn sync_all(path: ptr) -> bool {", "syncall", "false", "path = path, to = null"),
        ("export fn make_executable(path: ptr) -> bool {", "chmod", "false", "path = path, to = null"),
    ];
    // Injects full-disk errors and partial writes through the stub's own OS imports.
    static string Failing => Windows
        ? """
          fn refuse() { SetLastError(code = 112) }
          fn halved(file: u64, bytes: ptr, count: u64) { let _ = WriteFile(file = ptr(file), bytes = bytes, count = u32(min(count, 1048576)), written = stack(8), overlapped = null) }
          """
        : """
          fn refuse() { store(i32, sys_errno(), 28) }
          fn halved(file: u64, bytes: ptr, count: u64) { let _ = sys_write(fd = fd(of = file), bytes = bytes, count = count) }
          """;

    static string OsText => File.ReadAllText(Path.Combine(Src, "stub", Windows ? "win" : "linux", "os.puck"));

    // Replaces one unique substring in text.
    static string Once(string text, string from, string to) {
        Assert.Equal(2, text.Split(from).Length, $"expected '{from}' to appear exactly once in module");
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    // Intercepts listed OS calls and stdout writes through `watcher`. Return 0 proceeds; nonzero fails disk calls
    // or suppresses stdout as if written. On `write`, code 3 first attempts half the bytes (capped at 1 MiB on Windows).
    internal static string WatchedOs() {
        var text = OsText;
        foreach (var (head, name, refused, paths) in Writes) {
            text = Once(text, head, $"{head}\n  let fate = step(what = \"{name}\", {paths}, count = 0){(name == "write" ? "\n  if fate == 3 { halved(file = file, bytes = address(bytes), count = length(bytes) / 2) }" : "")}\n  if fate != 0 {{\n    refuse()\n    return {refused}\n  }}\n ");
        }
        // Windows flushes a rename before it ends, so one that has moved the file can still fail.
        if (!Windows) text = Once(text, "sys_rename(from = from, to = to) == 0", "sys_rename(from = from, to = to) == 0 and step(what = \"moved\", path = to, to = null, count = 0) == 0");
        text = Once(text, "export fn out(text: [u8]) -> bool {", "export fn out(text: [u8]) -> bool {\n  if step(what = \"said\", path = address(text), to = null, count = length(text)) != 0 { return true }\n ");
        return text + $$"""

            cell watcher
            foreign puck { fn watched(what: ptr, path: ptr, to: ptr, count: u64) -> u32 }
            fn step(what: ptr, path: ptr, to: ptr, count: u64) -> u32 {
              let door = load(ptr, address(watcher))
              return if u64(door) == 0 then 0 else watched(at = door, what = what, path = path, to = to, count = count)
            }
            {{Failing}}
            """.ReplaceLineEndings("\n");
    }
}

public static unsafe partial class NodeLaws {
    internal static WorldProduct Product => MappedModules.Headless.Value.Product;

    static ModuleProduct Entry => MappedModules.Headless.Value.Node.Modules["Scheduler"];
    static readonly Digest Release = Digest.Of("a release"u8);

    static Boot Boot(params BootWorld[] worlds) {
        var ordinal = (uint)Entry.Interface.Exports.ToList().FindIndex(e => e.Name == "run");
        return new Boot(BootReason.Fresh, ordinal, 1, Release, Product.Plan.Hash, worlds);
    }

    // Returns whether the scheduler accepted the offer for world index world. The switch can still fail.
    static bool Offer(NodeHost h, int world, Digest plan, ulong at) {
        Span<byte> bytes = stackalloc byte[64];
        plan.Bytes.CopyTo(bytes);
        Release.Bytes.CopyTo(bytes[32..]);
        fixed (byte* names = bytes)
            return h.Call(Entry, "offer", h.Table, h.Block, world, (long)names, (long)(names + 32), (long)at) != 0;
    }

    internal sealed record Seen(ulong Tick, Digest Chain, Fingerprint State, long[] Values);

    static Digest Running(NodeHost h, int world) => h.Digest($"worlds[{world}]/generations[{h.Number($"worlds[{world}]/current")}]/plan");

    // One plan generation in a replay, starting at tick From with acceleration Accel.
    internal sealed record Leg(ulong From, WorldProduct World, string Accel) {
        // Ticks per full turn at full right stick input.
        public int? TicksPerTurn { get; init; }
    }

    // Reference model of slice playback and migrations per spec/plan.md §4, §6 and spec/input.md §3.
    internal static List<Seen> Model(Digest world, Recording recording, params Leg[] legs) {
        var layouts = legs.SelectMany(l => l.World.Layouts).DistinctBy(l => l.Key).ToDictionary(l => l.Key, l => l.Value);
        var leg = legs[0];
        var arena = Arena.Genesis(leg.World.Plan, d => layouts[d]);
        var chain = Chain.Genesis(world, leg.World.Plan.Hash);
        var seen = new List<Seen>();
        foreach (var played in recording.Inputs) {
            var t = played.Tick;
            var input = played;
            if (legs.Skip(1).FirstOrDefault(l => l.From == t) is { } next) {
                input = played with { Switch = next.World.Plan.Hash };
                if (next.World.Plan.ArenaDigest != leg.World.Plan.ArenaDigest) {
                    arena = Arena.Migrate(next.World.Plan.MigrationFrom(leg.World.Plan.ArenaDigest)!, arena, next.World.Plan, d => layouts[d], t);
                }
                leg = next;
            }
            var plan = leg.World.Plan;
            var seat = arena.AsSpan((int)plan.Seats[0].Offset, 24);
            seat.Clear();
            foreach (var c in input.Commands) c.Bytes.CopyTo(seat);
            var shape = arena.AsSpan((int)plan.Blocks[1].Offset);
            long[] pos = [BinaryPrimitives.ReadInt64LittleEndian(shape), BinaryPrimitives.ReadInt64LittleEndian(shape[8..])];
            long[] vel = [BinaryPrimitives.ReadInt64LittleEndian(shape[16..]), BinaryPrimitives.ReadInt64LittleEndian(shape[24..])];
            Slice.Tick(pos, vel, BinaryPrimitives.ReadInt64LittleEndian(seat), BinaryPrimitives.ReadInt64LittleEndian(seat[8..]), leg.Accel);
            for (var k = 0; k < 2; k++) {
                BinaryPrimitives.WriteInt64LittleEndian(shape[(8 * k)..], pos[k]);
                BinaryPrimitives.WriteInt64LittleEndian(shape[(16 + (8 * k))..], vel[k]);
            }
            var held = 0L;
            if (leg.TicksPerTurn is { } ticks) {
                var spin = shape[layouts[plan.Blocks[1].Layout].Locate("spin").Offset..];
                var old = BinaryPrimitives.ReadInt64LittleEndian(spin);
                var direction = BinaryPrimitives.ReadInt64LittleEndian(seat);
                held = Fixed.Saturate(Kind.Fixed64, Fixed.RoundDiv((Int128)old * ticks + direction, ticks));
                BinaryPrimitives.WriteInt64LittleEndian(spin, held);
            }
            var bytes = input.Encode();
            chain = Chain.Next(chain, world, 0, t, plan.Hash, bytes);
            seen.Add(new Seen(t, chain, StateHash.Compute(world, t, plan.SimPlan, arena), [.. pos, .. vel, held]));
        }
        return seen;
    }
}

// Each slice edit compiles in a fresh Session seeded with the previous world.
public static class Slices {
    /// <summary>Source module defining the input struct used by <c>worlds/slice</c>.</summary>
    public static Source Pads { get; } = Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "std", "gamepads.puck"));
    public static string Text { get; } = File.ReadAllText(Path.Combine(Paths.Root, "worlds", "slice", "slice.puck")).ReplaceLineEndings("\n");

    public static Compiled First { get; } = Compile(Text);
    public static Compiled Constant { get; } = Compile(Text.Replace("0.004", "0.006", StringComparison.Ordinal), First);

    static Compiled Compile(string text, Compiled? prior = null) {
        var session = new Session();
        if (prior is not null) {
            Assert.True(Text != text, "edit did not modify slice source");
            session.Accept(prior.Worlds.Single());
        }
        var c = session.Compile([new Source("slice.puck", text), Pads], true);
        Assert.True(c.Succeeded, $"slice failed to compose:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    }
}

/// <summary>What several laws use and one of them makes. A make that fails is tried again: it can run out of memory beside other laws, and not alone.</summary>
public sealed class Made<T>(Func<T> make) {
    readonly Lock one = new();
    (bool Is, T Value) made;

    public T Value {
        get {
            lock (one) {
                if (!made.Is) made = (true, make());
                return made.Value;
            }
        }
    }
}

public static class MappedModules {
    // Compiles the full node once.
    public static Made<Compiled> Node { get; } = new(() => new Session().Compile(Sources("src/node", "src/std", "src/os", "src/gpu"), true));
    // Compiled node paired with a headless platform module that opens no display.
    public static Made<(Compiled Node, WorldProduct Product)> Headless { get; } = new(() => {
        var node = LocalPlayer.Node(Paths.Root, headless: true);
        Assert.True(node.Succeeded, $"headless node failed to compose:\n{string.Join("\n", node.Diagnostics)}");
        var product = node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"));
        Assert.True(product.Plan.Code.Any(c => c.Image == node.Modules["Headless"].Image), "headless node plan must include the `Headless` module image");
        return (node, product);
    });
    // Compiles std once, without a world.
    public static Made<Compiled> Std { get; } = new(() => new Session().Compile(Sources("src/std"), false) is { Succeeded: true } c ? c : throw new LawFailure("std is refused"));

    /// <summary>Compiles the module <c>Try</c> with the modules it needs from <paramref name="folders"/>.</summary>
    public static Compiled Tried(string text, params string[] folders) {
        var entered = new Source("entered.puck", text);
        var made = new Session().Compile(Files.Needed([entered, .. Sources(folders)], "Try"), false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(5)));
        return made;
    }

    // Loads all source files under the given directories relative to experimental/vNext.
    public static Source[] Sources(params string[] directories) =>
        [.. Files.Find(directories.Select(d => Path.Combine(Paths.Root, d))).Select(f => Files.Read(Paths.Root, f))];
}

/// <summary>The structs of a module, also the private ones, as the checker hands them over.</summary>
static class Structs {
    public static StructType Of(ModuleProduct module, string name) {
        static IEnumerable<Ty> All(Ty type) => (type switch {
            Ty.Array a => All(a.Element), Ty.View v => All(v.Element), Ty.Ref r => All(r.Target), Ty.Maybe m => All(m.Of), Ty.Record r => r.Members.SelectMany(m => All(m.Type)), _ => [],
        }).Prepend(type);
        var signed = module.Interface.Exports.Concat(module.Internals?.Exports ?? []).SelectMany(e => e.Parameters.Append(e.Result)).Where(t => t is not null).Select(t => t!).Concat(module.Inside.State).SelectMany(All);
        return (StructType)(module.Interface.Type(name) ?? module.Internals?.Type(name) ?? signed.OfType<Ty.Record>().FirstOrDefault(r => r.Name == name)
            ?? throw new LawFailure($"no signature of `{module.Name}` says what `{name}` is: {string.Join(", ", module.Internals?.Exports.Select(e => $"{e.Name}({string.Join(", ", e.Parameters)})") ?? [])}")).InMemory();
    }

    public static (int Size, IReadOnlyDictionary<string, int> Offsets) Placement(ModuleProduct module, string name) {
        var type = Of(module, name);
        var (size, _, offsets) = Measure.Struct(type, LayoutRule.State);
        return (size, type.Fields.Select((f, i) => (f.Name, offsets[i])).ToDictionary(x => x.Name, x => x.Item2, StringComparer.Ordinal));
    }
}

public static class Slice {
    // Replay identity for worlds/slice (spec/input.md §1): test root federation, no maker, family 'slice', zero nonce.
    public static Identity Of { get; } = new(Digest.Of(Convert.FromHexString(Releases.Root)), default, "slice", new string('0', 32));
    public static Digest World { get; } = Of.World;

    // Reference fixed-point step for `shape.tick`: `vel = vel * drag + dir * accel - clamp(vel, -unit, unit)`.
    // With no input, one raw step of friction per tick brings velocity to rest.
    // Rounds and saturates `vel` once, then clamps `pos + vel` to `-1..=1`.
    public static void Tick(Span<long> pos, Span<long> vel, long right, long down, string accel) {
        var f = Kind.Fixed64;
        var a = Fixed.Literal(f, accel);
        var d = Fixed.Literal(f, "0.9");
        long[] dir = [right, down];
        for (var i = 0; i < 2; i++) {
            var sum = (Int128)vel[i] * d + (Int128)dir[i] * a - Fixed.One * Fixed.Clamp(f, vel[i], -1, 1);
            vel[i] = Fixed.Saturate(f, Fixed.RoundDiv(sum, Fixed.One));
            pos[i] = Fixed.Clamp(f, Fixed.Add(f, pos[i], vel[i]), -Fixed.One, Fixed.One);
        }
    }
}
