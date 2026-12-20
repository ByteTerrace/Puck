using System.Text;

namespace Puck.Formats;

public enum PlanKind : uint { World = 1, Node = 2 }
/// <summary>The platform a node plan is for (spec/plan.md §2); world plans are for every platform (0).</summary>
public enum PlanOs : uint { Any = 0, Windows = 1, Linux = 2 }

/// <summary>Instruction sets an image is for (spec/image.md §2): 1 is x86-64-v3 with the Puck ABI.</summary>
public static class Isa {
    public const uint X64 = 1;
}
public enum PortKind : uint { SampledIn = 1, EventIn = 2, EventOut = 3 }
public enum ExportKind : uint { Sampled = 1, Event = 2 }

public sealed record CodeSlot(uint Target, uint Ordinal) {
    public const uint Cell = 0xFFFFFFFF;
    /// <summary>The slot of a platform import (spec/image.md §2, kind 3): the image's own thunk for the platform's convention.</summary>
    public const uint Platform = 0xFFFFFFFE;
    public static CodeSlot DataCell { get; } = new(Cell, 0);
    public static CodeSlot PlatformThunk { get; } = new(Platform, 0);
}

/// <summary>One mapped binding: an image per instruction set (sorted by ISA), the same slots for each.</summary>
public sealed record CodeEntry(Seq<IsaImage> Images, Seq<CodeSlot> Slots) {
    public CodeEntry(Digest x64, Seq<CodeSlot> slots) : this(new[] { new IsaImage(Isa.X64, x64) }, slots) { }
    public Digest Image => Images.First(i => i.Isa == Isa.X64).Image;
}

public sealed record IsaImage(uint Isa, Digest Image);

/// <summary>The frame program for one GPU code target (spec/frame.md §4): 1 is SPIR-V 1.6 for Vulkan 1.3.</summary>
public sealed record TargetProgram(uint Target, Digest Program) {
    public const uint SpirV = 1;
}

public sealed record Block(string Key, Seq<string> Was, Digest Layout, uint Offset, uint Size, uint Code, uint Tick, uint Migrate, Seq<uint> Reads, Seq<uint> Writes) {
    public const uint None = 0xFFFFFFFF;
}

public sealed record Copy(uint From, uint To, uint Length);
public sealed record Seat(string Key, Digest Layout, uint Offset);
public sealed record Port(string Key, PortKind Kind, Digest Layout, uint Offset, uint Capacity, uint MaxBytes, string Source);
public sealed record PlanExport(string Key, ExportKind Kind, Digest Layout, uint Offset, uint Size);
public sealed record MigrationEntry(Digest From, Seq<MigrationOp> Program) {
    /// <summary>That a block's state has gone through this migrate of its module, or began after it. It comes from no arena and has no ops.</summary>
    public static MigrationEntry Done(string block, string migrate) => new(Hash.Tagged("puck.migrated.v1", new ByteWriter().Str(block).Bytes(Encoding.UTF8.GetBytes(migrate)).ToArray()), Seq<MigrationOp>.Empty);
}

/// <summary>A device profile's declared time targets (spec/budget.md §2).</summary>
public sealed record TimeTarget(string Profile, ulong TickNs, ulong FrameNs);

/// <summary>The budget section (spec/budget.md §2): declared bounds and the composer's proved needs.</summary>
public sealed record Budget(ulong CpuDeclared, ulong CpuNeed, ulong GpuDeclared, ulong GpuNeed, ulong TickTime, ulong FrameOps, ulong StackBytes, ulong BakeDeclared, Seq<TimeTarget> Targets) {
    public uint MaxWorlds { get; init; }
    public uint MaxRetiring { get; init; }
    public Seq<NodePool> Pools { get; init; } = Seq<NodePool>.Empty;
}

/// <summary>A node pool reserved whole at start (spec/budget.md §5).</summary>
public sealed record NodePool(string Name, ulong Bytes);

