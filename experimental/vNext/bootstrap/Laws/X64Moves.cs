using System.Runtime.InteropServices;
using Puck.Compiler.X64;
using Puck.Formats;

namespace Puck.Laws;

// Checks `ParallelMove` against a simultaneous-move reference model reading all sources before any writes.
// Emits random moves between general registers, vector registers, 8/16/32-byte stack slots, constants, and
// addresses inside a load/store harness and compares resulting state natively. Uses `Spare.Kept`, random spares,
// or no spares (plus one reserve frame slot); 1 in 40 sets writes every register, and 1 in 40 reads every register of a class,
// each beside slot-to-slot copies.
// Runs on a monitored background thread to catch non-termination. `Failing` lists any expected failures in `Sets`.
public static unsafe class X64Moves {
    /// <summary>Named reference sets currently expected to fail in <c>ParallelMove</c>.</summary>
    static readonly string[] Failing = [];
    static readonly Gpr[] Pool = [.. Enum.GetValues<Gpr>().Where(r => r != Gpr.Rsp)];
    static readonly Xmm[] Vectors = [.. Enumerable.Range(0, 16).Select(x => (Xmm)x)];
    const int Slots = 16, SlotBytes = 32, GprAt = 0, XmmAt = 128, SlotAt = 640, RspAt = 1152, BlockBytes = 1160, Frame = 1024;
    /// <summary>Frame slot past the harness area that <c>ParallelMove</c> may borrow for temporary storage.</summary>
    static readonly Mem Reserve = new(Gpr.Rsp, 768);

    enum Way { Word, Float, Pair, Whole }
    sealed record Move(Spot To, Spot From, Way Way);

    public static void Moves() => Run(3, 1500);

    // A set that hangs leaves its emitting thread spinning until the run ends, so these run alone and last.
    public static void Judged() {
        var failed = new List<string>();
        foreach (var (name, moves) in Sets()) {
            try {
                Check(moves, false, $"the judges' set '{name}'", Spare.Kept with { Slot = Reserve });
            } catch (LawFailure f) {
                Assert.True(Failing.Contains(name), f.Message);
                failed.Add(name);
                Console.WriteLine($"x86/moves-judged: expected to fail: {f.Message}");
                continue;
            }
            Assert.True(!Failing.Contains(name), $"reference set '{name}' now passes; remove it from `Failing`");
        }
        Console.WriteLine($"x86/moves-judged: {failed.Count} sets fail as expected");
    }

    // Run all cases on one dedicated thread with a stall watchdog to avoid per-case thread-spawn overhead under CPU load.
    public static void Run(int seed, int cases) {
        var watch = new Watched();
        var all = new Thread(() => {
            try {
                var rng = new Random(seed);
                for (var c = 0; c < cases; c++) {
                    var wide = c % 2 == 1;
                    watch.Begin($"case {c} of seed {seed}");
                    if (c % 40 == 19) {
                        Check(Unstored(rng), false, watch.Case, new Spare([], [], [], [], Reserve), own: false);
                    } else if (c % 40 == 39) {
                        Check(Crowded(rng), false, watch.Case, new Spare([], [], [], [], Reserve), own: false);
                    } else {
                        Check(Drawn(rng, wide), wide, watch.Case, Spared(rng), own: false);
                    }
                }
            } catch (Exception e) {
                watch.Failed = e;
            }
        }) { IsBackground = true };
        all.Start();
        while (!all.Join(TimeSpan.FromSeconds(1))) Assert.True(watch.Quiet < 30_000, $"{watch.Case}: emitting did not end in 30 s");
        if (watch.Failed is LawFailure f) throw f;
        if (watch.Failed is not null) throw new LawFailure($"{watch.Case}: {watch.Failed.Message}");
        Console.WriteLine($"x86/moves: {cases} sets of moves held (seed {seed})");
    }

    sealed class Watched {
        long began = Environment.TickCount64;
        volatile string at = "";
        public Exception? Failed;
        public string Case => at;
        public long Quiet => Environment.TickCount64 - Volatile.Read(ref began);
        public void Begin(string which) { at = which; Volatile.Write(ref began, Environment.TickCount64); }
    }

