using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Puts operations in another order where a function has more values alive than there are registers: each result is made whole, with all that only it
/// needs, before the next one begins. A vector's step is one operation for each lane, so its lanes come out side by side, and a long formula
/// holds what it works on for all of them at once; lane after lane it holds one lane's (the depth first order of Sethi and Ullman, 1970, over
/// the graph that a stretch without jumps is). The processor runs what is ready in either order.
/// </summary>
static class Order {
    /// <summary>The operations in that order, or null where it is the one they have.</summary>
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

    /// <summary>Whether an operation only gives registers from registers and from what memory holds: no jump, no write, and no flag that another one waits for.</summary>
    static bool Moves(Operation o) => !o.KeepCarry && o.Defines.Length > 0
        && o.Code is Code.Arith or Code.Unary or Code.Compare or Code.Select or Code.Convert or Code.Load or Code.Address or Code.AddressOf or Code.Divide or Code.MultiplyWide or Code.MultiplyCarryless or Code.Checksum or Code.Packed;

    static bool Stretch(MachineFunction f, int from, int to, List<Operation> made) {
        var ops = f.Operations;
        // Choices by one condition stay together, for only the first of them compares. Each piece of the stretch begins here.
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
                // In node code other threads can see in which order memory is read (spec/pir.md §3.4).
                if (f.Ordered && (ops[i].Code == Code.Load || ops[i].Uses.Any(u => u.IsMemory))) {
                    if (looked is { } before && before != n) {
                        mine.Add(before);
                    }
                    looked = n;
                }
                foreach (var d in ops[i].Defines) {
                    // What it overwrites was made and read before.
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
        // First what nothing here reads, each with all it needs; then what is left, which only gives way to what came later.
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
