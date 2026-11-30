namespace Puck.SdfVm;

// The material ids a mesh's triangles name: the material order of the group whose bake numbered them
// (SdfMeshBakeGroup.MaterialOrder), and whether every triangle names one of its places
// (SdfMeshGeometryBuilder.MaterialsClosed), which no triangle of a group holding a world segment or a stride-carrying warp
// does. A draw adds its material word to each triangle's id (sdfMeshMaterialOf, and every CPU reader of a draw's
// materials), so a mesh numbered in one order draws a group of another by one offset where every place moved alike.
internal readonly record struct SdfMeshNumbering(int[] Order, bool Closed) {
    // The offset a draw of a mesh numbered so adds to its triangles' ids to name another order's materials place for place:
    // zero where the orders are the same array or hold the same ids, the one difference every place moved by where all moved
    // alike (a palette registered before them came or went), and null otherwise (an order of another length, places that
    // moved apart, or a mesh whose triangles may name an id no place holds, which an offset would move too).
    public int? ShiftTo(int[] to) {
        if (ReferenceEquals(objA: Order, objB: to) || Order.AsSpan().SequenceEqual(other: to)) { return 0; }
        if (!Closed || (Order.Length != to.Length) || (Order.Length == 0)) { return null; }

        var shift = (to[0] - Order[0]);

        for (var place = 1; (place < Order.Length); place++) {
            if ((to[place] - Order[place]) != shift) { return null; }
        }
        return shift;
    }
}

// The same place-based material mapping serves live variants and the store's canonical palette.
internal static class SdfMeshMaterials {
    // The renumbering a decode applies to the triangle ids it writes, from the entry's canonical ids to the taking group's,
    // or null when the ids are held as stored: they are the same, or `to` names two places by one id and could not be
    // renumbered back by place.
    // A restore (`restoring`) renumbers to the ids the restored mesh already carries (SdfMeshStorage.WritesMaterialsIn)
    // whether or not they could be renumbered back by place, since the mesh holds them either way.
    internal static Remap? RemapOf(int[] from, int[]? to, bool restoring = false) => (((to is null) || from.AsSpan().SequenceEqual(other: to) || (!restoring && (to.Distinct().Count() != to.Length))) ? null : new Remap(from, to, detectCollision: true));

    // Writes ids renumbered by place as Renumber does, and notes whether a mesh can be held in `to`'s ids and renumbered
    // from them again: it cannot when an id outside `from` (one no shape of the group owns, which renumbering keeps) is one
    // of `to`'s, where it would read as a place. A decode that meets one holds the entry's ids instead.
    internal sealed class Remap {
        private readonly Dictionary<uint, uint> m_ids;
        private readonly HashSet<uint>? m_targets;

        public Remap(int[] from, int[] to, bool detectCollision = false) {
            m_ids = new(from.Length);
            for (var place = 0; place < from.Length; place++) {
                var id = unchecked((uint)from[place]);
                m_ids.TryAdd(id, place < to.Length ? unchecked((uint)to[place]) : id);
            }
            if (detectCollision) { m_targets = [.. to.Select(static id => unchecked((uint)id))]; }
        }

        public uint Renumber(uint id) => m_ids.GetValueOrDefault(id, id);
        public bool Collided { get; private set; }

        public void Apply(Span<uint> ids) {
            foreach (ref var id in ids) {
                if (m_ids.TryGetValue(id, out var mapped)) { id = mapped; }
                else if (m_targets!.Contains(id)) { Collided = true; }
            }
        }
    }

    // Shapes are keyed by material place, never by a program's palette registration. Keep ids no shape owns
    // unchanged, and reserve them before choosing canonical ids so a load cannot mistake one for a place.
    internal static int[] Canonical(IReadOnlyList<SdfMesh> pieces, int[] materials) {
        if (materials.Length == 0) { return []; }
        var owned = materials.ToHashSet();
        HashSet<uint>? outside = null;

        void Reserve(ReadOnlySpan<uint> values) {
            foreach (var value in values) {
                if (!owned.Contains(unchecked((int)value))) { (outside ??= []).Add(item: value); }
            }
        }

        foreach (var piece in pieces) {
            using var held = piece.Hold();

            for (var level = 0; (level <= piece.Levels.Count); level++) { Reserve(values: held.LevelMaterials(level: level).Span); }
        }

        var canonical = new int[materials.Length];
        var next = 0U;

        for (var place = 0; (place < canonical.Length); place++) {
            while (outside?.Contains(item: next) ?? false) { next++; }
            canonical[place] = unchecked((int)next++);
        }

        return canonical;
    }
}
