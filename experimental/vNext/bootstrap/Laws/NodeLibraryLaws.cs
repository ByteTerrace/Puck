using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>The node's own libraries (src/node), compiled, mapped by the stub and called, against the C# formats that define the spec's bytes.</summary>
public static unsafe class NodeLibraryLaws {
    static readonly Shared<MappedModules> Code = new("the node's libraries, mapped", () => new MappedModules(MappedModules.Node.Value, "Migrations", "Devices", "Presents", "Inputs", "States"));

    static ulong Call(string module, string export, params long[] args) => Code.Value.Call(module, export, args);

    static readonly string[] Families = ["PLN", "LAY", "INP", "BUD", "PKM", "NOD"];
    static string Name(ulong code) => code == 0 ? "accept" : $"{Families[(int)(code / 1000) - 1]}{code % 1000:00}";

    static string Told(Action body) {
        try {
            body();
            return "accept";
        } catch (Refusal r) {
            return r.Code;
        }
    }

    static string Expected(Vector v) => v.Expect == "accept" ? "accept" : v.Expect["refuse ".Length..];

    /// <summary>The node's state hash is the reference's over arenas of one block to seventy, and each of its parts moves it (spec/layout.md §9).</summary>
    [Law("node/state-hash")]
    public static void States() {
        var rng = new Random(9);
        using var names = new Room(64);
        using var at = new Room(Fingerprint.Size);
        rng.NextBytes(names.Span);
        for (var blocks = 1; blocks <= 70; blocks++) {
            using var arena = new Room(blocks * StateHash.BlockSize);
            rng.NextBytes(arena.Span);
            var tick = (ulong)rng.NextInt64();
            Fingerprint Both(string what) {
                Call("States", "hash", names, (long)tick, names + 32, arena, blocks, at);
                var got = Fingerprint.Read(at.Span);
                Assert.Equal(StateHash.Compute(new Digest(names.Span[..32]), tick, new Digest(names.Span[32..]), arena.Span), got, $"{blocks} blocks, {what}");
                return got;
            }
            var seen = new HashSet<Fingerprint> { Both("as they are") };
            arena.Span[rng.Next(arena.Span.Length)] ^= 1;
            seen.Add(Both("with a bit of the arena turned"));
            names.Span[rng.Next(64)] ^= 1;
            seen.Add(Both("with a bit of the world or the plan turned"));
            tick++;
            seen.Add(Both("at the next tick"));
            Assert.Equal(4, seen.Count, $"{blocks} blocks: four states, four hashes");
        }
    }

    // ---- plans

    static ulong OpenPlan(byte[] bytes, out Room from, out Room kit) {
        from = new Room(bytes);
        var room = (int)Call("Plans", "room", bytes.Length);
        kit = new Room(room);
        return Call("Plans", "open", kit, room, from, bytes.Length);
    }

    /// <summary>Every plan vector, accepted and refused, by the node's reader: the spec's code, and the same three digests.</summary>
    [Law("node/plans")]
    public static void PlanVectors() {
        using var digests = new Room(96);
        var read = 0;
        foreach (var v in VectorFiles.All.Where(v => v.Dir == "plan")) {
            var code = OpenPlan(v.Bytes, out var from, out var kit);
            Assert.Equal(Expected(v), Name(code), $"plan/{v.Name}");
            if (code == 0) {
                var plan = Plan.Decode(v.Bytes);
                Call("Plans", "digests", kit, digests);
                Assert.Equal($"{plan.SimPlan} {plan.PresentSchema} {plan.ArenaDigest}", string.Join(' ', Enumerable.Range(0, 3).Select(i => new Digest(digests.Span.Slice(32 * i, 32)))), $"plan/{v.Name}'s sim_plan, present schema and arena digest");
            }
            from.Dispose();
            kit.Dispose();
            read++;
        }
        Assert.True(read > 20, $"{read} plan vectors");
    }

