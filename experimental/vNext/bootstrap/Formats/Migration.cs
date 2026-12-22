using System.Buffers.Binary;
using System.Numerics;

namespace Puck.Formats;

/// <summary>Base record for binary arena migration instructions.</summary>
public abstract record MigrationOp {
    public sealed record CopyBytes(uint From, uint To, uint Length) : MigrationOp;
    public sealed record Extend(bool Signed, uint From, uint To, uint Count, byte FromSize, byte ToSize) : MigrationOp;
    public sealed record Shrink(uint Pool, uint OldCapacity, uint NewCapacity, string Path) : MigrationOp;
    /// <summary>Clears every name in the new block <see cref="Block"/> whose place its pool has no more, wherever the block's types hold one.</summary>
    public sealed record NullHandles(uint Block) : MigrationOp;
    public sealed record Call(uint Block, uint OldOffset, uint OldSize) : MigrationOp;
    /// <summary>Names the initializer the node runs at <see cref="Ordinal"/> before its first tick.</summary>
    public sealed record Begin(uint Block, uint Ordinal) : MigrationOp;
    /// <summary>Skips the next <see cref="Skip"/> instructions unless the <see cref="Size"/>-byte unsigned little-endian integer at <see cref="From"/> in the old arena equals <see cref="Number"/>.</summary>
    public sealed record Unless(uint From, uint Size, ulong Number, uint Skip) : MigrationOp;
    public sealed record Put(uint To, Seq<byte> Bytes) : MigrationOp;
    /// <summary>
    /// Repeats the next <see cref="Ops"/> instructions <see cref="Count"/> times, advancing source and destination offsets by their strides. Cannot nest. With <see cref="Living"/>, the old
    /// offset of a pool's occupancy, only for the slots that are taken.
    /// </summary>
    public sealed record Repeat(uint Count, uint FromStride, uint ToStride, uint Ops, uint Living = Repeat.All) : MigrationOp {
        public const uint All = 0xFFFFFFFF;
    }
    /// <summary>Clamps new arena values to <see cref="Within"/>. The node counts changes by field path.</summary>
    public sealed record Hold(uint To, uint Count, Kind Kind, Bounds Within, string Path) : MigrationOp {
        public bool Whole => Kind.IsInt;
        public bool Signed => Kind.IsFixed || Int.Signed(Kind);
    }
    /// <summary>Counts dropped array elements that differed from <see cref="Began"/> without modifying the new arena.</summary>
    public sealed record Gone(uint From, uint Count, uint Kept, string Path, Seq<byte> Began) : MigrationOp;

    /// <summary>
    /// Gives a struct in the new arena its start values back, all that its facts name, where one of the facts does not hold: mending one alone could break the next.
    /// The node counts them by path.
    /// </summary>
    public sealed record Mend(uint To, Seq<byte> Start, string Path, string Says, Seq<LayoutFact> Facts) : MigrationOp;

    /// <summary>Returns whether the program contains a <c>Hold</c>, <c>Gone</c> or <c>Mend</c> instruction (disallowed in player releases).</summary>
    public static bool Cuts(Seq<MigrationOp> program) => program.Any(op => op is Hold or Gone or Mend);

    public static void Write(ByteWriter w, Seq<MigrationOp> program) {
        w.U32(program.Count);
        foreach (var op in program) {
            switch (op) {
                case CopyBytes c: w.U8(1).Zeros(3).U32(c.From).U32(c.To).U32(c.Length); break;
                case Extend e: w.U8(e.Signed ? 2 : 3).Zeros(3).U32(e.From).U32(e.To).U32(e.Count).U8(e.FromSize).U8(e.ToSize).U16(0); break;
                case Shrink s: w.U8(4).Zeros(3).U32(s.Pool).U32(s.OldCapacity).U32(s.NewCapacity).Str(s.Path); break;
                case NullHandles n: w.U8(5).Zeros(3).U32(n.Block); break;
                case Unless u: w.U8(9).Zeros(3).U32(u.From).U32(u.Size).U64(u.Number).U32(u.Skip); break;
                case Put p: w.U8(10).Zeros(3).U32(p.To).U32(p.Bytes.Count).Bytes(p.Bytes.ToArray()); break;
                case Repeat a: w.U8(11).Zeros(3).U32(a.Count).U32(a.FromStride).U32(a.ToStride).U32(a.Ops).U32(a.Living); break;
                case Hold h:
                    w.U8(12).Zeros(3).U32(h.To).U32(h.Count).U8(h.Kind.Size).U8((h.Signed ? 1 : 0) | (h.Whole ? 2 : 0)).U8((int)h.Kind).U8(0);
                    h.Within.Write(w, h.Kind);
                    w.Str(h.Path).Str($"{Bounds.Spell(h.Kind, h.Within.Low)}..={Bounds.Spell(h.Kind, h.Within.High)}");
                    break;
                case Gone g: w.U8(13).Zeros(3).U32(g.From).U32(g.Count).U32(g.Kept).Str(g.Path).U32(g.Began.Count).Bytes(g.Began.ToArray()); break;
                case Mend m: {
                    var facts = new ByteWriter();
                    LayoutFact.Write(facts, m.Facts);
                    w.U8(14).Zeros(3).U32(m.To).Str(m.Path).Str(m.Says).U32(m.Start.Count).Bytes(m.Start.ToArray()).U32(facts.ToArray().Length).Bytes(facts.ToArray());
                    break;
                }
                case Begin b: w.U8(8).Zeros(3).U32(b.Block).U32(b.Ordinal); break;
                case Call c: w.U8(7).Zeros(3).U32(c.Block).U32(c.OldOffset).U32(c.OldSize); break;
            }
        }
    }

    public static Seq<MigrationOp> Read(ref ByteReader r) {
        var n = r.U32("migration op count");
        Require.That(n <= (uint)r.Remaining, "PLN01", $"Migration instruction count `{n}` cannot fit in {r.Remaining} remaining {(r.Remaining == 1 ? "byte" : "bytes")}. Fetch the plan again by content digest.");
        var ops = new List<MigrationOp>();
        for (var i = 0; i < n; i++) {
            var code = r.U8("migration op");
            r.Zeros(3, "migration op's reserved bytes", "PLN11");
            ops.Add(code switch {
                1 => new CopyBytes(r.U32("copy from"), r.U32("copy to"), r.U32("copy length")),
                2 or 3 => ReadExtend(ref r, code == 2),
                4 => new Shrink(r.U32("shrink pool"), r.U32("old capacity"), r.U32("new capacity"), r.Str("shrink path", "PLN11")),
                5 => new NullHandles(r.U32("nullh block")),
                7 => new Call(r.U32("call block"), r.U32("call old offset"), r.U32("call old size")),
                9 => new Unless(r.U32("unless from"), r.U32("unless size"), r.U64("unless number"), r.U32("unless skip")),
                10 => new Put(r.U32("put to"), r.Bytes(checked((int)Math.Min(r.U32("put length"), int.MaxValue)), "put bytes").ToArray()),
                11 => new Repeat(r.U32("repeat count"), r.U32("repeat from stride"), r.U32("repeat to stride"), r.U32("repeat ops"), r.U32("repeat living")),
                8 => new Begin(r.U32("begin block"), r.U32("begin ordinal")),
                12 => ReadHold(ref r),
                13 => new Gone(r.U32("gone from"), r.U32("gone count"), r.U32("gone kept"), r.Str("gone path", "PLN11"), r.Bytes(checked((int)Math.Min(r.U32("gone length"), int.MaxValue)), "gone bytes").ToArray()),
                14 => ReadMend(ref r),
                _ => throw new Refusal("PLN11", $"Unknown migration opcode {code} at instruction {i}. Compose the plan again."),
            });
        }
        return ops.ToArray();
    }