    static IEnumerable<(string Name, Move[] Moves)> Sets() {
        yield return ("r10 and r11 swapped, rax taken",
            [new(Spot.Of(Gpr.R10), Spot.Of(Gpr.R11), Way.Word), new(Spot.Of(Gpr.R11), Spot.Of(Gpr.R10), Way.Word), new(Spot.Of(Gpr.Rax), Spot.Const(1UL << 40), Way.Word)]);
        yield return ("the cycle r10 <- r11, r11 <- rax, rax <- r10",
            [new(Spot.Of(Gpr.R10), Spot.Of(Gpr.R11), Way.Word), new(Spot.Of(Gpr.R11), Spot.Of(Gpr.Rax), Way.Word), new(Spot.Of(Gpr.Rax), Spot.Of(Gpr.R10), Way.Word)]);
    }

    static Mem Slot(int k) => new(Gpr.Rsp, SlotBytes * k);

    // Standard spares (`Spare.Kept`), a random subset, or none; always includes `Reserve`.
    static Spare Spared(Random rng) {
        if (rng.Next(3) == 0) return Spare.Kept with { Slot = Reserve };
        var few = rng.Next(2) == 0 ? 0 : rng.Next(1, 4);
        Gpr[] gprs = [.. Pool.OrderBy(_ => rng.Next()).Take(few)];
        Xmm[] vectors = [.. Vectors.OrderBy(_ => rng.Next()).Take(rng.Next(2) == 0 ? 0 : rng.Next(1, 3))];
        return new Spare(gprs, [.. gprs.Reverse()], vectors, [.. vectors.Reverse()], Reserve);
    }

    // Each slot has one width in a set, as a value's slot has; each destination is written once.
    static Move[] Drawn(Random rng, bool wide) {
        var widths = Enumerable.Range(0, Slots).Select(_ => rng.Next(wide ? 3 : 2)).ToArray();
        Spot Memory(int width) {
            var options = Enumerable.Range(0, Slots).Where(k => widths[k] == width).ToArray();
            return options.Length == 0 ? Spot.Of(Pool[0]) : width switch { 0 => Spot.At(Slot(options[rng.Next(options.Length)])), 1 => Spot.AllOf(Slot(options[rng.Next(options.Length)])), _ => Spot.WholeOf(Slot(options[rng.Next(options.Length)])) };
        }
        var moves = new List<Move>();
        var written = new HashSet<Spot>();
        var n = rng.Next(1, 9);
        for (var tries = 0; moves.Count < n && tries < 200; tries++) {
            Spot G() => Spot.Of(Pool[rng.Next(Pool.Length)]);
            Spot X() => Spot.Of(Vectors[rng.Next(Vectors.Length)]);
            ulong K() => rng.Next(3) switch { 0 => 0, 1 => (ulong)rng.Next(-1000, 1000), _ => (ulong)rng.NextInt64() };
            var way = (Way)rng.Next(wide ? 4 : 3);
            var (to, from) = way switch {
                Way.Word => (rng.Next(3) == 0 ? Memory(0) : G(), rng.Next(5) switch { 0 => Memory(0), 1 => Spot.Const(K()), 2 => Spot.Where(Slot(rng.Next(Slots))), _ => G() }),
                Way.Float => rng.Next(6) switch {
                    0 => (X(), X()), 1 => (X(), G()), 2 => (X(), Memory(0)), 3 => (X(), Spot.Const(K())), 4 => (G(), X()), _ => (Memory(0), X()),
                },
                Way.Pair => rng.Next(4) switch { 0 => (X(), X()), 1 => (X(), Memory(1)), 2 => (Memory(1), X()), _ => (Memory(1), Memory(1)) },
                Way.Whole => rng.Next(4) switch { 0 => (X(), X()), 1 => (X(), Memory(2)), 2 => (Memory(2), X()), _ => (Memory(2), Memory(2)) },
            };
            if (to.Kind == 5 || to == from && to.Kind != 0 || !Fits(to, from, way) || !written.Add(to)) {
                continue;
            }
            moves.Add(new(to, from, way));
        }
        return [.. moves];
    }