    /// <summary>Damaged plans: the node's reader takes exactly those that the C# reader takes, and reads nothing outside them.</summary>
    [Law("node/plans-damaged")]
    public static void DamagedPlans() {
        var rng = new Random(2);
        var good = VectorFiles.All.Where(v => v.Dir == "plan" && v.Expect == "accept").Select(v => v.Bytes).ToList();
        var (taken, codes) = (0, 0);
        for (var i = 0; i < 12_000; i++) {
            var b = (byte[])good[i % good.Count].Clone();
            for (var k = rng.Next(1, 4); k > 0; k--) {
                var at = rng.Next(b.Length);
                b[at] = rng.Next(3) switch { 0 => (byte)rng.Next(256), 1 => (byte)(b[at] + 1), _ => (byte)(b[at] ^ (1 << rng.Next(8))) };
            }
            if (rng.Next(8) == 0) {
                b = b[..rng.Next(b.Length)];
            }
            var (want, why) = ("accept", "");
            try {
                Plan.Decode(b);
            } catch (Refusal r) {
                (want, why) = (r.Code, r.Text);
            }
            var got = Name(OpenPlan(b, out var from, out var kit));
            from.Dispose();
            kit.Dispose();
            // A name that is no UTF-8 is refused by the C# reader alone: the node compares names and shows none.
            if (why.Contains("not valid UTF-8", StringComparison.Ordinal)) {
                continue;
            }
            Assert.Equal(want == "accept", got == "accept", $"damaged plan {i} ({string.Join(", ", b.Zip(good[i % good.Count]).Select((p, k) => (p, k)).Where(x => x.p.First != x.p.Second).Select(x => $"{x.k}: {x.p.Second:x2} to {x.p.First:x2}"))}): the C# reader says {want}, the node's {got}");
            (taken, codes) = (taken + (want == "accept" ? 1 : 0), codes + (want == got ? 1 : 0));
        }
        Assert.True(taken > 100 && codes > 10_000, $"{taken} damaged plans were still plans, and {codes} of 12000 had the same code from both");
    }

    /// <summary>
    /// Everything a plan says lies in its arena, its world block or its present block is taken when it ends where that ends, and refused when it
    /// ends a byte later, by the C# reader and the node's: the node writes where a plan says. A damaged plan seldom comes to the last byte.
    /// </summary>
    [Law("node/plans-at-their-ends")]
    public static void PlansAtTheirEnds() {
        var plan = Plans.Ports;
        var (arena, world, present) = (plan.ArenaSize, plan.Blocks[0].Size, plan.PresentSize);
        void Both(string what, Plan p, string want) {
            var bytes = p.Encode();
            var node = Name(OpenPlan(bytes, out var from, out var kit));
            from.Dispose();
            kit.Dispose();
            Assert.Equal((want, want), (Told(() => Plan.Decode(bytes)), node), $"{what}: what the C# reader and the node's say");
        }
        void Ends(string what, Func<uint, Plan> at, uint last, string past) {
            Both($"{what}, at the end", at(last), "accept");
            Both($"{what}, a byte past it", at(last + 1), past);
        }
        Both("the plan as it is", plan, "accept");
        Ends("a prev copy from the arena", x => plan with { PrevCopies = new[] { new Copy(x, 0, 16) } }, arena - 16, "PLN08");
        Ends("a prev copy into the world block", x => plan with { PrevCopies = new[] { new Copy(0, x, 16) } }, world - 16, "PLN08");
        Ends("a present field from the arena", x => plan with { PresentFields = new[] { new Copy(x, 0, 16) } }, arena - 16, "PLN08");
        Ends("a present field into its block", x => plan with { PresentFields = new[] { new Copy(576, x, 16) } }, present - 16, "PLN08");
        Ends("an export", x => plan with { Exports = new[] { plan.Exports[0] with { Offset = x } } }, arena - plan.Exports[0].Size, "PLN08");
        for (var i = 0; i < plan.Ports.Count; i++) {
            var port = plan.Ports[i];
            Plan With(Port p) => plan with { Ports = plan.Ports.Select((was, k) => k == i ? p : was).ToArray() };
            if (port.Kind == PortKind.SampledIn) {
                var most = ((world - port.Offset) & ~7u) - 40;
                Both($"port {port.Key}, its record to the end of the world block", With(port with { MaxBytes = most }), "accept");
                Both($"port {port.Key}, its record past it", With(port with { MaxBytes = most + 8 }), "PLN08");
                continue;
            }
            foreach (var bytes in new uint[] { 1, 8, 32, 100 }) {
                var most = (world - port.Offset - 48) / ((16 + bytes + 7) & ~7u);
                Both($"port {port.Key}, {most} entries of {bytes} bytes", With(port with { MaxBytes = bytes, Capacity = most }), "accept");
                Both($"port {port.Key}, {most + 1} entries of {bytes} bytes", With(port with { MaxBytes = bytes, Capacity = most + 1 }), "PLN08");
            }
        }
        Plan Migrates(MigrationOp op) => plan with { Migrations = new[] { new MigrationEntry(Digest.Of([1]), new[] { op }) } };
        Ends("a migration's copy", x => Migrates(new MigrationOp.CopyBytes(0, x, 16)), arena - 16, "PLN11");
        Ends("a migration's longer numbers", x => Migrates(new MigrationOp.Extend(true, 0, x, 3, 4, 8)), arena - 24, "PLN11");
        Ends("a migration's null handles", x => Migrates(new MigrationOp.NullHandles(x, 3, 32, 4)), arena - 72, "PLN11");
        Ends("a migration's no handles", x => Migrates(new MigrationOp.NullHandles(x, 0, 32, 4)), arena, "PLN11");
        Ends("a migration's new stream", x => Migrates(new MigrationOp.Seed(x, "shape", "rng")), arena - 16, "PLN11");
        Both("a pool that shrinks by one", Migrates(new MigrationOp.Shrink(0, 4, 3)), "accept");
        Both("a pool that shrinks by none", Migrates(new MigrationOp.Shrink(0, 4, 4)), "PLN11");
    }

