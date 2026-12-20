namespace Puck.Formats;

/// <summary>Computes CPU and GPU memory budget requirements for a plan.</summary>
public static class Budgets {
    static ulong Round(ulong x, ulong a) => (x + a - 1) / a * a;

    public static ulong Slots(Plan p) => (ulong)PresentSlot.Region((int)p.PresentSize);

    public static ulong Envs(Plan p) => p.Blocks.Skip(1).Aggregate(0UL, (sum, b) => sum + Round(24 + 8UL * (ulong)(b.Reads.Count + b.Writes.Count), 8));

    /// <summary>Returns the maximum <c>TickInput</c> size in bytes accepted by <paramref name="p"/>, using <paramref name="layouts"/> for command sizes.</summary>
    public static ulong MaxTickInput(Plan p, Func<Digest, LayoutDescriptor> layouts) {
        var eventPorts = (ulong)p.Ports.Count(x => x.Kind is PortKind.EventIn or PortKind.EventOut);
        ulong size = 8 + 1 + 32 + 2 + 34 * eventPorts;
        size += 2 + p.Seats.Aggregate(0UL, (s, seat) => s + 4 + (ulong)layouts(seat.Layout).Size);
        size += 2 + p.Ports.Where(x => x.Kind == PortKind.SampledIn).Aggregate(0UL, (s, x) => s + 46 + x.MaxBytes);
        size += 2 + p.Ports.Where(x => x.Kind == PortKind.EventIn).Aggregate(0UL, (s, x) => s + (ulong)x.Capacity * (46 + x.MaxBytes));
        size += 2 + 10 * (ulong)p.Ports.Count(x => x.Kind == PortKind.EventOut);
        return size;
    }

    /// <summary>Returns runtime CPU memory in bytes excluding arena and present slots: <c>TickEnv</c> structs plus retained inputs.</summary>
    public static ulong Running(Plan p, Func<Digest, LayoutDescriptor> layouts) => Envs(p) + (p.Rate * MaxTickInput(p, layouts));

    public static ulong CpuNeed(Plan next, IEnumerable<Plan> predecessors, Func<Digest, LayoutDescriptor> layouts) {
        var running = Running(next, layouts);
        // The predecessor ticks until the switch completes; reserve only the excess runtime memory not reused by the next plan.
        ulong Beside(Plan a) => Running(a, layouts) is var r && r < running ? r : r - running;
        var old = predecessors.Select(a => a.ArenaSize + Slots(a) + Beside(a)).DefaultIfEmpty(0UL).Max();
        return old + next.ArenaSize + Slots(next) + running;
    }

    /// <summary>Returns required GPU memory in bytes: two halves per frame in flight across both the active and replacement programs.</summary>
    public static ulong GpuNeed(Plan p) => p.PresentSize == 0 ? 0 : 4 * Round((ulong)PresentSlot.Size((int)p.PresentSize) - 64, 64);

    /// <summary>Validates that <paramref name="next"/> fits within its declared GPU memory budget, throwing <c>BUD02</c> otherwise.</summary>
    public static void CheckGpu(string world, Plan next) => Require.That(GpuNeed(next) <= next.Budget.GpuDeclared, "BUD02",
        $"World '{world}' requires {GpuNeed(next)} bytes of GPU memory, exceeding declared budget of {next.Budget.GpuDeclared} bytes (4 rounded present-slot halves for a {next.PresentSize}-byte present block). Reduce present data or raise `budget gpu`.");

    /// <summary>Validates that <paramref name="next"/> and its predecessors fit within the declared CPU memory budget, throwing <c>BUD01</c> otherwise.</summary>
    public static void CheckCpu(string world, Plan next, IEnumerable<Plan> predecessors, Func<Digest, LayoutDescriptor> layouts) {
        var preds = predecessors.ToList();
        var need = CpuNeed(next, preds, layouts);
        if (need > next.Budget.CpuDeclared) {
            var terms = new (string Name, ulong Bytes)[] {
                ("the arena", next.ArenaSize), ("the predecessor", need - (next.ArenaSize + Slots(next) + Envs(next) + next.Rate * MaxTickInput(next, layouts))),
                ("retained inputs", next.Rate * MaxTickInput(next, layouts)), ("present slots", Slots(next)),
            }.OrderByDescending(t => t.Bytes).Take(2);
            throw new Refusal("BUD01", $"World '{world}' requires {need} bytes of CPU memory, exceeding declared budget of {next.Budget.CpuDeclared} bytes (largest: {string.Join(", ", terms.Select(t => $"{t.Name} {t.Bytes} bytes"))}). Lower a capacity or raise `budget cpu`.");
        }
    }
}
