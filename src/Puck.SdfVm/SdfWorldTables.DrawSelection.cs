using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    private DrawSelection? m_selection;
    private int m_drawsShed;
    private int m_reachShed;
    private long m_drawShedStagings;
    private bool m_capacityRefused;
    private float m_stagedReach = float.PositiveInfinity;
    private SdfDisplayDemand? m_stagedEyes;

    private bool RetrySelection => m_capacityRefused || m_stagedReach != Grant.ResidentReach ||
        (float.IsFinite(m_stagedReach) && !ReferenceEquals(m_stagedEyes, MeshDemand?.Display));

    // No projection or roster walk on the usual path. A reach limit applies before any growth
    // request, so far-away draws do not even reserve table space. Both regions must fit a row:
    // dropping its look after admitting the record would leave an invisible draw.
    private StagedDraws SelectDraws(SdfFrame frame, SdfMeshDraws source) {
        m_drawsShed = m_reachShed = 0;
        m_stagedReach = Grant.ResidentReach;
        m_stagedEyes = MeshDemand?.Display;
        var bounded = float.IsFinite(m_stagedReach) && m_stagedEyes is { RenderedCount: > 0 };
        if (!bounded && EnsureMeshDrawCapacity(source.Count) == source.Count &&
            EnsureMeshEntryCapacity(source.EntryCount) == source.EntryCount) {
            m_capacityRefused = false;
            return new(source);
        }

        var selection = m_selection ??= new();
        selection.Collect(this, frame, source, out m_reachShed);
        var rows = bounded ? EnsureMeshDrawCapacity(selection.Candidates) : m_meshDrawCapacity;
        // A draw growth refusal can still leave room for a smaller entry table. Never repeat a
        // failed allocation of the whole entry table in the same staging.
        var entries = Math.Min(rows, selection.DistinctEntries);
        if (bounded || rows < source.Count || entries < source.EntryCount) {
            _ = EnsureMeshEntryCapacity(entries);
        }
        m_capacityRefused = !bounded || rows < selection.Candidates || m_entryCapacity < selection.DistinctEntries;
        selection.Admit(this, source, rows, m_entryCapacity);
        m_drawsShed = selection.Candidates - selection.Sources.Length;
        if (m_drawsShed > 0) { m_drawShedStagings++; }
        return new(source, selection);
    }

    // Scratch holds indices, never a second set of draws or mesh claims. Only the source row
    // map escapes to pick readbacks. It is immutable and shared until the survivor set changes.
    private sealed class DrawSelection {
        private readonly List<(float Priority, float Distance, int Row, int Entry)> m_order = [];
        private readonly List<int> m_kept = [];
        private int[] m_index = [];
        private byte[] m_floors = [];
        private (int Entry, int Next)[] m_rows = [];
        private (int Source, int First)[] m_entries = [];

        public int[] Sources { get; private set; } = [];
        public int Candidates => m_order.Count;
        public int DistinctEntries { get; private set; }
        public int EntryCount { get; private set; }
        public bool SingleTier { get; private set; }
        public int SourceEntry(int entry) => m_entries[entry].Source;
        public int FirstRowOf(int entry) => m_entries[entry].First;
        public int NextRowOf(int row) => m_rows[row].Next;
        public int EntryOf(int row) => m_rows[row].Entry;
        public int ProjectEntry(int entry) => m_index[entry];

        public void Collect(SdfWorldTables tables, SdfFrame frame, SdfMeshDraws source, out int beyond) {
            m_order.Clear();
            beyond = DistinctEntries = 0;
            ArrayCapacity.EnsureScratch(ref m_index, source.EntryCount).AsSpan(0, source.EntryCount).Fill(-1);

            var demand = tables.MeshDemand;
            for (var row = 0; row < source.Count; row++) {
                var draw = source[row];
                if (draw.Mesh is null) { continue; }
                var entry = source.RecordOf(row).Entry;
                // No conservative box means no distance rejection (for example a skin). A
                // rendered eye can protect a draw even outside the current view frustum.
                var priority = float.PositiveInfinity;
                var distance = 0f;
                if (!draw.FarOverlay && demand is not null && SdfMeshDemand.BoxOf(draw, frame.DynamicTransforms, out var center, out var half)) {
                    // Use the common bound for both tiers of this placement. A reach cut through
                    // a group must never keep the detail's record and drop its floor's rows.
                    if (draw.Band is { Role: not SdfMeshBandRole.None } band) {
                        var radius = new Vector3(band.Radius);
                        var (local, extent) = SdfMeshBox.ObjectBox(band.Center - radius, band.Center + radius,
                            draw.Displacement?.Source.Growth ?? SdfDisplacementGrowth.None, draw.Bend.Distance);
                        var box = SdfMeshBox.Placed(draw, local, extent, draw.PlacementIn(frame.DynamicTransforms));
                        (center, half) = (box.Center, box.AxisHalf);
                    }
                    if (float.IsFinite(tables.m_stagedReach) && demand.Display.DistanceTo(center, half) > tables.m_stagedReach) {
                        beyond++;
                        continue;
                    }
                    priority = demand.Priority(center, half);
                    distance = demand.Distance(center, half);
                }
                if (m_index[entry] == -1) { m_index[entry] = -2; DistinctEntries++; }
                m_order.Add((priority, distance, row, entry));
            }
        }

        // A band's two roles are complementary. When both roles do not fit, one role
        // draws unconditionally. Prefer a complete, resident floor and otherwise the detail.
        private void ChooseFloors(SdfWorldTables tables, SdfMeshDraws source) {
            ArrayCapacity.EnsureScratch(ref m_floors, source.EntryCount).AsSpan(0, source.EntryCount).Clear();
            for (var entry = 0; entry < source.EntryCount; entry++) {
                var band = source.Entry(entry).Band;
                if (band.Role != SdfMeshBandRole.Fine || band.FloorEntries <= 0 ||
                    band.FloorEntry < 0 || band.FloorEntry > source.EntryCount - band.FloorEntries ||
                    m_floors[band.FloorEntry] != 0) { continue; }
                m_floors[band.FloorEntry] = 1;
                for (var i = band.FloorEntry; i < band.FloorEntry + band.FloorEntries; i++) {
                    if (source.Entry(i) is { Band.IsFloor: true, Mesh: { } piece } && m_index[i] == -2 &&
                        tables.MeshStands(piece)) { continue; }
                    m_floors[band.FloorEntry] = 2;
                    break;
                }
            }
        }

        public void Admit(SdfWorldTables tables, SdfMeshDraws source, int rows, int entries) {
            SingleTier = Candidates > rows || DistinctEntries > entries;
            if (SingleTier) {
                ChooseFloors(tables, source);
                m_order.Sort(static (a, b) => {
                    var priority = b.Priority.CompareTo(a.Priority);
                    if (priority != 0) { return priority; }
                    var distance = a.Distance.CompareTo(b.Distance);
                    return distance != 0 ? distance : a.Row.CompareTo(b.Row);
                });
            }
            m_kept.Clear();
            var count = 0;
            foreach (var (_, _, row, entry) in m_order) {
                if (m_kept.Count >= rows) { break; }
                if (SingleTier && source.Entry(entry) is { Band.Role: not SdfMeshBandRole.None } look) {
                    var first = look.Band.IsFloor ? entry - look.Piece : look.Band.FloorEntry;
                    var useFloor = (uint)first < (uint)source.EntryCount && m_floors[first] == 1;
                    if (look.Band.IsFloor != useFloor) { continue; }
                }
                if (m_index[entry] < 0) {
                    // A later placement of an admitted look still fits when the entry table is full.
                    if (count >= entries) { continue; }
                    m_index[entry] = count++;
                }
                m_kept.Add(row);
            }
            if (SingleTier) { m_kept.Sort(); }
            var kept = CollectionsMarshal.AsSpan(m_kept);
            if (!kept.SequenceEqual(Sources)) { Sources = kept.ToArray(); }

            // Keep the source order on both sides, so moving a camera without changing the
            // survivors never reseats a row or changes a surface generation.
            ArrayCapacity.EnsureScratch(ref m_entries, count);
            ArrayCapacity.EnsureScratch(ref m_rows, Sources.Length);
            EntryCount = 0;
            for (var entry = 0; entry < source.EntryCount && EntryCount < count; entry++) {
                if (m_index[entry] < 0) { continue; }
                m_entries[EntryCount] = (entry, -1);
                m_index[entry] = EntryCount++;
            }
            for (var row = Sources.Length - 1; row >= 0; row--) {
                var entry = m_index[source.RecordOf(Sources[row]).Entry];
                m_rows[row] = (entry, m_entries[entry].First);
                m_entries[entry].First = row;
            }
        }
    }

    // Source identity, occupancy and journal endpoints stay the producer's. Its row and entry
    // addresses are projected together for recording, motion history, landing and row checks.
    private readonly struct StagedDraws(SdfMeshDraws source, DrawSelection? selection = null) {
        public bool Projected => selection is not null;
        public int[]? Sources => selection?.Sources;
        public SdfMeshRows? Rows => source.Rows;
        public object Roster => source.Roster;
        public long Revision => source.Revision;
        public long Serial => source.Serial;
        public GpuRowChanges? Changes => source.Changes;
        public SdfMeshStagingCause? Cause => source.Cause;
        public long EntryRevision => source.EntryRevision;
        public long EntrySerial => source.EntrySerial;
        public GpuRowChanges? EntryChanges => source.EntryChanges;
        public int Count => Sources?.Length ?? source.Count;
        public int EntryCount => selection?.EntryCount ?? source.EntryCount;
        public int SourceEntry(int entry) => selection?.SourceEntry(entry) ?? entry;
        public int FirstRowOf(int entry) => selection?.FirstRowOf(entry) ?? source.FirstRowOf(entry);
        public int NextRowOf(int row) => selection?.NextRowOf(row) ?? source.NextRowOf(row);
        public SdfMeshDraw this[int row] => source[Sources?[row] ?? row];
        public ulong Occupancy(int row) {
            var original = Sources?[row] ?? row;
            return Rows is null && original != row ? (ulong)original + 1 : source.Occupancy(original);
        }
        public ulong EntryOccupancy(int entry) => source.EntryOccupancy(SourceEntry(entry));
        public SdfMeshDraw RecordOf(int row) => selection is null ? source.RecordOf(row) :
            source.RecordOf(selection.Sources[row]) with { Entry = selection.EntryOf(row) };
        public SdfMeshEntry Entry(int entry) {
            var look = source.Entry(SourceEntry(entry));
            var band = look.Band;
            if (selection is null || band.Role == SdfMeshBandRole.None) { return look; }
            if (selection.SingleTier) { band = default; }
            else if (band.Role == SdfMeshBandRole.Fine) {
                // Entries retain source order. The floor's whole run stays contiguous.
                var first = band.FloorEntry;
                var count = band.FloorEntries;
                var target = first >= 0 && count > 0 && first <= source.EntryCount - count ? selection.ProjectEntry(first) : -1;
                band = target >= 0 && selection.ProjectEntry(first + count - 1) == target + count - 1
                    ? band with { FloorEntry = target } : default;
            }
            return new(look.Mesh, look.Material, look.Tier, look.Trace, look.Piece, band);
        }
    }
}
