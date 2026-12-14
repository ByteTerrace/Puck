namespace Puck.SdfVm;

// A copy of a static template that moves to another template (a responding row whose holding swapped its creation)
// keeps drawing the template it drew until the one it names has a mesh to draw, and that template bakes ahead of
// everything else. A responding row's other creations are templates nothing draws until a swap shows one, so their
// groups bake only once a copy names them; without a stand-in the copy would draw nothing (a blank screen, a missing
// door) for as long as that bake waits behind the rest of the world's. No variant is baked before it is shown.
//
// The invariant: the dresser draws every copy whose previous template drew through that template, never through
// none, until each group of the template it now names shows what a settled bake of it shows: its own product past the
// floor an arrival plans first, or no surface (RangeShown and DrawOutcome). Enforced by
// DressedCopiesOf, the one list the dresser reads a group's copies from (FrameAccess.CopiesOf). Demand reads the
// copies a template is named by and those still standing in on it (CopiesOf), so the template a copy names is
// measured, planned and baked as if it already drew, and the one it stands in on keeps its demand until the copy
// leaves it. Where it stops: a stand-in is kept only across a frame whose program shares the held one's field
// (SdfProgram.SharesField, which keeps every group), and only for a copy whose motion identity and scale the frame
// before named at the same index, so a recomposed program or a template baked at another scale draws each copy as it
// names. A copy list the journal proves position by position (SdfFrame.MeshCopyChanges) keeps the stand-ins of the
// positions it holds across a change of its count; one it cannot prove draws each copy as it names once its count moves.
public sealed partial class SdfMeshPathBake {
    // Each copy standing in, by its index in the frame's copies, with the template range it still draws.
    private readonly Dictionary<int, SdfMeshTemplateRange> m_standIns = [];
    // The copies the dresser draws at the instances a stand-in moves (the membership index elsewhere), by instance.
    private readonly Dictionary<int, List<int>> m_drawnCopies = [];
    // The copies demand reads at the instances a stand-in holds (the membership index elsewhere), by instance.
    private readonly Dictionary<int, List<int>> m_heldCopies = [];
    // The instances of the templates a stand-in waits on, whose groups bake first (Prioritized, RaiseAwaited).
    private readonly HashSet<int> m_awaitedInstances = [];
    // One more each time the stand-ins' lists are laid again (IndexStandIns), and its value when ServeAhead last named
    // the meshes they wait on.
    private long m_standInsRevision;
    private long m_standInsNamed = -1L;

