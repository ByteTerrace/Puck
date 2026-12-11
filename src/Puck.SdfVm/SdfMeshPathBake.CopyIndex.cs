using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

// The copy-membership index: the one answer to which rigid copies draw a group's mesh, read by demand (CopiesOf) and by
// the dresser (FrameAccess.CopiesOf, DressedCopiesOf). It holds no poses: a moving copy keeps its membership and supplies
// its matrix through m_copyPoses.
//
// Invariant: after a prepared frame the index is the index a rebuild from that frame's copies gives (IndexCopiesWhole),
// and every listed group whose copies differ from those the last dress read is either touched for the dresser
// (TouchCopies, beside a move of m_copyLayoutRevision) or covered by a move of m_copyLayoutWholeRevision, which has the
// dresser reconcile every group. Enforced here, by IndexCopies, the one door the frame's copies enter through, and by the
// stand-ins' doors (StandIns), which touch the instances they draw at.
//
// Why the touched groups are every group whose rows can change (SdfMeshDresser.DressGroup, PlacementBindings): a group's
// rows read its drawn mesh, floor, tiers, materials and trace (FrameAccess.MeshOf to TraceOf, moved only through Touch,
// or the whole list); the copies it is drawn at (FrameAccess.CopiesOf, which is DressedCopiesOf: the lists below, the
// stand-ins' drawn lists and the dormant forms); and, per placement, its copy's pose, revision, frame slot, material
// offset and identity, its slot's units and the program's object keys, which the dresser reposes from its own copy
// cursor, its slot pass and its program comparison, by row, with no group walk. So the copy lists are the one group
// input this file changes, and a list it changes names its key's groups here. A new input of DressedCopiesOf is touched
// here or moves the whole revision; one it does not is drawn stale with no error, which the row checks
// (SdfMeshDresser.CheckDress, world.rows check on) catch by comparing each dress with a rebuild.
public sealed partial class SdfMeshPathBake {
    // Each list holds its copies in ascending order, as a rebuild from the copies' order lays them, so a tick-locked
    // dress's canonical layout reads the same list whichever way the index was brought to the copies.
    private readonly Dictionary<int, List<int>> m_slotCopies = [];
    private readonly Dictionary<int, List<int>> m_instanceCopies = [];
    // The slots a fixed copy rides, each with the number of times the copies name it (CountFixed).
    private readonly Dictionary<int, int> m_fixedAssetSlots = [];
    // The instances of the frame's static templates: each keeps a list in m_instanceCopies however few copies name it, so
    // CopiesOf answers an empty list for a template nothing copies and no list for an instance that is no template's.
    private readonly HashSet<int> m_templateInstances = [];
    private CopyLayout[] m_copyLayout = [];
    private int[] m_copyAssetSlots = [];
    private SdfMeshTemplateRange[] m_copyTemplateRanges = [];
    // The same slots as a set, which CopiesOf asks of every dynamic group.
    private readonly HashSet<int> m_copyAssetSlotSet = [];
    // The copy journal's endpoint the layout was last compared at, the runs it named, and whether they are every copy
    // because the journal could not prove the window.
    private readonly GpuRowCursor m_copyCursor = new();
    private readonly GpuUploadRuns m_copyRuns = new(GpuRegion.MaxCopyRuns);
    private bool m_copiesWhole;

    // One more on every change of the copy index (IndexCopies, the stand-ins, the dormant forms), and on those of them
    // that name no group: the dresser reconciles every group when the second moves and the groups the bake touched when
    // only the first does (FrameAccess.CopyLayoutRevision, CopyLayoutWholeRevision).
    private long m_copyLayoutRevision;
    private long m_copyLayoutWholeRevision;

    // A template copy's scale and motion identity are what a stand-in is matched by across layouts (StandIns).
    private readonly record struct CopyLayout(int AssetSlot, SdfMeshTemplateRange? TemplateRange, bool IsDynamic, bool HasMesh, int[] OtherAssetSlots, object? MotionIdentity, float Scale);