    static Hold ReadHold(ref ByteReader r) {
        var (to, count, size, flags, kind) = (r.U32("hold to"), r.U32("hold count"), r.U8("hold size"), r.U8("hold flags"), (Kind)r.U8("hold kind"));
        r.Zeros(1, "hold's reserved byte", "PLN11");
        Require.That(Enum.IsDefined(kind) && (kind.IsInt || kind.IsFixed), "PLN11", $"Migration hold instruction specifies invalid kind {kind}; expected an integer or fixed-point type. Compose the plan again.");
        var h = new Hold(to, count, kind, Bounds.Read(ref r, kind), r.Str("hold path", "PLN11"));
        var said = r.Str("hold range", "PLN11");
        Require.That(size == kind.Size && flags == ((h.Signed ? 1 : 0) | (h.Whole ? 2 : 0)) && said.Length > 0, "PLN11", $"Migration hold metadata does not match kind `{kind.Name}` (or range text is empty). Compose the plan again.");
        return h;
    }

    static Mend ReadMend(ref ByteReader r) {
        var (to, path, says) = (r.U32("mend to"), r.Str("mend path", "PLN11"), r.Str("mend facts", "PLN11"));
        var start = r.Bytes(checked((int)Math.Min(r.U32("mend length"), int.MaxValue)), "mend bytes").ToArray();
        var length = r.U32("mend facts length");
        var before = r.Remaining;
        var facts = LayoutFact.Read(ref r, "PLN11");
        Require.That(before - r.Remaining == length, "PLN11", "The facts of a migration instruction have another length than it says. Compose the plan again.");
        return new Mend(to, start, path, says, facts);
    }

    static Extend ReadExtend(ref ByteReader r, bool signed) {
        var e = new Extend(signed, r.U32("extend from"), r.U32("extend to"), r.U32("extend count"), r.U8("from size"), r.U8("to size"));
        r.Zeros(2, "extend's reserved bytes", "PLN11");
        return e;
    }

    /// <summary>Validates migration instruction structure, destination bounds, and repeat and skip lengths against <paramref name="plan"/>, throwing <c>PLN11</c> on violation.</summary>
    public static void Check(Seq<MigrationOp> program, Plan plan) {
        var (repeats, reach) = (0, 0UL);
        for (var i = 0; i < program.Count; i++) {
            var op = program[i];
            if (i >= repeats) reach = 0;
            bool Within(uint to, ulong bytes) => to + reach + bytes <= plan.ArenaSize;
            bool Holds(uint ops) => ops > 0 && (ulong)i + ops < (ulong)program.Count && (i >= repeats || (ulong)i + ops < (ulong)repeats);
            var ok = op switch {
                CopyBytes c => Within(c.To, c.Length),
                Extend e => e.FromSize is 1 or 2 or 4 or 8 or 16 && e.ToSize is 2 or 4 or 8 or 16 or 32 && e.FromSize < e.ToSize && Within(e.To, (ulong)e.Count * e.ToSize),
                Shrink s => s.NewCapacity < s.OldCapacity,
                NullHandles n => n.Block < plan.Blocks.Count,
                Begin b => b.Block > 0 && b.Block < plan.Blocks.Count,
                Call c => c.Block < plan.Blocks.Count && plan.Blocks[(int)c.Block].Migrate != Block.None,
                Unless u => u.Size is 1 or 2 or 4 or 8 && Holds(u.Skip),
                Put p => Within(p.To, (ulong)p.Bytes.Count),
                Repeat a => i >= repeats && a.Count > 0 && Holds(a.Ops),
                Hold h => Within(h.To, (ulong)h.Count * (ulong)h.Kind.Size),
                Gone g => g.Began.Count > 0,
                Mend m => Within(m.To, (ulong)m.Start.Count) && m.Facts.Count > 0 && m.Facts.All(f => f.Holds(m.Start.ToArray())),
                _ => false,
            };
            Require.That(ok, "PLN11", $"Invalid migration instruction {i} ({op}): invalid parameters, out-of-bounds target, or malformed repeat/skip range. Compose the plan again.");
            if (op is Repeat r) {
                (repeats, reach) = (i + 1 + (int)r.Ops, (ulong)(r.Count - 1) * r.ToStride);
            }
        }
    }
}

/// <summary>Builds default and genesis arena images and interprets migration programs.</summary>
public static class Arena {
    /// <summary>Builds the plan's default arena by placing each block's default image at its offset, leaving gaps zeroed.</summary>
    public static byte[] Defaults(Plan plan, Func<Digest, LayoutDescriptor> layouts) {
        plan.CheckLayouts(layouts);
        var arena = new byte[plan.ArenaSize];
        foreach (var b in plan.Blocks) {
            var d = layouts(b.Layout);
            Require.That(d.Size == b.Size, "PLN05", $"Block `{b.Key}` declares size {b.Size} {(b.Size == 1 ? "byte" : "bytes")}, but its layout size is {d.Size} {(d.Size == 1 ? "byte" : "bytes")}. Compose the plan again.");
            Restore.Check(d, d.Defaults);
            d.Defaults.CopyTo(arena, (int)b.Offset);
        }
        return arena;
    }

    /// <summary>Validates a restored arena's total size, every block against its layout, and zero bytes outside all blocks (<c>LAY10</c>).</summary>
    public static void CheckRestore(Plan plan, Func<Digest, LayoutDescriptor> layouts, ReadOnlySpan<byte> arena) {
        plan.CheckLayouts(layouts);
        Require.That(arena.Length == plan.ArenaSize, "LAY10", $"Restored arena size is {arena.Length} {(arena.Length == 1 ? "byte" : "bytes")}, expected {plan.ArenaSize} {(plan.ArenaSize == 1 ? "byte" : "bytes")}. Fetch the snapshot again by content digest.");
        var covered = new bool[arena.Length];
        foreach (var b in plan.Blocks) {
            Restore.Check(layouts(b.Layout), arena.Slice((int)b.Offset, (int)b.Size));
            covered.AsSpan((int)b.Offset, (int)b.Size).Fill(true);
        }
        for (var i = 0; i < arena.Length; i++) {
            Require.That(covered[i] || arena[i] == 0, "LAY10", $"Non-zero padding byte at arena offset {i} outside the blocks. Fetch the snapshot again by content digest.");
        }
    }

    /// <summary>Creates the tick-0 arena from each block's defaults.</summary>
    public static byte[] Genesis(Plan plan, Func<Digest, LayoutDescriptor> layouts) {
        var arena = Defaults(plan, layouts);
        Number(plan, layouts, arena, 0);
        CheckRestore(plan, layouts, arena);
        return arena;
    }

    /// <summary>
    /// Gives each pool of a default arena the number that its members' names carry, made from the oldest key of the instance, the way to the pool and the tick at which the pool begins. A pool that
    /// a migration carries over keeps the number that it had.
    /// </summary>
    static void Number(Plan plan, Func<Digest, LayoutDescriptor> layouts, byte[] arena, ulong tick) {
        foreach (var b in plan.Blocks) {
            var d = layouts(b.Layout);
            foreach (var (pool, at, way) in Measure.Pools(d.Root, d.Rule)) {
                var from = new ByteWriter().Str(b.Was.Count > 0 ? b.Was[0] : b.Key);
                foreach (var step in way) _ = step is string key ? from.Str(key) : from.U32((uint)step);
                // A static pool keeps its number in the upper half of 64 bits, with zero below: what a running world numbers from counts up there.
                var number = (int)b.Offset + at + Measure.Number(pool, d.Rule);
                arena.AsSpan(number, 4).Clear();
                Hash.Tagged("puck.population.v1", from.U64(tick).ToArray()).Bytes[..4].CopyTo(arena.AsSpan(number + 4));
            }
        }
    }

