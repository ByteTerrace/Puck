using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    private const int CompactRows = 256;
    private (long Capacity, long Payload, long Holes) m_packedCache;
    private long m_packedRows;
    private bool m_packingCache;
    private int m_packingLevel;
    private int m_packingSlot;
    private readonly List<CacheMove> m_moves = [];
    private readonly record struct CacheMove((int X, int Y, int Z) Cell, ProbeData Value, ProbeStorage Source) {
        public bool Matches(ProbeStorage other) => (Source, other) switch {
            (ProbeBlock a, ProbeBlock b) => a.HasHits == b.HasHits,
            (LightBlock a, LightBlock b) => a.Device == b.Device && ReferenceEquals(a.Inputs, b.Inputs),
            _ => false,
        };
    }

    // A short first batch or a partially accepted landing can leave holes without releasing a single row.
    // A replacement can also fragment the same byte count. Remember both at the start of a scan and after
    // allocation refusal so a stalled cache stays quiet until something actually changes. Under the gate.
    private (long Capacity, long Payload, long Holes) CacheShape => (m_cacheCapacity, m_cachePayload, m_cacheHoles);
    private bool OwesCompaction => m_packingCache ||
        (m_cacheCapacity - m_cachePayload > m_cachePayload / 6 && CacheShape != m_packedCache);

    // A cache row may outlive the rest of its trace batch by many window moves. Gather a
    // bounded slice under the gate. The epoch keeps every source alive while the upkeep
    // worker allocates and copies the slice with the gate open. A newer relight always wins.
    private void CompactCache() {
        using var hold = m_blocks.Enter();
        ProbeCache cache;
        lock (m_gate) {
            if (m_disposed || !OwesCompaction) { return; }
            if (!m_packingCache) {
                m_packingCache = true;
                m_packedCache = CacheShape;
                m_packingLevel = m_packingSlot = 0;
            }
            cache = m_levels[m_packingLevel].Cache;
            if (cache.CollectSparse(ref m_packingSlot, m_moves)) {
                m_packingSlot = 0;
                if (++m_packingLevel == m_levels.Length) { m_packingCache = false; }
            }
        }

        try {
            while (m_moves.Count > 0) { PackCompatible(cache, in hold); }
        } catch (HostMemoryRefusedException) {
            // No publication needs the space. Resume when a landing or release changes the cache.
            lock (m_gate) { m_packingCache = false; m_packedCache = CacheShape; }
        } finally {
            m_moves.Clear();
        }
    }

    private void PackCompatible(ProbeCache cache, in ReaderEpochs<Reclaimable>.Hold hold) {
        var match = m_moves[^1].Source;
        var start = m_moves.Count;
        for (var i = start - 1; i >= 0; i--) {
            if (!m_moves[i].Matches(match)) { continue; }
            --start;
            (m_moves[start], m_moves[i]) = (m_moves[i], m_moves[start]);
        }
        var count = m_moves.Count - start;
        ProbeStorage target = match is LightBlock light
            ? new LightBlock(count, light.Inputs, m_allocator, light.Device)
            : new ProbeBlock(count, m_allocator, payloadHits: ((ProbeBlock)match).HasHits);
        target.Charge(this);
        try {
            for (var row = 0; row < count; row++) {
                var move = m_moves[start + row];
                if (move.Source is ProbeBlock hits) {
                    hits.CopyTo(move.Value.HitIndex, target, row);
                    if (hits.HasHits) { hits.Hits(move.Value.HitIndex).CopyTo(((ProbeBlock)target).Hits(row)); }
                } else {
                    move.Source.CopyTo(move.Value.LightIndex, target, row);
                }
            }
            lock (m_gate) {
                for (var row = 0; row < count && !m_disposed; row++) {
                    var move = m_moves[start + row];
                    if (!cache.TryGetValue(move.Cell, out var current, in hold)) { continue; }
                    if (move.Source is ProbeBlock) {
                        if (current.HitsBlock != move.Value.HitsBlock || current.HitIndex != move.Value.HitIndex) { continue; }
                        current = current with { HitsBlock = target.Index, HitIndex = row };
                    } else {
                        if (current.ShadingBlock != move.Value.ShadingBlock || current.LightIndex != move.Value.LightIndex) { continue; }
                        current = current with { ShadingBlock = target.Index, LightIndex = row };
                    }
                    if (cache.TrySet(move.Cell, in current)) { m_packedRows++; }
                }
            }
        } finally {
            lock (m_gate) { target.Release(m_blocks); }
        }
        m_moves.RemoveRange(start, count);
    }
}
