using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Reorders pure straight-line stretches depth-first (Sethi and Ullman, 1970) to reduce live-register pressure when spills occur.
/// </summary>
/// <remarks>
/// Vector operations emit one lane after another and interleave their intermediates, keeping all lanes live across long formulas;
/// depth-first scheduling completes one result and its private operands before starting the next. Out-of-order CPUs execute either order.
/// </remarks>
static class Order {
    /// <summary>Returns a reordered copy of <paramref name="f"/>'s operations, or <see langword="null"/> if the order is unchanged.</summary>
    public static List<Operation>? Run(MachineFunction f) {
        var made = new List<Operation>(f.Operations.Count);
        var moved = false;
        for (var at = 0; at < f.Operations.Count;) {
            var end = at;
            while (end < f.Operations.Count && Moves(f.Operations[end])) {
                end++;
            }
            if (end - at > 3) {
                moved |= Stretch(f, at, end, made);
            } else {
                made.AddRange(f.Operations[at..end]);
            }
            if (end < f.Operations.Count) {
                made.Add(f.Operations[end++]);
            }
            at = end;
        }
        return moved ? made : null;
    }

    /// <summary>Returns whether <paramref name="o"/> is pure and flag-independent enough to reorder within a basic-block stretch.</summary>
    static bool Moves(Operation o) => !o.KeepCarry && o.Defines.Length > 0
        && o.Code is Code.Arith or Code.Unary or Code.Compare or Code.Select or Code.Convert or Code.Load or Code.Address or Code.AddressOf or Code.Divide or Code.MultiplyWide or Code.MultiplyCarryless or Code.Checksum or Code.Packed;

    static bool Stretch(MachineFunction f, int from, int to, List<Operation> made) {
        var ops = f.Operations;
        // Keep adjacent Select ops sharing a comparison grouped so only the first emits cmp/test.
        var starts = new List<int>();
        for (var i = from; i < to; i++) {
            if (i == from || !Together(ops[i - 1], ops[i])) {
                starts.Add(i);
            }
        }
        starts.Add(to);
        var count = starts.Count - 1;
        var (needs, wanted) = (new SortedSet<int>[count], new bool[count]);
        var (gave, read) = (new Dictionary<int, int>(), new Dictionary<int, List<int>>());
        int? looked = null;
        for (var n = 0; n < count; n++) {
            var mine = needs[n] = [];
            for (var i = starts[n]; i < starts[n + 1]; i++) {
                foreach (var u in ops[i].Uses) {
                    if (u.IsRegister) {
                        if (gave.TryGetValue(u.Register, out var by) && by != n) {
                            mine.Add(by);
                            wanted[by] = true;
                        }
                        if (!read.TryGetValue(u.Register, out var readers)) {
                            read.Add(u.Register, readers = []);
                        }
                        readers.Add(n);
                    }
                }
                // Preserve memory-read order in node code where other threads may observe it (spec/pir.md §3.4).
                if (f.Ordered && (ops[i].Code == Code.Load || ops[i].Uses.Any(u => u.IsMemory))) {
                    if (looked is { } before && before != n) {
                        mine.Add(before);
                    }
                    looked = n;
                }
                foreach (var d in ops[i].Defines) {
                    // Preserve WAW and WAR register dependencies against prior writers and readers.
                    if (gave.TryGetValue(d, out var by) && by != n) {
                        mine.Add(by);
                    }
                    if (read.Remove(d, out var readers)) {
                        mine.UnionWith(readers);
                        mine.Remove(n);
                    }
                    gave[d] = n;
                }
            }
        }
        var (done, moved, open) = (new bool[count], false, new Stack<(int Piece, IEnumerator<int> Needs)>());
        var next = 0;
        // Schedule roots (unused within the stretch) depth-first, then any remaining pieces ordered only by WAW/WAR edges.
        foreach (var root in Enumerable.Range(0, count).Where(n => !wanted[n]).Concat(Enumerable.Range(0, count)).ToArray()) {
            if (!done[root]) {
                done[root] = true;
                open.Push((root, needs[root].GetEnumerator()));
            }
            while (open.TryPeek(out var top)) {
                if (top.Needs.MoveNext()) {
                    if (!done[top.Needs.Current]) {
                        done[top.Needs.Current] = true;
                        open.Push((top.Needs.Current, needs[top.Needs.Current].GetEnumerator()));
                    }
                    continue;
                }
                open.Pop();
                moved |= top.Piece != next++;
                made.AddRange(ops[starts[top.Piece]..starts[top.Piece + 1]]);
            }
        }
        return moved;
    }

    static bool Together(Operation a, Operation b) => a.Code == Code.Select && b.Code == Code.Select && a.Cmp == b.Cmp && a.From == b.From && a.Tests == b.Tests
        && (Selector.Wide(a.From) ? 4 : 2) is var at && a.Uses.AsSpan(0, at).SequenceEqual(b.Uses.AsSpan(0, at));
}
