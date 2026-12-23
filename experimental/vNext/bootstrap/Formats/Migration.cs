namespace Puck.Formats;

/// <summary>
/// Programs that take the state of one plan to another (<c>spec/plan.md §6</c>). <c>src/std/contracts/migrations.puck</c> checks and runs them, for the node and here, and
/// <c>src/compiler/derivation.puck</c> derives them. The compiler sets what enters both when it is loaded.
/// </summary>
public static class MigrationProgram {
    /// <summary>Finds how many bytes the program at the start of <paramref name="text"/> has, or 0 if it is none for these blocks, and whether it holds or drops what no longer fits.</summary>
    public delegate (int Length, bool Cuts) Taker(ReadOnlySpan<byte> text, uint arena, Seq<Block> blocks);
    /// <summary>Runs a program from <paramref name="old"/> into <paramref name="arena"/>. Returns whether the state fits, or null if the program reads past the old one, what there is to tell of it, and the blocks that it begins.</summary>
    public delegate (bool? Fits, string Told, Seq<Block> Begun) Runner(ReadOnlySpan<byte> program, ReadOnlySpan<byte> old, Span<byte> arena, Seq<Block> blocks, Func<Digest, LayoutDescriptor> layouts);
    public static Taker? Takes { get; set; }
    public static Runner? Runs { get; set; }

    /// <summary>A program without a step.</summary>
    public static Seq<byte> Empty { get; } = new byte[4];

    /// <summary>Reads a program for a plan with these blocks, and refuses one that is cut off or leaves the arena (<c>PLN11</c>).</summary>
    public static Seq<byte> Read(ref ByteReader r, uint arena, Seq<Block> blocks) {
        var (length, _) = LayoutDescriptor.Given(Takes)(r.Data[r.Position..], arena, blocks);
        Require.That(length > 0, "PLN11", "A migration program is cut off, has an unknown instruction, or writes outside the arena. Compose the plan again.");
        return r.Bytes(length, "migration program").ToArray();
    }

    /// <summary>Returns whether a program of <paramref name="plan"/> holds or drops what no longer fits, which a release for players may not.</summary>
    public static bool Cuts(Plan plan) => plan.Migrations.Any(m => LayoutDescriptor.Given(Takes)(m.Program.ToArray(), plan.ArenaSize, plan.Blocks).Cuts);
}

/// <summary>Builds default and genesis arena images and carries an arena over to another plan.</summary>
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

    /// <summary>Runs a migration program from <paramref name="old"/> into a new default arena for <paramref name="next"/>, and adds the blocks that it begins to <paramref name="begun"/>.</summary>
    /// <remarks>Throws <c>PLN20</c> if the state does not fit. The code of an authored <c>migrate</c> is not here, so a program that calls one is refused as well.</remarks>
    public static byte[] Migrate(Seq<byte> program, ReadOnlySpan<byte> old, Plan next, Func<Digest, LayoutDescriptor> layouts, ulong tick, ISet<Block>? begun = null) {
        var arena = Defaults(next, layouts);
        Number(next, layouts, arena, tick);
        var (fits, told, blocks) = LayoutDescriptor.Given(MigrationProgram.Runs)(program.ToArray(), old, arena, next.Blocks, layouts);
        Require.That(fits is not null, "PLN11", $"The migration program reads past the old arena of {old.Length} {(old.Length == 1 ? "byte" : "bytes")}. Compose the plan against the running plan.");
        if (fits is false) throw told.Length > 0 ? new Refusal("PLN20", $"Switch to plan {next.Hash} refused at tick {tick}: {told}. The old arena is unchanged.")
            : new NotSupportedException("A module of this plan has a `migrate` block, and only a node runs one.");
        begun?.UnionWith(blocks);
        CheckRestore(next, layouts, arena);
        return arena;
    }
}

/// <summary>The state field of a script (<c>spec/layout.md §7</c>), known by its members and by the keys of its places.</summary>
public static class Scripts {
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
}
