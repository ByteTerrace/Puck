using System.Buffers.Binary;
using System.Globalization;
using Puck.Compiler;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>What the compiler makes of the slice: PIR, an image, plans, migrations and a stub's executable image.</summary>
public static unsafe class ProductLaws {
    static Compiled Compiled(Session session, string fixture, bool accept = true) {
        var c = session.Compile([new Source("slice.puck", FrontLaws.Fixture(fixture))], true);
        Assert.True(c.Succeeded, $"{fixture} composes:\n{string.Join("\n", c.Diagnostics)}");
        if (accept) {
            session.Accept(c.Worlds.Single());
        }
        return c;
    }

    // ---- the golden trace (spec/vectors/chain/slice-trace.txt)

    sealed record Tick(int Number, byte[] Stick, string State, long[] Pos, long[] Vel);

    static IReadOnlyList<Tick> Golden { get; } = [.. File.ReadAllLines(Trace.Path).Where(l => l.StartsWith("tick ", StringComparison.Ordinal)).Select(l => {
        var w = l.Split(' ');
        var input = TickInput.Decode(Convert.FromHexString(w[7]));
        long N(int i) => long.Parse(w[i], CultureInfo.InvariantCulture);
        return new Tick(int.Parse(w[1], CultureInfo.InvariantCulture), input.Commands.Count == 0 ? new byte[6] : input.Commands[0].Bytes, w[11], [N(13), N(14)], [N(16), N(17)]);
    })];

    /// <summary>
    /// The slice's source, lowered, is verified PIR whose tick leaves the same memory as shape.pir's at every one of the
    /// trace's 600 ticks, across the constant edit at tick 301; and both are the trace's recorded positions.
    /// </summary>
    [Law("pir/slice-lowers-to-shape")]
    public static void LowersToShape() {
        Assert.Equal(600, Golden.Count, "the golden trace's ticks");
        var shape = File.ReadAllText(Path.Combine(Paths.PirFixtures, "shape.pir"));
        var (a, b) = (new byte[256], new byte[256]);
        foreach (var m in new[] { a, b }) {
            BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(16), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(m.AsSpan(24), 64);
        }
        Module Lowered(string fixture) {
            var pir = FrontLaws.Compile(FrontLaws.Fixture(fixture)).Modules["shape"].Pir!;
            Verifier.Verify(pir);
            Assert.Equal(Printer.Print(pir), Printer.Print(Pir.Parser.Parse(Printer.Print(pir))), "the lowered PIR's text reads back");
            return pir;
        }
        var ours = (Lowered("slice"), Lowered("slice-constant"));
        var theirs = (Pir.Parser.Parse(shape), Pir.Parser.Parse(shape.Replace("0.004", "0.006", StringComparison.Ordinal)));
        foreach (var t in Golden) {
            var edited = t.Number >= Trace.SwitchAt;
            t.Stick.CopyTo(a, 64);
            t.Stick.CopyTo(b, 64);
            new Interpreter(edited ? ours.Item2 : ours.Item1, a).Call("tick", [128], [0]);
            new Interpreter(edited ? theirs.Item2 : theirs.Item1, b).Call("tick", [128], [0]);
            Assert.Bytes(b, a, $"tick {t.Number}: the lowered tick against shape.pir's");
            Assert.Equal((t.Pos[0], t.Pos[1], t.Vel[0], t.Vel[1]), State(a.AsSpan(128)), $"tick {t.Number}: the trace's pos and vel");
        }
    }

    static (long, long, long, long) State(ReadOnlySpan<byte> block) => (BinaryPrimitives.ReadInt64LittleEndian(block), BinaryPrimitives.ReadInt64LittleEndian(block[8..]), BinaryPrimitives.ReadInt64LittleEndian(block[16..]), BinaryPrimitives.ReadInt64LittleEndian(block[24..]));

    // ---- the image, mapped as the stub maps it

    /// <summary>
    /// spec/image.md §5: every entry of a plan's code table gets a base, then every slot is checked and sealed. The
    /// images are read back from their bytes, so what runs is what a channel would carry.
    /// </summary>
    internal sealed class Mapping : IDisposable {
        readonly List<(nint Base, nuint Size)> entries = [];
        readonly List<Pkm> images = [];
        readonly List<(nint Base, nuint Size)> cells = [];

        public Mapping(Plan plan, Func<Digest, byte[]> objects) {
            images.AddRange(plan.Code.Select(c => Pkm.Decode(objects(c.Image))));
            Formats.Binding.Check(plan, d => Pkm.Decode(objects(d)));
            foreach (var i in images) {
                var at = Native.Memory.Allocate((nuint)i.Extent);
                i.Text.CopyTo(new Span<byte>((void*)at, i.Text.Length));
                i.Const.CopyTo(new Span<byte>((void*)(at + (nint)i.ConstRva), i.Const.Length));
                entries.Add((at, (nuint)i.Extent));
            }
            for (var e = 0; e < images.Count; e++) {
                for (var s = 0; s < plan.Code[e].Slots.Count; s++) {
                    var slot = plan.Code[e].Slots[s];
                    nint value;
                    if (slot.Target == CodeSlot.Cell) {
                        cells.Add((Native.Memory.Allocate(4096), 4096));
                        value = cells[^1].Base;
                    } else if (slot.Target == CodeSlot.Platform) {
                        // own base + the thunk offset for the stub's platform convention (spec/image.md §5)
                        value = entries[e].Base + (nint)images[e].Imports[s].ThunkFor(Native.Platform);
                    } else {
                        value = Export(slot.Target, slot.Ordinal);
                    }
                    *(nint*)(entries[e].Base + (nint)images[e].BindingRva + (8 * s)) = value;
                }
                Native.Memory.Protect(entries[e].Base, images[e].ConstRva, true);
                if (entries[e].Size > images[e].ConstRva) {
                    Native.Memory.Protect(entries[e].Base + (nint)images[e].ConstRva, entries[e].Size - images[e].ConstRva, false);
                }
            }
        }

        public nint Export(uint entry, uint ordinal) => entries[(int)entry].Base + (nint)images[(int)entry].Exports[(int)ordinal].Offset;

        public void Dispose() {
            foreach (var (b, s) in entries.Concat(cells)) {
                Native.Memory.Free(b, s);
            }
        }
    }

    /// <summary>Calls a Puck-ABI function by way of the compiler's own inbound thunk: <c>call(f, a, b, c)</c>.</summary>
    static readonly Shared<Native> Trampoline = new("the door into Puck code of ProductLaws", () => Native.Load(
        "module t\n\nfn @call(%f: ptr, %a: ptr, %b: ptr, %c: ptr) -> (u32) effect node {\n  %r = callptr puck %f(%a, %b, %c) -> (u32)\n  return %r\n}\n", ["call"]));

    static uint Enter(nint f, nint a, nint b, nint c = 0) => (uint)Trampoline.Value.Call("call", f, a, b, c);