    /// <summary>
    /// Executes a migration program from <paramref name="old"/> into a new default-initialized arena for <paramref name="next"/>. This interpreter skips <c>Begin</c> and emits no <c>Hold</c> or <c>Gone</c> reports.
    /// </summary>
    /// <remarks>Throws <c>PLN20</c> on data-dependent refusals. Authored migrations require <paramref name="call"/>. It receives block copies. Only a <see langword="null"/> return commits the new bytes.</remarks>
    public static byte[] Migrate(Seq<MigrationOp> program, ReadOnlySpan<byte> old, Plan next, Func<Digest, LayoutDescriptor> layouts,
        ulong tick, Func<uint, byte[], byte[], string?>? call = null) {
        MigrationOp.Check(program, next);
        // Validate every source before touching staging or invoking an authored migration.
        var (repeats, reach) = (0, 0UL);
        for (var i = 0; i < program.Count; i++) {
            if (i >= repeats) reach = 0;
            switch (program[i]) {
                case MigrationOp.CopyBytes c: In(old, c.From + reach, c.Length); break;
                case MigrationOp.Extend e: In(old, e.From + reach, (ulong)e.Count * e.FromSize); break;
                case MigrationOp.Unless u: In(old, u.From + reach, u.Size); break;
                case MigrationOp.Repeat a:
                    if (a.Living != MigrationOp.Repeat.All) In(old, a.Living, 8 * ((a.Count + 63UL) / 64));
                    (repeats, reach) = (i + 1 + (int)a.Ops, (ulong)(a.Count - 1) * a.FromStride);
                    break;
                case MigrationOp.Shrink s: In(old, s.Pool, 8 * ((s.OldCapacity + 63UL) / 64)); break;
                case MigrationOp.Call c: In(old, c.OldOffset, c.OldSize); break;
                case MigrationOp.Gone g: In(old, g.From + reach, (ulong)g.Count * (ulong)g.Began.Count); break;
            }
        }
        var arena = Defaults(next, layouts);
        Number(next, layouts, arena, tick);
        // Track the active repeat block: first instruction index, exclusive end index, remaining iterations, and accumulated strides.
        var (first, last, count, turns, from, to) = (0, -1, 0u, 0u, 0, 0);
        var (fromStride, toStride, living) = (0, 0, MigrationOp.Repeat.All);
        for (var here = 0; here < program.Count || here == last; here++) {
            if (here == last) {
                if (--turns > 0) {
                    (here, from, to) = (first, from + fromStride, to + toStride);
                } else {
                    (last, from, to) = (-1, 0, 0);
                    if (here == program.Count) break;
                }
            }
            if (here == first && turns > 0 && living != MigrationOp.Repeat.All) {
                var place = (int)(count - turns);
                if ((old[(int)living + (place / 8)] >> (place % 8) & 1) == 0) {
                    here = last - 1;
                    continue;
                }
            }
            switch (program[here]) {
                case MigrationOp.Repeat a:
                    (first, last, turns, fromStride, toStride) = (here + 1, here + 1 + (int)a.Ops, a.Count, (int)a.FromStride, (int)a.ToStride);
                    (living, count) = (a.Living, a.Count);
                    break;
                case MigrationOp.Unless u: {
                    var number = 0UL;
                    for (var i = (int)u.Size - 1; i >= 0; i--) number = number << 8 | old[(int)u.From + from + i];
                    here += number == u.Number ? 0 : (int)u.Skip;
                    break;
                }
                case MigrationOp.Put p:
                    p.Bytes.ToArray().CopyTo(arena, (int)p.To + to);
                    break;
                case MigrationOp.CopyBytes c:
                    old.Slice((int)c.From + from, (int)c.Length).CopyTo(arena.AsSpan((int)c.To + to));
                    break;
                case MigrationOp.Extend e:
                    for (var i = 0; i < e.Count; i++) {
                        var src = old.Slice((int)(e.From + i * e.FromSize) + from, e.FromSize);
                        var dst = arena.AsSpan((int)(e.To + i * e.ToSize) + to, e.ToSize);
                        src.CopyTo(dst);
                        dst[e.FromSize..].Fill(e.Signed && src[^1] >= 0x80 ? (byte)0xFF : (byte)0);  // Sign byte is last in little-endian layout.
                    }
                    break;
                case MigrationOp.Hold h:
                    for (var i = 0; i < h.Count; i++) {
                        var lane = arena.AsSpan((int)h.To + to + (i * h.Kind.Size), h.Kind.Size);
                        Int.Write(h.Kind, BigInteger.Clamp(Int.Read(h.Kind, lane), h.Within.Low, h.Within.High), lane);
                    }
                    break;
                case MigrationOp.Mend m: {
                    var value = arena.AsSpan((int)m.To + to, m.Start.Count);
                    foreach (var f in m.Facts) {
                        if (f.Holds(value)) continue;
                        var start = m.Start.ToArray();
                        foreach (var t in m.Facts.SelectMany(x => x.Terms)) start.AsSpan((int)t.At, t.Kind.Size).CopyTo(value[(int)t.At..]);
                        break;
                    }
                    break;
                }
                case MigrationOp.Shrink s:
                    for (var i = s.NewCapacity; i < s.OldCapacity; i++) {
                        var word = BinaryPrimitives.ReadUInt64LittleEndian(old[(int)(s.Pool + 8 * (i / 64))..]);
                        if ((word >> (int)(i % 64) & 1) != 0) {
                            throw new Refusal("PLN20", $"Switch to plan {next.Hash} refused at tick {tick}: `{s.Path}` has room for {s.NewCapacity} now, and a member lives at place {i}. The old arena is unchanged.");
                        }
                    }
                    break;
                case MigrationOp.NullHandles n: {
                    var within = next.Blocks[(int)n.Block];
                    Restore.Forget(layouts(within.Layout), arena.AsSpan((int)within.Offset, (int)within.Size));
                    break;
                }
                case MigrationOp.Call c:
                    if (call is null) {
                        throw new NotSupportedException("An authored `migrate` block requires a callback. Supply `call` to the interpreter.");
                    }
                    var b = next.Blocks[(int)c.Block];
                    var newBlock = arena.AsSpan((int)b.Offset, (int)b.Size).ToArray();
                    var reason = call(c.Block, old.Slice((int)c.OldOffset, (int)c.OldSize).ToArray(), newBlock);
                    if (reason is not null) {
                        throw new Refusal("PLN20", $"Switch to plan {next.Hash} refused at tick {tick}: {reason}. The old arena is unchanged.");
                    }
                    newBlock.CopyTo(arena, (int)b.Offset);
                    break;
            }
        }
        CheckRestore(next, layouts, arena);
        return arena;
    }

    static void In(ReadOnlySpan<byte> old, ulong from, ulong length) =>
        Require.That(from + length <= (ulong)old.Length, "PLN11", $"Migration instruction reads bytes {from}..{from + length}, exceeding old arena size of {old.Length} {(old.Length == 1 ? "byte" : "bytes")}. Compose the plan against the running plan.");
}

