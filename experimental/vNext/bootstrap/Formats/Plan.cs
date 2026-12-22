using System.Text;

namespace Puck.Formats;

public enum PlanKind : uint { World = 1, Node = 2 }
/// <summary>Identifies the target OS for a node plan. World plans use <see cref="Any"/> (0).</summary>
public enum PlanOs : uint { Any = 0, Windows = 1, Linux = 2 }

/// <summary>The instruction sets that a PKM code image can be made for (<c>spec/abi.md</c> §1). Both use the Puck ABI.</summary>
public static class Isa {
    /// <summary>x86-64-v3, which every processor that Puck runs on has.</summary>
    public const uint Low = 1;
    /// <summary>ISA 1 with AVX-512 and the instructions beside it.</summary>
    public const uint Upper = 2;
}

public sealed record CodeSlot(uint Target, uint Ordinal) {
    public const uint Cell = 0xFFFFFFFF;
    /// <summary>Sentinel target for a platform import, resolved to the image's own thunk for the host calling convention.</summary>
    public const uint Platform = 0xFFFFFFFE;
    /// <summary>Sentinel target for the stub's <c>split</c> (<see cref="ImportKind.Split"/>).</summary>
    public const uint Split = 0xFFFFFFFD;
    public static CodeSlot DataCell { get; } = new(Cell, 0);
    public static CodeSlot PlatformThunk { get; } = new(Platform, 0);
    public static CodeSlot Splits { get; } = new(Split, 0);
    /// <summary>Whether the slot names an export of another code entry.</summary>
    public bool Binds => Target < Split;
}

/// <summary>Maps one code entry to its images, sorted by instruction set, and the binding slots that they share.</summary>
/// <remarks>The image for <see cref="Isa.Low"/> is always there. One for <see cref="Isa.Upper"/> stands beside it only where its code differs.</remarks>
public sealed record CodeEntry(Seq<IsaImage> Images, Seq<CodeSlot> Slots) {
    public CodeEntry(Digest low, Seq<CodeSlot> slots) : this(new[] { new IsaImage(Isa.Low, low) }, slots) { }
    public CodeEntry(Digest low, Digest upper, Seq<CodeSlot> slots) : this(low == upper ? new[] { new IsaImage(Isa.Low, low) } : new[] { new IsaImage(Isa.Low, low), new IsaImage(Isa.Upper, upper) }, slots) { }
    /// <summary>The image that every processor can run.</summary>
    public Digest Image => For(Isa.Low);
    /// <summary>The image that a processor with <paramref name="isa"/> runs.</summary>
    public Digest For(uint isa) => Images.Last(i => i.Isa <= isa).Image;
}

public sealed record IsaImage(uint Isa, Digest Image);

/// <summary>Pairs a GPU code target (<c>1</c> is SPIR-V 1.6 for Vulkan 1.3) with its frame program digest.</summary>
public sealed record TargetProgram(uint Target, Digest Program) {
    public const uint SpirV = 1;
}

public sealed record Block(string Key, Seq<string> Was, Digest Layout, uint Offset, uint Size, uint Code, uint Tick, uint Migrate, Seq<uint> Inputs) {
    public const uint None = 0xFFFFFFFF;
}