    /// <summary>spec/plan.md §4 step 4: each scheduled instance's tick(self, env), its TickEnv built from the plan (spec/abi.md §1).</summary>
    static void RunSchedule(Mapping code, Plan plan, byte* arena, ulong tick) {
        var env = stackalloc ulong[16];
        foreach (var i in plan.Schedule) {
            var block = plan.Blocks[(int)i];
            (env[0], env[1], env[2]) = (tick, 0, (ulong)block.Reads.Count);
            for (var r = 0; r < block.Reads.Count; r++) {
                env[3 + r] = (ulong)(arena + block.Reads[r]);
            }
            Enter(code.Export(block.Code, block.Tick), (nint)(arena + block.Offset), (nint)env);
        }
    }

    internal static Func<Digest, byte[]> Objects(params Compiled[] all) {
        var map = all.SelectMany(c => c.Products).DistinctBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value);
        return d => map.TryGetValue(d, out var b) && Digest.Of(b) == d ? b : throw new LawFailure($"no product {d}");
    }

    /// <summary>
    /// The whole slice from source as the machine runs it: the plan's images mapped in two phases, its arena at genesis,
    /// 600 ticks of the golden trace with the constant edit's plan switched in at 301. Positions, velocities and, under the
    /// vectors' sim plans, every tick's state hash are the trace's.
    /// </summary>
    [Law("x86/slice-trace")]
    public static void SliceTrace() {
        var session = new Session();
        var first = Compiled(session, "slice");
        var second = Compiled(session, "slice-constant");
        var objects = Objects(first, second);
        var (a, b) = (first.Worlds.Single(), second.Worlds.Single());
        Assert.Equal(a.Plan.ArenaDigest, b.Plan.ArenaDigest, "the constant edit keeps the arena: the state carries by identity");
        using var one = new Mapping(a.Plan, objects);
        using var two = new Mapping(b.Plan, objects);
        var arena = Arena.Genesis(a.Plan, a.Layout, Slice.World);
        fixed (byte* at = arena) {
            foreach (var t in Golden) {
                var edited = t.Number >= Trace.SwitchAt;
                var plan = edited ? b.Plan : a.Plan;
                t.Stick.CopyTo(arena, (int)plan.Seats[0].Offset);
                RunSchedule(edited ? two : one, plan, at, (ulong)t.Number);
                Assert.Equal((t.Pos[0], t.Pos[1], t.Vel[0], t.Vel[1]), State(arena.AsSpan(64)), $"tick {t.Number}: the trace's pos and vel");
                Assert.Equal(t.State, StateHash.Compute(Slice.World, (ulong)t.Number, (edited ? Plans.Constant : Plans.Slice).SimPlan, arena).ToString(), $"tick {t.Number}: the trace's state hash");
            }
        }
    }

    /// <summary>The same motion written as immediate component assignments. Compare the mapped code directly with
    /// the evaluator, using the actual plan's offsets and input bindings.</summary>
    [Law("x86/component-tick")]
    public static void ComponentTick() {
        const string source = """
            module Glider
            input steer: Stick
            state {
              pos: vec2 = (0, 0)
              velocity: vec2 = (0, 0)
            }
            const thrust: fixed = 0.004
            tick {
              velocity = velocity * 0.9 + steer.dir * thrust - clamp(velocity, (-0.00002, -0.00002), (0.00002, 0.00002))
              pos = pos + velocity
              pos.x = clamp(pos.x, -1, 1)
              pos.y = clamp(pos.y, -1, 1)
            }
            pass show: graphics(screen, clear = (0, 0, 0, 1)) {
              push { center: f32x2 = (shown(pos.x), shown(pos.y)),
                     tint: f32x4 = (0.25, 1, 0, 1) }
              vertex(index: vertex_index) -> position {
                (corner(index) + center, 0, 1)
              }
              fragment -> color0 { tint }
              draw 3
            }

            world Field {
              rate 60
              seat pilot: Stick
              Glider(steer = pilot)
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """;
        var session = new Session();
        Compiled Build(string text) {
            var c = session.Compile([new Source("glider.puck", text)], true);
            Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
            session.Accept(c.Worlds.Single());
            return c;
        }
        var first = Build(source);
        var second = Build(source.Replace("0.004", "0.006", StringComparison.Ordinal));
        var world = first.Worlds.Single();
        var arena = Arena.Genesis(world.Plan, world.Layout, Slice.World);
        long[] pos = [0, 0], vel = [0, 0];
        foreach (var (result, changed) in new[] { (first, false), (second, true) }) {
            var w = result.Worlds.Single();
            using var code = new Mapping(w.Plan, Objects(result));
            var block = w.Plan.Blocks[(int)w.Plan.Schedule.Single()];
            foreach (var t in Golden.Where(t => (t.Number >= Trace.SwitchAt) == changed)) {
                t.Stick.CopyTo(arena, (int)w.Plan.Seats[0].Offset);
                fixed (byte* at = arena) {
                    RunSchedule(code, w.Plan, at, (ulong)t.Number);
                }
                Slice.Tick(pos, vel, BinaryPrimitives.ReadInt16LittleEndian(t.Stick), BinaryPrimitives.ReadInt16LittleEndian(t.Stick.AsSpan(2)), changed ? "0.006" : "0.004");
                Assert.Equal((pos[0], pos[1], vel[0], vel[1]), State(arena.AsSpan((int)block.Offset)), $"component tick {t.Number}");
            }
        }
    }

    [Law("products/image")]
    public static void Image() {
        var c = Compiled(new Session(), "slice");
        var m = c.Modules["shape"];
        var bytes = m.Bytes[m.Image];
        var image = Pkm.Decode(bytes);
        Assert.Bytes(bytes, image.Encode(), "the image's bytes are canonical");
        Assert.Equal(m.Interface.Hash, image.Interface, "the header names the interface");
        Assert.Equal(m.Interface.Hash, ModuleInterface.Decode(m.Bytes[m.Interface.Hash]).Hash, "the interface reads back");
        Assert.Equal(Signature.Parse("fn(ptr,ptr)->()").Hash, image.Exports[0].Signature, "export 0 is the tick, by its signature");
        var again = Compiled(new Session(), "slice").Modules["shape"];
        Assert.Equal(m.Image, again.Image, "the same source gives the same image");
    }

    // ---- names

    /// <summary>
    /// A product's name is its content's: a compiler with another identity, as any edit to it makes, that gives the same code gives
    /// every image, interface, shader, layout, frame program and plan the same name. Only the build keys move (spec/plan.md §1).
    /// </summary>
    [Law("products/names-are-content")]
    public static void NamesAreContent() {
        var (one, two) = (new Session(), new Session(Digest.Of("a compiler with a comment edited"u8)));
        foreach (var (a, b) in Fixtures(one).Zip(Fixtures(two))) {
            SameNames(a.Name, a.Compiled, b.Compiled);
        }
    }

    static IEnumerable<(string Name, Compiled Compiled)> Fixtures(Session session) {
        yield return ("slice", Compiled(session, "slice"));
        yield return ("slice-spin", Compiled(session, "slice-spin"));  // migrates from the slice
        yield return ("node", session.Compile([new Source("node.puck", NodePlanLaws.Fixture)], true));
    }

    /// <summary>The same of the node as it is: every module of src it runs, and its plans.</summary>
    [Law("products/node-names-are-content", Slow = true)]
    public static void NodeNamesAreContent() =>
        SameNames("the node", MappedModules.Node.Value, new Session(Digest.Of("a compiler with a comment edited"u8)).Compile(MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"), true));

    static void SameNames(string what, Compiled a, Compiled b) {
        Assert.True(a.Succeeded && b.Succeeded, $"{what} composes:\n{string.Join("\n", a.Diagnostics.Concat(b.Diagnostics))}");
        Assert.True(a.Modules.Values.All(m => b.Modules[m.Name].BuildKey != m.BuildKey), $"{what}: every build key names the compiler");
        Assert.Equal(string.Join('\n', Names(a)), string.Join('\n', Names(b)), $"{what}: the names from a compiler with another identity");
    }

    /// <summary>
    /// A module's build key is of the module, not of where its file lies: the same modules given with two sets of paths, whose common
    /// roots differ, have the same keys, so one machine's build association answers another's question (spec/plan.md §1).
    /// </summary>
    [Law("products/key-ignores-path")]
    public static void KeyIgnoresPath() {
        static Compiled Given(params string[] directories) {
            var files = Files.Find(directories.Select(d => Path.Combine(Paths.Root, d)));
            var root = Files.Root(files);
            return new Session().Compile([.. files.Select(f => Files.Read(root, f))], false);
        }
        var (alone, among) = (Given("worlds/slice"), Given("worlds/slice", "src/std"));
        var std = Given("src/std");
        Assert.True(alone.Succeeded && among.Succeeded && std.Succeeded, string.Join("\n", alone.Diagnostics.Concat(among.Diagnostics).Concat(std.Diagnostics)));
        Assert.True(alone.Modules["shape"].Symbol!.Source.Path != among.Modules["shape"].Symbol!.Source.Path, "the two name the slice's file differently");
        foreach (var m in alone.Modules.Values.Concat(std.Modules.Values)) {
            Assert.Equal(m.BuildKey, among.Modules[m.Name].BuildKey, $"{m.Name}'s build key from two sets of paths");
            Assert.Equal(m.Image, among.Modules[m.Name].Image, $"{m.Name}'s image from two sets of paths");
        }
    }

    internal static string NamesPath => Path.Combine(Paths.Vectors, "products", "names.txt");

    /// <summary>The table of spec/vectors/products/names.txt, from the compiler as it is.</summary>
    internal static string NamesText() => """
        # The names puckc gives its fixtures' products (spec/plan.md §1), the same on every OS and in every checkout. A name that moves is
        # content that moved: the code the compiler emits, a format or a fixture. --write-vectors rewrites the table.
        #   <fixture>: <product> <whose> = <SHA-256 of its bytes>      sim-plan is a plan's second hash (spec/plan.md §2)

        """.ReplaceLineEndings("\n") + string.Concat(Fixtures(new Session()).SelectMany(f => Names(f.Compiled).Select(n => $"{f.Name}: {n}\n")));

    /// <summary>
    /// The same sources give the same names on every machine: each runs this law over one table. The libraries' own bytes differ between
    /// Windows and Linux (their PDBs record the OS's reference pack and line endings), and no product's name shows it.
    /// </summary>
    [Law("products/names")]
    public static void PinnedNames() =>
        Assert.Equal(File.ReadAllText(NamesPath).ReplaceLineEndings("\n"), NamesText(), "the fixtures' product names (if the compiler's output was meant to change, rerun --write-vectors)");

    /// <summary>Every product by what it is and its name, one a line.</summary>
    internal static IEnumerable<string> Names(Compiled c) {
        foreach (var m in c.Modules.Values.OrderBy(m => m.Name, StringComparer.Ordinal)) {
            yield return $"image {m.Name} = {m.Image}";
            yield return $"interface {m.Name} = {m.Interface.Hash}";
            yield return $"state {m.Name} = {m.State.Hash}";
            if (m.Pass is { } pass) {
                yield return $"vertex {m.Name}.{pass.Name} = {pass.Vertex}";
                yield return $"fragment {m.Name}.{pass.Name} = {pass.Fragment}";
                if (pass.Push is { } push) {
                    yield return $"push {m.Name}.{pass.Name} = {push.Hash}";
                }
            }
        }
        foreach (var w in c.Worlds.OrderBy(w => w.World, StringComparer.Ordinal)) {
            if (w.Frame is { } frame) {
                yield return $"frame {w.World} = {Digest.Of(frame.Encode())}";
            }
            yield return $"plan {w.World} = {w.Plan.Hash}";
            yield return $"sim-plan {w.World} = {w.Plan.SimPlan}";
        }
    }

    // ---- plans

    /// <summary>
    /// The vectors name stand-ins where the compiler has real products (spec/vectors/plan): the image and the two shaders,
    /// by their digests, and three counts of the budget that a model cannot know. Everything else must come out equal.
    /// </summary>
    static (Plan Plan, byte[] Frame) WithStandIns(Session session, string fixture, string image, Dictionary<Digest, LayoutDescriptor> layouts, Plan[] old) {
        var c = session.Compile([new Source("slice.puck", FrontLaws.Fixture(fixture))], false);
        Assert.True(c.Succeeded, $"{fixture} builds:\n{string.Join("\n", c.Diagnostics)}");
        var m = c.Modules["shape"];
        var name = Slice.StandIn(image);
        var module = m with { Image = name, Pass = m.Pass! with { Vertex = Slice.StandIn("spirv draw.vertex"), Fragment = Slice.StandIn("spirv draw.fragment") } };
        var d = new Diagnostics();
        var tree = Puck.Compiler.Parser.Parse(new Source("slice.puck", FrontLaws.Fixture(fixture)), d);
        var syntax = tree.Root.Child(SyntaxKind.World)!.Value;
        var world = WorldChecker.Check(syntax, d, new Dictionary<string, ModuleInterface?> { ["shape"] = m.Interface }, new Dictionary<string, Syntax>());
        var predecessors = old.Select(p => new WorldProduct("slice", p, null, new Dictionary<Digest, byte[]>(), layouts)).ToArray();
        var made = Composer.Compose(world, new Dictionary<string, ModuleProduct> { ["shape"] = module }, predecessors, d);
        Assert.True(made is not null, $"{fixture} composes:\n{string.Join("\n", d.All)}");
        foreach (var (h, l) in made!.Layouts) {
            layouts[h] = l;
        }
        // Check the real costs independently before comparing bytes with the format model.
        var cost = made.Plan.Budget;
        Assert.Equal(fixture == "slice-spin" ? (32UL, 12UL, 48UL) : (27UL, 12UL, 32UL),
            (cost.TickOps, cost.FrameOps, cost.StackBytes), $"{fixture} tick, frame and stack");
        var model = Slice.SliceBudget;
        return (made.Plan with { Budget = made.Plan.Budget with { TickOps = model.TickOps, FrameOps = model.FrameOps, StackBytes = model.StackBytes } }, made.Frame!.Encode());
    }

    [LawSource]
    public static IEnumerable<Law> PlanVectors() {
        foreach (var (fixture, image, vector) in new[] {
            ("slice", "image shape", "slice"), ("slice-constant", "image shape accel 0.006", "slice-constant"),
            ("slice-color", "image shape", "slice-color"), ("slice-spin", "image shape spin", "slice-spin"),
        }) {
            yield return new Law($"products/plan-{vector}", () => {
                var layouts = new Dictionary<Digest, LayoutDescriptor>();
                var (slice, _) = WithStandIns(new Session(), "slice", "image shape", layouts, []);
                var (plan, frame) = vector == "slice" ? WithStandIns(new Session(), "slice", image, layouts, []) : WithStandIns(new Session(), fixture, image, layouts, [slice]);
                var want = Plans.Named(vector);
                Assert.Equal(want with { Budget = plan.Budget }, plan, $"the composed plan's records against plan/{vector}");
                var file = Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, "plan", $"{vector}.hex")));
                Assert.Bytes(file, plan.Encode(), $"the composed plan against spec/vectors/plan/{vector}.hex");
                var frameName = vector == "slice-color" ? "slice-color" : "slice";
                Assert.Bytes(Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, "frame", $"{frameName}.hex"))), frame, $"the frame program against spec/vectors/frame/{frameName}.hex");
            });
        }
    }

    /// <summary>An edit that only presents differently leaves the image, sim_plan and so every state hash alone (spec/plan.md §2).</summary>
    [Law("products/colour-edit")]
    public static void ColourEdit() {
        var session = new Session();
        var (a, b) = (Compiled(session, "slice"), Compiled(session, "slice-color"));
        Assert.True(a.Modules["shape"].BuildKey != b.Modules["shape"].BuildKey, "another source, another build key");
        Assert.Equal(a.Modules["shape"].Image, b.Modules["shape"].Image, "the colour is not in the image");
        Assert.Equal(a.Worlds[0].Plan.SimPlan, b.Worlds[0].Plan.SimPlan, "sim_plan is unchanged");
        Assert.Equal(0, b.Worlds[0].Plan.Migrations.Count, "nothing migrates");
    }

    /// <summary>The added field: the migration is derived, and carries the state of a running world.</summary>
    [Law("products/added-field")]
    public static void AddedField() {
        var session = new Session();
        var a = Compiled(session, "slice").Worlds[0];
        var b = Compiled(session, "slice-spin").Worlds[0];
        var entry = b.Plan.Migrations.Single();
        Assert.Equal(a.Plan.ArenaDigest, entry.From, "the migration is from the running arena");
        var old = Arena.Genesis(a.Plan, a.Layout, Slice.World);
        new Random(5).NextBytes(old.AsSpan(64, 24));
        old[64 + 7] = old[64 + 15] = old[64 + 23] = 0;  // no field holds MIN
        var next = Arena.Migrate(entry.Program, old, b.Plan, b.Layout, Slice.World, 9);
        Assert.Bytes(old.AsSpan(64, 32), next.AsSpan(64, 32), "pos and vel came across");
        Assert.Bytes(new byte[8], next.AsSpan(96, 8), "spin starts at its default");
    }

    /// <summary>The refused type change: spec/plan.md §7 by way of LAY08's text, at the field, with a fix that composes; what runs stays.</summary>
    [Law("products/type-change")]
    public static void TypeChange() {
        var session = new Session();
        var running = Compiled(session, "slice").Worlds[0];
        var c = session.Compile([new Source("slice.puck", FrontLaws.Fixture("slice-intpos"))], true);
        var d = c.Diagnostics.Single();
        Assert.Equal("LAY08", d.Code, "the refusal's code");
        Assert.Equal("'shape/pos' changes from vec2<fixed> to vec2<i32>, which cannot be derived; keep the type, or add a migrate that assigns it", d.Problem, "the refusal's text");
        Assert.Equal("vec2<i32>", d.Source.Slice(d.Span), "it points at the type");
        Assert.Equal(0, c.Worlds.Count, "no plan is made");
        Assert.Equal(running.Plan.Hash, session.Running["slice"].Plan.Hash, "what ran runs on");
        var authored = Diagnostics.Apply(d.Source, c.Diagnostics);
        var m = session.Compile([new Source("slice.puck", authored)], true);
        Assert.True(m.Succeeded, $"with a migrate it composes:\n{string.Join("\n", m.Diagnostics)}");
        var next = Migrated(running, m, pos: [98304, -163840], vel: [7, -9]);
        Assert.Equal((2, -2, 7L, -9L), (BinaryPrimitives.ReadInt32LittleEndian(next), BinaryPrimitives.ReadInt32LittleEndian(next.AsSpan(4)), BinaryPrimitives.ReadInt64LittleEndian(next.AsSpan(8)), BinaryPrimitives.ReadInt64LittleEndian(next.AsSpan(16))), "1.5 and -2.5 round to even, and vel is carried");
    }

    [Law("products/migrate-needs-predecessor")]
    public static void NeedsPredecessor() {
        var text = FrontLaws.Fixture("slice-intpos").Replace("pass draw", "migrate { pos = sat(round(old.pos)) vel = old.vel }\npass draw", StringComparison.Ordinal);
        foreach (var compose in new[] { false, true }) {
            var result = new Session().Compile([new Source("slice.puck", text)], compose);
            Assert.True(!result.Succeeded && result.Worlds.Count == 0, $"no predecessor: {result.Modules.Count} modules, {result.Worlds.Count} worlds, success {result.Succeeded}");
            var error = result.Diagnostics.Single();
            Assert.Equal("F004", error.Code, error.Problem);
            Assert.True(error.StandIn, "removing a migrate discards code");
            var retry = new Session().Compile([new Source("slice.puck", Diagnostics.Apply(error.Source, result.Diagnostics))], compose);
            Assert.True(retry.Succeeded && retry.Modules.ContainsKey("shape"), "removing the migration builds the module");
        }
    }

    /// <summary>A previous build attempt is not an accepted switch. The running fields may have moved since then.</summary>
    [Law("products/migrate-cache-layout")]
    public static void MigrationCacheLayout() {
        var session = new Session();
        Compiled(session, "slice");
        var text = FrontLaws.Fixture("slice-intpos").Replace("pass draw", "migrate { pos = sat(round(old.pos)) vel = old.vel }\npass draw", StringComparison.Ordinal);
        Compiled TryEdit() => session.Compile([new Source("slice.puck", text)], true);
        var first = TryEdit();
        var swapped = FrontLaws.Fixture("slice").Replace("pos: vec2 = (0, 0)\n  vel:", "vel: vec2 = (0, 0)\n  pos:", StringComparison.Ordinal);
        var moved = session.Compile([new Source("slice.puck", swapped)], true);
        session.Accept(moved.Worlds.Single());
        var after = TryEdit();
        Assert.True(after.Succeeded, string.Join("\n", after.Diagnostics));
        Assert.True(first.Modules["shape"].BuildKey != after.Modules["shape"].BuildKey, "the old layouts have different offsets and require distinct build keys");
        Assert.Equal(moved.Modules["shape"].State.Hash, after.Modules["shape"].Symbol!.Previous!.Hash, "the migration reads the current predecessor");
    }

    /// <summary>Runs a switch whose plan calls the module's own migrate, as emitted code, and gives the instance's new block.</summary>
    static byte[] Migrated(WorldProduct running, Compiled next, long[] pos, long[] vel) {
        var world = next.Worlds.Single();
        var old = Arena.Genesis(running.Plan, running.Layout, Slice.World);
        for (var k = 0; k < 2; k++) {
            BinaryPrimitives.WriteInt64LittleEndian(old.AsSpan(64 + (8 * k)), pos[k]);
            BinaryPrimitives.WriteInt64LittleEndian(old.AsSpan(80 + (8 * k)), vel[k]);
        }
        var program = world.Plan.MigrationFrom(running.Plan.ArenaDigest)!;
        Assert.True(program[^1] is MigrationOp.Call, "the program ends in the authored migrate");
        using var code = new Mapping(world.Plan, Objects(next));
        var arena = Arena.Migrate(program, old, world.Plan, world.Layout, Slice.World, 12, (b, from, to) => {
            var block = world.Plan.Blocks[(int)b];
            fixed (byte* f = from, t = to) {
                return Enter(code.Export(block.Code, block.Migrate), (nint)f, (nint)t) == 0 ? null : "refused";
            }
        });
        return arena[64..(64 + (int)world.Plan.Blocks[1].Size)];
    }

    /// <summary>
    /// The syntax test's six versions in order, each composed from the one that runs: the added field, the narrowing with its
    /// migrate, the rename by lineage and the move to a port each carry the state.
    /// </summary>
    [Law("products/form-a-edits")]
    public static void FormAEdits() {
        var session = new Session();
        WorldProduct? running = null;
        byte[]? arena = null;
        foreach (var t in Enumerable.Range(1, 6).Select(i => $"T{i}")) {
            var c = session.Compile([new Source("slice.puck", File.ReadAllText(Path.Combine(Paths.Root, "bootstrap", "Compiler", "fixtures", "form-a", t, "slice.puck")))], true);
            Assert.True(c.Succeeded, $"{t} composes from what runs:\n{string.Join("\n", c.Diagnostics)}");
            var world = c.Worlds.Single(w => w.World == "Zone");
            using var code = new Mapping(world.Plan, Objects(c));
            if (running is null) {
                arena = Arena.Genesis(world.Plan, world.Layout, Slice.World);
            } else if (world.Plan.MigrationFrom(running.Plan.ArenaDigest) is { } program) {
                arena = Arena.Migrate(program, arena, world.Plan, world.Layout, Slice.World, 2, (b, from, to) => {
                    var block = world.Plan.Blocks[(int)b];
                    fixed (byte* f = from, n = to) {
                        return Enter(code.Export(block.Code, block.Migrate), (nint)f, (nint)n) == 0 ? null : "refused";
                    }
                });
            }
            // One tick of (1, -1/2) in every version: the seat through T5, and in T6 the record of a sampled port.
            var mover = world.Plan.Blocks[1];
            BinaryPrimitives.WriteInt16LittleEndian(arena.AsSpan((int)mover.Reads[0]), short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(arena.AsSpan((int)mover.Reads[0] + 2), -16384);
            fixed (byte* at = arena) {
                RunSchedule(code, world.Plan, at, 1);
            }
            Restore.Check(world.Layout(mover.Layout), arena.AsSpan((int)mover.Offset, (int)mover.Size));
            foreach (var w in c.Worlds) {
                session.Accept(w);
            }
            running = world;
        }
        var east = BinaryPrimitives.ReadInt64LittleEndian(arena.AsSpan((int)running!.Plan.Blocks[1].Offset));
        var travel = BinaryPrimitives.ReadInt32LittleEndian(arena.AsSpan((int)running.Plan.Blocks[1].Offset + 16));
        var (step1, step2) = (Fixed.Literal(FixedType.Fixed, "0.02"), Fixed.Literal(FixedType.Fixed, "0.04"));
        Assert.Equal(step1 + (5 * step2), east, "east holds six ticks of x's motion across every edit");
        Assert.Equal(Fixed.Literal(FixedType.Fixed, "0.25") + (4 * step2), travel, "travel holds four ticks of its own, narrowed on the way");
    }

    [Law("products/migrate-unused")]
    public static void MigrateUnused() {
        var session = new Session();
        Compiled(session, "slice");
        var idle = FrontLaws.Fixture("slice-spin").Replace("pass draw", "migrate {\n  pos = old.pos\n  vel = old.vel\n  spin = 0\n}\npass draw", StringComparison.Ordinal);
        var c = session.Compile([new Source("slice.puck", idle)], true);
        Assert.Equal("F004", string.Join(' ', c.Diagnostics.Select(d => d.Code)), "a migrate the derived program never calls is refused");
        var fixedText = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics);
        Assert.True(session.Compile([new Source("slice.puck", fixedText)], true).Succeeded, "and its fix composes");
        // One that did run is past: recomposing the same source is not an error, and the next edit drops it.
        var authored = FrontLaws.Fixture("slice-intpos").Replace("pass draw", "migrate {\n  pos = sat(round(old.pos))\n  vel = old.vel\n}\npass draw", StringComparison.Ordinal);
        session.Accept(session.Compile([new Source("slice.puck", authored)], true).Worlds.Single());
        Assert.True(session.Compile([new Source("slice.puck", authored)], true).Succeeded, "the same source again");
        var edited = session.Compile([new Source("slice.puck", authored.Replace("0.9", "0.8", StringComparison.Ordinal))], true);
        Assert.True(edited.Diagnostics.Any(d => d.Code == "F004"), $"an edit that keeps the spent migrate is told to drop it, not:\n{string.Join("\n", edited.Diagnostics)}");
    }

    [Law("products/migrate-two-layouts")]
    public static void MigrateTwoLayouts() {
        var session = new Session();
        var one = FrontLaws.Fixture("slice");
        var both = one + one[one.IndexOf("world slice", StringComparison.Ordinal)..].Replace("world slice", "world other", StringComparison.Ordinal);
        foreach (var w in session.Compile([new Source("slice.puck", both)], true).Worlds) {
            session.Accept(w);
        }
        var spin = new Session();
        Compiled(spin, "slice-spin");
        session.Accept(spin.Running["slice"]);  // 'slice' moved on and 'other' did not
        var c = session.Compile([new Source("slice.puck", both.Replace("pass draw", "migrate {\n  pos = old.pos\n  vel = old.vel\n}\npass draw", StringComparison.Ordinal))], true);
        Assert.True(c.Diagnostics.Any(d => d.Code == "F005"), $"one migrate for two old layouts is refused, not:\n{string.Join("\n", c.Diagnostics)}");
    }

    /// <summary>Removing a field asks for its name to be retired, and a rename keeps its lineage; each refusal's fix composes.</summary>
    [Law("products/lineage")]
    public static void Lineage() {
        foreach (var (what, from, to) in new[] {
            ("a removed field", "  spin: fixed = 0\n", ""),
            ("a rename without 'from'", "spin: fixed = 0", "turn: fixed = 0"),
        }) {
            var session = new Session();
            Compiled(session, "slice-spin");
            var text = FrontLaws.Fixture("slice-spin").Replace(from, to, StringComparison.Ordinal).Replace("  spin = spin + steer.x * 0.01\n", "", StringComparison.Ordinal);
            var c = session.Compile([new Source("slice.puck", text)], true);
            Assert.Equal("LAY07", string.Join(' ', c.Diagnostics.Select(d => d.Code)), what);
            var again = session.Compile([new Source("slice.puck", Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics))], true);
            Assert.True(again.Succeeded && again.Worlds[0].Dropped.Contains("shape/spin"), $"{what}: the fix retires the name and the plan reports what it drops:\n{string.Join("\n", again.Diagnostics)}");
        }
        var renamed = new Session();
        Compiled(renamed, "slice");
        var first = FrontLaws.Fixture("slice").Replace("pos: vec2 = (0, 0)", "place: vec2 = (0, 0) from pos", StringComparison.Ordinal).Replace("pos = clamp(pos", "place = clamp(place", StringComparison.Ordinal).Replace("shown(pos)", "shown(place)", StringComparison.Ordinal);
        var b = renamed.Compile([new Source("slice.puck", first)], true);
        Assert.True(b.Succeeded, $"a rename with its lineage composes:\n{string.Join("\n", b.Diagnostics)}");
        renamed.Accept(b.Worlds[0]);
        var cut = renamed.Compile([new Source("slice.puck", first.Replace(" from pos", "", StringComparison.Ordinal))], true);
        Assert.Equal("LAY07", string.Join(' ', cut.Diagnostics.Select(d => d.Code)), "a lineage that is cut");
        Assert.True(renamed.Compile([new Source("slice.puck", Diagnostics.Apply(cut.Diagnostics[0].Source, cut.Diagnostics))], true).Succeeded, "and its fix gives it back");
    }

    [Law("products/budget")]
    public static void Budget() {
        var text = FrontLaws.Fixture("slice").Replace("cpu 64 KiB", "cpu 8 KiB", StringComparison.Ordinal);
        var c = new Session().Compile([new Source("slice.puck", text)], true);
        var d = c.Diagnostics.Single();
        Assert.True(d.Code == "BUD01" && d.Problem.StartsWith("world 'slice' needs 8236 of cpu but declares 8192", StringComparison.Ordinal), $"the need over the declaration is refused: {d}");
        Assert.True(new Session().Compile([new Source("slice.puck", Diagnostics.Apply(d.Source, c.Diagnostics))], true).Succeeded, "the fix raises it to the need");
    }

    // ---- modules together

    const string Two = """
        module Shared
        export fn scale(x: fixed) -> fixed { return x * 0.5 }
        export fn pick(i: u32) -> u32 { return sizes[i % 4] }
        const sizes: [u32; 4] = (10, 20, 30, 40)

        module User
        import Shared
        input stick: Stick
        state { x: fixed = 1 n: u32 = 3 }
        tick {
          x = Shared.scale(x) + stick.x
          n = Shared.pick(n)
        }

        world Pair {
          rate 30
          seat a: Stick
          seat b: Stick
          left: User(stick = a)
          right: User(stick = b)
          budget { cpu 64 KiB, gpu 0 }
        }
        """;

    /// <summary>Two instances of an importing module: one binding of each image, the call through its sealed slot, separate states.</summary>
    [Law("products/imports")]
    public static void Imports() {
        var c = new Session().Compile([new Source("pair.puck", Two)], true);
        Assert.True(c.Succeeded, $"it composes:\n{string.Join("\n", c.Diagnostics)}");
        var plan = c.Worlds.Single().Plan;
        Assert.Equal(2, plan.Code.Count, "one mapped binding for each image");
        Assert.Equal("_world left right", string.Join(' ', plan.Blocks.Select(b => b.Key)), "an instance each");
        using var code = new Mapping(plan, Objects(c));
        var arena = Arena.Genesis(plan, c.Worlds[0].Layout, Slice.World);
        BinaryPrimitives.WriteInt16LittleEndian(arena.AsSpan((int)plan.Seats[1].Offset), short.MaxValue);
        fixed (byte* at = arena) {
            RunSchedule(code, plan, at, 1);
        }
        foreach (var (block, x) in new[] { (plan.Blocks[1], 32768L), (plan.Blocks[2], 32768L + 65536) }) {
            Assert.Equal(x, BinaryPrimitives.ReadInt64LittleEndian(arena.AsSpan((int)block.Offset)), $"{block.Key}.x");
            Assert.Equal(40u, BinaryPrimitives.ReadUInt32LittleEndian(arena.AsSpan((int)block.Offset + 8)), $"{block.Key}.n");
        }
    }

    /// <summary>Caches: an unchanged module is not rebuilt, and an importer is rebuilt only when the interface it sees changed.</summary>
    [Law("products/rebuilds-one-module")]
    public static void RebuildsOneModule() {
        var split = Two.IndexOf("module User", StringComparison.Ordinal);
        var (shared, rest) = (Two[..split], Two[split..]);
        var session = new Session();
        string Rebuilt(string a, string b) {
            var c = session.Compile([new Source("shared.puck", a), new Source("user.puck", b)], true);
            Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
            return string.Join(' ', c.Rebuilt);
        }
        Assert.Equal("Shared User", Rebuilt(shared, rest), "the first build");
        Assert.Equal("", Rebuilt(shared, rest), "nothing changed");
        Assert.Equal("Shared", Rebuilt(shared.Replace("0.5", "0.25", StringComparison.Ordinal), rest), "a body edit rebuilds its module alone");
        Assert.Equal("User", Rebuilt(shared.Replace("0.5", "0.25", StringComparison.Ordinal), rest.Replace("= 3", "= 2", StringComparison.Ordinal)), "and so does the other's");
        Assert.Equal("", Rebuilt(shared.Replace("0.5", "0.25", StringComparison.Ordinal), rest.Replace("= 3", "= 2", StringComparison.Ordinal).Replace("rate 30", "rate 60", StringComparison.Ordinal)), "a world's edit rebuilds no module");
        Assert.Equal("Shared User", Rebuilt(shared.Replace("fn scale(x: fixed)", "fn twice(x: fixed) -> fixed { return x * 2 }\nexport fn scale(x: fixed)", StringComparison.Ordinal), rest), "a new export changes the interface, so the importer follows");
    }

    // ---- the stub's executable image

    [Law("products/start-name")]
    public static void StartName() {
        var result = FrontLaws.Compile("module M export fn start() -> u32 { return 7 }");
        Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics));
        using var code = Native.Load(result.Modules["M"].Pir!, ["start"]);
        Assert.Equal(7L, code.Call("start"), "an ordinary function called start");
    }

    [Law("products/import-aliases")]
    public static void ImportAliases() {
        var c = FrontLaws.Compile("""
            module Main
            import Query
            foreign win64 "kernel32.dll" { fn get() -> u32 as "GetCurrentProcessId" }
            entry(peb: ptr) -> u32 { return get() ^ Query.thread() }

            module Query
            foreign win64 "kernel32.dll" { fn get() -> u32 as "GetCurrentThreadId" }
            export fn thread() -> u32 { return get() }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var image = Builder.Executable(c.Modules["Main"], c.Modules, ExecutablePlatform.Windows);
        var symbols = image.Fixups.Where(f => f.Target == FixupTarget.Import).Select(f => image.Imports[(int)f.TargetOffset / 8].Symbol);
        Assert.Equal("ExitProcess GetCurrentProcessId GetCurrentThreadId", string.Join(' ', symbols.Order(StringComparer.Ordinal)), "each module's local name resolves to its own symbol");
    }

    [Law("products/shared-import")]
    public static void SharedImport() {
        var c = FrontLaws.Compile("""
            module Main
            import Query
            foreign win64 "kernel32.dll" { fn get() -> u32 as "GetCurrentProcessId" }
            entry(peb: ptr) -> u32 { return get() ^ Query.process() }

            module Query
            foreign win64 "KERNEL32.dll" { fn pid() -> u32 as "GetCurrentProcessId" }
            export fn process() -> u32 { return pid() }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var image = Builder.Executable(c.Modules["Main"], c.Modules, ExecutablePlatform.Windows);
        PeWriter.Write(image);
        var slot = image.Imports.ToList().FindIndex(i => i.Symbol == "GetCurrentProcessId");
        Assert.Equal(2, image.Fixups.Count(f => f.Target == FixupTarget.Import && f.TargetOffset == 8 * slot), "both calls use the same slot");
    }

    /// <summary>The stub calls the node's mapped run by address and supplies a Puck function in the HostTable.</summary>
    [Law("products/dispatch")]
    public static void Dispatch() {
        var example = FrontLaws.LanguageExamples().Single(s => s.StartsWith("module Launch\n", StringComparison.Ordinal));
        var launcher = FrontLaws.Compile(example + "\nexport fn lastCount() -> u32 { return load(u32, address(last)) }");
        Assert.True(launcher.Succeeded, string.Join("\n", launcher.Diagnostics));
        var node = FrontLaws.Compile("""
            module Node
            export fn run(host: Host, arena: ptr) -> u32 {
              host.log(arena, 42)
              return load(u32, arena)
            }
            """);
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        var plan = Plans.Slice with { Code = new CodeEntry[] {
            new(launcher.Modules["Launch"].Image, new[] { CodeSlot.DataCell }),
            new(node.Modules["Node"].Image, Seq<CodeSlot>.Empty),
        } };
        using var code = new Mapping(plan, Objects(launcher, node));
        var host = stackalloc byte[HostTable.Size];
        new Span<byte>(host, HostTable.Size).Clear();
        HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>(host, 32));
        ulong arena = 17;
        Assert.Equal(17u, Enter(code.Export(0, 0), code.Export(1, 0), (nint)host, (nint)(&arena)), "the node's return");
        Assert.Equal(42u, Enter(code.Export(0, 1), 0, 0), "the callback's write");
    }

    /// <summary>A program over two modules with a cell, tables and a foreign call, linked for a platform.</summary>
    static ExecutableImage Linked(ExecutablePlatform platform) {
        var foreign = platform == ExecutablePlatform.Windows ? "foreign win64 \"kernel32.dll\" {\n  fn GetCurrentProcessId() -> u32\n}\n"
            : "foreign sysv \"libc.so.6\" {\n  fn GetCurrentProcessId() -> u32 as \"getpid\" version \"GLIBC_2.2.5\"\n}\n";
        var text = "module Main\nimport Sums\ncell seen\n" + foreign + """
            const weights: [u32; 4] = (1, 10, 100, 8)
            entry(start: ptr) -> u32 {
              store(u32, address(seen), 5)
              var total = load(u32, address(seen))
              for i in 0..4 { total = Sums.add(total, weights[i]) }
              if GetCurrentProcessId() == 0 { return 0 }
              return total
            }

            module Sums
            const bias: [u32; 1] = (1)
            export fn add(a: u32, b: u32) -> u32 { return wrap(a + b + bias[0]) }
            """;
        var c = new Session().Compile([new Source("main.puck", text)], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        Assert.True(c.Modules["Main"].Code is null && c.Modules["Sums"].Code is not null, "a module that imports from the OS has no image");
        return Builder.Executable(c.Modules["Main"], c.Modules, platform);
    }

    const uint ExitCode = 5 + 119 + 4;

    /// <summary>
    /// The program through the seam the PE and ELF writers take: sections placed and patched as they will, the imports
    /// resolved by the OS, and entered at its entry point. Its exit function is ours, which returns here instead of ending
    /// the process.
    /// </summary>
    [Law("products/executable")]
    public static void Executable() {
        var platform = OperatingSystem.IsWindows() ? ExecutablePlatform.Windows : ExecutablePlatform.Linux;
        var image = Linked(platform);
        Assert.Equal(platform == ExecutablePlatform.Windows ? "kernel32.dll!GetCurrentProcessId kernel32.dll!ExitProcess" : "libc.so.6!getpid libc.so.6!exit", string.Join(' ', image.Imports.Select(i => $"{i.Library}!{i.Symbol}")), "the imports a writer names");
        Assert.True(image.Fixups.All(f => f.Target != FixupTarget.Text), "calls inside the text are already final");
        if (OperatingSystem.IsWindows()) {
            Assert.True(image.Unwind.Count > 0 && image.Unwind.Zip(image.Unwind.Skip(1)).All(p => p.First.End <= p.Second.Begin), "every frame has its unwind entry, in order");
        }

        static int Page(int n) => (n + 4095) / 4096 * 4096;
        var (readOnly, data) = (Page(image.Text.Length), Page(image.Text.Length) + Page(image.ReadOnly.Length));
        var imports = data + Page(image.Data.Length);
        var at = Native.Memory.Allocate((nuint)(imports + 4096));
        var code = image.Text.ToArray();
        foreach (var f in image.Fixups) {
            var target = f.Target switch { FixupTarget.ReadOnly => readOnly, FixupTarget.Data => data, _ => imports } + (int)f.TargetOffset;
            BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan((int)f.At), target - (int)f.NextInstruction);
        }
        code.CopyTo(new Span<byte>((void*)at, code.Length));
        image.ReadOnly.Span.CopyTo(new Span<byte>((void*)(at + readOnly), image.ReadOnly.Length));
        for (var i = 0; i < image.Imports.Count; i++) {
            var import = image.Imports[i];
            var library = System.Runtime.InteropServices.NativeLibrary.Load(import.Library);
            *(nint*)(at + imports + (8 * i)) = import.Symbol is "ExitProcess" or "exit" ? Escape.Exit : System.Runtime.InteropServices.NativeLibrary.GetExport(library, import.Symbol);
        }
        Native.Memory.Protect(at, (nuint)readOnly, true);
        Assert.Equal(ExitCode, Escape.Run(at + (nint)image.EntryOffset), "the exit code the program gave the platform");
        Native.Memory.Free(at, (nuint)(imports + 4096));
    }

    /// <summary>Link the manual's actual stub example and let Windows load it, bind its imports and enter it.</summary>
    [Law("products/link-windows")]
    public static void LinkWindows() {
        var dir = Directory.CreateTempSubdirectory("link-");
        try {
            var source = Path.Combine(dir.FullName, "hello.puck");
            var path = Path.Combine(dir.FullName, "hello.exe");
            File.WriteAllText(source, FrontLaws.LanguageExamples().Single(s => s.StartsWith("module Hello\n", StringComparison.Ordinal)));
            Assert.Equal(0, Compiler.Program.Main(["link", source, "--platform", "windows", "--out", path]), "puckc link");
            Assert.Bytes("MZ"u8, File.ReadAllBytes(path).AsSpan(0, 2), "DOS signature");
            if (OperatingSystem.IsWindows()) {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                })!;
                if (!p.WaitForExit(10_000)) {
                    p.Kill();
                    throw new LawFailure("the example did not exit");
                }
                Assert.Equal("hello, puck", p.StandardOutput.ReadToEnd(), "WriteFile output");
                Assert.Equal("hello, puck".Length & 1, p.ExitCode, "low bit of the byte count");
            }
        } finally {
            dir.Delete(true);
        }
    }

    /// <summary>The same program as a file P2's writer made, started by the kernel and ld.so.</summary>
    [Law("products/elf-runs")]
    public static void ElfRuns() {
        var bytes = ElfWriter.Write(Linked(ExecutablePlatform.Linux));
        if (OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: the program is an ELF64, which starts on x86-64 Linux only");
        }
        var path = Path.Combine(Path.GetTempPath(), $"puckc-{Environment.ProcessId}");
        File.WriteAllBytes(path, bytes);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try {
            using var p = System.Diagnostics.Process.Start(path);
            p.WaitForExit();
            Assert.Equal((int)ExitCode, p.ExitCode, "the program's exit code");
        } finally {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Slice step 1's hello, from source: an image whose run calls the host by its table's entry and keeps a count in its
    /// data cell, as the node will (spec/abi.md §5, §7).
    /// </summary>
    [Law("products/host")]
    public static void Host() {
        var c = new Session().Compile([new Source("hello.puck", """
            module Hello
            cell calls
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              host.log("hello, puck", length("hello, puck"))
              store(u32, address(calls), wrap(load(u32, address(calls)) + 1))
              return load(u32, address(calls))
            }
            """)], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var m = c.Modules["Hello"];
        Assert.Equal(Signature.Parse("fn(ptr,ptr,ptr)->u32").Hash, m.Code!.Exports[0].Signature, "run's signature is the one the stub calls (spec/abi.md §1)");
        var plan = Plans.Slice with { Code = new[] { new CodeEntry(m.Image, new[] { CodeSlot.DataCell }) } };
        using var code = new Mapping(plan, Objects(c));
        using var host = Native.Load("module h\n\nfn @log(%p: ptr, %n: u64) -> () effect node {\n  %t = address @said\n  store %p, %t + 0\n  store %n, %t + 8\n  return\n}\n\ncell @said\n\nfn @said_at(%i: u32) -> (u64) effect node {\n  %t = address @said\n  %q = index %t, %i, 8\n  %x = load u64, %q + 0\n  return %x\n}\n\nfn @enter(%f: ptr, %host: ptr) -> (u32) effect node {\n  %r = callptr puck %f(%host, %host, %host) -> (u32)\n  return %r\n}\n", ["log", "said_at", "enter"]);
        var table = stackalloc byte[HostTable.Size];
        new Span<byte>(table, HostTable.Size).Clear();
        HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>(table, 32));
        *(nint*)(table + HostTable.Offset(0)) = host.Body("log");
        for (var call = 1; call <= 3; call++) {
            Assert.Equal((long)call, host.Call("enter", code.Export(0, 0), (nint)table), $"call {call}: the cell keeps its count between calls");
        }
        Assert.Equal("hello, puck", System.Text.Encoding.UTF8.GetString((byte*)host.Call("said_at", 0), (int)host.Call("said_at", 1)), "the line host.log was given");
    }

    /// <summary>A world cannot instance a module that imports from the OS, directly or through another.</summary>
    [Law("products/native-module")]
    public static void NativeModule() {
        var text = """
            module Clock
            foreign win64 "kernel32.dll" { fn GetTickCount64() -> u64 }
            export fn now() -> u64 { return GetTickCount64() }

            module Face
            import Clock
            export fn read() -> u64 { return Clock.now() }

            world Wall {
              rate 60
              Face()
              budget { cpu 64 KiB, gpu 0 }
            }
            """;
        var c = new Session().Compile([new Source("wall.puck", text)], true);
        Assert.Equal("W008", string.Join(' ', c.Diagnostics.Select(d => d.Code)), $"it is refused: {string.Join("\n", c.Diagnostics)}");
        Assert.True(new Session().Compile([new Source("wall.puck", Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics))], true).Succeeded, "its fix composes");
    }

    /// <summary>The slice's shaders, from its source, pass the Khronos validator (spec/frame.md §2).</summary>
    [Law("products/shaders")]
    public static void Shaders() {
        var c = Compiled(new Session(), "slice");
        var pass = c.Modules["shape"].Pass!;
        var frame = c.Worlds[0].Frame!;
        Assert.Equal((pass.Vertex, pass.Fragment), (frame.Passes[0].Vertex, frame.Passes[0].Fragment), "the frame program names the shaders");
        Assert.Equal(frame.Hash, c.Worlds[0].Plan.FrameProgram, "and the plan the frame program");
        if (SpirV.SpirvVal.Tool is null) {
            throw new LawFailure("not run: spirv-val is not on this machine");
        }
        foreach (var shader in new[] { pass.Vertex, pass.Fragment }) {
            SpirV.SpirvVal.Check(Objects(c)(shader));
        }
    }

    /// <summary>
    /// Enters code that never returns and comes back when it exits: what setjmp and longjmp do, in the compiler's own
    /// encoder. Run saves the registers and the stack pointer; Exit, given as the platform's exit function, restores them.
    /// </summary>
    static class Escape {
        static readonly nint Code = Make(out var exit);
        public static nint Exit => Code + ExitOffset;
        static int ExitOffset;

        static nint Make(out int exit) {
            var win = OperatingSystem.IsWindows();
            // push rbx, rbp, rdi, rsi, r12-r15; mov rax, [rip + saved's address]; mov [rax], rsp; align; enter.
            byte[] push = [0x53, 0x55, 0x57, 0x56, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57];
            byte[] pop = [0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5E, 0x5F, 0x5D, 0x5B, 0xC3];
            var saved = Native.Memory.Allocate(4096);
            var code = new List<byte>(push);
            code.AddRange([0x49, 0xBB, .. BitConverter.GetBytes((long)saved)]);                                  // mov r11, saved
            code.AddRange([0x49, 0x89, 0x23]);                                                                  // mov [r11], rsp
            code.AddRange(win ? [0x48, 0x89, 0xC8] : [0x48, 0x89, 0xF8]);                                       // mov rax, the entry
            code.AddRange([0x48, 0x83, 0xE4, 0xF0]);                                                            // and rsp, -16
            code.AddRange(win ? [0xFF, 0xD0] : [0x48, 0xC7, 0x04, 0x24, 0, 0, 0, 0, 0xFF, 0xE0]);               // call rax as Windows does; jmp rax as Linux does
            code.Add(0xCC);
            while (code.Count % 16 != 0) { code.Add(0xCC); }
            exit = ExitOffset = code.Count;
            code.AddRange([0x49, 0xBB, .. BitConverter.GetBytes((long)saved)]);
            code.AddRange([0x49, 0x8B, 0x23]);                                                                  // mov rsp, [r11]
            code.AddRange(win ? [0x89, 0xC8] : [0x89, 0xF8]);                                                   // mov eax, the exit code
            code.AddRange(pop);
            var at = Native.Memory.Allocate(4096);
            code.ToArray().CopyTo(new Span<byte>((void*)at, code.Count));
            Native.Memory.Protect(at, 4096, true);
            return at;
        }

        public static uint Run(nint entry) => ((delegate* unmanaged<nint, uint>)Code)(entry);
    }
}