    // Assign every register as a destination with slot-to-slot copies and no spare registers.
    // Copies may stage only through registers written by later moves.
    static Move[] Crowded(Random rng) {
        var moves = new List<Move>();
        foreach (var r in Pool) moves.Add(new(Spot.Of(r), Spot.At(Slot(rng.Next(8))), Way.Word));
        foreach (var x in Vectors) moves.Add(new(Spot.Of(x), Spot.AllOf(Slot(10 + rng.Next(4))), Way.Pair));
        foreach (var k in new[] { 8, 9 }.Take(rng.Next(1, 3))) moves.Add(new(Spot.At(Slot(k)), Spot.At(Slot(rng.Next(8))), Way.Word));
        foreach (var k in new[] { 14, 15 }.Take(rng.Next(1, 3))) moves.Add(new(Spot.AllOf(Slot(k)), Spot.AllOf(Slot(10 + rng.Next(4))), Way.Pair));
        return [.. moves.OrderBy(_ => rng.Next())];
    }

    // Every register of a class a source still to be stored, and a copy from slot to slot that has to come before one of the stores: a call with
    // more arguments than registers, whose own values take every register (`every` of Flocks.evaluate). No register is free or dead for the copy.
    static Move[] Unstored(Random rng) {
        int[] slots = [.. Enumerable.Range(0, Slots).OrderBy(_ => rng.Next())];
        List<Move> moves = rng.Next(2) == 0
            ? [.. Pool.Select((r, k) => new Move(Spot.At(Slot(slots[k])), Spot.Of(r), Way.Word)), new(Spot.At(Slot(slots[^1])), Spot.At(Slot(slots[rng.Next(Pool.Length)])), Way.Word)]
            : [.. Vectors.SkipLast(2).Select((x, k) => new Move(Spot.AllOf(Slot(slots[k])), Spot.Of(x), Way.Pair)), new(Spot.Of(Gpr.Rax), Spot.Of(Vectors[^1]), Way.Float), new(Spot.Of(Gpr.Rbx), Spot.Of(Vectors[^2]), Way.Float),
                .. slots[^2..].Select(k => new Move(Spot.AllOf(Slot(k)), Spot.AllOf(Slot(slots[rng.Next(Vectors.Length - 2)])), Way.Pair))];
        return [.. moves.OrderBy(_ => rng.Next())];
    }

    // Whether the destination and source kinds make the move `way` describes (a stand-in register when no slot had the width).
    static bool Fits(Spot to, Spot from, Way way) => way switch {
        Way.Word => to.Kind is 0 or 2 && from.Kind is 0 or 2 or 3 or 5,
        Way.Float => (to.Kind, from.Kind) is (1, 1) or (1, 0) or (1, 2) or (1, 3) or (0, 1) or (2, 1),
        Way.Pair => (to.Kind, from.Kind) is (1, 1) or (1, 4) or (4, 1) or (4, 4),
        Way.Whole => (to.Kind, from.Kind) is (1, 1) or (1, 6) or (6, 1) or (6, 6),
    };