    /// <summary>Step 2 of a tick (spec/plan.md §4): each prev read's whole value is copied, in the plan's order, and nothing beside it.</summary>
    [Law("node/prev-copies")]
    public static void PrevCopies() {
        var rng = new Random(4);
        for (var round = 0; round < 60; round++) {
            var (arena, world) = ((int)Plans.Ports.ArenaSize, (int)Plans.Ports.Blocks[0].Size);
            var copies = Enumerable.Range(0, rng.Next(1, 6)).Select(_ => rng.Next(1, 200) is var n ? new Copy((uint)rng.Next(world, arena - n), (uint)rng.Next(0, world - n), (uint)n) : null!).ToArray();
            Assert.Equal(0UL, OpenPlan((Plans.Ports with { PrevCopies = copies }).Encode(), out var from, out var kit), "the plan opens");
            using var memory = new Room(arena);
            rng.NextBytes(memory.Span);
            var want = memory.Span.ToArray();
            foreach (var c in copies) {
                want.AsSpan((int)c.From, (int)c.Length).CopyTo(want.AsSpan((int)c.To));
            }
            Call("Plans", "previous", kit, memory);
            Assert.Bytes(want, memory.Span.ToArray(), $"the arena after {string.Join(", ", copies.Select(c => $"{c}"))}");
            from.Dispose();
            kit.Dispose();
        }
    }

    // ---- layouts

    static ulong OpenLayout(byte[] bytes, out Room from, out Room view) {
        from = new Room(bytes);
        var room = (int)Call("Layouts", "room", bytes.Length);
        view = new Room(room);
        return Call("Layouts", "open", view, room, from, bytes.Length);
    }