public sealed record Copy(uint From, uint To, uint Length);
/// <summary>A place in <c>_world</c> for what the devices of players give (<c>spec/input.md §7</c>).</summary>
/// <param name="Places">Number of optional records, or 0 for one that is always there.</param>
/// <param name="Record">Layout of the record that one player gives.</param>
/// <param name="Players">Offset in <c>_world</c> of a <c>u64</c> for each place, which says who has it.</param>
/// <param name="From">Index of the answer whose askers bring their players here, or <see cref="Block.None"/>.</param>
/// <param name="Taken">Offset in the optional answer of the byte that is zero if the player stays with the asker: the <c>bool</c>, or the tag of the optional value.</param>
public sealed record Seat(string Key, Digest Layout, uint Offset, uint Places, Digest Record, uint Players, uint From, uint Taken) {
    public uint Count => Math.Max(Places, 1);
}
/// <summary>Reads the export <paramref name="Source"/> of another world into an optional record of <paramref name="Size"/> bytes.</summary>
public sealed record Port(string Key, Digest Layout, uint Offset, uint Size, string Source) {
    /// <summary>Returns the end, from the port's offset, of its optional record of this size and alignment (<c>spec/input.md §5</c>).</summary>
    public static long End(int size, int align) => Measure.Round(40, align) + (align + size <= 8 ? (long)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)(align + size)) : Measure.Round(align + size, Math.Max(8, align)));
}
public sealed record PlanExport(string Key, Digest Layout, uint Offset, uint Size);
/// <summary>Asks another world to run the function that it exports as <paramref name="Source"/> (<c>spec/input.md §5</c>).</summary>
/// <param name="Offset">Offset in <c>_world</c> of the bound world's id. The records of the places follow after 32 bytes.</param>
/// <param name="Places">Number of places, each with a record of its own question.</param>
/// <param name="Stride">Bytes from one record to the next.</param>
/// <param name="QuestionAt">Offset in the record of the optional question.</param>
/// <param name="AnswerAt">Offset in the record of the optional answer.</param>
/// <param name="New">Whether each question starts a world of its own, which ends with the answer.</param>
/// <param name="KeyAt">Offset in the optional question of the key of the world that it goes to.</param>
/// <param name="KeyBytes">Size of that key, or 0 if the family has one world, or one for each question.</param>
public sealed record Ask(string Key, Digest Question, Digest Answer, uint Offset, uint Places, uint Stride, uint QuestionAt, uint AnswerAt, bool New, uint KeyAt, uint KeyBytes, string Source) {
    /// <summary>Whether questions start worlds, so that the family's own world only gives them their plan.</summary>
    public bool Begins => New || KeyBytes > 0;
    /// <summary>The family that the port names.</summary>
    public string Family => Source.Split('.')[0];
    /// <summary>Offset of an ask's first record after the bound world's id. Each record begins with the ticks <c>asked</c> and <c>answered</c>, and then <c>waits</c>.</summary>
    public const uint RecordAt = 32, AskedAt = 0, AnsweredAt = 8, WaitsAt = 16;
}
/// <summary>A function that other worlds ask, with one row in <c>_world</c> for each asker: a place of another world's port (<c>spec/input.md §5</c>).</summary>
/// <param name="Block">Block of the module instance whose state the function takes.</param>
/// <param name="Ordinal">Export ordinal of the entry that runs the function on a question (<c>spec/abi.md §1</c>).</param>
/// <param name="Askers">Number of rows.</param>
/// <param name="Later">Whether a script answers, once it returns. It takes one question at a time.</param>
public sealed record Answer(string Key, Digest Question, Digest Reply, uint Block, uint Ordinal, uint Askers, bool Later, uint Offset, uint Stride, uint AnswerAt) {
    /// <summary>Offsets in a row, after the asking world's id, of the number of the question that was decided last and of the place that asks, and the first offset that the answer can have.</summary>
    public const uint DecidedAt = 32, PlaceAt = 40, AnswerFrom = 44;
    /// <summary>In a row of a script, whether it runs for the question decided last.</summary>
    public const uint RunsAt = 44;
    public const string Runs = "runs", Gives = "answer";
    /// <summary>Most askers of all functions of a world, and most places of all its asks, because a <see cref="TickInput"/> counts its lists in 16 bits.</summary>
    public const uint Most = ushort.MaxValue;
}
public sealed record MigrationEntry(Digest From, Seq<byte> Program) {
    /// <summary>Marks a block that ran this migration or began afterwards. The marker names no source arena and contains no operations.</summary>
    public static MigrationEntry Done(string block, string migrate) => new(Hash.Tagged("puck.migrated.v1", new ByteWriter().Str(block).Bytes(Encoding.UTF8.GetBytes(migrate)).ToArray()), MigrationProgram.Empty);
}

/// <summary>Defines declared tick and frame time limits (in nanoseconds) for a device profile.</summary>
public sealed record TimeTarget(string Profile, ulong TickNs, ulong FrameNs);

/// <summary>Stores declared resource limits and composer-computed requirements for a plan.</summary>
public sealed record Budget(ulong CpuDeclared, ulong CpuNeed, ulong GpuDeclared, ulong GpuNeed, ulong FrameOps, ulong StackBytes, ulong BakeDeclared, Seq<TimeTarget> Targets) {
    public uint MaxWorlds { get; init; }
    public uint MaxRetiring { get; init; }
    public Seq<NodePool> Pools { get; init; } = Seq<NodePool>.Empty;
}

/// <summary>Describes a node memory pool reserved in full at startup.</summary>
public sealed record NodePool(string Name, ulong Bytes);