/// <summary>A plan (spec/plan.md §2).</summary>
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
    /// <summary>The SPIR-V frame program, or zero for a world without a frame.</summary>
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

    /// <summary>The instances that begin, as the program from nothing lists them: that from the zero digest, which is no arena's.</summary>
    public IEnumerable<MigrationOp.Begin> Begins => Migrations.FirstOrDefault(m => m.From == Digest.Zero)?.Program.OfType<MigrationOp.Begin>() ?? [];

    public Digest SimPlan => Formats.Hash.Tagged("puck.simplan.v1", new ByteWriter().U32((uint)Kind).U32((uint)Os).Bytes(SimSection()).ToArray());

    public Digest PresentSchema => Formats.Hash.Tagged("puck.present.v1", PresentSection());

    /// <summary>
    /// The program a switch from a running plan with arena digest <paramref name="from"/> runs (spec/plan.md §6): null
    /// for an identical arena (identity), else this plan's program from it, else PLN10.
    /// </summary>
    public Seq<MigrationOp>? MigrationFrom(Digest from) {
        if (from == ArenaDigest) {
            return null;
        }
        var m = Migrations.FirstOrDefault(x => x.From == from);
        Require.That(m is not null, "PLN10", $"no migration from arena {from}; the predecessor was not given to compose, so recompose against the running plan");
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
            w.U32(b.Reads.Count);
            foreach (var r in b.Reads) {
                w.U32(r);
            }
            w.U32(b.Writes.Count);
            foreach (var x in b.Writes) {
                w.U32(x);
            }
        }
        w.U32(Schedule.Count);
        foreach (var s in Schedule) {
            w.U32(s);
        }
        Copies(w, PrevCopies);
        w.U32(Seats.Count);
        foreach (var s in Seats) {
            w.Str(s.Key).D(s.Layout).U32(s.Offset);
        }
        w.U32(Ports.Count);
        foreach (var p in Ports) {
            w.Str(p.Key).U32((uint)p.Kind).D(p.Layout).U32(p.Offset).U32(p.Capacity).U32(p.MaxBytes).Str(p.Source);
        }
        w.U32(Exports.Count);
        foreach (var e in Exports) {
            w.Str(e.Key).U32((uint)e.Kind).D(e.Layout).U32(e.Offset).U32(e.Size);
        }
        w.U32(Migrations.Count);
        foreach (var m in Migrations) {
            w.D(m.From);
            MigrationOp.Write(w, m.Program);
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
            .U64(b.TickTime).U64(b.FrameOps).U64(b.StackBytes).U64(b.BakeDeclared).U32(b.Targets.Count);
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
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "PLN02", "magic is not PUCKPLN version 1; this is not a plan, or it is from a newer composer");
        r.Position = 8;
        var kind = r.U32("kind");
        var os = r.U32("os");
        var ok = (kind == 1 && os == 0) || (kind == 2 && os is 1 or 2);
        Require.That(ok, "PLN03", $"kind {kind} with os {os}; a world plan has kind 1 and os 0, a node plan kind 2 and os 1 or 2");
        var simSize = r.U32("sim section size");
        var presentSize = r.U32("present section size");
        var budgetSize = r.U32("budget section size");
        r.Zeros(4, "header bytes 28..32", "PLN99");
        Require.That((long)32 + simSize + presentSize + budgetSize <= bytes.Length, "PLN01", $"plan ends inside its sections: the header gives {simSize} + {presentSize} + {budgetSize} bytes after byte 32 of {bytes.Length}; fetch the plan again by hash");
        var family = r.Str("family", "PLN99");
        var rate = r.U32("rate");
        Require.That(rate > 0 && 50400 % rate == 0, "PLN04", $"rate {rate} does not divide 50400; choose a rate such as 30, 60 or 120");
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
            var reads = U32s(ref r, "reads");
            var writes = U32s(ref r, "writes");
            blocks.Add(new Block(key, was.ToArray(), layout, off, size, c, tick, mig, reads, writes));
        }
        var schedule = U32s(ref r, "schedule");
        var prev = ReadCopies(ref r, "prev copies");
        var seats = new List<Seat>();
        var nSeats = Count(ref r, "seats");
        for (var i = 0; i < nSeats; i++) {
            seats.Add(new Seat(r.Str("seat key", "PLN99"), r.D("seat layout"), r.U32("seat offset")));
        }
        var ports = new List<Port>();
        var nPorts = Count(ref r, "ports");
        for (var i = 0; i < nPorts; i++) {
            var key = r.Str("port key", "PLN99");
            var pk = r.U32("port kind");
            Require.That(pk is >= 1 and <= 3, "PLN99", $"port '{key}' has kind {pk}; plan is not in canonical form at byte {r.Position - 4}, so recompose it");
            ports.Add(new Port(key, (PortKind)pk, r.D("port layout"), r.U32("port offset"), r.U32("port capacity"), r.U32("port max bytes"), r.Str("port source", "PLN99")));
        }
        var exports = new List<PlanExport>();
        var nExports = Count(ref r, "exports");
        for (var i = 0; i < nExports; i++) {
            var key = r.Str("export key", "PLN99");
            var ek = r.U32("export kind");
            Require.That(ek is 1 or 2, "PLN99", $"export '{key}' has kind {ek}; plan is not in canonical form at byte {r.Position - 4}, so recompose it");
            exports.Add(new PlanExport(key, (ExportKind)ek, r.D("export layout"), r.U32("export offset"), r.U32("export size")));
        }
        var migrations = new List<MigrationEntry>();
        var nMig = Count(ref r, "migrations");
        for (var i = 0; i < nMig; i++) {
            var from = r.D("migration from");
            migrations.Add(new MigrationEntry(from, MigrationOp.Read(ref r)));
        }
        Require.That(r.Position == 32 + simSize, "PLN99", $"plan is not in canonical form at byte {r.Position}: the sim section's size says it ends at {32 + simSize}; recompose it");
        var pSize = r.U32("present size");
        var fields = ReadCopies(ref r, "present fields");
        var frames = new List<TargetProgram>();
        var nf = Count(ref r, "frame programs");
        for (var k = 0; k < nf; k++) {
            frames.Add(new TargetProgram(r.U32("gpu target"), r.D("frame program")));
        }
        Require.That(r.Position == 32 + simSize + presentSize, "PLN99", $"plan is not in canonical form at byte {r.Position}: the present section's size says it ends at {32 + simSize + presentSize}; recompose it");
        var budget = new Budget(r.U64("cpu declared"), r.U64("cpu need"), r.U64("gpu declared"), r.U64("gpu need"), r.U64("tick ops"), r.U64("frame ops"), r.U64("stack bytes"), r.U64("bake declared"), ReadTargets(ref r)) {
            MaxWorlds = r.U32("max worlds"),
            MaxRetiring = r.U32("max retiring"),
            Pools = ReadPools(ref r),
        };
        r.End("PLN99");
        var plan = new Plan((PlanKind)kind, (PlanOs)os, family, rate, arena, entry, run, code.ToArray(), blocks.ToArray(), schedule, prev,
            seats.ToArray(), ports.ToArray(), exports.ToArray(), migrations.ToArray(), pSize, fields, frames.ToArray(), budget);
        plan.Validate();
        var again = plan.Encode();
        if (!again.AsSpan().SequenceEqual(bytes)) {
            var at = 0;
            while (at < again.Length && at < bytes.Length && again[at] == bytes[at]) {
                at++;
            }
            throw new Refusal("PLN99", $"plan is not in canonical form at byte {at}; recompose it");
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
        Require.That(n <= (uint)r.Remaining, "PLN01", $"plan ends inside {what}: {n} entries cannot fit in {r.Remaining} bytes; fetch the plan again by hash");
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

    static Seq<Copy> ReadCopies(ref ByteReader r, string what) {
        var n = Count(ref r, what);
        var list = new Copy[n];
        for (var i = 0; i < n; i++) {
            list[i] = new Copy(r.U32(what), r.U32(what), r.U32(what));
        }
        return list;
    }

    /// <summary>The structural rules of spec/plan.md §2-§4 (PLN05-PLN11).</summary>
    public void Validate() {
        Require.That(ArenaSize > 0 && ArenaSize % StateHash.BlockSize == 0, "PLN05", $"block '_world' at 0 (size {ArenaSize}) overlaps another, leaves the arena of {ArenaSize} bytes, or is not 64-aligned; recompose the plan");
        Require.That(Blocks.Count >= 1 && Blocks[0].Key == "_world" && Blocks[0].Code == Block.None &&
            Blocks[0].Offset == 0 && Blocks[0].Tick == Block.None && Blocks[0].Migrate == Block.None,
            "PLN05", "block 0 must be '_world' at arena offset 0 with no code or exports; recompose the plan");
        Require.That(Kind == PlanKind.World ? EntryBlock == Block.None && RunOrdinal == Block.None
            : EntryBlock < Blocks.Count && Blocks[(int)EntryBlock].Code != Block.None && RunOrdinal != Block.None,
            "PLN03", $"entry block {EntryBlock} and run ordinal {RunOrdinal} must name a node instance and its run export, or both be 0xffffffff for a world; recompose the plan");
        ulong end = 0;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in Blocks) {
            foreach (var key in b.Was.Prepend(b.Key))
                Require.That(keys.Add(key), "PLN09", $"blocks have a duplicate key '{key}' in their names or lineage; give each instance its own keys");
            var fits = b.Offset % 64 == 0 && b.Offset >= end && (ulong)b.Offset + b.Size <= ArenaSize;
            Require.That(fits, "PLN05", $"block '{b.Key}' at {b.Offset} (size {b.Size}) overlaps another, leaves the arena of {ArenaSize} bytes, or is not 64-aligned; recompose the plan");
            end = (ulong)b.Offset + b.Size;
            if (b.Code != Block.None) {
                Require.That(b.Code < Code.Count, "PLN06", $"code entry {b.Code} slot 0 names entry {b.Code}, which does not exist, or the imports form a cycle; recompose the plan");
            }
            foreach (var at in b.Reads.Concat(b.Writes)) {
                Require.That(at < ArenaSize, "PLN08", $"block '{b.Key}' read or write offset {at} (length 0) is outside the arena or the world block; recompose the plan");
            }
        }
        for (var i = 0; i < Code.Count; i++) {
            var isas = Code[i].Images.Select(x => x.Isa).ToList();
            Require.That(isas.Count >= 1 && isas.Zip(isas.Skip(1)).All(p => p.First < p.Second) && isas.All(x => x == Isa.X64), "PLN06",
                $"code entry {i} names images for instruction sets [{string.Join(", ", isas)}]; each entry names one image per ISA, sorted, and v1 knows ISA 1 (x86-64-v3); recompose the plan");
            for (var s = 0; s < Code[i].Slots.Count; s++) {
                var t = Code[i].Slots[s].Target;
                Require.That(t is CodeSlot.Cell or CodeSlot.Platform || (t < Code.Count && t != i), "PLN06", $"code entry {i} slot {s} names entry {t}, which does not exist, or the imports form a cycle; recompose the plan");
            }
        }
        Acyclic();
        var instances = Enumerable.Range(1, Blocks.Count - 1).Select(i => (uint)i).ToHashSet();
        Require.That(Schedule.Count == instances.Count && Schedule.All(instances.Contains) && Schedule.Distinct().Count() == Schedule.Count, "PLN07",
            $"the schedule is not each instance once in an order where every read follows its writer: it lists [{string.Join(", ", Schedule)}] for instances 1..{Blocks.Count - 1}; recompose, and break a same-tick cycle with prev");
        // The world block contains seats, ports and prev shadows. Reads into any other
        // block require that instance to have finished. Blocks are in arena order.
        foreach (var index in Schedule) {
            foreach (var read in Blocks[(int)index].Reads) {
                int lo = 0, hi = Blocks.Count;
                while (lo < hi) {
                    int mid = lo + (hi - lo) / 2;
                    var b = Blocks[mid];
                    if ((ulong)b.Offset + b.Size <= read) lo = mid + 1;
                    else hi = mid;
                }
                Require.That(lo < Blocks.Count && Blocks[lo].Offset <= read, "PLN08",
                    $"read offset {read} falls in an arena gap; bind the read to a field");
                Require.That(!instances.Contains((uint)lo), "PLN07",
                    $"the schedule reads '{Blocks[lo].Key}' before its writer finishes; recompose, and break a same-tick cycle with prev");
            }
            instances.Remove(index);
        }
        var world = Blocks[0];
        foreach (var c in PrevCopies) {
            Require.That((ulong)c.From + c.Length <= ArenaSize && c.To >= world.Offset && (ulong)c.To + c.Length <= (ulong)world.Offset + world.Size, "PLN08", $"prev copy offset {c.To} (length {c.Length}) is outside the arena or the world block; recompose the plan");
        }
        foreach (var s in Seats) {
            Require.That(s.Offset < world.Size, "PLN08", $"seat '{s.Key}' offset {s.Offset} (length 0) is outside the arena or the world block; recompose the plan");
        }
        foreach (var c in PresentFields) {
            Require.That((ulong)c.From + c.Length <= ArenaSize && (ulong)c.To + c.Length <= PresentSize, "PLN08", $"present field offset {c.From} (length {c.Length}) is outside the arena or the world block; recompose the plan");
        }
        foreach (var p in Ports) {
            Require.That(p.Kind != PortKind.SampledIn || p.Capacity == 1, "PLN16", $"sampled port '{p.Key}' has capacity {p.Capacity}; a sampled port holds one record: capacity 1 and max bytes its record's size");
            Require.That(p.Kind == PortKind.SampledIn || p.Capacity >= 1, "PLN16", $"event port '{p.Key}' has capacity 0; give it room for at least one event");
            // For u32 maxima even a u64 product can overflow. Compare the slot count with
            // the number of whole entries that fit after the port header.
            var available = (long)world.Size - p.Offset;
            var fits = p.Kind == PortKind.SampledIn
                ? available >= ((40L + p.MaxBytes + 7) & ~7L)
                : available >= 48 && p.Capacity <= (available - 48) / ((16L + p.MaxBytes + 7) & ~7L);
            Require.That(fits, "PLN08", $"port '{p.Key}' at {p.Offset} exceeds the world block; recompose the plan");
        }
        foreach (var e in Exports)
            Require.That((ulong)e.Offset + e.Size <= ArenaSize, "PLN08",
                $"export '{e.Key}' offset {e.Offset} (length {e.Size}) is outside the arena; recompose the plan");
        Sorted("seats", Seats.Select(s => s.Key));
        Sorted("ports", Ports.Select(p => p.Key));
        Sorted("exports", Exports.Select(e => e.Key));
        Sorted("migrations", Migrations.Select(m => m.From.ToString()));
        Sorted("time targets", Budget.Targets.Select(t => t.Profile));
        var targets = FramePrograms.Select(f => f.Target).ToList();
        Require.That(targets.Zip(targets.Skip(1)).All(p => p.First < p.Second) && targets.All(t => t == TargetProgram.SpirV), "PLN09",
            $"frame programs is not sorted or has a duplicate key '{string.Join(",", targets)}'; one frame program per GPU code target, and v1 knows target 1 (SPIR-V); recompose the plan");
        Sorted("pools", Budget.Pools.Select(p => p.Name));
        Require.That(Kind == PlanKind.Node || (Budget.MaxWorlds == 0 && Budget.MaxRetiring == 0 && Budget.Pools.Count == 0), "BUD06",
            "the budget section is a world plan's with node pools; recompose the plan");
        for (var i = 1; i < PresentFields.Count; i++) {
            Require.That(PresentFields[i].To > PresentFields[i - 1].To, "PLN09", $"present fields is not sorted or has a duplicate key '{PresentFields[i].To}'; recompose the plan");
        }
        foreach (var m in Migrations) {
            MigrationOp.Check(m.Program, this);
        }
    }

    /// <summary>Validate the record lengths once their descriptors are available at compose or admission.</summary>
    public void CheckLayouts(Func<Digest, LayoutDescriptor> layouts) {
        foreach (var s in Seats) {
            var command = layouts(s.Layout);
            var length = command.Size;
            Require.That(length <= ushort.MaxValue && (ulong)s.Offset + (uint)length <= Blocks[0].Size, "PLN08",
                $"seat '{s.Key}' at {s.Offset} (length {length}) exceeds the command or world block; recompose the plan");
            Restore.Check(command, new byte[length]);
        }
        foreach (var p in Ports.Where(p => p.Kind == PortKind.SampledIn)) {
            var record = layouts(p.Layout);
            Require.That(p.MaxBytes == record.Size, "PLN16", $"sampled port '{p.Key}' has max bytes {p.MaxBytes}; use its record's size");
            Require.That((long)p.Offset + Measure.Round(40, record.Align) + record.Size <= Blocks[0].Size, "PLN08",
                $"port '{p.Key}' at {p.Offset} exceeds the world block; recompose the plan");
            Restore.Check(record, new byte[record.Size]);  // before the first sample
        }
        foreach (var e in Exports.Where(e => e.Kind == ExportKind.Sampled))
            Require.That(e.Size == layouts(e.Layout).Size, "PLN08",
                $"sampled export '{e.Key}' has length {e.Size}; use its record's size");
    }

    void Acyclic() {
        var state = new int[Code.Count];
        void Visit(int i) {
            Require.That(state[i] != 1, "PLN06", $"code entry {i} slot 0 names entry {i}, which does not exist, or the imports form a cycle; recompose the plan");
            if (state[i] == 2) {
                return;
            }
            state[i] = 1;
            foreach (var s in Code[i].Slots) {
                if (s.Target is not (CodeSlot.Cell or CodeSlot.Platform)) {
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
            Require.That(prev is null || string.CompareOrdinal(prev, k) < 0, "PLN09", $"{list} is not sorted or has a duplicate key '{k}'; recompose the plan");
            prev = k;
        }
    }
}

/// <summary>build_key and source_hash (spec/plan.md §1).</summary>
public static class BuildKey {
    public const string Target = "x86-64-v3+spirv-1.6";

    /// <summary>A module's source: its name and its own text, wherever its file lies.</summary>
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