    // How a prepared frame changed the copy index.
    private enum CopyIndexChange : byte { None, Narrow, Whole }

    // A narrow update's working sets, kept across frames so an update allocates nothing once warm: the positions whose
    // layout changed and those whose motion identity or scale alone did, the keys one copy is filed under, each key's
    // copies leaving and joining its list, a merged list, and the instances a stand-in draws at.
    private readonly List<int> m_changedCopies = [];
    private readonly List<int> m_refreshedCopies = [];
    private readonly List<(bool Dynamic, int Key)> m_copyKeys = [];
    private readonly Dictionary<(bool Dynamic, int Key), CopyEdit> m_copyEdits = [];
    private readonly Stack<CopyEdit> m_spareCopyEdits = new();
    private readonly List<int> m_mergedCopies = [];
    private readonly HashSet<int> m_standInKeys = [];

    private sealed class CopyEdit {
        public readonly List<int> Leaving = [];
        public readonly List<int> Joining = [];
    }

    // Brings the copy index to the frame's copies, comparing them at the positions the producer's journal names changed
    // since the last prepared frame (every position when it cannot prove that window). A narrow update moves each changed
    // position out of the keys its old layout filed it under and into those its new one does (KeysOf, the enumeration a
    // rebuild files by), keeps every list ascending (MergeCopies), and touches the listed groups of each key whose list it
    // changed and of each instance a stand-in draws at before or after (TouchCopyKey): with the dormant forms, whose
    // change moves the whole revision, those lists are every input of DressedCopiesOf. A position the journal does not
    // name holds the layout it held (the journal's stable rows), and the positions past a smaller count leave every list.
    // A frame whose template ranges or asset slots moved, whose journal lost its window across a count change, whose
    // program no longer shares the field the stand-ins were decided for, or that changed most of its copies is indexed
    // whole and names no group. It collects the cursor PrepareFrame commits. Under the gate, on the frame's thread, after
    // the demand measure is joined.
    private CopyIndexChange IndexCopies(SdfFrame frame) {
        var copies = frame.MeshInstances;
        var count = copies.Count;
        var held = m_copyLayout.Length;
        var whole = m_copyCursor.Collect(frame.MeshCopyChanges, frame.MeshCopyChangesSerial, copies, count, 0, m_copyRuns, force: (frame.MeshCopyChanges is null));

        m_copiesWhole = whole;
        if (!SameCopyLists(frame: frame) || (whole && (count != held))) {
            IndexCopiesWhole(frame: frame);
            return CopyIndexChange.Whole;
        }
        m_changedCopies.Clear();
        m_refreshedCopies.Clear();
        var standing = Math.Min(val1: count, val2: held);
        var refreshesStandIn = false;

        for (var run = 0; (run < m_copyRuns.Count); run++) {
            var start = m_copyRuns.Start(index: run);
            var end = Math.Min(val1: (start + m_copyRuns.Length(index: run)), val2: standing);

            SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.DressCopiesVisited, amount: Math.Max(val1: 0, val2: (end - start)));
            for (var index = start; (index < end); index++) {
                var old = m_copyLayout[index];
                var copy = copies[index];

                if (!SameLayout(copy: copy, layout: in old)) {
                    m_changedCopies.Add(item: index);
                } else if (!Equals(objA: old.MotionIdentity, objB: copy.MotionIdentity) || (BitConverter.SingleToInt32Bits(value: old.Scale) != BitConverter.SingleToInt32Bits(value: copy.Scale))) {
                    m_refreshedCopies.Add(item: index);
                    refreshesStandIn |= m_standIns.ContainsKey(key: index);
                }
            }
        }
        var changes = (m_changedCopies.Count + Math.Abs(value: (count - held)));

        if ((changes == 0) && !refreshesStandIn) {
            // Only what a stand-in is matched by moved, at copies that stand in on nothing: the layouts take it, so the
            // next decision compares with the frame before, as a rebuild's would.
            Refresh();
            return CopyIndexChange.None;
        }
        if (!frame.Program.SharesField(other: m_program) || ((2 * changes) > Math.Max(val1: count, val2: held))) {
            IndexCopiesWhole(frame: frame);
            return CopyIndexChange.Whole;
        }
        // The stand-ins are decided from the layouts the copies had, so before the changed positions take their new ones;
        // the instances they draw at before and after are touched, since their lists read the index (IndexStandIns).
        var standIns = (m_standIns.Count > 0);