/// <summary>Represents a world or node execution plan.</summary>
public sealed record Plan(
    PlanKind Kind,
    PlanOs Os,
    string Family,
    uint Rate,
    uint ArenaSize,
    uint EntryBlock,
    uint RunOrdinal,
    Seq<CodeEntry> Code,
    Seq<Block> Blocks,
    Seq<uint> Schedule,
    Seq<Copy> PrevCopies,
    Seq<Seat> Seats,
    Seq<Port> Ports,
    Seq<PlanExport> Exports,
    Seq<MigrationEntry> Migrations,
    uint PresentSize,
    Seq<Copy> PresentFields,
    Seq<TargetProgram> FramePrograms,
    Budget Budget) {
    /// <summary>Gets the functions of other worlds that this world asks, sorted by key.</summary>
    public Seq<Ask> Asks { get; init; } = Seq<Ask>.Empty;
    /// <summary>Gets the functions that other worlds ask of this one, sorted by key.</summary>
    public Seq<Answer> Answers { get; init; } = Seq<Answer>.Empty;
    /// <summary>Gets for how many seconds of play a world with a key runs on after the last question to it, or 0 for a world without one.</summary>
    public uint Rest { get; init; }
    /// <summary>Gets the plan that this one was composed against, or <see cref="Digest.Zero"/>. A world that slept through several edits goes from one to the next.</summary>
    public Digest Before { get; init; } = Digest.Zero;
    /// <summary>Gets the SPIR-V frame program digest, or <see cref="Digest.Zero"/> if the world has no frame.</summary>
    public Digest FrameProgram => FramePrograms.FirstOrDefault(p => p.Target == TargetProgram.SpirV)?.Program ?? Digest.Zero;
    public static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x50, 0x4C, 0x4E, 0x01];

    public byte[] Encode() {
        var sim = SimSection();
        var present = PresentSection();
        var budget = BudgetSection();
        return new ByteWriter().Bytes(Magic).U32((uint)Kind).U32((uint)Os).U32(sim.Length).U32(present.Length).U32(budget.Length).U32(0)
            .Bytes(sim).Bytes(present).Bytes(budget).ToArray();
    }

    public Digest Hash => Digest.Of(Encode());

    public Digest SimPlan => Formats.Hash.Tagged("puck.simplan.v1", new ByteWriter().U32((uint)Kind).U32((uint)Os).Bytes(SimSection()).ToArray());

    public Digest PresentSchema => Formats.Hash.Tagged("puck.present.v1", PresentSection());

    /// <summary>
    /// Returns the migration program from arena digest <paramref name="from"/>, or <see langword="null"/> if the arena layout is unchanged.
    /// </summary>
    /// <remarks>Throws <c>PLN10</c> if the arena changes and no migration entry matches <paramref name="from"/>.</remarks>
    public Seq<byte>? MigrationFrom(Digest from) {
        if (from == ArenaDigest) {
            return null;
        }
        var m = Migrations.FirstOrDefault(x => x.From == from);
        Require.That(m is not null, "PLN10", $"No migration found from arena digest {from}. Compose the plan against the running plan.");
        return m!.Program;
    }

    public Digest ArenaDigest {
        get {
            var w = new ByteWriter().U32(ArenaSize).U32(Blocks.Count);
            foreach (var b in Blocks) {
                w.Str(b.Key).D(b.Layout).U32(b.Offset).U32(b.Size);
            }
            return Formats.Hash.Tagged("puck.arena.v1", w.ToArray());
        }
    }

    byte[] SimSection() {
        var w = new ByteWriter().Str(Family).U32(Rate).U32(ArenaSize).U32(EntryBlock).U32(RunOrdinal);
        w.U32(Code.Count);
        foreach (var c in Code) {
            w.U32(c.Images.Count);
            foreach (var i in c.Images) {
                w.U32(i.Isa).D(i.Image);
            }
            w.U32(c.Slots.Count);
            foreach (var s in c.Slots) {
                w.U32(s.Target).U32(s.Ordinal);
            }
        }
        w.U32(Blocks.Count);
        foreach (var b in Blocks) {
            w.Str(b.Key).U16(b.Was.Count);
            foreach (var was in b.Was) {
                w.Str(was);
            }
            w.D(b.Layout).U32(b.Offset).U32(b.Size).U32(b.Code).U32(b.Tick).U32(b.Migrate);
            w.U32(b.Inputs.Count);
            foreach (var i in b.Inputs) {
                w.U32(i);
            }
        }
        w.U32(Schedule.Count);
        foreach (var s in Schedule) {
            w.U32(s);
        }
        Copies(w, PrevCopies);
        w.U32(Seats.Count);
        foreach (var s in Seats) {
            w.Str(s.Key).D(s.Layout).U32(s.Offset).U32(s.Places).D(s.Record).U32(s.Players).U32(s.From).U32(s.Taken);
        }
        w.U32(Ports.Count);
        foreach (var p in Ports) {
            w.Str(p.Key).D(p.Layout).U32(p.Offset).U32(p.Size).Str(p.Source);
        }
        w.U32(Exports.Count);
        foreach (var e in Exports) {
            w.Str(e.Key).D(e.Layout).U32(e.Offset).U32(e.Size);
        }
        w.U32(Asks.Count);
        foreach (var a in Asks) {
            w.Str(a.Key).D(a.Question).D(a.Answer).U32(a.Offset).U32(a.Places).U32(a.Stride).U32(a.QuestionAt).U32(a.AnswerAt).U16(a.New ? 1 : 0).U32(a.KeyAt).U32(a.KeyBytes).Str(a.Source);
        }
        w.U32(Answers.Count);
        foreach (var a in Answers) {
            w.Str(a.Key).D(a.Question).D(a.Reply).U32(a.Block).U32(a.Ordinal).U16((int)a.Askers).U16(a.Later ? 1 : 0).U32(a.Offset).U32(a.Stride).U32(a.AnswerAt);
        }
        w.U32(Rest).D(Before).U32(Migrations.Count);
        foreach (var m in Migrations) {
            w.D(m.From);
            w.Bytes(m.Program.ToArray());
        }
        return w.ToArray();
    }

    byte[] PresentSection() {
        var w = new ByteWriter().U32(PresentSize);
        Copies(w, PresentFields);
        w.U32(FramePrograms.Count);
        foreach (var f in FramePrograms) {
            w.U32(f.Target).D(f.Program);
        }
        return w.ToArray();
    }

    byte[] BudgetSection() {
        var b = Budget;
        var w = new ByteWriter().U64(b.CpuDeclared).U64(b.CpuNeed).U64(b.GpuDeclared).U64(b.GpuNeed)
            .U64(b.FrameOps).U64(b.StackBytes).U64(b.BakeDeclared).U32(b.Targets.Count);
        foreach (var t in b.Targets) {
            w.Str(t.Profile).U64(t.TickNs).U64(t.FrameNs);
        }
        w.U32(b.MaxWorlds).U32(b.MaxRetiring).U32(b.Pools.Count);
        foreach (var p in b.Pools) {
            w.Str(p.Name).U64(p.Bytes);
        }
        return w.ToArray();
    }

    static void Copies(ByteWriter w, Seq<Copy> copies) {
        w.U32(copies.Count);
        foreach (var c in copies) {
            w.U32(c.From).U32(c.To).U32(c.Length);
        }
    }

    public static Plan Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "PLN01", "plan");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "PLN02", "Plan header magic is not `PUCKPLN` version 1. Rebuild or fetch a compatible plan.");
        r.Position = 8;
        var kind = r.U32("kind");
        var os = r.U32("os");
        var ok = (kind == 1 && os == 0) || (kind == 2 && os is 1 or 2);
        Require.That(ok, "PLN03", $"Invalid plan kind {kind} and OS {os}; expected (kind 1, os 0) for a world or (kind 2, os 1 or 2) for a node. Compose the plan again.");
        var simSize = r.U32("sim section size");
        var presentSize = r.U32("present section size");
        var budgetSize = r.U32("budget section size");
        r.Zeros(4, "header bytes 28..32", "PLN99");
        Require.That((long)32 + simSize + presentSize + budgetSize <= bytes.Length, "PLN01", $"Plan sections ({simSize} + {presentSize} + {budgetSize} bytes after the 32-byte header) exceed total size of {bytes.Length} {(bytes.Length == 1 ? "byte" : "bytes")}. Fetch the plan again by content digest.");
        var family = r.Str("family", "PLN99");
        var rate = r.U32("rate");
        Require.That(rate > 0 && 50400 % rate == 0, "PLN04", $"Tick rate `{rate}` must be a positive divisor of `50400` Hz");
        var arena = r.U32("arena size");
        var entry = r.U32("entry block");
        var run = r.U32("run ordinal");
        var code = new List<CodeEntry>();
        var nCode = Count(ref r, "code table");
        for (var i = 0; i < nCode; i++) {
            var images = new List<IsaImage>();
            var ni = Count(ref r, "code images");
            for (var k = 0; k < ni; k++) {
                images.Add(new IsaImage(r.U32("image isa"), r.D("code image")));
            }
            var slots = new List<CodeSlot>();
            var m = Count(ref r, "slots");
            for (var k = 0; k < m; k++) {
                slots.Add(new CodeSlot(r.U32("slot target"), r.U32("slot ordinal")));
            }
            code.Add(new CodeEntry(images.ToArray(), slots.ToArray()));
        }
        var blocks = new List<Block>();
        var nBlocks = Count(ref r, "blocks");
        for (var i = 0; i < nBlocks; i++) {
            var key = r.Str("block key", "PLN99");
            var wasN = r.U16("was count");
            var was = new List<string>();
            for (var k = 0; k < wasN; k++) {
                was.Add(r.Str("block was", "PLN99"));
            }
            var layout = r.D("block layout");
            var off = r.U32("block offset");
            var size = r.U32("block size");
            var c = r.U32("block code");
            var tick = r.U32("block tick");
            var mig = r.U32("block migrate");
            blocks.Add(new Block(key, was.ToArray(), layout, off, size, c, tick, mig, U32s(ref r, "inputs")));
        }
        var schedule = U32s(ref r, "schedule");
        var prev = ReadCopies(ref r, "prev copies");
        var seats = new List<Seat>();
        var nSeats = Count(ref r, "seats");
        for (var i = 0; i < nSeats; i++) {
            seats.Add(new Seat(r.Str("seat key", "PLN99"), r.D("seat layout"), r.U32("seat offset"), r.U32("seat places"), r.D("seat record"), r.U32("seat players"), r.U32("seat function"), r.U32("seat taken")));
        }
        var ports = new List<Port>();
        var nPorts = Count(ref r, "ports");
        for (var i = 0; i < nPorts; i++) {
            ports.Add(new Port(r.Str("port key", "PLN99"), r.D("port layout"), r.U32("port offset"), r.U32("port size"), r.Str("port source", "PLN99")));
        }
        var exports = new List<PlanExport>();
        var nExports = Count(ref r, "exports");
        for (var i = 0; i < nExports; i++) {
            exports.Add(new PlanExport(r.Str("export key", "PLN99"), r.D("export layout"), r.U32("export offset"), r.U32("export size")));
        }
        var asks = new Ask[Count(ref r, "asks")];
        for (var i = 0; i < asks.Length; i++) {
            asks[i] = new Ask(r.Str("ask key", "PLN99"), r.D("question layout"), r.D("answer layout"), r.U32("ask offset"), r.U32("ask places"), r.U32("ask stride"), r.U32("question offset"), r.U32("answer offset"), Flag(ref r, "whether an ask starts worlds"), r.U32("key offset"), r.U32("key size"), r.Str("ask source", "PLN99"));
        }
        var answers = new Answer[Count(ref r, "answers")];
        for (var i = 0; i < answers.Length; i++) {
            answers[i] = new Answer(r.Str("answer key", "PLN99"), r.D("question layout"), r.D("answer layout"), r.U32("answer block"), r.U32("answer ordinal"), r.U16("askers"), Flag(ref r, "whether an answer comes later"), r.U32("answer rows"), r.U32("answer row stride"), r.U32("answer offset"));
        }
        var migrations = new List<MigrationEntry>();
        var rest = r.U32("rest");
        var before = r.D("plan before");
        var nMig = Count(ref r, "migrations");
        for (var i = 0; i < nMig; i++) {
            var from = r.D("migration from");
            migrations.Add(new MigrationEntry(from, MigrationProgram.Read(ref r, arena, blocks.ToArray())));
        }
        Require.That(r.Position == 32 + simSize, "PLN99", $"Simulation section ended at byte {r.Position}, expected {32 + simSize}. Compose the plan again.");
        var pSize = r.U32("present size");
        var fields = ReadCopies(ref r, "present fields");
        var frames = new List<TargetProgram>();
        var nf = Count(ref r, "frame programs");
        for (var k = 0; k < nf; k++) {
            frames.Add(new TargetProgram(r.U32("gpu target"), r.D("frame program")));
        }
        Require.That(r.Position == 32 + simSize + presentSize, "PLN99", $"Present section ended at byte {r.Position}, expected {32 + simSize + presentSize}. Compose the plan again.");
        var budget = new Budget(r.U64("cpu declared"), r.U64("cpu need"), r.U64("gpu declared"), r.U64("gpu need"), r.U64("frame ops"), r.U64("stack bytes"), r.U64("bake declared"), ReadTargets(ref r)) {
            MaxWorlds = r.U32("max worlds"),
            MaxRetiring = r.U32("max retiring"),
            Pools = ReadPools(ref r),
        };
        r.End("PLN99");
        var plan = new Plan((PlanKind)kind, (PlanOs)os, family, rate, arena, entry, run, code.ToArray(), blocks.ToArray(), schedule, prev,
            seats.ToArray(), ports.ToArray(), exports.ToArray(), migrations.ToArray(), pSize, fields, frames.ToArray(), budget) { Asks = asks, Answers = answers, Rest = rest, Before = before };
        plan.Validate();
        var again = plan.Encode();
        if (!again.AsSpan().SequenceEqual(bytes)) {
            var at = 0;
            while (at < again.Length && at < bytes.Length && again[at] == bytes[at]) {
                at++;
            }
            throw new Refusal("PLN99", $"Plan is not in canonical form at byte {at}. Compose the plan again.");
        }
        return plan;
    }

    static Seq<TimeTarget> ReadTargets(ref ByteReader r) {
        var n = Count(ref r, "time targets");
        var list = new List<TimeTarget>();
        for (var i = 0; i < n; i++) {
            list.Add(new TimeTarget(r.Str("profile", "PLN99"), r.U64("tick ns"), r.U64("frame ns")));
        }
        return list.ToArray();
    }

    static Seq<NodePool> ReadPools(ref ByteReader r) {
        var n = Count(ref r, "pools");
        var list = new List<NodePool>();
        for (var i = 0; i < n; i++) {
            list.Add(new NodePool(r.Str("pool name", "PLN99"), r.U64("pool bytes")));
        }
        return list.ToArray();
    }

    static int Count(ref ByteReader r, string what) {
        var n = r.U32($"{what} count");
        Require.That(n <= (uint)r.Remaining, "PLN01", $"Invalid {what} count `{n}` for {r.Remaining} remaining {(r.Remaining == 1 ? "byte" : "bytes")}. Fetch the plan again by content digest.");
        return (int)n;
    }

    static Seq<uint> U32s(ref ByteReader r, string what) {
        var n = Count(ref r, what);
        var list = new uint[n];
        for (var i = 0; i < n; i++) {
            list[i] = r.U32(what);
        }
        return list;
    }

    static bool Flag(ref ByteReader r, string what) {
        var flag = r.U16(what);
        Require.That(flag <= 1, "PLN99", $"Invalid value {flag} for {what}. Compose the plan again.");
        return flag == 1;
    }

    static Seq<Copy> ReadCopies(ref ByteReader r, string what) {
        var n = Count(ref r, what);
        var list = new Copy[n];
        for (var i = 0; i < n; i++) {
            list[i] = new Copy(r.U32(what), r.U32(what), r.U32(what));
        }
        return list;
    }

    /// <summary>Validates structural invariants of the plan (code table, block layout, schedule, ports, exports, sorting, and migrations).</summary>
    public void Validate() {
        Require.That(ArenaSize > 0 && ArenaSize % StateHash.Line == 0, "PLN05", $"Arena size {ArenaSize} {(ArenaSize == 1 ? "byte" : "bytes")} must be a positive multiple of {StateHash.Line} bytes. Compose the plan again.");
        Require.That(Blocks.Count >= 1 && Blocks[0].Key == "_world" && Blocks[0].Code == Block.None &&
            Blocks[0].Offset == 0 && Blocks[0].Tick == Block.None && Blocks[0].Migrate == Block.None,
            "PLN05", "Block 0 must be `_world` at offset 0 with no code, tick, or migrate export. Compose the plan again.");
        Require.That(Kind == PlanKind.World ? EntryBlock == Block.None && RunOrdinal == Block.None
            : EntryBlock < Blocks.Count && Blocks[(int)EntryBlock].Code != Block.None && RunOrdinal != Block.None,
            "PLN03", $"Invalid entry block {EntryBlock} and run ordinal {RunOrdinal} for plan kind `{Kind}`. World plans use 0xffffffff for both; node plans must name a code block and export ordinal. Compose the plan again.");
        ulong end = 0;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in Blocks) {
            foreach (var key in b.Was.Prepend(b.Key))
                Require.That(keys.Add(key), "PLN09", $"Duplicate block key or prior key `{key}`. Give each module instance distinct keys.");
            var fits = b.Offset % 64 == 0 && b.Offset >= end && (ulong)b.Offset + b.Size <= ArenaSize;
            Require.That(fits, "PLN05", $"Block `{b.Key}` at offset {b.Offset} (size {b.Size} {(b.Size == 1 ? "byte" : "bytes")}) must start on a 64-byte boundary at or after the previous end and fit in the {ArenaSize}-byte arena. Compose the plan again.");
            end = (ulong)b.Offset + b.Size;
            if (b.Code != Block.None) {
                Require.That(b.Code < Code.Count, "PLN06", $"Block `{b.Key}` references code entry {b.Code}, which is out of range for {Code.Count} {(Code.Count == 1 ? "entry" : "entries")}. Compose the plan again.");
            }
            foreach (var at in b.Inputs) {
                Require.That(at < ArenaSize, "PLN08", $"Block `{b.Key}` read or write offset {at} is outside the {ArenaSize}-byte arena. Compose the plan again.");
            }
        }
        for (var i = 0; i < Code.Count; i++) {
            var isas = Code[i].Images.Select(x => x.Isa).ToList();
            Require.That(isas is [Isa.Low] or [Isa.Low, Isa.Upper], "PLN06",
                $"Code entry {i} lists ISAs [{string.Join(", ", isas)}]; expected [{Isa.Low}] or [{Isa.Low}, {Isa.Upper}]. Compose the plan again.");
            for (var s = 0; s < Code[i].Slots.Count; s++) {
                var t = Code[i].Slots[s].Target;
                Require.That(!Code[i].Slots[s].Binds || (t < Code.Count && t != i), "PLN06", $"Code entry {i} slot {s} targets invalid entry {t} (out of range or self-reference). Compose the plan again.");
            }
        }
        Acyclic();
        var instances = Enumerable.Range(1, Blocks.Count - 1).Select(i => (uint)i).ToHashSet();
        Require.That(Schedule.Count == instances.Count && Schedule.All(instances.Contains) && Schedule.Distinct().Count() == Schedule.Count, "PLN07",
            $"Schedule [{string.Join(", ", Schedule)}] must list each of the {Blocks.Count - 1} module instances once, numbered from 1. Compose the plan again.");
        // The world block holds seats, ports, and prev shadows. Reads into any other
        // block require its writer instance to have run. Blocks are ordered by arena offset.
        foreach (var index in Schedule) {
            foreach (var read in Blocks[(int)index].Inputs) {
                int lo = 0, hi = Blocks.Count;
                while (lo < hi) {
                    int mid = lo + (hi - lo) / 2;
                    var b = Blocks[mid];
                    if ((ulong)b.Offset + b.Size <= read) lo = mid + 1;
                    else hi = mid;
                }
                Require.That(lo < Blocks.Count && Blocks[lo].Offset <= read, "PLN08",
                    $"Read offset {read} falls in an unallocated arena gap. Bind the read to a field.");
                Require.That(!instances.Contains((uint)lo), "PLN07",
                    $"Schedule reads `{Blocks[lo].Key}` before its writer runs. Compose the plan again, and break same-tick cycles with `prev`.");
            }
            instances.Remove(index);
        }
        var world = Blocks[0];
        foreach (var c in PrevCopies) {
            Require.That((ulong)c.From + c.Length <= ArenaSize && c.To >= world.Offset && (ulong)c.To + c.Length <= (ulong)world.Offset + world.Size, "PLN08", $"Previous-state copy ({c.From} -> {c.To}, {c.Length} {(c.Length == 1 ? "byte" : "bytes")}) exceeds the arena or `_world` block. Compose the plan again.");
        }
        foreach (var s in Seats) {
            Require.That(s.Offset < world.Size && s.Players + 8UL * s.Count <= world.Size, "PLN08", $"Seat `{s.Key}` offset {s.Offset} is outside the {world.Size}-byte `_world` block. Compose the plan again.");
            Require.That(s.From == Block.None || (s.From < Answers.Count && Answers[(int)s.From] is { Later: false } a && a.Askers == s.Count && Seats.Count(x => x.From == s.From) == 1), "PLN16", $"Seat `{s.Key}` does not have a place for each asker of answer {s.From}, or is not its only seat. Compose the plan again.");
        }
        foreach (var c in PresentFields) {
            Require.That((ulong)c.From + c.Length <= ArenaSize && (ulong)c.To + c.Length <= PresentSize, "PLN08", $"Present field copy ({c.From} -> {c.To}, {c.Length} {(c.Length == 1 ? "byte" : "bytes")}) exceeds the {ArenaSize}-byte arena or {PresentSize}-byte present block. Compose the plan again.");
        }
        foreach (var p in Ports) {
            Require.That((long)world.Size - p.Offset >= 41L + p.Size, "PLN08", $"Port `{p.Key}` at offset {p.Offset} exceeds the {world.Size}-byte `_world` block. Compose the plan again.");
        }
        foreach (var e in Exports)
            Require.That((ulong)e.Offset + e.Size <= ArenaSize, "PLN08",
                $"Export `{e.Key}` at offset {e.Offset} (size {e.Size} {(e.Size == 1 ? "byte" : "bytes")}) exceeds the {ArenaSize}-byte arena. Compose the plan again.");
        Sorted("seats", Seats.Select(s => s.Key));
        Sorted("ports", Ports.Select(p => p.Key));
        Require.That(Asks.Sum(a => (long)a.Places) <= Answer.Most && Answers.Sum(a => (long)a.Askers) <= Answer.Most, "PLN16", $"World `{Family}` has more than {Answer.Most} places that ask or askers. Ask from fewer places, or give `asker` parameters smaller ranges.");
        foreach (var a in Asks)
            Require.That(a.Places > 0 && Math.Max(a.QuestionAt, a.AnswerAt) <= a.Stride && a.Offset + (ulong)Ask.RecordAt + (ulong)a.Places * a.Stride <= world.Size, "PLN08", $"Ask `{a.Key}` at offset {a.Offset} exceeds the {world.Size}-byte `_world` block. Compose the plan again.");
        foreach (var a in Answers) {
            Require.That(a.Askers > 0 && a.Block > 0 && a.Block < Blocks.Count, "PLN16", $"Answer `{a.Key}` names block {a.Block} and {a.Askers} askers. It needs a module instance and at least one asker. Compose the plan again.");
            Require.That(a.AnswerAt >= (a.Later ? Answer.RunsAt + 1 : Answer.AnswerFrom) && a.AnswerAt <= a.Stride && a.Offset + (ulong)a.Askers * a.Stride <= world.Size, "PLN08", $"Rows of answer `{a.Key}` at offset {a.Offset} exceed the {world.Size}-byte `_world` block. Compose the plan again.");
        }
        Sorted("exports", Exports.Select(e => e.Key));
        Sorted("asks", Asks.Select(a => a.Key));
        Sorted("answers", Answers.Select(a => a.Key));
        Sorted("migrations", Migrations.Select(m => m.From.ToString()));
        Sorted("time targets", Budget.Targets.Select(t => t.Profile));
        var targets = FramePrograms.Select(f => f.Target).ToList();
        Require.That(targets.Zip(targets.Skip(1)).All(p => p.First < p.Second) && targets.All(t => t == TargetProgram.SpirV), "PLN09",
            $"Frame program targets [{string.Join(",", targets)}] must be sorted, unique, and supported (only target {TargetProgram.SpirV}, SPIR-V). Compose the plan again.");
        Sorted("pools", Budget.Pools.Select(p => p.Name));
        Require.That(Kind == PlanKind.Node || (Budget.MaxWorlds == 0 && Budget.MaxRetiring == 0 && Budget.Pools.Count == 0), "BUD06",
            "World plans cannot specify node limits (`MaxWorlds`, `MaxRetiring`, or `Pools`). Compose the plan again.");
        for (var i = 1; i < PresentFields.Count; i++) {
            Require.That(PresentFields[i].To > PresentFields[i - 1].To, "PLN09", $"Present fields are unsorted or contain duplicate destination offset {PresentFields[i].To}. Compose the plan again.");
        }
    }

    /// <summary>Validates the sizes of seats, ports, exports, asks and answers once layout descriptors are loaded.</summary>
    public void CheckLayouts(Func<Digest, LayoutDescriptor> layouts) {
        foreach (var s in Seats) {
            var command = layouts(s.Layout);
            var length = command.Size;
            Require.That(length <= ushort.MaxValue && (ulong)s.Offset + (uint)length <= Blocks[0].Size, "PLN08",
                $"Seat `{s.Key}` at offset {s.Offset} (size {length} {(length == 1 ? "byte" : "bytes")}) exceeds the {ushort.MaxValue}-byte command limit or the {Blocks[0].Size}-byte `_world` block. Compose the plan again.");
            Restore.Check(command, new byte[length]);
        }
        foreach (var p in Ports) {
            var record = layouts(p.Layout);
            Require.That(p.Size == record.Size, "PLN16", $"Port `{p.Key}` declares size {p.Size} {(p.Size == 1 ? "byte" : "bytes")}, expected layout size {record.Size} {(record.Size == 1 ? "byte" : "bytes")}. Compose the plan again.");
            Require.That(p.Offset + Port.End(record.Size, record.Align) <= Blocks[0].Size, "PLN08",
                $"Port `{p.Key}` at offset {p.Offset} exceeds the {Blocks[0].Size}-byte `_world` block. Compose the plan again.");
        }
        foreach (var a in Asks) {
            Require.That(a.KeyBytes == 0 || !a.New && (ulong)a.KeyAt + a.KeyBytes <= (ulong)layouts(a.Question).Size, "PLN16", $"Ask `{a.Key}` has a key of {a.KeyBytes} bytes at {a.KeyAt} that its question does not hold. Compose the plan again.");
            Require.That(Math.Max((long)a.QuestionAt + layouts(a.Question).Size, (long)a.AnswerAt + layouts(a.Answer).Size) <= a.Stride, "PLN08",
                $"Question or answer of ask `{a.Key}` exceeds its {a.Stride}-byte record. Compose the plan again.");
        }
        foreach (var a in Answers) {
            Require.That((long)a.AnswerAt + layouts(a.Reply).Size <= a.Stride, "PLN08", $"Answer `{a.Key}` of {layouts(a.Reply).Size} bytes exceeds its {a.Stride}-byte row. Compose the plan again.");
        }
        foreach (var e in Exports)
            Require.That(e.Size == layouts(e.Layout).Size, "PLN08",
                $"Export `{e.Key}` declares size {e.Size} {(e.Size == 1 ? "byte" : "bytes")}, expected layout size {layouts(e.Layout).Size} {(layouts(e.Layout).Size == 1 ? "byte" : "bytes")}. Compose the plan again.");
    }

    void Acyclic() {
        var state = new int[Code.Count];
        void Visit(int i) {
            Require.That(state[i] != 1, "PLN06", $"Code entry {i} is part of an import cycle. Compose the plan again.");
            if (state[i] == 2) {
                return;
            }
            state[i] = 1;
            foreach (var s in Code[i].Slots) {
                if (s.Binds) {
                    Visit((int)s.Target);
                }
            }
            state[i] = 2;
        }
        for (var i = 0; i < Code.Count; i++) {
            Visit(i);
        }
    }

    static void Sorted(string list, IEnumerable<string> keys) {
        string? prev = null;
        foreach (var k in keys) {
            Require.That(prev is null || string.CompareOrdinal(prev, k) < 0, "PLN09", $"List `{list}` is unsorted or contains duplicate key `{k}`. Compose the plan again.");
            prev = k;
        }
    }
}

/// <summary>Computes module source digests and build keys.</summary>
public static class BuildKey {
    public const string Target = "x86-64-v3+spirv-1.6";

    /// <summary>Computes a module's source digest from its name and text, independent of file path.</summary>
    public static Digest Source(string module, ReadOnlySpan<byte> text) =>
        Hash.Tagged("puck.source.v1", new ByteWriter().Str(module).U64((ulong)text.Length).Bytes(text).ToArray());

    public static Digest Of(Digest source, Digest compiler, string target, string options, IEnumerable<(string Name, Digest Interface)> imports) {
        var list = imports.ToList();
        var w = new ByteWriter().D(source).D(compiler).Str(target).Str(options).U32(list.Count);
        foreach (var (name, iface) in list) {
            w.Str(name).D(iface);
        }
        return Hash.Tagged("puck.build.v1", w.ToArray());
    }
}
