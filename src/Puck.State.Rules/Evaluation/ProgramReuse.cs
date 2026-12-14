namespace Puck.State.Rules;

// Each walk covers only the ordinary operands of one frame region. Deferred bodies and bound bodies own regions of
// their own. The first visited occurrence stores its answer in place. Later occurrences can only load after that
// visit, because a halt that prevents the store also prevents every later visit within this region.
internal sealed class ProgramReuse {
    internal static ProgramReuse None { get; } = new(null);
    private readonly Dictionary<ProgramGraph.Node, int>? m_slots;
    private static readonly Puck.Abstractions.Collections.SharedPool<HashSet<ProgramGraph.Node>> Visited = new(static () => new());

    private ProgramReuse(Dictionary<ProgramGraph.Node, int>? slots) => m_slots = slots;

    // A repeated subtree of three or more nodes, or a repeated read that probes the key table, is read once and its
    // answer loaded at every later use: either costs more than the store and the loads that replace it.
    internal static ProgramReuse Plan(ProgramGraph.Node[] roots) {
        if (roots is not [_]) { return None; }
        var seen = Visited.Rent();
        try {
            Dictionary<ProgramGraph.Node, int>? slots = null;
            foreach (var node in ProgramGraph.Postfix(roots)) {
                if (node.CanReuse && Pays(node) && !seen.Add(node)) {
                    slots ??= [];
                    slots.TryAdd(node, slots.Count);
                }
            }
            return slots is null ? None : new ProgramReuse(slots);
        } finally {
            seen.Clear();
            Visited.Return(seen);
        }
    }

    internal int Count => m_slots?.Count ?? 0;

    internal static bool SameStableSource(CompiledProgram? first, CellKind firstKind, CompiledProgram? next, CellKind nextKind) =>
        ReferenceEquals(first, next) && firstKind == nextKind &&
        first?.Nodes is [{ CanReuse: true } node] && Pays(node);

    private static bool Pays(ProgramGraph.Node node) => (node.Length > 2) || node.ProbesKey;

    internal IEnumerable<(ProgramGraph.Node Node, int Store, int Load)> Emit(ProgramGraph.Node[] roots) {
        var slots = m_slots!;
        var seen = new bool[Count];
        foreach (var node in ProgramGraph.Postfix(roots, node => !slots.TryGetValue(node, out var slot) || !seen[slot])) {
            if (!slots.TryGetValue(node, out var slot)) {
                yield return (node, -1, -1);
            } else if (seen[slot]) {
                yield return (node, -1, slot);
            } else {
                seen[slot] = true;
                yield return (node, slot, -1);
            }
        }
    }
}
