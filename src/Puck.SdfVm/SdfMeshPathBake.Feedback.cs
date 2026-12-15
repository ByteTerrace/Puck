namespace Puck.SdfVm;

/// <summary>Admission history of a surface across detail and floor replacements.</summary>
public struct SdfSpeculativeDetail {
    private long m_serial;
    private long m_camera;
    private int m_quiet;
    public int RequiredQuietFrames { get; private set; }
    public long ReleasedBytes { get; private set; }
    public readonly bool Waiting => ReleasedBytes > 0;

    public void Reclaim(long bytes, long serial, long camera) {
        m_serial = serial;
        m_camera = camera;
        ReleasedBytes = bytes;
        m_quiet = 0;
        RequiredQuietFrames = (int)Math.Min(int.MaxValue, 2L * Math.Max(SdfMeshTier.BiasQuietFrames, RequiredQuietFrames));
    }

    // The same floor may have been selected alongside the unused fine band. Seeing it again
    // after the exchange cannot by itself undo that eviction. A new view can supply new demand.
    public bool Observe(bool near, SdfSelectionUse use, long serial, long camera) {
        if (!near && (use != SdfSelectionUse.Used || serial <= m_serial || camera == m_camera)) { return false; }
        this = default;
        return true;
    }

    public bool Fits(long spare, long estimate, int elapsed) {
        if (spare < Math.Max(estimate, ReleasedBytes)) {
            m_quiet = 0;
            return false;
        }
        m_quiet = (int)Math.Min(RequiredQuietFrames, (long)m_quiet + elapsed);
        return m_quiet >= RequiredQuietFrames;
    }

    public void Admitted() {
        ReleasedBytes = 0;
        m_quiet = 0;
    }
}

public sealed partial class SdfMeshPathBake {
    private readonly HashSet<SdfMesh> m_optionalPieces = new(ReferenceEqualityComparer.Instance);
    private readonly List<(float Pixel, int Index, int Tier)> m_optionalCandidates = [];
    private (long Selection, long Camera, long Product, long Named, float Reach) m_pricedSelection;
    private long m_speculativeBytes;
    private long m_speculativeEvictions;
    private long m_speculativeStarts;
    private long m_speculativeReturns;
    private float m_eyeReach = SdfMeshDemand.NearDistance;

    private bool UnusedDetail(Group group, SdfWorldTables tables) =>
        !group.Live && !group.SharedMinimum && group.Mesh is { } mesh &&
        tables.SelectionUseOf(mesh, out _) == SdfSelectionUse.Unused && Beyond(group, tables.Grant.Demand, m_eyeReach);

    private void Classify(Group group, bool speculative) {
        if (group.Speculative == speculative) { return; }
        group.Speculative = speculative;
        m_finerDemandRevision++;
    }

    private long PriceSelection(SdfFrame frame) {
        m_eyeReach = MathF.Max(SdfMeshDemand.NearDistance, frame.Settings.InteractionReach);
        if (m_observedTables is not { } tables) { return 0; }
        var key = (tables.SelectionSerial, tables.Grant.Demand.CameraRevision, m_productRevision, m_regionNamedBytes, m_eyeReach);
        if (m_pricedSelection == key) { return m_speculativeBytes; }
        m_pricedSelection = key;
        for (var i = 0; i < m_keepers.Count; i++) {
            var group = m_keepers[i];
            if (!CanEvict(group) || !group.DrawsOwn || ReferenceEquals(group.Mesh, group.KeptFloor)) { continue; }
            Classify(group, UnusedDetail(group, tables));
            if (!group.Speculative) { continue; }
            var mesh = group.Mesh!;
            for (var piece = 0; piece < mesh.PieceCount; piece++) { _ = m_optionalPieces.Add(mesh.Piece(piece)); }
        }
        m_speculativeBytes = m_optionalPieces.Count > 0 ? tables.MeshStore.ReclaimableBytes(tables, m_optionalPieces) : 0;
        m_optionalPieces.Clear();
        return m_speculativeBytes;
    }

    private bool OptionalUpgrade(Group group) {
        if (group.Live || group.SharedMinimum || group.Replaces is not null || group.Ahead ||
            !group.DrawsOwn || group.Mesh is not { } mesh || m_observedTables is not { } tables) { return false; }
        var demand = tables.Grant.Demand;
        var use = tables.SelectionUseOf(mesh, out var serial);
        var near = !Beyond(group, demand, m_eyeReach);
        if (group.DetailHistory.Waiting && group.DetailHistory.Observe(near, use, serial, demand.CameraRevision)) {
            group.DeclinedTier = TierDecline.None;
        }
        Classify(group, !near && use == SdfSelectionUse.Unused);
        return group.Speculative || group.DetailHistory.Waiting;
    }

    private void AdmitOptional(SdfFrame frame, int elapsed, long spare, ref int inFlight, ref bool replaced, ref long filled) {
        m_optionalCandidates.Sort(static (a, b) => a.Pixel.CompareTo(b.Pixel) is var order and not 0 ? order : a.Index.CompareTo(b.Index));
        foreach (var (_, index, tier) in m_optionalCandidates) {
            var old = m_groups[index];
            var bytes = old.PlacedBytes;
            var estimate = SdfMeshTier.BytesAt(bytes, old.Tier, tier) - bytes;
            var cost = Math.Max(old.DetailHistory.ReleasedBytes, estimate);
            if (!old.DetailHistory.Fits(spare, cost, elapsed) || inFlight >= SdfMeshTier.MaxInFlight) { continue; }
            var started = Retier(frame, index, old, tier, cost);
            if (started == TierStart.None) { continue; }
            if (old.DetailHistory.Waiting) { m_speculativeReturns++; }
            m_groups[index].DetailHistory.Admitted();
            m_speculativeStarts++;
            spare -= cost;
            filled += cost;
            if (started == TierStart.Baking) {
                inFlight++;
                replaced = true;
            }
        }
        m_optionalCandidates.Clear();
    }
}