/// <summary>Derives a migration program by comparing the layouts of two plans.</summary>
/// <summary>The state field of a script (<c>spec/layout.md §7</c>), known by its members and by the keys of its places.</summary>
public static partial class Scripts {
    public const string Due = "due", At = "at", Idle = "none", Begins = "start", Answer = "answer";
    /// <summary>The field in which a module keeps the tick for its passes, if one of them shows how long a script still waits. It comes and goes with that pass.</summary>
    public const string Clock = "_clock";
    /// <summary>
    /// The field in which a module keeps, for each 64 places of a population whose members have scripts, a tick that none of these goes on before, and a bit for each
    /// place that was given since the last tick looked. No edit carries it over: it begins as 0, at which all are looked at.
    /// </summary>
    public const string Rows = "_due";
    /// <summary>What <see cref="Refusal.Key"/> says of a script that can stand at a place that is gone.</summary>
    public const string Stops = "stop()";

    [System.Text.RegularExpressions.GeneratedRegex("^(until|seconds|ticks)(_.*)?_[0-9]+_of_[0-9]+$")]
    private static partial System.Text.RegularExpressions.Regex Place { get; }

    /// <summary>Returns whether both are the state field of a script. One without any <c>wait</c> left has no key that says so.</summary>
    public static bool Are(StructType a, StructType b) => Places(a) is { } x && Places(b) is { } y && x + y > 0;

    /// <summary>Counts the <c>wait</c>s of what has the shape of a script, or returns null for any other struct.</summary>
    static int? Places(StructType t) => t.Fields is [{ Key: Due }, { Key: At, Type: EnumType { Optional: false, Set: false } at }, ..] && (t.Fields.Count == 2 || t.Fields is [_, _, { Key: Answer, Type: EnumType { Optional: true } }])
        && at.Values.Count >= 2 && at.Values[0].Key == Idle && at.Values[1].Key == Begins && at.Values.Skip(2).All(v => Place.IsMatch(v.Key)) ? at.Values.Count - 2 : null;
}

public static class Derive {
    public sealed record Result(Seq<MigrationOp> Program, Seq<string> Dropped);

    /// <summary>Formats an error message for a new key that collides with a prior key.</summary>
    static string Taken(string key, string by) => $"Key `{key}` already identifies `{by}` in earlier saves. Give the new item a different key.";

    static void Lineage(bool kept, string path, string key, string text) {
        if (!kept) {
            throw new Refusal("LAY07", text) { Path = path, Key = key };
        }
    }

    /// <param name="cuts">Whether shrinking arrays or narrowing ranges emits <c>Gone</c>/<c>Hold</c> operations (author runs only).</param>
    public static Result Program(Plan old, Plan next, Func<Digest, LayoutDescriptor> layouts, bool cuts = false) {
        var ops = new List<MigrationOp>();
        var dropped = new List<string>();
        var matched = new HashSet<int>();
        var pools = next.Blocks.Select(b => layouts(b.Layout).Root).ToList();
        for (var bi = 0; bi < next.Blocks.Count; bi++) {
            var nb = next.Blocks[bi];
            var oi = Enumerable.Range(0, old.Blocks.Count).FirstOrDefault(i => old.Blocks[i].Key == nb.Key || nb.Was.Contains(old.Blocks[i].Key), -1);
            var nd = layouts(nb.Layout);
            if (oi < 0) {
                ops.AddRange(next.Begins.Where(b => b.Block == bi));
                continue;
            }
            matched.Add(oi);
            var ob = old.Blocks[oi];
            foreach (var alias in ob.Was)
                Lineage(nb.Key == alias || nb.Was.Contains(alias), nb.Key, alias, next.Blocks.Any(b => b.Key == alias) ? Taken(alias, nb.Key) : $"Module instance `{nb.Key}` lost prior key `{alias}`. Keep the key in `from`.");
            if (ob.Layout == nb.Layout) {
                ops.Add(new MigrationOp.CopyBytes(ob.Offset, nb.Offset, nb.Size));
                continue;
            }
            var od = layouts(ob.Layout);
            var ctx = new Ctx(ops, nb.Key, nb.Migrate != Block.None, nd.Rule, bi == 0) { Pools = pools, Cuts = cuts && nb.Migrate == Block.None, Begins = (od.Defaults, (int)ob.Offset), Fresh = (nd.Defaults, (int)nb.Offset) };
            // World-block fields represent seats, ports, and prev shadows; removed ones are retired automatically.
            var mine = bi == 0 ? nd.Root with { Retired = od.Root.Fields.SelectMany(f => f.Was.Prepend(f.Key)).Except(nd.Root.Fields.SelectMany(f => f.Was.Prepend(f.Key))).ToArray() } : nd.Root;
            ctx.Struct(od.Root, (int)ob.Offset, mine, (int)nb.Offset, "", dropped);
            if (ctx.Beyond) ops.Add(new MigrationOp.NullHandles((uint)bi));
            if (nb.Migrate != Block.None) {
                ops.Add(new MigrationOp.Call((uint)bi, ob.Offset, ob.Size));  // Runs after derived field copies.
            }
        }
        for (var i = 0; i < old.Blocks.Count; i++) {
            if (!matched.Contains(i)) {
                dropped.Add(old.Blocks[i].Key);
            }
        }
        return new Result(ops.ToArray(), dropped.ToArray());
    }

    /// <summary>Returns top-level fields requiring an authored assignment, up to the first refusal.</summary>
    public static IReadOnlySet<string> Open(LayoutDescriptor old, LayoutDescriptor next) {
        var ctx = new Ctx([], "", true, next.Rule, false) { Pools = [next.Root] };
        try {
            ctx.Struct(old.Root, 0, next.Root, 0, "", []);
        } catch (Refusal) {
            // Reported later by the composer when it has world context.
        }
        return ctx.Open;
    }

    sealed class Ctx(List<MigrationOp> ops, string instance, bool authored, LayoutRule rule, bool world) {
        /// <summary>Gets top-level fields with missing migrations that the instance's <c>migrate</c> block assigns.</summary>
        public HashSet<string> Open { get; } = [];
        public bool Cuts { get; init; }
        /// <summary>Gets the default bytes for the current container and its starting offset in the old arena.</summary>
        public (Seq<byte> Bytes, int At) Begins { get; set; } = (Seq<byte>.Empty, 0);
        /// <summary>Gets the start value of the member of a pool that is migrated, and its offset in the new arena.</summary>
        (Seq<byte> Bytes, int At)? Starts { get; set; }
        /// <summary>Gets whether a name can lie beyond its pool now.</summary>
        public bool Beyond { get; private set; }
        /// <summary>Gets the new blocks, whose fields say what a pool was called.</summary>
        public required IReadOnlyList<StructType> Pools { get; init; }

        static string Join(string path, string key) => path.Length == 0 ? key : $"{path}/{key}";

