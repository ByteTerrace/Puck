using System.Buffers.Binary;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static partial class FrontLaws {
    internal static Compiled Compile(string text, bool compose = false) {
        Source[] sources = [new("slice.puck", text)];
        return compose ? new Session().Compile(sources, true) : new Session().Check(sources);
    }
}

public static partial class StubLaws {
    /// <summary>Puts a release of a node and the slice's world in a store, and the install record that has it.</summary>
    internal static void Install(string root, Plan node, Plan world) {
        Put(root, node.Encode());
        Put(root, world.Encode());
        var zero = new string('0', 64);
        var manifest = Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {(Windows ? "win" : "linux")} {node.Hash} {node.Encode().Length}\nworld slice {world.Hash} {world.Encode().Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n");
        Put(root, manifest);
        File.WriteAllText(Path.Combine(root, "install"), InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {Hex(Digest.Of("the active stub"u8.ToArray()))}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {Hex(Digest.Of(manifest))}\nsequence 1\n"));
    }

    /// <summary>
    /// 'puck run &lt;store&gt; --play slice' with these options, until the node says the recording is played: its tick lines of the world, and the first of what else it said.
    /// </summary>
    internal static (List<string> Ticks, string Said) Played(string root, string id, string[] options) {
        using var p = Start(["run", root, "--play", "slice", .. options]);
        List<string> ticks = [], others = [];
        try {
            while (true) {
                var line = p.StandardOutput.ReadLineAsync();
                if (!line.Wait(TimeSpan.FromSeconds(20)) || line.Result is not { } text) {
                    break;
                }
                (text.StartsWith($"world slice {id}: tick ", StringComparison.Ordinal) ? ticks : others).Add(text);
                if (text.Contains("its recording is played", StringComparison.Ordinal)) {
                    break;
                }
            }
        } finally {
            if (p.HasExited) {
                others.Add($"(the stub exited {p.ExitCode})");
            }
            p.Kill(true);
            p.WaitForExit(10_000);
        }
        return (ticks, string.Join(" | ", others.Take(8)));
    }

    /// <summary>A store installed at the channel's head as it is now, with the server in its record and this machine's stub under stubs/.</summary>
    static string StoreAt(string name, HostileChannel channel, (string Hex, byte[] Bytes) stub, string more = "") {
        var store = Path.Combine(Fresh(name), "store");
        foreach (var b in channel.Objects) {
            Put(store, b);
        }
        PutStub(store, stub);
        var zero = new string('0', 64);
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed($"puck-install 1\nchannel test\nserver {channel.At}\nactive {stub.Hex}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {channel.Head!.Name}\nsequence {channel.Head.Sequence}\n{more}"));
        return store;
    }

    static string StubFile(string store, string hex) => Path.Combine(store, "stubs", hex, Windows ? "puck.exe" : "puck");

    static void PutStub(string store, (string Hex, byte[] Bytes) stub) {
        var path = StubFile(store, stub.Hex);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, stub.Bytes);
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>The os module's calls that change the disk, what each gives when the disk refuses it, and the paths it is given.</summary>
    static readonly (string Head, string Name, string Refused, string Paths)[] Writes = [
        ("export fn open_new(path: ptr) -> u64 {", "create", "0", "path, null"), ("export fn write(file: u64, bytes: ptr, count: u64) -> bool {", "write", "false", "null, null"),
        ("export fn sync(file: u64) -> bool {", "sync", "false", "null, null"), ("export fn rename(from: ptr, to: ptr, replace: bool) -> bool {", "rename", "false", "from, to"),
        ("export fn remove(path: ptr) -> bool {", "remove", "false", "path, null"), ("export fn make_dir(path: ptr) -> bool {", "mkdir", "false", "path, null"),
        ("export fn sync_dir(path: ptr) -> bool {", "syncdir", "false", "path, null"), ("export fn make_executable(path: ptr) -> bool {", "chmod", "false", "path, null"),
    ];

    /// <summary>What the os module lacks to fail: a process ended at once, an error that says the disk is full, and half of a write.</summary>
    static (string Foreign, string Body) Failing => Windows
        ? ("foreign win64 \"kernel32.dll\" {\n  fn GetEnvironmentVariableA(name: ptr, buffer: ptr, size: u32) -> u32\n  fn TerminateProcess(process: ptr, code: u32) -> i32\n",
            "fn asked(buffer: ptr) -> u32 { return GetEnvironmentVariableA(\"PUCK_FAULT\", buffer, 64) }\nfn end_now() { TerminateProcess(GetCurrentProcess(), 77) }\nfn refuse() { SetLastError(112) }\nfn halved(file: u64, bytes: ptr, count: u64) { WriteFile(ptr(file), bytes, u32(min(count, 1048576)), stack(8), null) }\n")
        : ("foreign sysv \"libc.so.6\" {\n  fn sys_getenv(name: ptr) -> ptr as \"getenv\" version \"GLIBC_2.2.5\"\n",
            "fn asked(buffer: ptr) -> u32 {\n  let value = sys_getenv(\"PUCK_FAULT\")\n  if u64(value) == 0 { return 0 }\n  var n: u32 = 0\n  while n < 60 and load(u8, value + n) != 0 bound 60 {\n    store(u8, buffer + n, load(u8, value + n))\n    n = n + 1\n  }\n  return n\n}\nfn end_now() { sys_exit_now(77) }\nfn refuse() { store(i32, sys_errno(), 28) }\nfn halved(file: u64, bytes: ptr, count: u64) { sys_write(fd(file), bytes, count) }\n");

    static string OsText => File.ReadAllText(Path.Combine(Src, "stub", Windows ? "win" : "linux", "os.puck"));

    /// <summary>The text with one place in it changed.</summary>
    static string Once(string text, string from, string to) {
        Assert.Equal(2, text.Split(from).Length, $"'{from}' is in the module once");
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    /// <summary>
    /// This machine's os module for a stub in the laws' own process: whoever's address is in the cell 'watcher' is asked before each of those calls, and answers
    /// 0 to go on, 1 for the disk to refuse it, 3 for half of a write. It hears what the stub says, and decides whether this file system can sync a directory.
    /// </summary>
    internal static string WatchedOs() {
        var text = OsText;
        foreach (var (head, name, refused, paths) in Writes) {
            text = Once(text, head, $"{head}\n  let fate = step(\"{name}\", {paths}, 0){(name == "write" ? "\n  if fate == 3 { halved(file, bytes, count / 2) }" : "")}\n  if fate != 0 {{\n    refuse()\n    return {refused}\n  }}\n ");
        }
        text = Once(text, "export fn cannot_sync_dir() -> bool {", "export fn cannot_sync_dir() -> bool {\n  if step(\"unsynced\", null, null, 0) != 0 { return true }\n ");
        text = Once(text, "export fn out(bytes: ptr, count: u64) -> bool {", "export fn out(bytes: ptr, count: u64) -> bool {\n  if step(\"said\", bytes, null, count) != 0 { return true }\n ");
        var (foreign, body) = Failing;
        return Once(text, foreign[..(foreign.IndexOf('\n') + 1)], foreign) + $$"""


            cell watcher
            foreign puck { fn watched(what: ptr, path: ptr, to: ptr, count: u64) -> u32 }
            fn step(what: ptr, path: ptr, to: ptr, count: u64) -> u32 {
              let door = load(ptr, address(watcher))
              return if u64(door) == 0 then 0 else watched(door, what, path, to, count)
            }
            {{body}}
            """.ReplaceLineEndings("\n");
    }
}

public static unsafe partial class NodeLaws {
    internal static WorldProduct Product => ProductOf(MappedModules.Node.Value);

    internal static WorldProduct ProductOf(Compiled c) => c.Succeeded
        ? c.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"))
        : throw new LawFailure($"the node composes:\n{string.Join("\n", c.Diagnostics)}");

    static ModuleProduct Entry => MappedModules.Node.Value.Modules["Scheduler"];
    static readonly Digest Release = Digest.Of("a release"u8);

    static Boot Boot(params BootWorld[] worlds) {
        var ordinal = (uint)Entry.Interface.Exports.ToList().FindIndex(e => e.Name == "run");
        return new Boot(BootReason.Fresh, ordinal, 1, Release, Product.Plan.Hash, worlds);
    }

    /// <summary>Offers a world a plan, as the channel's poller does.</summary>
    static bool Offer(NodeHost h, int world, Digest plan, ulong at) {
        using var names = new Room([.. plan.Bytes, .. Release.Bytes]);
        return h.Call(Entry, "offer", h.Table, h.Block, world, names, names + 32, (long)at) != 0;
    }

    /// <summary>One tick of a world as the node leaves it; from the model, also the present fields before and after it.</summary>
    internal sealed record Seen(ulong Tick, Digest Plan, byte[] Input, Digest Chain, Fingerprint State) {
        public byte[] Before { get; init; } = [];
        public byte[] After { get; init; } = [];
        /// <summary>The state itself after it, raw: pos, vel, and the spin of a slice that has one.</summary>
        public long[] Values { get; init; } = [];
    }

    static Digest Running(NodeHost h, int world) => h.Digest($"worlds[{world}]/generations[{h.Number($"worlds[{world}]/current")}]/plan");

    /// <summary>A plan the world runs from a tick on, with its shape's constant; or one whose switch at that tick its data refuses.</summary>
    internal sealed record Leg(ulong From, WorldProduct World, string Accel, bool IsRefused = false) {
        /// <summary>What the shape's spin gains a tick at full stick to the right, where its tick turns it.</summary>
        public string? Spin { get; init; }
    }

    /// <summary>spec/plan.md §4 and §6 and spec/input.md §3 over the slice, with the reference evaluator for its tick.</summary>
    /// <remarks>Shared with stub/play-trace, which runs it over the real composed plans to check the real stub's replay.</remarks>
    internal static List<Seen> Model(Digest world, Recording recording, params Leg[] legs) {
        var layouts = legs.SelectMany(l => l.World.Layouts).DistinctBy(l => l.Key).ToDictionary(l => l.Key, l => l.Value);
        var leg = legs[0];
        var arena = Arena.Genesis(leg.World.Plan, d => layouts[d], world);
        var chain = Chain.Genesis(world, leg.World.Plan.Hash);
        var seen = new List<Seen> { new(0, leg.World.Plan.Hash, [], chain, StateHash.Compute(world, 0, leg.World.Plan.SimPlan, arena)) };
        foreach (var played in recording.Inputs) {
            var t = played.Tick;
            var (input, neutral) = (played, false);
            if (legs.Skip(1).FirstOrDefault(l => l.From == t) is { } next) {
                input = played with { Switch = next.World.Plan.Hash };
                neutral = next.IsRefused;
                if (!next.IsRefused) {
                    if (next.World.Plan.ArenaDigest != leg.World.Plan.ArenaDigest) {
                        arena = Arena.Migrate(next.World.Plan.MigrationFrom(leg.World.Plan.ArenaDigest)!, arena, next.World.Plan, d => layouts[d], world, t);
                    }
                    leg = next;
                }
            }
            var plan = leg.World.Plan;
            byte[] Shown() => [.. plan.PresentFields.OrderBy(f => f.To).SelectMany(f => arena[(int)f.From..(int)(f.From + f.Length)])];
            var was = Shown();
            var seat = arena.AsSpan((int)plan.Seats[0].Offset, 6);
            seat.Clear();
            foreach (var c in input.Commands.Where(_ => !neutral)) {
                c.Bytes.CopyTo(seat);
            }
            var shape = arena.AsSpan((int)plan.Blocks[1].Offset);
            long[] pos = [BinaryPrimitives.ReadInt64LittleEndian(shape), BinaryPrimitives.ReadInt64LittleEndian(shape[8..])];
            long[] vel = [BinaryPrimitives.ReadInt64LittleEndian(shape[16..]), BinaryPrimitives.ReadInt64LittleEndian(shape[24..])];
            Slice.Tick(pos, vel, BinaryPrimitives.ReadInt16LittleEndian(seat), BinaryPrimitives.ReadInt16LittleEndian(seat[2..]), leg.Accel);
            for (var k = 0; k < 2; k++) {
                BinaryPrimitives.WriteInt64LittleEndian(shape[(8 * k)..], pos[k]);
                BinaryPrimitives.WriteInt64LittleEndian(shape[(16 + (8 * k))..], vel[k]);
            }
            var held = 0L;
            if (leg.Spin is { } turns) {
                var spin = shape[layouts[plan.Blocks[1].Layout].Locate("spin").Offset..];
                BinaryPrimitives.WriteInt64LittleEndian(spin, held = Fixed.Add(Kind.Fixed64, BinaryPrimitives.ReadInt64LittleEndian(spin),
                    Fixed.Mul(Kind.Fixed64, Fixed.FromSnorm16(BinaryPrimitives.ReadInt16LittleEndian(seat)), Fixed.Literal(Kind.Fixed64, turns))));
            }
            var bytes = input.Encode();
            chain = Chain.Next(chain, world, 0, t, plan.Hash, bytes);
            seen.Add(new Seen(t, plan.Hash, bytes, chain, StateHash.Compute(world, t, plan.SimPlan, arena)) { Before = was, After = Shown(), Values = [.. pos, .. vel, held] });
        }
        return seen;
    }
}

/// <summary>The slice (worlds/slice) and its edits, each composed after the first as a session does it.</summary>
public static class Slices {
    public static string Text { get; } = File.ReadAllText(Path.Combine(Paths.Root, "worlds", "slice", "slice.puck")).ReplaceLineEndings("\n");

    static readonly Session Session = new();
    static readonly Lazy<Compiled> Made = new(() => {
        var c = Compile(Text);
        Session.Accept(c.Worlds.Single());
        return c;
    });

    static Compiled Compile(string text) {
        lock (Session) {
            var c = Session.Compile([new Source("slice.puck", text)], true);
            Assert.True(c.Succeeded, $"the slice composes:\n{string.Join("\n", c.Diagnostics)}");
            return c;
        }
    }

    public static Compiled First => Made.Value;
    static readonly Lazy<Compiled> Edited = new(() => Edit("0.004", "0.006"));
    public static Compiled Constant => Edited.Value;

    /// <summary>The slice with one text in place of another, composed as the next plan after <see cref="First"/>.</summary>
    public static Compiled Edit(string from, string to) {
        Assert.True(First.Succeeded && Text.Contains(from, StringComparison.Ordinal), $"the slice has '{from}'");
        return Compile(Text.Replace(from, to, StringComparison.Ordinal));
    }
}

public sealed unsafe partial class MappedModules {
    /// <summary>The node (src/node with src/std) and the slice (worlds/slice), compiled once.</summary>
    public static Lazy<Compiled> Node { get; } = new(() => new Session().Compile(Sources("src/node", "src/std", "src/os", "src/gpu"), true));

    /// <summary>The installed node with the same scheduler and a platform that never opens a display.</summary>
    public static Lazy<(Compiled Node, WorldProduct Product)> Headless { get; } = new(() => {
        var node = new Session().Compile([.. Sources("src/node", "src/std", "src/os", "src/gpu").Select(s => s.Path != "src/node/scheduler.puck" ? s
            : new Source(s.Path, s.Text.Replace("\n  Win()\n", "\n  Headless()\n", StringComparison.Ordinal).Replace("\n  Linux()\n", "\n  Headless()\n", StringComparison.Ordinal)))], true);
        Assert.True(node.Succeeded, $"the node composes without a display:\n{string.Join("\n", node.Diagnostics)}");
        var product = node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"));
        Assert.True(product.Plan.Code.Any(c => c.Image == node.Modules["Headless"].Image), "its plan has the headless platform");
        return (node, product);
    });

    /// <summary>Every source under directories of vNext, named from its root.</summary>
    public static Source[] Sources(params string[] directories) =>
        [.. Files.Find(directories.Select(d => Path.Combine(Paths.Root, d))).Select(f => Files.Read(Paths.Root, f))];
}

public static partial class Slice {
    /// <summary>A world id for the vectors: owner key 32 × 0x01, family 'slice', nonce zero (spec/input.md §1).</summary>
    public static Digest World { get; } = WorldId.Make(new Digest(Enumerable.Repeat((byte)1, 32).ToArray()), "slice", new byte[16]);

    public const string Accel = "0.004";
    public const string Drag = "0.9";

    /// <summary>
    /// shape.tick on the reference evaluator: vel = vel × drag + dir × accel - clamp(vel, -unit, unit), unit one raw step, so
    /// every speed comes to exactly 0 once the stick is still; pos = clamp(pos + vel, -1, 1).
    /// </summary>
    public static void Tick(Span<long> pos, Span<long> vel, short stickX, short stickY, string accel = Accel) {
        var f = Kind.Fixed64;
        var a = Fixed.Literal(f, accel);
        var d = Fixed.Literal(f, Drag);
        long[] dir = [Fixed.FromSnorm16(stickX), Fixed.FromSnorm16(stickY)];
        for (var i = 0; i < 2; i++) {
            vel[i] = Fixed.Sub(f, Fixed.Add(f, Fixed.Mul(f, vel[i], d), Fixed.Mul(f, dir[i], a)), Fixed.Clamp(f, vel[i], -1, 1));
            pos[i] = Fixed.Clamp(f, Fixed.Add(f, pos[i], vel[i]), -Fixed.One, Fixed.One);
        }
    }
}