    /// <summary>Layout descriptors: the sizes, default images and refusals of the vectors, and which bytes are values of a type.</summary>
    [Law("node/layouts")]
    public static void Layouts() {
        static LType S(Scalar k) => LType.Of(k);
        var nested = new StructType(new Field("on", S(Scalar.Bool)), new Field("at", new VecType(Scalar.Fixed, 3)), new Field("axis", S(Scalar.Snorm16)), new Field("sum", S(Scalar.U128)), new Field("pair", new VecType(Scalar.I128, 2)), new Field("row", new ArrayType(new StructType(new Field("n", S(Scalar.Fixed32)), new Field("b", S(Scalar.U8))), 3)));
        var root = new StructType(new Field("head", S(Scalar.U16)), new Field("body", nested), new Field("grid", new ArrayType(new ArrayType(S(Scalar.Bool), 3), 2)), new Field("tail", S(Scalar.U64)));
        var bare = new LayoutDescriptor(LayoutRule.State, root);
        var image = new byte[bare.Size];
        (image[0], image[1], image[bare.Locate("tail").Offset], image[^1]) = (9, 8, 7, 6);
        var made = new LayoutDescriptor(LayoutRule.State, root, image);
        var rng = new Random(3);
        foreach (var d in new[] { Slice.StickLayout, Slice.Shape, Slice.WorldBlock, Slice.ShapeWithSpin, Slice.ShapeIntPos, Slice.Named, made }) {
            Assert.Equal("accept", Name(OpenLayout(d.Encode(), out var from, out var view)), $"{d.Root} opens");
            Assert.Equal((ulong)d.Size, Call("Layouts", "extent", view), $"{d.Root}'s size");
            using var block = new Room(d.Size);
            Call("Layouts", "defaults", view, block);
            Assert.Bytes(d.Defaults, block.Span.ToArray(), $"{d.Root}'s default image");
            for (var i = 0; i < 4000; i++) {
                block.Span.Clear();
                for (var k = rng.Next(5); k > 0; k--) {
                    block.Span[rng.Next(d.Size)] = rng.Next(3) switch { 0 => 1, 1 => 0x80, _ => (byte)rng.Next(256) };
                }
                var want = Told(() => Restore.Check(d, block.Span)) == "accept";
                Assert.Equal(want, (Call("Layouts", "holds", view, block) & 1) == 1, $"whether {Convert.ToHexString(block.Span)} is a {d.Root}");
            }
            from.Dispose();
            view.Dispose();
        }
        foreach (var v in VectorFiles.All.Where(v => v.Dir == "layout")) {
            var code = Name(OpenLayout(v.Bytes, out var from, out var view));
            // The node takes state layouts of what the language has, and reads no names or an enum's numbers: LAY06, LAY11, LAY13 and LAY15 are the composer's.
            if (v.Expect == "accept") {
                var d = LayoutDescriptor.Decode(v.Bytes);
                Assert.Equal(d.Rule == LayoutRule.Gpu ? "LAY04" : d.Root.Fields.Any(f => f.Type is PoolType) ? "NOD02" : "accept", code, $"layout/{v.Name}");
            } else {
                Assert.True(code != "accept" || Expected(v) is "LAY06" or "LAY11" or "LAY10" or "LAY15" or "LAY99", $"layout/{v.Name}: {v.Expect}, and the node's reader says {code}");
            }
            from.Dispose();
            view.Dispose();
        }
    }

    /// <summary>
    /// Each byte of a block by itself, at the values where a type's own end: a bool of 2, the least fixed, the axis nothing gives, a byte of
    /// padding between two fields and after the last. The node says of each what the C# check does, and here both answers come up.
    /// </summary>
    [Law("node/layouts-each-byte")]
    public static void EachByte() {
        static LType S(Scalar k) => LType.Of(k);
        var tailed = new LayoutDescriptor(LayoutRule.State, new StructType(new Field("a", S(Scalar.U64)), new Field("on", S(Scalar.Bool)), new Field("x", S(Scalar.Fixed)), new Field("axis", S(Scalar.Snorm16)), new Field("last", S(Scalar.Bool))));
        var inner = new StructType(new Field("n", S(Scalar.U32)), new Field("b", S(Scalar.Bool)));
        var rows = new LayoutDescriptor(LayoutRule.State, new StructType(new Field("rows", new ArrayType(inner, 3)), new Field("f", S(Scalar.Fixed32)), new Field("v", new VecType(Scalar.Fixed, 2)), new Field("end", S(Scalar.U8))));
        foreach (var d in new[] { tailed, rows, Slice.Shape, Slice.ShapeWithSpin, Slice.WorldBlock }) {
            Assert.Equal("accept", Name(OpenLayout(d.Encode(), out var from, out var view)), $"{d.Root} opens");
            using var block = new Room(d.Size);
            var (taken, refused) = (0, 0);
            for (var at = 0; at < d.Size; at++) {
                foreach (var value in new byte[] { 0, 1, 2, 0x7F, 0x80, 0xFF }) {
                    block.Span.Clear();
                    block.Span[at] = value;
                    var want = Told(() => Restore.Check(d, block.Span)) == "accept";
                    Assert.Equal(want, (Call("Layouts", "holds", view, block) & 1) == 1, $"whether {d.Root} may have {value} at byte {at} of {d.Size}");
                    (taken, refused) = (taken + (want ? 1 : 0), refused + (want ? 0 : 1));
                }
            }
            Assert.True(taken >= d.Size && (refused > 0 || d == Slice.WorldBlock), $"{d.Root}: {taken} taken and {refused} refused");
            from.Dispose();
            view.Dispose();
        }
        Assert.True(tailed.Size - tailed.Locate("last").Offset > 1 && rows.Size - rows.Locate("end").Offset > 1, "both have padding after their last field");
    }