        public void Struct(StructType o, int oAt, StructType n, int nAt, string path, List<string> dropped) {
            var (_, _, oOff) = Measure.Struct(o, rule);
            var (_, _, nOff) = Measure.Struct(n, rule);
            // An earlier save can still refer to a retired key. Reuse claims that identity.
            bool Again(string key) => n.Fields.Any(f => f.Key == key || f.Was.Contains(key));
            foreach (var r in o.Retired) {
                Lineage(n.Retired.Contains(r) || Again(r), $"{instance}/{Join(path, r)}", r, $"Retired field key `{Join(path, r)}` is missing. Keep `retired {r}` or reclaim the key.");
            }
            var used = new HashSet<int>();
            for (var i = 0; i < n.Fields.Count; i++) {
                var f = n.Fields[i];
                var j = f.Key == Scripts.Rows ? -1 : Enumerable.Range(0, o.Fields.Count).FirstOrDefault(k => o.Fields[k].Key == f.Key || f.Was.Contains(o.Fields[k].Key), -1);
                if (j < 0) {
                    // A new field keeps its default bytes, which a pool's member states apart.
                    var size = Measure.Of(f.Type, rule).Size;
                    if (Starts is { } s && !Restore.Fits(rule, f.Type, s.Bytes.Skip(nAt + nOff[i] - s.At).Take(size).ToArray())) {
                        var added = $"{instance}/{Join(path, f.Key)}";
                        throw new Refusal("LAY08", $"Field `{added}` is new, and the members that live have no value for it. Give it a start value in the struct.") { Path = added };
                    }
                    continue;
                }
                used.Add(j);
                if (world && path.Length == 0 && f.Type != o.Fields[j].Type && InFlight(o.Fields[j].Type, oAt + oOff[j], f, nAt + nOff[i])) {
                    continue;
                }
                foreach (var alias in world && path.Length == 0 ? Seq<string>.Empty : o.Fields[j].Was)
                    Lineage(f.Key == alias || f.Was.Contains(alias), $"{instance}/{Join(path, f.Key)}", alias, n.Fields.Any(x => x.Key == alias) ? Taken(alias, Join(path, f.Key)) : $"Field `{Join(path, f.Key)}` lost prior key `{alias}`. Keep the key in `from`.");
                Value(o.Fields[j].Type, oAt + oOff[j], f.Type, nAt + nOff[i], Join(path, f.Key), dropped);
            }
            for (var j = 0; j < o.Fields.Count; j++) {
                var key = o.Fields[j].Key;
                if (used.Contains(j) || key is Scripts.Clock or Scripts.Rows) {
                    continue;
                }
                foreach (var k in o.Fields[j].Was.Prepend(key))
                    Lineage(n.Retired.Contains(k) || k != key && Again(k), $"{instance}/{Join(path, k)}", k, $"Removed field key `{Join(path, k)}` is unaccounted for. Keep the field or mark `{k}` as retired.");
                var removed = world && path.Length == 0 ? $"{(key.StartsWith("answer_", StringComparison.Ordinal) ? "export" : key.StartsWith("seat_", StringComparison.Ordinal) ? "seat" : "port")} `{o.Fields[j].Name}`" : $"{instance}/{Join(path, key)}";
                if (!dropped.Contains(removed)) dropped.Add(removed);
            }
        }