    static void Check(Move[] moves, bool wide, string which, Spare spare, bool own = true) {
        var a = new Assembler { Wide = wide };
        var argument = Native.Platform == Convention.Win64 ? Gpr.Rcx : Gpr.Rdi;
        a.Arith(Alu.Sub, Gpr.Rsp, Frame + 8);
        Gpr[] kept = [Gpr.Rbx, Gpr.Rbp, Gpr.R12, Gpr.R13, Gpr.R14, Gpr.R15, Gpr.Rdi, Gpr.Rsi];
        for (var k = 0; k < kept.Length; k++) a.Store(new Mem(Gpr.Rsp, 512 + 8 * k), kept[k], 8);
        for (var x = 6; x < 16; x++) a.StoreAll(new Mem(Gpr.Rsp, 576 + 16 * (x - 6)), (Xmm)x);
        a.Store(new Mem(Gpr.Rsp, 1000), argument, 8);
        for (var k = 0; k < Slots * SlotBytes / 8; k++) {
            a.Load(Gpr.Rax, new Mem(argument, SlotAt + 8 * k));
            a.Store(new Mem(Gpr.Rsp, 8 * k), Gpr.Rax, 8);
        }
        for (var x = 0; x < 16; x++) a.LoadWhole((Xmm)x, new Mem(argument, XmmAt + 32 * x));
        foreach (var r in Enum.GetValues<Gpr>().Where(r => r != Gpr.Rsp && r != argument)) a.Load(r, new Mem(argument, GprAt + 8 * (int)r));
        a.Load(argument, new Mem(argument, GprAt + 8 * (int)argument));
        // Dedicated thread (not thread pool) so parallel test load does not delay startup and trip the 30 s hang check.
        Exception? failed = null;
        if (!own) {
            try {
                ParallelMove.Emit(a, moves.Select(m => (m.To, m.From)), spare: spare);
            } catch (Exception e) {
                failed = e;
            }
        }
        var emitting = own ? new Thread(() => {
            try {
                ParallelMove.Emit(a, moves.Select(m => (m.To, m.From)), spare: spare);
            } catch (Exception e) {
                failed = e;
            }
        }) { IsBackground = true } : null;
        emitting?.Start();
        Assert.True(emitting?.Join(TimeSpan.FromSeconds(30)) ?? true, $"{which}: emitting {Shown(moves)} did not end in 30 s");
        if (failed is not null) throw new LawFailure($"{which}: emitting {Shown(moves)} failed: {failed.Message}");
        a.Store(new Mem(Gpr.Rsp, 1008), Gpr.Rax, 8);
        a.Load(Gpr.Rax, new Mem(Gpr.Rsp, 1000));
        foreach (var r in Enum.GetValues<Gpr>().Where(r => r is not (Gpr.Rsp or Gpr.Rax))) a.Store(new Mem(Gpr.Rax, GprAt + 8 * (int)r), r, 8);
        a.Load(Gpr.Rcx, new Mem(Gpr.Rsp, 1008));
        a.Store(new Mem(Gpr.Rax, GprAt), Gpr.Rcx, 8);
        a.Store(new Mem(Gpr.Rax, RspAt), Gpr.Rsp, 8);
        for (var x = 0; x < 16; x++) a.StoreWhole(new Mem(Gpr.Rax, XmmAt + 32 * x), (Xmm)x);
        for (var k = 0; k < Slots * SlotBytes / 8; k++) {
            a.Load(Gpr.Rcx, new Mem(Gpr.Rsp, 8 * k));
            a.Store(new Mem(Gpr.Rax, SlotAt + 8 * k), Gpr.Rcx, 8);
        }
        for (var k = 0; k < kept.Length; k++) a.Load(kept[k], new Mem(Gpr.Rsp, 512 + 8 * k));
        for (var x = 6; x < 16; x++) a.LoadAll((Xmm)x, new Mem(Gpr.Rsp, 576 + 16 * (x - 6)));
        a.Arith(Alu.Add, Gpr.Rsp, Frame + 8);
        a.Return();
        var (bytes, fixups, _) = a.Finish();
        Assert.True(fixups.Count == 0 && bytes.Length < 1 << 16, $"{which}: the harness must be plain code");
        var code = Native.Memory.Allocate(1 << 16);
        Marshal.Copy(bytes, 0, code, bytes.Length);
        Native.Memory.Protect(code, 1 << 16, true);

        var rng = new Random(which.GetHashCode());
        var block = new byte[BlockBytes];
        rng.NextBytes(block);
        var got = (byte[])block.Clone();
        fixed (byte* b = got) {
            Native.Call(code, [(long)(nint)b]);
        }
        Native.Memory.Free(code, 1 << 16);
        var rsp = BitConverter.ToUInt64(got, RspAt);
        var want = Model(block, moves, rsp);
        bool Named(Spot s) => moves.Any(m => m.To == s || m.From == s);
        var spares = spare.Staging.Concat(spare.Cycles).ToHashSet();
        var spareVectors = spare.VectorStaging.Concat(spare.VectorCycles).ToHashSet();
        foreach (var r in Enum.GetValues<Gpr>().Where(r => r != Gpr.Rsp && (!spares.Contains(r) || Named(Spot.Of(r))))) {
            Same(GprAt + 8 * (int)r, 8, r.ToString());
        }
        for (var x = 0; x < 16; x++) {
            if (!spareVectors.Contains((Xmm)x) || Named(Spot.Of((Xmm)x))) {
                var to = moves.FirstOrDefault(m => m.To == Spot.Of((Xmm)x));
                var bytes2 = to is null ? (wide ? 32 : 16) : to.Way switch { Way.Float => 4, Way.Pair => 16, Way.Word or Way.Whole => 32 };
                Same(XmmAt + 32 * x, to is null && !wide ? 32 : bytes2, $"xmm{x}");
            }
        }
        for (var k = 0; k < Slots; k++) {
            Same(SlotAt + SlotBytes * k, SlotBytes, $"slot {k}");
        }

        void Same(int at, int count, string what) {
            Assert.True(got.AsSpan(at, count).SequenceEqual(want.AsSpan(at, count)),
                $"{which}{(wide ? ", wide" : "")}: {what} holds {Convert.ToHexString(got, at, count)}, the model {Convert.ToHexString(want, at, count)}, after {Shown(moves)}");
        }
    }