    // ---- inputs

    /// <summary>A plan, opened, with its seats' layouts: what a TickInput is checked against.</summary>
    sealed class Seated : IDisposable {
        readonly List<Room> rooms = [];
        public Room Kit { get; }
        public Seated(Plan plan) {
            Assert.Equal("accept", Name(OpenPlan(plan.Encode(), out var from, out var kit)), "the plan opens");
            Kit = kit;
            rooms.AddRange([from, kit]);
            for (var i = 0; i < plan.Seats.Count; i++) {
                Assert.Equal("accept", Name(OpenLayout(Plans.Layouts(plan.Seats[i].Layout).Encode(), out var bytes, out var view)), "the seat's layout opens");
                rooms.AddRange([bytes, view]);
                Assert.Equal("accept", Name(Call("Plans", "dress", kit, i, view, (long)Call("Layouts", "extent", view)) & uint.MaxValue), "the seat's command fits");
            }
        }
        public void Dispose() => rooms.ForEach(r => r.Dispose());
    }

    /// <summary>The input vectors that need no port, then damaged inputs, against the C# reader and its checks.</summary>
    [Law("node/inputs")]
    public static void Inputs() {
        using var slice = new Seated(Plans.Slice);
        string Both(byte[] b) => Told(() => TickInput.Decode(b).Check(Plans.Slice, Plans.Layouts));
        string Ours(byte[] b, bool planned) {
            using var from = new Room(b);
            return Name(Call("Inputs", "check", from, b.Length, 0, planned ? (long)slice.Kit : 0));
        }
        var read = 0;
        foreach (var v in VectorFiles.All.Where(v => v.Dir == "input")) {
            var plan = v.Inputs.FirstOrDefault(i => i.Key == "in.plan").Value;
            if (plan is null || plan.StartsWith("slice", StringComparison.Ordinal)) {
                Assert.Equal(Expected(v), Ours(v.Bytes, plan is not null), $"input/{v.Name}");
                read++;
            } else {
                Assert.Equal("INP06", Ours(v.Bytes, true), $"input/{v.Name}: a record for a port the slice has not");
            }
        }
        Assert.True(read >= 11, $"{read} input vectors need no port");
        var rng = new Random(4);
        var good = VectorFiles.All.Where(v => v.Dir == "input" && v.Expect == "accept").Select(v => v.Bytes).ToList();
        var taken = 0;
        for (var i = 0; i < 20_000; i++) {
            var b = (byte[])good[i % good.Count].Clone();
            for (var k = rng.Next(1, 3); k > 0; k--) {
                b[rng.Next(b.Length)] = rng.Next(2) == 0 ? (byte)rng.Next(4) : (byte)rng.Next(256);
            }
            if (rng.Next(6) == 0) {
                b = b[..rng.Next(b.Length)];
            }
            var (want, got) = (Both(b), Ours(b, true));
            Assert.True((want == "accept") == (got == "accept"), $"damaged input {Convert.ToHexString(b)}: the C# reader says {want}, the node's {got}");
            taken += want == "accept" ? 1 : 0;
        }
        Assert.True(taken > 500, $"{taken} damaged inputs were still inputs");
    }

