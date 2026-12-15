using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    // Preserve the source row addresses of caster changes until lighting next reads them.
    // A projection can replace the entire row map, so a change there invalidates that map.
    private readonly GpuUploadRuns m_traceCasters = new(capacity: GpuRegion.MaxCopyRuns);
    private bool m_allTraceCasters;

    private void TraceCasterChanged(int row) {
        if (m_currentDrawRows.Projected) { m_allTraceCasters = true; }
        else { m_traceCasters.Add(start: row, length: 1); }
    }

    // A reader belongs to the installed trace scene. It survives a device change and can also
    // consume a frame without device tables, as an offline lighting measurement does. Each row
    // names a run in the volume's immutable scene snapshot, possibly empty or a multi-piece floor.
    // Only Install advances that baseline. A dropped build leaves every pending change visible.
    internal sealed partial class TraceCasters {
        private readonly record struct Pieces(int Start, int Count, bool Floor, bool Omitted, bool Invalid);
        private Pieces[] m_installed = [];
        private Pieces[] m_building = [];
        private int m_installedExtent;
        private ulong m_readStore;
        private HashSet<int> m_changed = [];
        private HashSet<int> m_buildRows = [];
        private int m_buildExtent;
        private readonly List<SdfMesh> m_omitted = [];
        private bool m_invalidBefore;
        private bool m_invalidAfter;
        private readonly Dictionary<(ByReference<SdfMesh> Mesh, Matrix4x4 Matrix, int Material), (int Delta, int Example)> m_deltas = [];

        // The static-draw key as StaticKey last folded it, and what it read: the list and its journal, the journal serial and
        // list revision, and per draw whether it was static and its own digest. A frame whose journal names only rows that
        // are and were not static, or that digest as they did, keeps the key without reading the rest of the list. A row's
        // element reads its look (its trace, mesh and piece), so the key follows the entry journal too (CollectResolved): a
        // change of look re-keys the rows naming its entries, and a tier swap under one trace keeps each row's element.
        private readonly GpuRowCursor m_keyCursor = new();
        private readonly GpuRowCursor m_keyEntryCursor = new();
        private readonly GpuUploadRuns m_keyEntryRuns = new(capacity: GpuRegion.MaxCopyRuns);

        private MultisetDigest m_keyValue;
        private int m_keyStatic;
        private int m_keyExtent;
        private long m_skipKeyThrough;

        private ulong[] m_drawKeys = [];
        private bool[] m_drawStatic = [];
        private readonly HashSet<int> m_staticRows = [];
        private readonly GpuUploadRuns m_keyRuns = new(capacity: GpuRegion.MaxCopyRuns);

        // An order-independent multiset digest, updated only for cursor-named rows; packing leaves the scene standing.
        internal (MultisetDigest Key, int Draws) Read(SdfFrame frame, SdfWorldTables? tables) {
            var draws = frame.DrawRows;
            var region = tables?.MeshStore;
            var whole = draws.CollectResolved(entries: m_keyEntryRuns, entryCursor: m_keyEntryCursor, rowCursor: m_keyCursor, rows: m_keyRuns);

            // Region arrivals and caster changes have their own clock. A landing can move the
            // traced product without writing a single host row. Cover skipped table generations too.
            var store = region is null ? 0UL : ReferenceSerial.Of(region);
            if (store != m_readStore) { whole = true; m_readStore = store; }
            if (tables is not null) {
                if (tables.m_allTraceCasters) { whole = true; }
                if (!whole) {
                    var changes = tables.m_traceCasters;
                    for (var run = 0; run < changes.Count; run++) {
                        var start = changes.Start(run);
                        var end = Math.Min(draws.Count, start + changes.Length(run));
                        if (end > start) { m_keyRuns.Add(start: start, length: end - start); }
                    }
                }
                tables.m_traceCasters.Clear();
                tables.m_allTraceCasters = false;
            }
            if (whole) {
                m_keyRuns.Clear();
                m_keyRuns.Add(start: 0, length: draws.Count);
                m_changed.UnionWith(m_staticRows);
                SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.SceneWhole);
                m_keyValue = MultisetDigest.Empty; m_keyStatic = 0;
                Array.Clear(array: m_drawStatic); Array.Clear(array: m_drawKeys);
                m_staticRows.Clear();
            }
            if (m_drawKeys.Length < draws.Count) { var size = ArrayCapacity.Grown(m_drawKeys.Length, draws.Count); Array.Resize(array: ref m_drawKeys, newSize: size); Array.Resize(array: ref m_drawStatic, newSize: size); }
            for (var row = draws.Count; (row < m_keyExtent); row++) {
                if (m_drawStatic[row]) { m_keyValue = m_keyValue.Remove(element: m_drawKeys[row]); m_keyStatic--; }
                m_drawStatic[row] = false; m_drawKeys[row] = 0;
                if (m_staticRows.Remove(item: row)) { m_changed.Add(row); }
            }
            for (var run = 0; (run < m_keyRuns.Count); run++) {
                for (var row = m_keyRuns.Start(index: run); (row < (m_keyRuns.Start(index: run) + m_keyRuns.Length(index: run))); row++) {
                    if (m_drawStatic[row]) { m_keyValue = m_keyValue.Remove(element: m_drawKeys[row]); m_keyStatic--; }
                    var draw = draws[row];
                    var isStatic = draw.InStaticScene;

                    if (isStatic || m_drawStatic[row]) { m_changed.Add(row); }
                    m_drawStatic[row] = isStatic;
                    if (isStatic) { m_staticRows.Add(item: row); } else { m_staticRows.Remove(item: row); }
                    m_drawKeys[row] = (isStatic ? DrawKey(draw: in draw, region: region) : 0);
                    if (isStatic) { m_keyValue = m_keyValue.Add(element: m_drawKeys[row]); m_keyStatic++; }
                }
            }
            m_keyExtent = draws.Count;
            if (SdfRowChecks.SkipSceneRequested) { m_skipKeyThrough = ((draws.Serial + SdfMovedTransforms.History) + 2); SdfRowChecks.SkipSceneRequested = false; }
            if (draws.Serial <= m_skipKeyThrough) {
                SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.SceneSkipped);
                // Leave this consumer's cursor at its previous endpoint until its history expires.
            } else { m_keyCursor.Commit(); m_keyEntryCursor.Commit(); }
            return (m_keyValue, m_keyStatic);
        }
        // A static row's element of the scene key: what the scene holds for it (TraceDraws), so a row whose drawn mesh moves
        // to another tier while it traces its group's floor keeps the key. The mesh counts by reference, as the scene holds
        // it, the transform and material by their bits. Zero, which the digest's mix leaves out, stands for a row that
        // adds nothing to the scene.
        private static ulong DrawKey(in SdfMeshDraw draw, SdfMeshRegionStore? region) => ((draw.Trace is { } trace) &&
            ((region is null) || FloorStands(trace: trace, region: region, omitted: null)))
            ? ((draw.Piece == 0) ? DrawElement(material: draw.Material, mesh: trace, objectToWorld: draw.FixedPlacement) : 0UL)
            : DrawElement(material: draw.Material, mesh: draw.Mesh, objectToWorld: draw.FixedPlacement);
        private static ulong DrawElement(SdfMesh mesh, in Matrix4x4 objectToWorld, int material) {
            var hash = ProbeHash.Create();

            hash.Add(value: ReferenceSerial.Of(value: mesh));
            hash.AddBits(value: in objectToWorld);
            hash.Add(value: unchecked((uint)material));
            return hash.Value;
        }
        // Appends what the trace scene holds for one static row: its drawn mesh, or where the row's placement traces its
        // group's floor (SdfMeshDraw.Trace), every piece of that floor once, at the placement's first piece. With a region
        // (`region`, the residency's mesh store) it appends only meshes whose words stand there, which is all a probe job can
        // bind (SdfMeshRegionStore.TryProbeScene): a floor with a piece that does not stand gives way to the row's drawn mesh,
        // and a mesh left out is added to `omitted`, whose standing later makes the next scene build due (OmittedStands).
        private static int TraceDraws(in SdfMeshDraw draw, SdfMeshRegionStore? region, List<SdfMesh> omitted, ref SdfMeshDraw[] into, int count) {
            if ((draw.Trace is { } trace) && ((region is null) || FloorStands(trace: trace, region: region, omitted: (draw.Piece == 0) ? omitted : null))) {
                if (draw.Piece != 0) { return count; }
                for (var piece = 0; (piece < trace.PieceCount); piece++) {
                    var traced = (draw with { Mesh = trace.Piece(index: piece), Piece = 0, Trace = null });

                    if (!traced.IsStatic) { continue; }
                    Append(draw: in traced, into: ref into, count: ref count);
                }
                return count;
            }
            if ((region is not null) && !region.Stands(mesh: draw.Mesh)) {
                omitted.Add(item: draw.Mesh);
                return count;
            }
            Append(draw: (draw with { Trace = null }), into: ref into, count: ref count);
            return count;

            static void Append(in SdfMeshDraw draw, ref SdfMeshDraw[] into, ref int count) {
                if (count == into.Length) { into = RentedArrays.Grow(array: into, keep: count, minimumLength: Math.Max(val1: 16, val2: (2 * count))); }
                into[count++] = draw;
            }
        }
        // Whether every static piece of a floor stands in the region; the placement's first row records the pieces that do not.
        private static bool FloorStands(SdfMesh trace, SdfMeshRegionStore region, List<SdfMesh>? omitted) {
            var stands = true;

            for (var piece = 0; (piece < trace.PieceCount); piece++) {
                var mesh = trace.Piece(index: piece);

                if (region.Stands(mesh: mesh)) { continue; }
                stands = false;
                if (omitted is null) { break; }
                omitted.Add(item: mesh);
            }
            return stands;
        }

        internal (int Count, int Floors, SdfMesh[] Omitted) Capture(SdfFrame frame, SdfMeshRegionStore? region,
            SdfMeshDraw[] before, ref SdfMeshDraw[] after, bool unplaced, bool omitted) {
            var draws = frame.DrawRows;
            // An abandoned or refused build did not advance the installed baseline.
            // Collect its uncommitted changes before capturing a replacement.
            if (m_buildRows.Count != 0) {
                m_changed.UnionWith(m_buildRows);
                m_buildRows.Clear();
            }
            if (m_building.Length < draws.Count) {
                m_building = new Pieces[ArrayCapacity.Grown(m_building.Length, draws.Count)];
            } else {
                Array.Clear(m_building, 0, draws.Count);
            }
            var count = 0;
            var floors = 0;
            m_invalidAfter = false;
            m_omitted.Clear();
            foreach (var row in m_staticRows) {
                var prior = row < m_installedExtent ? m_installed[row] : default;
                // A missing floor can make every piece of its detail trace instead, including
                // rows which traced nothing when the first piece owned the complete floor.
                if (!unplaced && !prior.Omitted && !m_changed.Contains(row) && !(omitted && draws[row].Trace is not null)) {
                    if (after.Length - count < prior.Count) {
                        after = RentedArrays.Grow(after, keep: count, minimumLength: Math.Max(count + prior.Count, 2 * count));
                    }
                    before.AsSpan(prior.Start, prior.Count).CopyTo(after.AsSpan(count));
                    m_building[row] = prior with { Start = count };
                    m_invalidAfter |= prior.Invalid;
                    count += prior.Count;
                    if (prior.Floor) { floors++; }
                    continue;
                }

                m_changed.Add(row);
                var draw = draws[row];
                var floor = draw.Trace is not null && draw.Piece == 0;
                if (floor) { floors++; }
                var missing = m_omitted.Count;
                var start = count;
                count = TraceDraws(in draw, region, m_omitted, ref after, count);
                var matrix = draw.FixedPlacement;
                var invalid = count > start && matrix != draw.FixedPlacement;
                m_invalidAfter |= invalid;
                m_building[row] = new(start, count - start, floor, missing != m_omitted.Count, invalid);
            }
            // Reading a lighting key for the next frame can edit the journal while the
            // worker compares this snapshot. Both the row set and its extent belong to
            // the snapshot until the build lands.
            (m_changed, m_buildRows) = (m_buildRows, m_changed);
            m_buildExtent = draws.Count;
            return (count, floors, m_omitted.ToArray());
        }

        // Only changed rows enter this cancellation. Relocating a row, reordering a palette's
        // copies, or replacing a detail that still traces its floor can leave the same caster.
        // Cancel by reference, transform and material across rows, once per occurrence.
        internal bool CollectBoxes(SdfMeshDraw[] before, SdfMeshDraw[] after, List<SdfMeshBox> boxes) {
            if (m_invalidBefore || m_invalidAfter) { return false; }
            try {
                foreach (var row in m_buildRows) {
                    var old = row < m_installedExtent ? m_installed[row] : default;
                    var current = row < m_buildExtent ? m_building[row] : default;
                    for (var i = old.Start; i < old.Start + old.Count; i++) { Add(in before[i], -1, ~i); }
                    for (var i = current.Start; i < current.Start + current.Count; i++) { Add(in after[i], 1, i); }
                }
                foreach (var (delta, example) in m_deltas.Values) {
                    if (delta == 0) { continue; }
                    var draw = example < 0 ? before[~example] : after[example];
                    if (!SdfMeshBox.TryOfFixed(in draw, out var box)) { return false; }
                    for (var count = Math.Abs(delta); count > 0; count--) { boxes.Add(box); }
                }
                return true;
            } finally {
                m_deltas.Clear();
            }
        }

        private void Add(in SdfMeshDraw draw, int sign, int index) {
            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(m_deltas,
                (draw.Mesh, draw.FixedPlacement, draw.Material), out _);
            entry.Delta += sign;
            entry.Example = index;
        }

        internal void Install() {
            (m_installed, m_building) = (m_building, m_installed);
            m_installedExtent = m_buildExtent;
            m_invalidBefore = m_invalidAfter;
            m_buildRows.Clear();
            m_omitted.Clear();
        }
    }
}
