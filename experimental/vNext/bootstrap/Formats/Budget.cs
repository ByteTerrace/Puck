namespace Puck.Formats;

/// <summary>Computes CPU and GPU memory budget requirements for a plan.</summary>
public static class Budgets {
    static ulong Round(ulong x, ulong a) => (x + a - 1) / a * a;

    public static ulong Slots(Plan p) => (ulong)PresentSlot.Region((int)p.PresentSize);

    /// <summary>Returns the bytes of the copy of the last completed state that a world goes back to after a fault, with an XXH3-128 digest for each page.</summary>
    public static ulong LastState(Plan p) => p.ArenaSize + (Round(p.ArenaSize, StateHash.BlockSize) / StateHash.BlockSize * StateDigest);
    const uint StateDigest = 16;

    public static ulong Envs(Plan p) => p.Blocks.Skip(1).Aggregate(0UL, (sum, b) => sum + Round(40 + 8UL * (ulong)(b.Inputs.Count), 8));

    /// <summary>Returns the maximum <c>TickInput</c> size in bytes accepted by <paramref name="p"/>, using <paramref name="layouts"/> for command sizes.</summary>
    public static ulong MaxTickInput(Plan p, Func<Digest, LayoutDescriptor> layouts) {
        ulong size = 8 + 1 + 32 + 2 + 34 * (ulong)(p.Ports.Count + p.Asks.Count);
        size += 2 + p.Seats.Aggregate(0UL, (s, seat) => s + 4 + (ulong)layouts(seat.Layout).Size);
        size += 2 + p.Ports.Aggregate(0UL, (s, x) => s + 14 + x.Size);
        size += 4 + p.Answers.Aggregate(0UL, (s, x) => s + (ulong)x.Askers * (42 + 18 + (ulong)layouts(x.Question).Size));
        size += 2 + p.Asks.Aggregate(0UL, (s, x) => s + (ulong)x.Places * (18 + (ulong)layouts(x.Answer).Size));
        return size;
    }

    /// <summary>Returns runtime CPU memory in bytes excluding arena and present slots: <c>TickEnv</c> structs plus retained inputs.</summary>
    public static ulong Running(Plan p, Func<Digest, LayoutDescriptor> layouts) => Envs(p) + (p.Rate * MaxTickInput(p, layouts));

    public static ulong CpuNeed(Plan next, IEnumerable<Plan> predecessors, Func<Digest, LayoutDescriptor> layouts) {
        var running = Running(next, layouts);
        // Reuse the old ring if the next plan fits. Otherwise both rings must fit until the switch (spec/budget.md §3).
        ulong Beside(Plan a) => Running(a, layouts) is var r && r < running ? r : r - running;
        var old = predecessors.Select(a => a.ArenaSize + LastState(a) + Slots(a) + Beside(a)).DefaultIfEmpty(0UL).Max();
        return old + next.ArenaSize + LastState(next) + Slots(next) + running;
    }

    /// <summary>Returns GPU bytes for two frames each of two programs. Round each pair of halves together to 64 bytes, excluding the slot header.</summary>
    public static ulong GpuNeed(Plan p) => p.PresentSize == 0 ? 0 : 4 * Round((ulong)PresentSlot.Size((int)p.PresentSize) - 64, 64);

    /// <summary>Validates that <paramref name="next"/> fits within its declared GPU memory budget, throwing <c>BUD02</c> otherwise.</summary>
    public static void CheckGpu(string world, Plan next) => Require.That(GpuNeed(next) <= next.Budget.GpuDeclared, "BUD02",
        $"World `{world}` needs {GpuNeed(next)} GPU bytes but declares {next.Budget.GpuDeclared}. Four copies each hold two {next.PresentSize}-byte blocks with padding. Reduce present data or raise `budget gpu`.");

    /// <summary>Validates that <paramref name="next"/> and its predecessors fit within the declared CPU memory budget, throwing <c>BUD01</c> otherwise.</summary>
    public static void CheckCpu(string world, Plan next, IEnumerable<Plan> predecessors, Func<Digest, LayoutDescriptor> layouts) {
        var preds = predecessors.ToList();
        var need = CpuNeed(next, preds, layouts);
        if (need > next.Budget.CpuDeclared) {
            var terms = new (string Name, ulong Bytes)[] {
                ("the arena", next.ArenaSize), ("the copy of the last completed state", LastState(next)), ("the predecessor", need - (next.ArenaSize + LastState(next) + Slots(next) + Envs(next) + next.Rate * MaxTickInput(next, layouts))),
                ("retained inputs", next.Rate * MaxTickInput(next, layouts)), ("present slots", Slots(next)),
            }.OrderByDescending(t => t.Bytes).Take(2);
            throw new Refusal("BUD01", $"World `{world}` needs {need} CPU bytes but declares {next.Budget.CpuDeclared} (including {string.Join(", ", terms.Select(t => $"{t.Name} {t.Bytes} bytes"))}). Lower a capacity or raise `budget cpu`.");
        }
    }
}