    /// <summary>Sealing: the authority's bytes are TickInput's canonical ones, and applying them sets each seat and clears the rest.</summary>
    [Law("node/seals")]
    public static void Seals() {
        using var slice = new Seated(Plans.Slice);
        using var plan = new Room(Plans.Constant.Hash.Bytes);
        using var output = new Room(256);
        using var ring = new Room((int)Call("Devices", "room"));
        using var pads = new Room(48);
        Call("Devices", "open", ring);
        using var arena = new Room(4096);
        var rng = new Random(5);
        for (var t = 1; t <= 400; t++) {
            var (x, y, buttons) = ((short)rng.Next(short.MinValue, short.MaxValue + 1), rng.Next(3) == 0 ? (short)0 : short.MinValue, (ushort)(rng.Next(2) * rng.Next(65536)));
            if (rng.Next(4) == 0) {
                (x, y, buttons) = (0, 0, 0);
            }
            // Seat 0's pad is the first heard from; another pad, its right stick, a window and a repeated button say nothing to it.
            Assert.True(DeviceRing.Put(ring, 1, 0, 7, x) && DeviceRing.Put(ring, 1, 1, 7, y) && DeviceRing.Put(ring, 1, 0, 9, 5) && DeviceRing.Put(ring, 1, 3, 7, 6)
                && DeviceRing.Put(ring, 7, 1, 0, 800 << 16) && DeviceRing.Put(ring, 2, 0x13F + 1, 7, 1), "the events go in");
            for (var k = 0; k < 16; k++) {
                DeviceRing.Put(ring, 2, 0x130 + k, 7, (buttons >> k) & 1);
                DeviceRing.Put(ring, 2, 0x130 + k, 7, 2);
            }
            Call("Devices", "take", ring, pads);
            var switched = rng.Next(5) == 0;
            var list = (long)Call("Inputs", "begin", output, t, switched ? plan : 0);
            var end = (long)Call("Devices", "commands", pads, slice.Kit, list);
            var length = (int)Call("Inputs", "finish", output, end);
            var bytes = new byte[6];
            BinaryPrimitives.WriteInt16LittleEndian(bytes, Math.Max(x, (short)-32767));
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2), Math.Max(y, (short)-32767));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), buttons);
            var want = new TickInput((ulong)t, switched ? Plans.Constant.Hash : null, Seq<Route>.Empty, bytes.All(b => b == 0) ? [] : new[] { new Command(0, bytes) }, Seq<Sample>.Empty, Seq<Event>.Empty, Seq<Ack>.Empty);
            Assert.Bytes(want.Encode(), output.Span[..length].ToArray(), $"tick {t}: the sealed input");
            Assert.Equal("accept", Name(Call("Inputs", "check", output, length, t, slice.Kit)), $"tick {t}: it checks");
            Assert.Equal("INP11", Name(Call("Inputs", "check", output, length, t + 1, slice.Kit)), "and for no other tick");
            Call("Inputs", "apply", output, slice.Kit, arena);
            Assert.Bytes(bytes, arena.Span[..6].ToArray(), $"tick {t}: the seat");
        }
        var put = Enumerable.Range(0, 1100).Count(i => DeviceRing.Put(ring, 1, 0, 7, i));
        Assert.Equal(1024, put, "a ring full of events takes no more");
        Call("Devices", "take", ring, pads);
        Assert.True(DeviceRing.Put(ring, 1, 0, 7, 0) && *(ushort*)pads.At == 1023, "until the node has read them, in order");
    }

    [Law("node/recordings")]
    public static void Recordings() {
        using var slice = new Seated(Plans.Slice);
        using var world = new Room(Slice.World.Bytes);
        using var other = new Room(Plans.Slice.Hash.Bytes);
        foreach (var v in VectorFiles.All.Where(v => v.Dir == "recording")) {
            using var from = new Room(v.Bytes);
            Assert.Equal(Expected(v), Name(Call("Inputs", "recorded", from, v.Bytes.Length, world, slice.Kit)), $"recording/{v.Name}");
            Assert.Equal("NOD04", Name(Call("Inputs", "recorded", from, v.Bytes.Length, other, slice.Kit)), $"recording/{v.Name}, made in another world");
        }
    }

    // ---- migrations

    /// <summary>Random programs of every op but an authored migrate, against the reference interpreter: the same arena, or the same refusal.</summary>
    [Law("node/migrations")]
    public static void Migrations() {
        var rng = new Random(6);
        using var world = new Room(Slice.World.Bytes);
        using var origin = new Room(Plans.Slice.ArenaDigest.Bytes);
        using var reason = new Room(256);
        using var env = new Room(32);
        var refused = 0;
        uint At(int most) => (uint)rng.Next(most);
        for (var i = 0; i < 1500; i++) {
            var before = new byte[4096];
            for (var k = rng.Next(40); k > 0; k--) {
                before[rng.Next(256)] = (byte)rng.Next(256);
            }
            var ops = Enumerable.Range(0, rng.Next(1, 8)).Select(_ => {
                var (narrow, wide) = new (byte, byte)[] { (1, 2), (1, 4), (1, 8), (2, 4), (2, 8), (4, 8) }[rng.Next(6)];
                return (MigrationOp)(rng.Next(6) switch {
                    0 => new MigrationOp.CopyBytes(At(300), At(300), At(100)),
                    1 or 2 => new MigrationOp.Extend(rng.Next(2) == 0, At(200), At(200), At(12), narrow, wide),
                    3 => new MigrationOp.Shrink(8 * At(20), 70, At(70)),
                    4 => new MigrationOp.NullHandles(8 * At(20), At(6), 8 + (4 * At(3)), At(1 << 30)),
                    _ => new MigrationOp.Seed(8 * At(20), "shape", $"rng{At(5)}"),
                });
            }).ToArray();
            var next = Plans.Spin with { Migrations = new[] { new MigrationEntry(Plans.Slice.ArenaDigest, ops) } };
            Assert.Equal("accept", Name(OpenPlan(next.Encode(), out var from, out var kit)), "the plan opens");
            var program = (long)Call("Plans", "migration_of", kit, origin);
            Assert.True(program != 0, "the plan has the program");
            var length = (long)Call("Plans", "after", kit, program);
            Assert.Equal("accept", Name(Call("Migrations", "reads", program, length, 4096)), "its reads are in the arena");
            using var old = new Room(before);
            using var made = new Room(Arena.Defaults(next, Plans.Layouts));
            (*(ulong*)env.At, *(long*)(env.At + 8), *(long*)(env.At + 16)) = (9, world, reason);
            var code = Name(Call("Migrations", "run", program, length, old, made, kit, env));
            byte[]? want = null;
            var told = "";
            try {
                want = Arena.Migrate(ops, before, next, Plans.Layouts, Slice.World, 9);
            } catch (Refusal r) {
                told = r.Text;
            }
            if (want is null) {
                refused++;
                var said = Encoding.ASCII.GetString(reason.At, (int)*(uint*)(env.At + 24));
                Assert.Equal("PLN20", code, told);
                Assert.True(told.Contains($": {said}; the running plan continues", StringComparison.Ordinal), $"'{said}' is the reason in '{told}'");
            } else {
                Assert.Equal("accept", code, "the program runs");
                Assert.Bytes(want, made.Span.ToArray(), $"program {i}: {string.Join(", ", ops.Select(o => o.ToString()))}");
            }
            Assert.Bytes(before, old.Span.ToArray(), "the old arena is as it was");
            from.Dispose();
            kit.Dispose();
        }
        Assert.True(refused > 50, $"{refused} programs met a live slot");
        Assert.Equal("accept", Name(OpenPlan(Plans.Spin.Encode(), out var bytes, out var spin)), "slice-spin opens");
        var real = (long)Call("Plans", "migration_of", spin, origin);
        Assert.Equal("PLN11", Name(Call("Migrations", "reads", real, (long)Call("Plans", "after", spin, real), 90)), "a predecessor too small for the program's reads");
        Assert.Equal(0UL, Call("Plans", "migration_of", spin, world), "no program from an arena the plan does not know");
        bytes.Dispose();
        spin.Dispose();
    }

    /// <summary>A handle to a slot the new pool has not is set to none, and one to its last slot stays (spec/plan.md §6).</summary>
    [Law("node/handles-at-the-limit")]
    public static void HandlesAtTheLimit() {
        const uint Limit = 70;
        uint[] slots = [0, 1, Limit - 1, Limit, Limit + 1, uint.MaxValue];
        var before = new byte[4096];
        for (var i = 0; i < slots.Length; i++) {
            BitConverter.TryWriteBytes(before.AsSpan(8 * i), slots[i]);
            BitConverter.TryWriteBytes(before.AsSpan((8 * i) + 4), 5 + i);  // its generation
        }
        var ops = new MigrationOp[] { new MigrationOp.CopyBytes(0, 64, (uint)(8 * slots.Length)), new MigrationOp.NullHandles(64, (uint)slots.Length, 8, Limit) };
        var next = Plans.Spin with { Migrations = new[] { new MigrationEntry(Plans.Slice.ArenaDigest, ops) } };
        Assert.Equal("accept", Name(OpenPlan(next.Encode(), out var from, out var kit)), "the plan opens");
        using var world = new Room(Slice.World.Bytes);
        using var origin = new Room(Plans.Slice.ArenaDigest.Bytes);
        using var reason = new Room(256);
        using var env = new Room(32);
        (*(ulong*)env.At, *(long*)(env.At + 8), *(long*)(env.At + 16)) = (9, world, reason);
        var program = (long)Call("Plans", "migration_of", kit, origin);
        using var old = new Room(before);
        using var made = new Room(Arena.Defaults(next, Plans.Layouts));
        Assert.Equal("accept", Name(Call("Migrations", "run", program, (long)Call("Plans", "after", kit, program), old, made, kit, env)), "the program runs");
        Assert.Bytes(Arena.Migrate(ops, before, next, Plans.Layouts, Slice.World, 9), made.Span.ToArray(), "the arena, by the C# evaluator");
        var kept = string.Join(' ', slots.Select((_, i) => BitConverter.ToUInt64(made.Span[(64 + (8 * i))..]) == 0 ? "none" : $"{BitConverter.ToUInt32(made.Span[(64 + (8 * i))..])}"));
        Assert.Equal("0 1 69 none none none", kept, $"the handles to slots {string.Join(' ', slots)} of a pool of {Limit}");
        from.Dispose();
        kit.Dispose();
    }

    // ---- presents

    /// <summary>A region written and read by one thread: the slots' bytes by the C# reader, pins respected, the word that names the newest.</summary>
    [Law("node/presents")]
    public static void Presents() {
        foreach (var size in new[] { 0, 5, 16, 200 }) {
            Assert.Equal(((ulong)PresentSlot.Stride(size), (ulong)PresentSlot.Region(size)), (Call("Presents", "stride", size), Call("Presents", "room", size)), $"a region for {size} bytes");
        }
        const int P = 16;
        using var region = new Room(PresentSlot.Region(P));
        using var schema = new Room(Plans.Slice.PresentSchema.Bytes);
        Assert.Equal(0UL, Call("Presents", "pin", region, P), "nothing is published");
        void Publish(ulong t, bool expected = true) {
            var slot = (long)Call("Presents", "open", region, P);
            Assert.Equal(expected, slot != 0, $"tick {t} finds a slot");
            if (slot != 0) {
                new Span<byte>((byte*)Call("Presents", "before", slot), P).Fill((byte)(t - 1));
                new Span<byte>((byte*)Call("Presents", "after", slot, P), P).Fill((byte)t);
                Call("Presents", "publish", region, slot, P, (long)t, schema, 1);
            }
        }
        PresentSlot Read(long slot) => PresentSlot.Decode(new Span<byte>((void*)slot, PresentSlot.Size(P)), P);
        for (var t = 1UL; t <= 10; t++) {
            Publish(t);
            var pinned = (long)Call("Presents", "pin", region, P);
            var slot = Read(pinned);
            Assert.Equal((t, t, 1u, 1u, Plans.Slice.PresentSchema), (slot.Publication, slot.Tick, slot.Pins, slot.Flags, slot.Schema), $"the slot of tick {t}");
            Assert.True(slot.Previous.All(b => b == t - 1) && slot.Current.All(b => b == t), "both halves");
            Assert.Equal((PresentSlot.Latest(t, (int)((pinned - region - 64) / PresentSlot.Stride(P))), t), (*(ulong*)region.At, Call("Presents", "tick_of", pinned)), "the word that names it");
            Call("Presents", "unpin", pinned);
            Assert.Equal(0u, Read(pinned).Pins, "and its pin is given back");
        }
        // A reader that never lets go keeps its slot's bytes while ticks go on; a second one stops publication, not the tick.
        var held = (long)Call("Presents", "pin", region, P);
        for (var t = 11UL; t <= 20; t++) {
            Publish(t);
            Assert.Equal((10UL, (byte)10), (Read(held).Tick, Read(held).Current[0]), $"the held slot at tick {t}");
        }
        var second = (long)Call("Presents", "pin", region, P);
        Publish(21);
        Publish(22, false);
        var newest = (long)Call("Presents", "pin", region, P);
        Assert.Equal(21UL, Call("Presents", "tick_of", newest), "the newest is still the last published");
        Call("Presents", "unpin", newest);
        Call("Presents", "unpin", held);
        Publish(23);
        Assert.Equal((20UL, 23UL), (Read(second).Tick, Read(held).Tick), "the second reader's slot stays; the first's is used again");
    }
}