        CollectStandInKeys();
        PlaceStandInsAt(changed: m_changedCopies, copies: copies);
        standIns |= (m_standIns.Count > 0);
        for (var at = 0; (at < m_changedCopies.Count); at++) {
            var index = m_changedCopies[at];
            var layout = LayoutOf(copy: copies[index]);

            EditCopy(copy: index, joining: false, layout: in m_copyLayout[index]);
            EditCopy(copy: index, joining: true, layout: in layout);
            m_copyLayout[index] = layout;
        }
        Refresh();
        for (var index = count; (index < held); index++) { EditCopy(copy: index, joining: false, layout: in m_copyLayout[index]); }
        if (count != held) { Array.Resize(array: ref m_copyLayout, newSize: count); }
        for (var index = held; (index < count); index++) {
            m_copyLayout[index] = LayoutOf(copy: copies[index]);
            EditCopy(copy: index, joining: true, layout: in m_copyLayout[index]);
        }
        ApplyCopyEdits();
        if (standIns) {
            IndexStandIns();
            CollectStandInKeys();
        }
        foreach (var instance in m_standInKeys) { TouchCopyKey(key: (false, instance)); }
        m_standInKeys.Clear();
        m_copyLayoutRevision++;
        SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.DressCopyIndexNarrow);
        return CopyIndexChange.Narrow;

        void Refresh() {
            foreach (var index in m_refreshedCopies) {
                var copy = copies[index];

                m_copyLayout[index] = (m_copyLayout[index] with { MotionIdentity = copy.MotionIdentity, Scale = copy.Scale });
            }
        }
    }
    // Rebuilds the index from every copy of the frame and decides the stand-ins over the whole list, naming no group.
    private void IndexCopiesWhole(SdfFrame frame) {
        var previous = m_copyLayout;
        var copies = frame.MeshInstances;

        m_slotCopies.Clear();
        m_instanceCopies.Clear();
        m_fixedAssetSlots.Clear();
        m_templateInstances.Clear();
        m_copyAssetSlots = [.. frame.MeshAssetSlots];
        m_copyAssetSlotSet.Clear();
        m_copyAssetSlotSet.UnionWith(other: m_copyAssetSlots);
        m_copyLayout = new CopyLayout[copies.Count];
        for (var index = 0; (index < m_copyLayout.Length); index++) { m_copyLayout[index] = LayoutOf(copy: copies[index]); }
        m_copyLayoutRevision++;
        m_copyLayoutWholeRevision++;
        m_demandCopyLayout = true;
        m_demandCopyKeys.Clear();
        // Every static template's instances are indexed, with no copies, before the copies that name them: CopiesOf then
        // answers an empty list for a template nothing copies this frame, so it draws nothing rather than as itself.
        m_copyTemplateRanges = [.. frame.MeshTemplateRanges];
        foreach (var range in m_copyTemplateRanges) {
            for (var instance = range.FirstInstance; (instance < (range.FirstInstance + range.InstanceCount)); instance++) {
                _ = m_templateInstances.Add(item: instance);
                _ = m_instanceCopies.TryAdd(key: instance, value: []);
            }
        }
        for (var index = 0; (index < m_copyLayout.Length); index++) {
            KeysOf(into: m_copyKeys, layout: in m_copyLayout[index]);
            foreach (var key in m_copyKeys) {
                var table = (key.Dynamic ? m_slotCopies : m_instanceCopies);

                if (!table.TryGetValue(key: key.Key, value: out var indices)) { table.Add(key: key.Key, value: indices = []); }
                if ((indices.Count == 0) || (indices[^1] != index)) { indices.Add(item: index); }
            }
            CountFixed(delta: 1, layout: in m_copyLayout[index]);
        }
        PlaceStandIns(frame: frame, previous: previous);
        SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.DressCopyIndexWhole);
    }
    // Whether the frame's template ranges and asset slots are those the index was built from.
    private bool SameCopyLists(SdfFrame frame) {
        if ((m_copyAssetSlots.Length != frame.MeshAssetSlots.Count) || (m_copyTemplateRanges.Length != frame.MeshTemplateRanges.Count)) { return false; }
        for (var index = 0; (index < m_copyTemplateRanges.Length); index++) { if (m_copyTemplateRanges[index] != frame.MeshTemplateRanges[index]) { return false; } }
        for (var index = 0; (index < m_copyAssetSlots.Length); index++) { if (m_copyAssetSlots[index] != frame.MeshAssetSlots[index]) { return false; } }
        return true;
    }
    // Whether a copy is filed as a layout files it: the same keys (KeysOf), fixed slots and mesh, and for a template copy
    // the same scale, which a stand-in is drawn at.
    private static bool SameLayout(SdfMeshInstance copy, in CopyLayout layout) {
        if ((layout.AssetSlot != copy.AssetSlot) || (layout.TemplateRange != copy.TemplateRange) || (layout.IsDynamic != copy.IsDynamic) || (layout.HasMesh != (copy.Mesh is not null)) ||
            (layout.OtherAssetSlots.Length != copy.OtherAssetSlots.Count) || ((copy.TemplateRange is not null) && (layout.Scale != copy.Scale))) { return false; }
        for (var surface = 0; (surface < layout.OtherAssetSlots.Length); surface++) {
            if (layout.OtherAssetSlots[surface] != copy.OtherAssetSlots[surface]) { return false; }
        }
        return true;
    }
    private static CopyLayout LayoutOf(SdfMeshInstance copy) =>
        new(copy.AssetSlot, copy.TemplateRange, copy.IsDynamic, (copy.Mesh is not null), [.. copy.OtherAssetSlots], copy.MotionIdentity, copy.Scale);
    // The keys the index files a copy under (CopiesOf), in the group list's owner keys (GroupList.OwnerKey): each instance
    // of its template's range, or its asset slot and every other slot its surfaces ride. A rebuild and a narrow update
    // both file by this one enumeration.
    private static void KeysOf(in CopyLayout layout, List<(bool Dynamic, int Key)> into) {
        into.Clear();
        if (layout.TemplateRange is { } range) {
            for (var instance = range.FirstInstance; (instance < (range.FirstInstance + range.InstanceCount)); instance++) { into.Add(item: (false, instance)); }
            return;
        }
        into.Add(item: (true, layout.AssetSlot));
        foreach (var slot in layout.OtherAssetSlots) {
            if (slot != layout.AssetSlot) { into.Add(item: (true, slot)); }
        }
    }
    // Counts the slots a fixed copy rides in or out of m_fixedAssetSlots (GoesIntoStaticScene), once for each time its
    // layout names one.
    private void CountFixed(in CopyLayout layout, int delta) {
        if (layout.IsDynamic || (layout.TemplateRange is not null)) { return; }
        Count(slot: layout.AssetSlot);
        foreach (var slot in layout.OtherAssetSlots) { Count(slot: slot); }

        void Count(int slot) {
            var now = (m_fixedAssetSlots.GetValueOrDefault(key: slot) + delta);

            if (now > 0) { m_fixedAssetSlots[slot] = now; } else { _ = m_fixedAssetSlots.Remove(key: slot); }
        }
    }
    // Records that a copy leaves or joins the lists of every key a layout files it under.
    private void EditCopy(int copy, in CopyLayout layout, bool joining) {
        KeysOf(into: m_copyKeys, layout: in layout);
        foreach (var key in m_copyKeys) {
            if (!m_copyEdits.TryGetValue(key: key, value: out var edit)) {
                edit = (m_spareCopyEdits.TryPop(result: out var spare) ? spare : new CopyEdit());
                m_copyEdits.Add(key: key, value: edit);
            }
            (joining ? edit.Joining : edit.Leaving).Add(item: copy);
        }
        CountFixed(delta: (joining ? 1 : -1), layout: in layout);
    }
    // Applies the recorded edits to their lists, touching the groups of each key whose list changed.
    private void ApplyCopyEdits() {
        foreach (var (key, edit) in m_copyEdits) {
            var table = (key.Dynamic ? m_slotCopies : m_instanceCopies);
            var exists = table.TryGetValue(key: key.Key, value: out var list);

            edit.Leaving.Sort();
            edit.Joining.Sort();
            MergeCopies(into: m_mergedCopies, joining: edit.Joining, leaving: edit.Leaving, source: list);
            if (!exists || !CollectionsMarshal.AsSpan(list: m_mergedCopies).SequenceEqual(other: CollectionsMarshal.AsSpan(list: list))) {
                if ((m_mergedCopies.Count == 0) && (key.Dynamic || !m_templateInstances.Contains(item: key.Key))) {
                    _ = table.Remove(key: key.Key);
                } else if (list is null) {
                    table.Add(key: key.Key, value: [.. m_mergedCopies]);
                } else {
                    list.Clear();
                    list.AddRange(collection: m_mergedCopies);
                }
                if (exists || (m_mergedCopies.Count > 0)) { TouchCopyKey(key: key); }
            }
            edit.Leaving.Clear();
            edit.Joining.Clear();
            m_spareCopyEdits.Push(item: edit);
        }
        m_copyEdits.Clear();
        m_mergedCopies.Clear();
    }
    // Writes into `into` the ascending list `source` keeps once the copies leaving it go and those joining it come, each
    // copy once; both edits are ascending. A copy that leaves and joins stays.
    private static void MergeCopies(List<int>? source, List<int> leaving, List<int> joining, List<int> into) {
        into.Clear();
        var left = 0;
        var joined = 0;

        if (source is not null) {
            foreach (var copy in source) {
                while ((joined < joining.Count) && (joining[joined] < copy)) { Push(into: into, copy: joining[joined++]); }
                while ((left < leaving.Count) && (leaving[left] < copy)) { left++; }
                if ((left < leaving.Count) && (leaving[left] == copy)) { continue; }
                Push(into: into, copy: copy);
            }
        }
        while (joined < joining.Count) { Push(into: into, copy: joining[joined++]); }

        static void Push(List<int> into, int copy) {
            if ((into.Count == 0) || (into[^1] != copy)) { into.Add(item: copy); }
        }
    }
    // Touches every listed group filed under a key whose copies changed (TouchCopies), and owes the demand a measure of
    // them where their copies now stand (m_demandCopyKeys).
    private void TouchCopyKey((bool Dynamic, int Key) key) {
        for (var at = m_groups.FirstOf(dynamic: key.Dynamic, key: key.Key); (at >= 0); at = m_groups.NextOf(index: at)) { TouchCopies(group: m_groups[at]); }
        _ = m_demandCopyKeys.Add(item: key);
    }
    // Names a group whose copies changed to the dresser, as Touch names a drawn change. Its caller moves the copy layout
    // revision in the same hold of the gate (FrameAccess.CopyLayoutRevision), which is what has the dresser read the
    // touched groups; the product revision stands, since no group's drawn product moved.
    private void TouchCopies(Group group) {
        if (m_touchedAll) { return; }
        _ = m_touched.Add(group: group);
    }
    // Adds the instances a stand-in draws at (m_drawnCopies' keys) to the instances a change of the stand-ins touches.
    private void CollectStandInKeys() {
        foreach (var instance in m_drawnCopies.Keys) { _ = m_standInKeys.Add(item: instance); }
    }
    private IReadOnlyList<int>? CopiesOf(SdfMeshBakeGroup group) {
        if (!group.Dynamic) { return StandInCopiesOf(instance: group.FirstInstance, drawn: false); }
        if (!m_copyAssetSlotSet.Contains(item: group.Slot)) { return null; }
        return (m_slotCopies.TryGetValue(key: group.Slot, value: out var copies) ? copies : Array.Empty<int>());
    }
}