        /// <summary>Migrates a seat, port, ask or answer of <c>_world</c> whose type changed (<c>spec/layout.md §7</c>). Returns false for any other field.</summary>
        /// <remarks>
        /// None of them holds state of a module, so none can refuse an edit. Seats and ports start empty and are filled by the next input. An ask keeps its world,
        /// and forgets open questions only if their type changed. The rows of an answer keep their askers and what was decided last, and lose the answer only if its
        /// type changed. Rows are lost only in an author's run, which says so.
        /// </remarks>
        bool InFlight(LType o, int oAt, Field f, int nAt) {
            if (f.Key.StartsWith("seat_", StringComparison.Ordinal) || f.Key.StartsWith("port_", StringComparison.Ordinal)) {
                return true;
            }
            if (f.Key.StartsWith("ask_", StringComparison.Ordinal)) {
                var (from, to) = ((uint)oAt + Ask.RecordAt, (uint)nAt + Ask.RecordAt);
                ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, Ask.RecordAt));
                var (had, has) = (Records(o), Records(f.Type));
                var both = (uint)Math.Min(had.Count, has.Count);
                if (had.Element == has.Element) {
                    ops.Add(new MigrationOp.CopyBytes(from, to, both * Stride(had.Element)));
                    return true;
                }
                ops.Add(new MigrationOp.Repeat(both, Stride(had.Element), Stride(has.Element), 2));
                ops.Add(new MigrationOp.CopyBytes(from + Ask.AnsweredAt, to + Ask.AskedAt, 8));
                ops.Add(new MigrationOp.CopyBytes(from + Ask.AnsweredAt, to + Ask.AnsweredAt, 8));
                return true;
            }
            if (!f.Key.StartsWith("answer_", StringComparison.Ordinal) || o is not ArrayType was || f.Type is not ArrayType now) {
                return false;
            }
            uint Stride(LType row) => Measure.Of(row, rule) is var (size, align) ? (uint)Measure.Round(size, align) : 0;
            static ArrayType Records(LType ask) => (ArrayType)((StructType)ask).Fields[1].Type;
            var (count, stride) = ((uint)Math.Min(was.Count, now.Count), Stride(was.Element));
            if (was.Element == now.Element) {
                ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, count * stride));
            } else {
                ops.Add(new MigrationOp.Repeat(count, stride, Stride(now.Element), 1));
                ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, Answer.AnswerFrom));
                // A script that becomes a function keeps its answers, and the other way around.
                var (had, has) = ((StructType)was.Element, (StructType)now.Element);
                for (var i = has.Fields.Count - 1; i >= 0 && has.Fields[i].Key is Answer.Runs or Answer.Gives; i--) {
                    var j = Enumerable.Range(0, had.Fields.Count).FirstOrDefault(k => had.Fields[k].Key == has.Fields[i].Key && had.Fields[k].Type == has.Fields[i].Type, -1);
                    if (j >= 0) ops.Add(new MigrationOp.CopyBytes((uint)(oAt + Measure.Struct(had, rule).Offsets[j]), (uint)(nAt + Measure.Struct(has, rule).Offsets[i]), (uint)Measure.Of(has.Fields[i].Type, rule).Size));
                }
            }
            if (now.Count < was.Count) {
                Require.That(Cuts, "LAY08", $"Function `{f.Name}` takes {now.Count} askers, and earlier saves hold {was.Count}. Keep the range of its `asker` parameter at {was.Count} or more.");
                ops.Add(new MigrationOp.Gone((uint)oAt + (count * stride), (uint)was.Count - count, count, $"the askers of `{f.Name}`", new byte[stride]));
            }
            return true;
        }

        void Value(LType o, int oAt, LType n, int nAt, string path, List<string> dropped) {
            if (o == n) {
                ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, (uint)Measure.Of(n, rule).Size));
                return;
            }
            switch (o, n) {
                case (ArrayType oa, ArrayType na) when Cuts && na.Count < oa.Count: {
                    Value(oa with { Count = na.Count }, oAt, n, nAt, path, dropped);
                    var (size, align) = Measure.Of(oa.Element, rule);
                    var stride = Measure.Round(size, align);
                    byte[] Began(int i) => [.. Enumerable.Range(oAt + (i * stride) - Begins.At, stride).Select(at => at < Begins.Bytes.Count ? Begins.Bytes[at] : (byte)0)];
                    for (int i = na.Count, next; i < oa.Count; i = next) {
                        var began = Began(i);
                        for (next = i + 1; next < oa.Count && began.SequenceEqual(Began(next)); next++) { }
                        ops.Add(new MigrationOp.Gone((uint)(oAt + (i * stride)), (uint)(next - i), (uint)na.Count, $"{instance}/{path}", began));
                    }
                    return;
                }
                case (not EnumType { Optional: true }, EnumType { Optional: true } maybe): {
                    // Populate tag and explicit payload defaults before copying migrated payload fields.
                    var (size, _, room) = Measure.Named(maybe, rule);
                    var (all, some) = (new byte[size], maybe.Values[1]);
                    all[0] = (byte)some.Number;
                    some.Start.ToArray().CopyTo(all, room);
                    ops.Add(new MigrationOp.Put((uint)nAt, all));
                    Value(o, oAt, some.Of!, nAt + room, path, dropped);
                    return;
                }
                case (EnumType { Set: false } oe, EnumType { Set: false } ne) when oe.Optional == ne.Optional:
                    Names(oe, oAt, ne, nAt, path, dropped);
                    return;
                case (ArrayType oa, ArrayType na) when na.Count >= oa.Count && oa.Count > 1 && oa.Element != na.Element && !repeating && Changes(oa.Element, na.Element)
                    && Peopled(oa.Element).SequenceEqual(Peopled(na.Element)): {
                    var ((os, oal), (ns, nal)) = (Measure.Of(oa.Element, rule), Measure.Of(na.Element, rule));
                    var start = ops.Count;
                    ops.Add(null!);
                    repeating = true;
                    Value(oa.Element, oAt, na.Element, nAt, path, dropped);
                    repeating = false;
                    ops[start] = new MigrationOp.Repeat((uint)oa.Count, (uint)Measure.Round(os, oal), (uint)Measure.Round(ns, nal), (uint)(ops.Count - start - 1));
                    if (ops.Count == start + 1) ops.RemoveAt(start);
                    return;
                }
                case (ScalarType or EnumType { Set: true }, ScalarType or EnumType { Set: true }) when Numbers(o, oAt, n, nAt, 1, path):
                    return;
                case (ArrayType { Element: EnumType { Set: true } or ScalarType } oa, ArrayType { Element: EnumType { Set: true } or ScalarType } na) when na.Count >= oa.Count
                    && Numbers(oa.Element, oAt, na.Element, nAt, oa.Count, path):
                    return;
                case (VecType ov, VecType nv) when ov.Count == nv.Count && Numbers(ov.Lane, oAt, nv.Lane, nAt, ov.Count, path):
                    return;
                case (ArrayType oa, ArrayType na) when na.Count >= oa.Count: {
                    var (os, oal) = Measure.Of(oa.Element, rule);
                    var (ns, nal) = Measure.Of(na.Element, rule);
                    if (oa.Element == na.Element) {
                        ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, (uint)(oa.Count * Measure.Round(os, oal))));
                        return;
                    }
                    for (var i = 0; i < oa.Count; i++) {
                        Value(oa.Element, oAt + i * Measure.Round(os, oal), na.Element, nAt + i * Measure.Round(ns, nal), path, dropped);
                    }
                    return;
                }
                case (StructType ost, StructType nst) when Scripts.Are(ost, nst):
                    Script(ost, oAt, nst, nAt, path, dropped);
                    return;
                case (StructType ost, StructType nst):
                    Struct(ost, oAt, nst, nAt, path, dropped);
                    Mended(ost, nst, nAt, path);
                    return;
                case (HandleType oh, HandleType nh) when oh.Pool == nh.Pool || Pools.Any(r => Renamed(r, nh.Pool, oh.Pool)):
                    ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, (uint)Measure.Of(n, rule).Size));
                    Beyond |= nh.Capacity < oh.Capacity;
                    return;
                case (PoolType op, PoolType np): {
                    var o1 = Measure.Pool(op, rule);
                    var n1 = Measure.Pool(np, rule);
                    var keep = Math.Min(op.Capacity, np.Capacity);
                    if (np.Capacity < op.Capacity) {
                        ops.Add(new MigrationOp.Shrink((uint)oAt, (uint)op.Capacity, (uint)np.Capacity, $"{instance}/{path}"));
                    }
                    ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, (uint)(8 * Math.Min(o1.Words, n1.Words))));
                    ops.Add(new MigrationOp.CopyBytes((uint)(oAt + Measure.Number(op, rule)), (uint)(nAt + Measure.Number(np, rule)), 8));
                    // What a pool has made goes with it, so that no pool it makes later meets one that it made before.
                    if (Measure.Makes(op, rule) && Measure.Makes(np, rule)) ops.Add(new MigrationOp.CopyBytes((uint)(oAt + Measure.Made(op, rule)), (uint)(nAt + Measure.Made(np, rule)), 8));
                    // In the last copied occupancy word, the shrink check clears no bits. It refuses any occupied slot being removed.
                    ops.Add(new MigrationOp.CopyBytes((uint)(oAt + o1.Generations), (uint)(nAt + n1.Generations), (uint)(4 * keep)));
                    if (op.Element == np.Element) {
                        ops.Add(new MigrationOp.CopyBytes((uint)(oAt + o1.Slots), (uint)(nAt + n1.Slots), (uint)(keep * o1.Stride)));
                    } else {
                        // Free slots stay zeros. A taken one begins as the new element does, and keeps what it had.
                        var (start, around) = (ops.Count, (Begins, repeating));
                        ops.Add(null!);
                        if (np.Start.Any(b => b != 0)) ops.Add(new MigrationOp.Put((uint)(nAt + n1.Slots), np.Start));
                        var fresh = Fresh;
                        (Begins, Starts, repeating, Fresh) = ((op.Start, oAt + o1.Slots), (np.Start, nAt + n1.Slots), true, (np.Start, nAt + n1.Slots));
                        Value(op.Element, oAt + o1.Slots, np.Element, nAt + n1.Slots, path, dropped);
                        ((Begins, repeating), Starts, Fresh) = (around, null, fresh);
                        ops[start] = new MigrationOp.Repeat((uint)keep, (uint)o1.Stride, (uint)n1.Stride, (uint)(ops.Count - start - 1), (uint)oAt);
                        if (ops.Count == start + 1) ops.RemoveAt(start);  // `migrate` sets all there is.
                    }
                    return;
                }
            }
            if (authored) {
                Open.Add(path.Split('/')[0]);
                return;
            }
            var whole = $"{instance}/{path}";
            throw new Refusal("LAY08", $"Field `{whole}` changed from `{o}` to `{n}`, which cannot be migrated automatically. Keep the type or add a `migrate` block.") { Path = whole };
        }

        /// <summary>The pools in an element. One that changes is repeated over its slots, so the elements around it are written out one by one.</summary>
        IEnumerable<PoolType> Peopled(LType t) => Measure.Pools(t, rule).Select(p => p.Pool);

        /// <summary>Whether a pool anywhere in <paramref name="t"/> has the key <paramref name="now"/> and had <paramref name="was"/>.</summary>
        static bool Renamed(LType t, string now, string was) => t switch {
            StructType st => st.Fields.Any(f => f.Type is PoolType && f.Key == now && f.Was.Contains(was) || Renamed(f.Type, now, was)), ArrayType a => Renamed(a.Element, now, was), _ => false,
        };

        /// <summary>The start values of the container that is migrated, as the new plan has them, and where they lie in the new arena.</summary>
        public (Seq<byte> Bytes, int At) Fresh { get; set; } = (Seq<byte>.Empty, 0);

        /// <summary>Sees to what a struct says of its members, unless it said the same of the same numbers before. An author's run mends what breaks it, and any other plan is refused.</summary>
        void Mended(StructType o, StructType n, int nAt, string path) {
            // The same number is a field of the same key and type, at the same lane.
            (Field Of, int Lane, long Times) Named(StructType of, LayoutTerm t) => of.NumberAt(t.At) is var (field, lane, _) ? (of.Fields[field], lane, t.Times) : default;
            bool Same(LayoutFact now) => o.Facts.Any(was => was.Plus == now.Plus && was.Terms.Count == now.Terms.Count && now.Terms.All(t => Named(n, t) is var to
                && was.Terms.Any(x => Named(o, x) is var from && from.Lane == to.Lane && from.Times == to.Times && from.Of.Type == to.Of.Type && (from.Of.Key == to.Of.Key || to.Of.Was.Contains(from.Of.Key)))));
            if (n.Facts.All(Same)) return;
            var (whole, says) = ($"{instance}/{path}", string.Join(" and ", n.Facts.Select(n.Said)));
            if (!Cuts) {
                if (authored) {
                    Open.Add(path.Split('/')[0]);
                    return;
                }
                throw new Refusal("LAY08", $"`{whole}` says `{says}` now, and a save can hold numbers that break it. Add a `migrate` block that makes them.") { Path = whole };
            }
            Seq<byte> start = Fresh.Bytes.Skip(nAt - Fresh.At).Take(Measure.Of(n, rule).Size).ToArray();
            if (start.Count < Measure.Of(n, rule).Size || !n.Facts.All(f => f.Holds(start.ToArray()))) {
                throw new Refusal("LAY08", $"`{whole}` says `{says}` now, and has no start value that does. Give the members of the struct defaults that satisfy it.") { Path = whole };
            }
            ops.Add(new MigrationOp.Mend((uint)nAt, start, whole, says, n.Facts));
        }

        /// <summary>
        /// Moves a script (<c>spec/lang.md §8</c>). It goes on where it stood if that <c>wait</c> is still there and keeps no more than before. Else it stops: an
        /// author's run says so for each script that stood there, and any other plan is refused until a <c>migrate</c> block stops the script itself.
        /// </summary>
        void Script(StructType o, int oAt, StructType n, int nAt, string path, List<string> dropped) {
            var (from, to) = (Measure.Struct(o, rule).Offsets, Measure.Struct(n, rule).Offsets);
            var (was, now) = ((EnumType)o.Fields[1].Type, (EnumType)n.Fields[1].Type);
            // Holds what a place holds now, each of the same kind of number or the same type, so that no local begins from nothing.
            // A narrower range is held in an author's run alone.
            bool Goes(EnumValue v, EnumValue heir) => heir.Of is not StructType holds || v.Of is StructType held && holds.Fields.All(f => held.Fields.FirstOrDefault(x => x.Key == f.Key) is { } x
                && (x.Type == f.Type || (x.Type, f.Type) is (ScalarType a, ScalarType b) && a.Kind == b.Kind && (Cuts || (b.Limits ?? Bounds.Full(b.Kind)).Contains(a.Limits ?? Bounds.Full(a.Kind)))));
            EnumValue? Heir(EnumValue v) => now.Values.FirstOrDefault(x => x.Key == v.Key) is { } x && Goes(v, x) ? x : null;
            if (!Cuts && was.Values.FirstOrDefault(v => Heir(v) is null) is { } gone) {
                if (authored) {
                    Open.Add(path.Split('/')[0]);
                    return;
                }
                throw new Refusal("LAY07", $"A save can hold script `{path}` at `{gone.Key}`, which is gone or keeps other locals now. Stop the script in a `migrate` block, or keep that `wait` as it was.") { Path = $"{instance}/{path}", Key = Scripts.Stops };
            }
            var ((_, _, held), (size, _, room)) = (Measure.Named(was, rule), Measure.Named(now, rule));
            ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, 8));
            if (o.Fields.Count > 2 && n.Fields.Count > 2) Value(o.Fields[2].Type, oAt + from[2], n.Fields[2].Type, nAt + to[2], $"{path}/{Scripts.Answer}", dropped);
            foreach (var v in was.Values) {
                var start = ops.Count;
                ops.Add(null!);
                if (Heir(v) is { } heir) {
                    var all = new byte[size];
                    all[0] = (byte)heir.Number;
                    heir.Start.ToArray().CopyTo(all, room);
                    ops.Add(new MigrationOp.Put((uint)(nAt + to[1]), all));
                    if (heir.Of is StructType holds && v.Of is StructType old) {
                        var (inOld, inNew) = (Measure.Struct(old, rule).Offsets, Measure.Struct(holds, rule).Offsets);
                        for (var i = 0; i < holds.Fields.Count; i++) {
                            var j = Enumerable.Range(0, old.Fields.Count).First(k => old.Fields[k].Key == holds.Fields[i].Key);
                            Value(old.Fields[j].Type, oAt + from[1] + held + inOld[j], holds.Fields[i].Type, nAt + to[1] + room + inNew[i], $"{path}/{heir.Key}/{holds.Fields[i].Key}", dropped);
                        }
                    }
                } else {
                    ops.Add(new MigrationOp.Put((uint)nAt, new byte[to[1] + size]));
                    ops.Add(new MigrationOp.Gone((uint)(oAt + from[1]), 1, 0, $"{instance}/{path}/{v.Key}", new byte[1]));
                    if ($"{instance}/{path}/{v.Key}" is var stopped && !dropped.Contains(stopped)) dropped.Add(stopped);
                }
                ops[start] = new MigrationOp.Unless((uint)(oAt + from[1]), 1, (ulong)v.Number, (uint)(ops.Count - start - 1));
            }
        }

        /// <summary>Guards against nesting <see cref="MigrationOp.Repeat"/> instructions while emitting array element migrations.</summary>
        bool repeating;
        static bool Changes(LType o, LType n) => (o, n) is (EnumType { Set: false }, EnumType { Set: false }) or (StructType, StructType) or (_, EnumType { Optional: true });

        /// <summary>
        /// Maps every variant from the old enum to its matching or successor variant in the new enum (merging is allowed).
        /// </summary>
        /// <remarks>Keep <c>from old()</c> on dropped payloads so direct upgrades match upgrades through intermediate edits.</remarks>
        void Names(EnumType o, int oAt, EnumType n, int nAt, string path, List<string> dropped) {
            var now = new List<(EnumValue Old, EnumValue New)>();
            void Said(bool ok, EnumValue at, string key, string text) {
                if (!ok) {
                    throw new Refusal("LAY08", text) { Path = $"{instance}/{Join(path, at.Key)}", Key = key };
                }
            }
            foreach (var v in o.Values.Concat(o.Retired)) {
                var heir = n.Values.FirstOrDefault(x => x.Key == v.Key || x.Was.Contains(v.Key));
                Lineage(heir is not null, $"{instance}/{Join(path, v.Key)}", v.Key, $"Variant `{Join(path, v.Key)}` has no successor. Keep it or add `from {v.Key}` to its successor.");
                foreach (var alias in v.Was.Where(w => heir!.Key != w && !heir.Was.Contains(w))) {
                    Lineage(false, $"{instance}/{Join(path, heir!.Key)}", alias, n.Values.Any(x => x.Key == alias) ? Taken(alias, Join(path, heir.Key)) : $"Variant `{Join(path, heir.Key)}` lost prior key `{alias}`. Keep the key in `from`.");
                }
                var (to, bare) = (heir!, heir!.Bare.Contains(v.Key));
                if (v.Of is not null && to.Of is null) {
                    // Disallow reusing the same key after dropping its payload so saves stay unambiguous.
                    Said(to.Key != v.Key, to, $"{v.Key}!", $"Variant `{Join(path, v.Key)}` lost its payload under the same key. To drop it, rename the variant with `from {v.Key}()`.");
                    Said(bare, to, $"{v.Key}()", $"Variant `{Join(path, to.Key)}` replaces `{v.Key}` without its `{v.Of}` payload. Keep the payload or drop it explicitly with `from {v.Key}()`.");
                }
                foreach (var alias in v.Was) {
                    if (alias == to.Key) {
                        // Reusing a key after a payload was dropped must leave space for that payload in older saves.
                        Said(to.Of is not null || !bare && !v.Bare.Contains(alias), to, $"{alias}!", $"Reused key `{alias}` has no room for the payload dropped on the path through `{v.Key}`. Choose a key other than `{alias}`.");
                        continue;
                    }
                    var without = bare || v.Bare.Contains(alias);
                    Said(without == to.Bare.Contains(alias), to, without ? $"{alias}()" : alias, without ? $"Prior key `{alias}` loses its payload through `{v.Key}`. Use `{alias}()` in `from` so direct upgrades agree."
                        : $"The path through `{v.Key}` keeps the payload of `{alias}`. Use `{alias}` without parentheses in `from`.");
                }
                if (to.Of is not null && (v.Of is null || bare)) {
                    if (authored && !to.Begins) Open.Add(path.Split('/')[0]);
                    Said(to.Begins || authored, to, "=", $"Variant `{Join(path, to.Key)}` needs a default `{to.Of}` payload. Migration from `{v.Key}` {(bare ? "drops the old payload" : "supplies no payload")}. Set a default on `{to.Key}` or write a `migrate` block.");
                }
                if (v.Of is not null && bare && $"{instance}/{Join(path, v.Key)}" is var gone && !dropped.Contains(gone)) {
                    dropped.Add(gone);
                }
                now.Add((v, to));
            }
            var ((_, _, oRoom), (size, _, nRoom)) = (Measure.Named(o, rule), Measure.Named(n, rule));
            if (!o.Holds && !n.Holds && now.All(x => x.Old.Number == x.New.Number) && o.Whole == n.Whole) {
                ops.Add(new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, (uint)size));
                return;
            }
            foreach (var (was, becomes) in now) {
                var (bytes, number) = (o.Whole.Size, (ulong)(was.Number & ulong.MaxValue));
                var start = ops.Count;
                ops.Add(null!);
                // Write the full new variant bytes (tag plus defaults) before copying any surviving payload fields.
                var all = new byte[size];
                for (var i = 0; i < n.Whole.Size; i++) all[i] = (byte)(becomes.Number >> (8 * i) & 255);
                becomes.Start.ToArray().CopyTo(all, nRoom);
                ops.Add(new MigrationOp.Put((uint)nAt, all));
                if (was.Of is { } held && becomes.Of is { } holds && !becomes.Bare.Contains(was.Key)) {
                    var around = (Begins, Fresh);
                    (Begins, Fresh) = ((was.Start, oAt + oRoom), (becomes.Start, nAt + nRoom));
                    Value(held, oAt + oRoom, holds, nAt + nRoom, n.Optional ? path : Join(path, becomes.Key), dropped);
                    (Begins, Fresh) = around;
                }
                ops[start] = new MigrationOp.Unless((uint)oAt, (uint)bytes, bytes == 8 ? number : number & ((1UL << (8 * bytes)) - 1), (uint)(ops.Count - start - 1));
            }
        }

        /// <summary>
        /// Migrates numeric scalars or flag/enum backing integers, copying directly or widening; returns <see langword="false"/> if incompatible.
        /// </summary>
        /// <remarks>Between two enums, variant lineage and retirement rules must preserve every live value's identity.</remarks>
        bool Numbers(LType o, int oAt, LType n, int nAt, int count, string path) {
            static Kind Whole(LType t) => t is EnumType e ? e.Whole : ((ScalarType)t).Kind;
            var (from, to) = (Whole(o), Whole(n));
            var within = n is ScalarType { Limits: { } limits } && !limits.Contains((o as ScalarType)?.Limits ?? Bounds.Full(from)) ? limits : null;
            if (within is not null && !(Cuts && o is ScalarType)) return false;
            var widens = Widening(from, to);
            if ((o is EnumType a && n is EnumType b && (!Renamed(a, b, path) || a.Set != b.Set)) || (from != to && widens is null)) {
                return false;
            }
            ops.Add(widens is { } w ? new MigrationOp.Extend(w.Signed, (uint)oAt, (uint)nAt, (uint)count, w.From, w.To) : new MigrationOp.CopyBytes((uint)oAt, (uint)nAt, (uint)(count * to.Size)));
            if (within is not null) ops.Add(new MigrationOp.Hold((uint)nAt, (uint)count, to, within, $"{instance}/{path}"));
            return true;
        }

        /// <summary>Validates enum variant lineage and numeric stability; returns <see langword="false"/> if an authored <c>migrate</c> block must handle renumbered values.</summary>
        bool Renamed(EnumType o, EnumType n, string path) {
            var same = true;
            void Number(EnumValue old, EnumValue now, bool retired) {
                foreach (var alias in old.Was) {
                    Lineage(now.Key == alias || now.Was.Contains(alias), $"{instance}/{Join(path, now.Key)}", alias, n.Values.Any(x => x.Key == alias) ? Taken(alias, Join(path, now.Key)) : $"Flag `{Join(path, now.Key)}` lost prior key `{alias}`. Keep the key in `from`.");
                }
                if (old.Number == now.Number) {
                    return;
                }
                same = false;
                var whole = $"{instance}/{Join(path, now.Key)}";
                if (retired || !authored) {
                    var text = retired
                        ? $"Retired flag `{whole}` has value `{now.Number}` instead of `{old.Number}`. Keep `{old.Number}` reserved."
                        : $"Flag `{whole}` changed to `{now.Number}`. Keep `{old.Number}` or map the flags in a `migrate` block.";
                    throw new Refusal("LAY08", text) { Path = whole, Key = $"{old.Number}" };
                }
            }
            EnumValue? Retired(string key) => n.Retired.FirstOrDefault(v => v.Key == key);
            foreach (var r in o.Retired) {
                var again = n.Values.FirstOrDefault(v => v.Key == r.Key || v.Was.Contains(r.Key));
                var still = again ?? Retired(r.Key);
                Lineage(still is not null, $"{instance}/{Join(path, r.Key)}", r.Key, $"Retired flag `{Join(path, r.Key)}` is missing. Saved state may still contain it. Keep `retired {r.Key} = {r.Number}`.");
                Number(r, still!, retired: again is null);
            }
            foreach (var v in o.Values) {
                if (n.Values.FirstOrDefault(x => x.Key == v.Key || x.Was.Contains(v.Key)) is { } now) {
                    Number(v, now, retired: false);
                    continue;
                }
                if (n.Values.FirstOrDefault(x => x.Number == v.Number) is { } heir) {
                    Lineage(false, $"{instance}/{Join(path, heir.Key)}", v.Key, $"Flag `{Join(path, v.Key)}` disappeared and `{heir.Key}` reuses its value `{v.Number}`. For a rename, write `{heir.Key} = {heir.Number} from {v.Key}`. Otherwise reserve the old value.");
                }
                var gone = Retired(v.Key);
                Lineage(gone is not null, $"{instance}/{Join(path, v.Key)}", v.Key, $"Flag `{Join(path, v.Key)}` has no successor. Keep it or add `retired {v.Key} = {v.Number}`.");
                Number(v, gone!, retired: true);
            }
            return same;
        }

        static (bool Signed, byte From, byte To)? Widening(Kind from, Kind to) {
            if (from == Kind.Fixed32 && to == Kind.Fixed64) {
                return (true, 4, 8);
            }
            // Signed integers cannot widen directly to unsigned types because negatives are unrepresentable.
            return !from.IsInt || !to.IsInt || from.Size >= to.Size || from.IsSigned && !to.IsSigned ? null : (from.IsSigned, (byte)from.Size, (byte)to.Size);
        }
    }
}