    // Every source is read before any destination is written.
    static byte[] Model(byte[] block, Move[] moves, ulong rsp) {
        var after = (byte[])block.Clone();
        byte[] Read(Spot s, int bytes) => s.Kind switch {
            0 => block.AsSpan(GprAt + 8 * (int)s.Gpr, 8).ToArray(),
            1 => block.AsSpan(XmmAt + 32 * (int)s.Xmm, 32).ToArray(),
            3 => BitConverter.GetBytes(s.Constant),
            5 => BitConverter.GetBytes(rsp + (ulong)s.Memory.Disp),
            _ => block.AsSpan(SlotAt + s.Memory.Disp, 32).ToArray(),
        };
        var read = moves.Select(m => Read(m.From, 32)).ToArray();
        for (var i = 0; i < moves.Length; i++) {
            var (m, v) = (moves[i], read[i]);
            var (at, count) = m.To.Kind switch {
                0 => (GprAt + 8 * (int)m.To.Gpr, 8),
                1 => (XmmAt + 32 * (int)m.To.Xmm, 32),
                _ => (SlotAt + m.To.Memory.Disp, m.To.Kind switch { 2 => 8, 4 => 16, _ => 32 }),
            };
            var value = new byte[32];
            v.AsSpan(0, Math.Min(v.Length, 32)).CopyTo(value);
            if (m.Way == Way.Float) {
                // movd and movss move 4 bytes: a general register is zero-extended, a slot keeps its other bytes.
                value.AsSpan(4).Clear();
                if (m.To.Kind == 2) {
                    block.AsSpan(at + 4, 4).CopyTo(value.AsSpan(4));
                }
            }
            value.AsSpan(0, count).CopyTo(after.AsSpan(at, count));
        }
        return after;
    }

    static string Shown(Move[] moves) => string.Join(", ", moves.Select(m => $"{Spotted(m.To)} <- {Spotted(m.From)}"));
    static string Spotted(Spot s) => s.Kind switch {
        0 => $"{s.Gpr}", 1 => $"{s.Xmm}", 3 => $"#{s.Constant:x}", 5 => $"&[rsp+{s.Memory.Disp}]",
        2 => $"[rsp+{s.Memory.Disp}]", 4 => $"[rsp+{s.Memory.Disp}]x16", _ => $"[rsp+{s.Memory.Disp}]x32",
    };
}