    // Decides the stand-ins after the membership index is rebuilt: a copy at the same index and with the same motion
    // identity as before, whose template moved from one that draws to one that does not yet, stands in on the one it
    // drew (its earlier stand-in, if it stood in already). Under the gate, on the frame's thread.
    private void PlaceStandIns(SdfFrame frame, CopyLayout[] previous) {
        var held = ((m_standIns.Count == 0) ? null : new Dictionary<int, SdfMeshTemplateRange>(dictionary: m_standIns));

        m_standIns.Clear();
        if (frame.Program.SharesField(other: m_program) && (previous.Length == m_copyLayout.Length)) {
            for (var index = 0; (index < m_copyLayout.Length); index++) {
                var now = m_copyLayout[index];

                DecideStandIn(before: in previous[index], held: held, index: index, motionIdentity: now.MotionIdentity, range: now.TemplateRange, scale: now.Scale);
            }
        }
        IndexStandIns();
    }
    // Decides the stand-ins after a narrow update of the membership index (IndexCopies), as PlaceStandIns decides them over
    // the whole list: only a position whose layout changed or that stands in can stand in after it, since every other
    // position names the template it named before, which is the one it drew, and a position past the copies or new to
    // them has no template it drew. Reads the layouts the copies had, so it runs before the changed positions take their
    // new ones, and leaves the lists to IndexStandIns. Under the gate, on the frame's thread.
    private void PlaceStandInsAt(IReadOnlyList<SdfMeshInstance> copies, List<int> changed) {
        var held = ((m_standIns.Count == 0) ? null : new Dictionary<int, SdfMeshTemplateRange>(dictionary: m_standIns));

        m_standIns.Clear();
        if (held is not null) {
            foreach (var (index, _) in held) { Decide(index: index); }
        }
        foreach (var index in changed) {
            if ((held is null) || !held.ContainsKey(key: index)) { Decide(index: index); }
        }

        void Decide(int index) {
            if ((index >= copies.Count) || (index >= m_copyLayout.Length)) { return; }
            var copy = copies[index];

            DecideStandIn(before: in m_copyLayout[index], held: held, index: index, motionIdentity: copy.MotionIdentity, range: copy.TemplateRange, scale: copy.Scale);
        }
    }
    // Stands the copy at an index in on the template it drew, where it names another that does not draw yet and its
    // motion identity and scale are those the layout before held.
    private void DecideStandIn(int index, SdfMeshTemplateRange? range, object? motionIdentity, float scale, in CopyLayout before, Dictionary<int, SdfMeshTemplateRange>? held) {
        // The pose a copy carries scales the template it names, so it draws the one it drew only at that one's scale.
        if ((range is not { } named) || (motionIdentity is null) || (scale != before.Scale) || !Equals(objA: motionIdentity, objB: before.MotionIdentity)) { return; }

        var drew = (((held is not null) && held.TryGetValue(key: index, value: out var standing)) ? standing : before.TemplateRange);

        if ((drew is not { } old) || (old == named) || RangeShown(range: named, settled: true) || !RangeShown(range: old, settled: false)) { return; }
        m_standIns[index] = old;
    }
    // Lets each copy whose template now draws go back to it, and ranks what the rest still wait on first, at every
    // prepared frame. The instances the released copies drew at and named are touched (TouchCopyKey), since their lists
    // change. Under the gate, after the frame's groups have moved and before the measure reads the awaited instances.
    private void ReleaseStandIns() {
        if (m_standIns.Count == 0) { return; }

        List<int>? released = null;

        foreach (var (copy, _) in m_standIns) {
            if ((m_copyLayout[copy].TemplateRange is not { } range) || RangeShown(range: range, settled: true)) { (released ??= []).Add(item: copy); }
        }
        if (released is not null) {
            CollectStandInKeys();
            foreach (var copy in released) { _ = m_standIns.Remove(key: copy); }
            IndexStandIns();
            CollectStandInKeys();
            foreach (var instance in m_standInKeys) { TouchCopyKey(key: (false, instance)); }
            m_standInKeys.Clear();
            m_copyLayoutRevision++;
        }
        RaiseAwaited();
    }
    // Rebuilds the drawn and held lists at the instances the stand-ins touch from the membership index.
    private void IndexStandIns() {
        m_standInsRevision++;
        m_drawnCopies.Clear();
        m_heldCopies.Clear();
        m_awaitedInstances.Clear();
        foreach (var (copy, old) in m_standIns) {
            var range = m_copyLayout[copy].TemplateRange!.Value;

            for (var instance = range.FirstInstance; (instance < (range.FirstInstance + range.InstanceCount)); instance++) {
                _ = ListAt(table: m_drawnCopies, instance: instance).Remove(item: copy);
                _ = m_awaitedInstances.Add(item: instance);
            }
            for (var instance = old.FirstInstance; (instance < (old.FirstInstance + old.InstanceCount)); instance++) {
                Insert(copies: ListAt(table: m_drawnCopies, instance: instance), copy: copy);
                Insert(copies: ListAt(table: m_heldCopies, instance: instance), copy: copy);
            }
        }

        List<int> ListAt(Dictionary<int, List<int>> table, int instance) {
            if (!table.TryGetValue(key: instance, value: out var copies)) {
                table[instance] = copies = (m_instanceCopies.TryGetValue(key: instance, value: out var named) ? [.. named] : []);
            }
            return copies;
        }
        static void Insert(List<int> copies, int copy) {
            var at = copies.BinarySearch(item: copy);

            if (at < 0) { copies.Insert(index: ~at, item: copy); }
        }
    }
    // Ranks the groups a stand-in waits on, and the leaders baking their geometry, ahead of every other group now, rather
    // than when the measure's sweep next reaches them (Prioritized keeps them there).
    private void RaiseAwaited() {
        foreach (var instance in m_awaitedInstances) {
            for (var at = m_groups.FirstOf(dynamic: false, key: instance); (at >= 0); at = m_groups.NextOf(index: at)) {
                var group = m_groups[at];

                if (group.Done || group.Retired) { continue; }
                RaiseFirst(group: group);
                if (group.Leader is { Done: false } leader) { RaiseFirst(group: leader); }
            }
        }
    }
    // Ranks a group something draws in its place waits on (a stand-in's template, a held form) ahead of every other group
    // now, in view, and its waiter with it.
    private static void RaiseFirst(Group group) {
        group.Priority = float.MaxValue;
        group.InView = true;
        if (group.Waiter is { } waiter) { waiter.Priority = float.MaxValue; waiter.NeedsCoverage = true; }
    }
    // A template can hold a copy while it has a surface. A successor takes the copy when every group has settled
    // and its surfaces stand in the region.
    private bool RangeShown(SdfMeshTemplateRange range, bool settled) {
        for (var key = range.FirstInstance; key < range.FirstInstance + range.InstanceCount; key++) {
            for (var at = m_groups.FirstOf(dynamic: false, key: key); at >= 0; at = m_groups.NextOf(index: at)) {
                var group = m_groups[at];

                if (group.Retired) { continue; }
                if (!settled) {
                    if (group.Shown is { Lost: false }) { return true; }
                    continue;
                }
                var outcome = DrawOutcome(group, m_observedTables);
                if (outcome != SdfProductOutcome.Ready && outcome != SdfProductOutcome.Empty) { return false; }
            }
        }
        return settled;
    }

    // The copies at a static template's instance: those the dresser draws there, or those demand reads there (the copies
    // naming it and those standing in on it). Null where the instance is no template's.
    private IReadOnlyList<int>? StandInCopiesOf(int instance, bool drawn) =>
        (((m_standIns.Count > 0) && (drawn ? m_drawnCopies : m_heldCopies).TryGetValue(key: instance, value: out var copies))
            ? copies
            : m_instanceCopies.GetValueOrDefault(key: instance));
    // The copies the dresser draws a group's mesh for (FrameAccess.CopiesOf): none for a group riding a form its owner
    // does not draw (Forms).
    private IReadOnlyList<int>? DressedCopiesOf(SdfMeshBakeGroup group) => (group.Dynamic
        ? (Dormant(group: group) ? Array.Empty<int>() : CopiesOf(group: group))
        : StandInCopiesOf(instance: group.FirstInstance, drawn: true));
    // Whether a stand-in waits on a group's template, or a body waits on a group of the form it names (Forms).
    private bool AwaitedByStandIn(Group group) => (group.Dynamic
        ? HeldForm(group: group)
        : ((m_awaitedInstances.Count > 0) && m_awaitedInstances.Contains(item: group.FirstInstance)));
}
