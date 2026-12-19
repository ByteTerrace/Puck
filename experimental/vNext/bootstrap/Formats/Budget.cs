namespace Puck.Formats;

/// <summary>The needs of spec/budget.md §3 and §4.</summary>
public static class Budgets {
    static ulong Round(ulong x, ulong a) => (x + a - 1) / a * a;

    public static ulong Slots(Plan p) => (ulong)PresentSlot.Region((int)p.PresentSize);

    public static ulong Envs(Plan p) => p.Blocks.Skip(1).Aggregate(0UL, (sum, b) => sum + Round(24 + 8UL * (ulong)(b.Reads.Count + b.Writes.Count), 8));

    /// <summary>The largest TickInput the plan accepts; <paramref name="layouts"/> gives each seat's command size.</summary>
    public static ulong MaxTickInput(Plan p, Func<Digest, LayoutDescriptor> layouts) {
        var eventPorts = (ulong)p.Ports.Count(x => x.Kind is PortKind.EventIn or PortKind.EventOut);
        ulong size = 8 + 1 + 32 + 2 + 34 * eventPorts;
        size += 2 + p.Seats.Aggregate(0UL, (s, seat) => s + 4 + (ulong)layouts(seat.Layout).Size);
        size += 2 + p.Ports.Where(x => x.Kind == PortKind.SampledIn).Aggregate(0UL, (s, x) => s + 46 + x.MaxBytes);
        size += 2 + p.Ports.Where(x => x.Kind == PortKind.EventIn).Aggregate(0UL, (s, x) => s + (ulong)x.Capacity * (46 + x.MaxBytes));
        size += 2 + 10 * (ulong)p.Ports.Count(x => x.Kind == PortKind.EventOut);
        return size;
    }

    /// <summary>What a running world has beside its arena and slots: its TickEnvs and its retained inputs.</summary>
    public static ulong Running(Plan p, Func<Digest, LayoutDescriptor> layouts) => Envs(p) + (p.Rate * MaxTickInput(p, layouts));

    public static ulong CpuNeed(Plan next, IEnumerable<Plan> predecessors, Func<Digest, LayoutDescriptor> layouts) {
        var running = Running(next, layouts);
        // Until the switch the old plan ticks, so what it runs with stands too, less what the next one then takes over.
        ulong Beside(Plan a) => Running(a, layouts) is var r && r < running ? r : r - running;
        var old = predecessors.Select(a => a.ArenaSize + Slots(a) + Beside(a)).DefaultIfEmpty(0UL).Max();
        return old + next.ArenaSize + Slots(next) + running;
    }

    /// <summary>A present slot's two halves for each of two frames in flight, and as much for the program that takes over.</summary>
    public static ulong GpuNeed(Plan p) => p.PresentSize == 0 ? 0 : 4 * Round((ulong)PresentSlot.Size((int)p.PresentSize) - 64, 64);

    /// <summary>The same for what the frame shows (BUD02).</summary>
    public static void CheckGpu(string world, Plan next) => Require.That(GpuNeed(next) <= next.Budget.GpuDeclared, "BUD02",
        $"world '{world}' needs {GpuNeed(next)} of gpu but declares {next.Budget.GpuDeclared}: four times what it shows, {next.PresentSize} bytes now and a tick before; show less or raise 'budget gpu'");

    /// <summary>The composer's refusal when the need exceeds the declaration (BUD01).</summary>
    public static void CheckCpu(string world, Plan next, IEnumerable<Plan> predecessors, Func<Digest, LayoutDescriptor> layouts) {
        var preds = predecessors.ToList();
        var need = CpuNeed(next, preds, layouts);
        if (need > next.Budget.CpuDeclared) {
            var terms = new (string Name, ulong Bytes)[] {
                ("the arena", next.ArenaSize), ("the predecessor", need - (next.ArenaSize + Slots(next) + Envs(next) + next.Rate * MaxTickInput(next, layouts))),
                ("retained inputs", next.Rate * MaxTickInput(next, layouts)), ("present slots", Slots(next)),
            }.OrderByDescending(t => t.Bytes).Take(2);
            throw new Refusal("BUD01", $"world '{world}' needs {need} of cpu but declares {next.Budget.CpuDeclared}: {string.Join(", ", terms.Select(t => $"{t.Name} {t.Bytes}"))}; lower a capacity or raise 'budget cpu'");
        }
    }
}
