using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // What the residency's lighting reservation is sized from (Reserve): the trace words the frame's static draws need.
    // The frame thread's alone, as Stage is.

    internal string? ResidencyPending {
        get {
            // The scene and first usable light are admission work. Later history sweeps
            // can keep improving a resident volume while the player moves.
            lock (m_gate) {
                if (SceneOwed) { return "its static trace scene is rebuilding"; }
                if (m_volumeReplacementOwed) { return "its irradiance floor awaits allocation"; }
                if (OwesViews) { return "its views await first light or a visible relight"; }
                if (m_gpuTrace?.UploadingScene == true) { return "its trace scene awaits device publication"; }
                return null;
            }
        }
    }

    // Sizes the residency's lighting reservation (SdfLightingHold): the table, the hit cache and the occluded-light masks
    // at their bound (MaskBytesOf) of the layout the frame asks for, which the probe service allocates as its first
    // relight, trace and keying of that layout run, a stage of the largest batch for each batch kept on the device at once
    // (SdfMeshProbeGpuWork.Stages), a camera sample's cache for every origin it reads (each view, and each bounded medium
    // the volume table holds), and the
    // trace words of the meshes the frame's static draws name, from the frame they
    // name them: before their words stand in the region, before a scene builds them, and long before the probe scenes
    // grow to hold them, so the pool counts them from the first while the bake fills the region.
    //
    // The layouts are a ladder the hold reserves the finest it has room for from (SdfLightingHold.Reserve): the tier and
    // levels the views ask for, then the coarse volume in place of the fine one, then one level fewer at a time down to
    // the coarsest level alone, the floor. Returns the tier and levels held, which the volume lays itself out at.
    private (SdfIndirectTier Tier, int Levels) Reserve(SdfFrame frame, int origins, SdfLightingHold hold, SdfIndirectTier tier) {
        var read = (((frame.IndirectLevels <= 0) || (frame.IndirectLevels >= SdfMeshIrradianceProbe.Levels)) ? SdfMeshIrradianceProbe.Levels : frame.IndirectLevels);
        var coarse = ((tier == SdfIndirectTier.High) ? SdfIndirectTier.Medium : tier);
        var count = (read + ((tier == SdfIndirectTier.High) ? 1 : 0));
        Span<(SdfIndirectTier Tier, int Levels)> rungs = stackalloc (SdfIndirectTier, int)[count];
        Span<(long Table, long Cache)> layouts = stackalloc (long, long)[count];
        var at = 0;

        rungs[at++] = (tier, read);
        if (tier == SdfIndirectTier.High) { rungs[at++] = (coarse, read); }
        for (var levels = (read - 1); (levels >= 1); levels--) { rungs[at++] = (coarse, levels); }

        var shared = checked((long)((SdfMeshProbeGpuWork.Stages * SdfMeshProbeGpuWork.BatchOutputBytes(probes: DrainBatchProbes)) + SdfMeshProbeGpuWork.CameraSampleCacheBytes(origins: origins)));

        for (at = 0; (at < count); at++) {
            var layout = Layout.Of(bounces: frame.IndirectBounces, levels: rungs[at].Levels, reach: 1f, tier: rungs[at].Tier, window: frame.IndirectWindow);
            var masks = MaskBytesOf(lights: frame.Lights.Count, slots: layout.TotalCount);

            layouts[at] = (Table: (long)SdfMeshProbeGpuWork.FeedbackBytes(volumeWords: (layout.TotalCount * SdfMeshIrradianceProbe.ProbeWords)), Cache: checked(((long)SdfMeshProbeGpuWork.HitCacheBytes(capacity: HitCapacityOf(layout: layout))) + masks + shared));
        }
        return rungs[hold.Reserve(layouts: layouts, traceBytes: hold.TraceBytesFor(frame))];
    }

    // The trace words a frame's static draws need in the probe scenes (SdfMeshIrradianceScene.EstimateGpuWords): each
    // geometry once, however many draws trace it, and each draw's instance. A draw adds what the scene would hold for it
    // (TraceDraws): its group's floor pieces where it traces the floor (at the placement's first piece), else its own
    // mesh, whether or not its words stand yet. Kept by the rows the draws' journal names, as the scene key is
    // (StaticKey), so a frame whose static draws stand costs nothing.
    internal sealed class TraceEstimate(SdfLightingGeometry geometry) {
        private readonly GpuRowCursor m_cursor = new();
        private readonly GpuUploadRuns m_runs = new(capacity: GpuRegion.MaxCopyRuns);
        private readonly GpuRowCursor m_entryCursor = new();
        private readonly GpuUploadRuns m_entryRuns = new(capacity: GpuRegion.MaxCopyRuns);
        // Each geometry's draws and its block's words, as estimated when its first draw came.
        private readonly Dictionary<SdfMeshIrradianceScene.GeometryKey, (int Draws, long Words)> m_geometries = [];
        // The mesh each row traces (its own, or the floor whose pieces it traces), null for a row that adds nothing, and
        // whether it traces a floor.
        private SdfMesh?[] m_traced = [];
        private bool[] m_floors = [];
        private int m_extent;
        public void Clear() {
            foreach (var key in m_geometries.Keys) { geometry.Remove(key); }
            m_geometries.Clear();
            m_traced = [];
            m_floors = [];
            m_extent = 0;
            m_instanceWords = 0;
            geometry.Cover();
        }
        private long m_instanceWords;

        // Folds the rows the journal names since the last update and returns the words in all.
        public long Update(SdfMeshDraws draws) {
            // A row's traced mesh reads its look, so the window follows the entry journal too.
            if (draws.CollectResolved(entries: m_entryRuns, entryCursor: m_entryCursor, rowCursor: m_cursor, rows: m_runs)) {
                for (var row = 0; (row < m_extent); row++) { Remove(row: row); }
            }
            if (m_traced.Length < draws.Count) {
                var size = ArrayCapacity.Grown(current: m_traced.Length, required: draws.Count);

                Array.Resize(array: ref m_traced, newSize: size);
                Array.Resize(array: ref m_floors, newSize: size);
            }
            for (var row = draws.Count; (row < m_extent); row++) { Remove(row: row); }
            for (var run = 0; (run < m_runs.Count); run++) {
                var end = (m_runs.Start(index: run) + m_runs.Length(index: run));

                for (var row = m_runs.Start(index: run); (row < end); row++) {
                    Remove(row: row);

                    var draw = draws[row];

                    if (!draw.InStaticScene) { continue; }
                    if (draw.Trace is { } floor) {
                        if (draw.Piece != 0) { continue; }
                        m_traced[row] = floor;
                        m_floors[row] = true;
                    } else {
                        m_traced[row] = draw.Mesh;
                        m_floors[row] = false;
                    }
                    Change(row: row, sign: 1);
                }
            }
            m_extent = draws.Count;
            m_cursor.Commit();
            m_entryCursor.Commit();
            geometry.Cover();
            return m_instanceWords;
        }
        private void Remove(int row) {
            if (m_traced[row] is null) { return; }
            Change(row: row, sign: -1);
            m_traced[row] = null;
        }
        // Adds (sign one) or takes back (minus one) what a row's traced mesh, or each piece of its floor, adds.
        private void Change(int row, int sign) {
            var mesh = m_traced[row]!;
            var pieces = (m_floors[row] ? mesh.PieceCount : 1);

            for (var piece = 0; (piece < pieces); piece++) {
                var (key, words, instance) = SdfMeshIrradianceScene.EstimateGpuWords(error: TraceError, mesh: (m_floors[row] ? mesh.Piece(index: piece) : mesh));
                var (count, held) = (m_geometries.TryGetValue(key: key, value: out var entry) ? entry : (0, words));

                m_instanceWords += (sign * instance);
                count += sign;
                if (count == 0) {
                    _ = m_geometries.Remove(key: key);
                    geometry.Remove(key);
                    continue;
                }
                if (count == 1 && sign > 0) { geometry.Add(key, held * sizeof(uint)); }
                m_geometries[key] = (count, held);
            }
        }
    }
}
