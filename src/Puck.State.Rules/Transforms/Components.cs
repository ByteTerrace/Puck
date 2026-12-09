using System.Runtime.InteropServices;
using Puck.Abstractions.Collections;

namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    // One projection per arena and per set of rows (ArenaTransform.Components.Identity). Its graph is derived from the
    // arena's rows, so a new arena (a restore into a fresh one, a fork) builds its own from nothing, and a recompile that
    // addresses the same rows at the same capacities keeps the one it built.
    private static readonly Puck.Abstractions.CodeDerivedTable<StateArena, Dictionary<string, ComponentProjection>> ComponentProjections = new();

    private static bool TryComponents(in ArenaTransformContext context, ArenaTransform.Components components, out bool moved, out EffectRefusal refusal) {
        var projections = ComponentProjections.GetValue(key: context.Arena, derive: static _ => new Dictionary<string, ComponentProjection>(comparer: StringComparer.Ordinal));

        lock (projections) {
            if (!projections.TryGetValue(key: components.Identity, value: out var projection)) {
                projection = new ComponentProjection(shape: components);
                projections.Add(key: components.Identity, value: projection);
            }
            return projection.TryApply(components: components, context: in context, moved: out moved, refusal: out refusal);
        }
    }

    /// <summary>
    /// The graph a <see cref="ArenaTransform.Components"/> publishes, kept current from its rows. Each row it reads is
    /// followed by an <see cref="ArenaRowMirror"/>, which names the keys whose cells changed since the last firing (the
    /// committed changes, the open scopes' keys, and the keys a rewind may have taken back); the graph is a
    /// <see cref="DynamicComponents"/> over the members and active links; and each row it writes is followed too, so a
    /// cell a rewind, an undo or another writer moved is compared and written again.
    /// </summary>
    /// <remarks>
    /// <para>A firing applies every change the mirrors name in one batch: members join, links that gained an edge add it,
    /// then links that lost one cut it, so a rerouted link never splits what it still joins; the graph settles once;
    /// members that left go last, their edges already cut. Every cell it writes is compared with what the row holds, and
    /// a member or key stays pending until a later firing finds its cells as written, so a write the caller's scope
    /// rewound is written again. Writes go in member-id order, removals first, so each row's order is a function of
    /// the rows read, whatever order the changes arrived in.</para>
    /// <para>Every table is sized when the projection is built, from the capacities its identity names: room for twice
    /// the members, since members join before others leave in one firing; for every link key any link row can hold; and
    /// for two edges a link, since a moved link adds its new edge before it cuts its old one.</para>
    /// </remarks>
    private sealed class ComponentProjection {
        private const int None = -1;
        // What a pending member's publication owes: its own cells (label and held amounts), its component's totals under
        // its key, and a mark in the changed row whatever was written.
        private const byte PublishMember = 1;
        private const byte NotifyAlways = 4;
        private const byte PublishComponent = 2;
        // Which of a link's cells are held.
        private const byte HasFrom = 1;
        private const byte HasActive = 4;
        private const byte HasTo = 2;

        private readonly ArenaTransform.Components m_shape;
        private readonly int m_sums;
        private readonly DynamicComponents m_graph;
        private readonly (ArenaRowMirror Mirror, Fold Fold)[] m_inputs;
        private readonly (ArenaRowMirror Mirror, Fold Fold)[] m_outputs;
        // Members by id, and each element's member key.
        private readonly Dictionary<long, int> m_elementOf;
        private readonly CellKey[] m_memberKey;
        private readonly int[] m_freeElements;

        private int m_freeElementCount;

        private readonly int[] m_leftAt;
        private readonly int[] m_joinedAt;
        private readonly int[] m_seenAt;
        private readonly List<CellKey> m_joins;
        private readonly List<CellKey> m_leaves;
        private readonly List<int> m_leaving;
        // Links by key: each one's cells, and the edge it holds in the graph with the elements it joins.
        private readonly Dictionary<CellKey, int> m_linkOf;
        private readonly CellKey[] m_linkKey;
        private readonly long[] m_linkFrom;
        private readonly long[] m_linkTo;
        private readonly long[] m_linkActive;
        private readonly byte[] m_linkHas;
        private readonly int[] m_linkEdge;
        private readonly int[] m_linkFirst;
        private readonly int[] m_linkSecond;
        private readonly int[] m_freeLinks;

        private int m_freeLinkCount;

        private readonly bool[] m_linkDirty;
        private readonly int[] m_dirtyLinks;

        private int m_dirtyLinkCount;

        private readonly int[] m_edgeLink;
        private readonly int[] m_freeEdges;

        private int m_freeEdgeCount;

        private readonly int[] m_cuts;

        private int m_cutCount;

        // Members whose amounts moved.
        private readonly bool[] m_amountDirty;
        private readonly int[] m_dirtyAmounts;

        private int m_dirtyAmountCount;

        // Publication.
        private readonly byte[] m_pending;
        private readonly int[] m_pendingList;

        private int m_pendingCount;

        private readonly HashSet<CellKey> m_retired;
        private readonly HashSet<CellKey> m_retiredOwed;
        private readonly List<(long Order, CellKey Key)> m_retiredOrder;
        private readonly long[] m_orderIds;
        private readonly int[] m_orderElements;
        private readonly int[] m_notifiedAt;
        private readonly List<(long Order, CellKey Key)> m_notify;
        private readonly List<(int Row, CellKey Key, long Value, bool Removes)> m_staged;

        private StateArena? m_arena;
        private ArenaTime m_time;
        private int m_firing;

        internal ComponentProjection(ArenaTransform.Components shape) {
            var members = shape.MemberCapacity;
            var elements = (2 * members);
            var links = (shape.LinkCapacity * ((shape.Active >= 0) ? 3 : 2));
            var edges = (2 * shape.LinkCapacity);

            m_shape = shape;
            m_sums = shape.Sums.Count;
            m_graph = new DynamicComponents(amounts: m_sums, edges: edges, elements: elements);
            m_elementOf = new Dictionary<long, int>(capacity: elements);
            m_memberKey = new CellKey[elements];
            m_freeElements = Descending(count: elements);
            m_freeElementCount = elements;
            m_leftAt = new int[elements];
            m_joinedAt = new int[elements];
            m_seenAt = new int[elements];
            m_joins = new List<CellKey>(capacity: members);
            m_leaves = new List<CellKey>(capacity: members);
            m_leaving = new List<int>(capacity: members);
            m_linkOf = new Dictionary<CellKey, int>(capacity: links);
            m_linkKey = new CellKey[links];
            m_linkFrom = new long[links];
            m_linkTo = new long[links];
            m_linkActive = new long[links];
            m_linkHas = new byte[links];
            m_linkEdge = new int[links];
            m_linkFirst = new int[links];
            m_linkSecond = new int[links];
            m_freeLinks = Descending(count: links);
            m_freeLinkCount = links;
            m_linkDirty = new bool[links];
            m_dirtyLinks = new int[links];
            m_edgeLink = new int[edges];
            m_freeEdges = Descending(count: edges);
            m_freeEdgeCount = edges;
            m_cuts = new int[edges];
            m_amountDirty = new bool[elements];
            m_dirtyAmounts = new int[elements];
            m_pending = new byte[elements];
            m_pendingList = new int[elements];
            m_retired = new HashSet<CellKey>(capacity: members);
            m_retiredOwed = new HashSet<CellKey>(capacity: members);
            m_retiredOrder = new List<(long, CellKey)>(capacity: members);
            m_orderIds = new long[elements];
            m_orderElements = new int[elements];
            m_notifiedAt = new int[elements];
            m_notify = new List<(long, CellKey)>(capacity: (2 * members));
            m_staged = new List<(int, CellKey, long, bool)>(capacity: (4 * members));
            Array.Fill(array: m_linkEdge, value: None);

            var inputs = new List<(ArenaRowMirror, Fold)> {
                (new ArenaRowMirror(rowOrdinal: shape.Members), new Fold(index: 0, owner: this, role: Role.Members)),
                (new ArenaRowMirror(rowOrdinal: shape.From), new Fold(index: 0, owner: this, role: Role.From)),
                (new ArenaRowMirror(rowOrdinal: shape.To), new Fold(index: 0, owner: this, role: Role.To)),
            };
            var outputs = new List<(ArenaRowMirror, Fold)> {
                (new ArenaRowMirror(rowOrdinal: shape.Labels), new Fold(index: 0, owner: this, role: Role.MemberOutput)),
            };

            if (shape.Active >= 0) { inputs.Add(item: (new ArenaRowMirror(rowOrdinal: shape.Active), new Fold(index: 0, owner: this, role: Role.Active))); }
            for (var sum = 0; (sum < m_sums); sum++) {
                inputs.Add(item: (new ArenaRowMirror(rowOrdinal: shape.Sums[sum].Of), new Fold(index: sum, owner: this, role: Role.Amount)));
                outputs.Add(item: (new ArenaRowMirror(rowOrdinal: shape.Sums[sum].Into), new Fold(index: sum, owner: this, role: Role.TotalOutput)));
                if (shape.Sums[sum].Held >= 0) {
                    outputs.Add(item: (new ArenaRowMirror(rowOrdinal: shape.Sums[sum].Held), new Fold(index: sum, owner: this, role: Role.MemberOutput)));
                }
            }
            m_inputs = [.. inputs];
            m_outputs = [.. outputs];
        }

        internal bool TryApply(in ArenaTransformContext context, ArenaTransform.Components components, out bool moved, out EffectRefusal refusal) {
            m_arena = context.Arena;
            m_time = context.Time;
            m_firing++;
            m_joins.Clear();
            m_leaves.Clear();
            m_leaving.Clear();
            foreach (var (mirror, fold) in m_inputs) { _ = mirror.Sync(arena: m_arena, fold: fold, time: in m_time); }
            Join();
            Leave();
            Relink();
            Retire();
            Reweigh();
            foreach (var (mirror, fold) in m_outputs) { _ = mirror.Sync(arena: m_arena, fold: fold, time: in m_time); }
            foreach (var element in m_graph.Marked) {
                if (!m_graph.Contains(element: element)) { continue; }
                var marks = m_graph.MarksOf(element: element);

                Pend(element: element, owed: ((byte)((((marks & (DynamicComponentMarks.Label | DynamicComponentMarks.Amount)) != 0) ? PublishMember : 0) |
                    (((marks & DynamicComponentMarks.Component) != 0) ? PublishComponent : 0))));
            }
            m_graph.ClearMarks();

            var restamp = ((components.Revision >= 0) && (!m_arena.TryRead(rowOrdinal: components.Revision, key: components.Slot, value: out var stamp) ||
                (stamp.Kind != CellKind.Text) || !string.Equals(a: stamp.AsText, b: components.RevisionText, comparisonType: StringComparison.Ordinal)));

            if (restamp) {
                foreach (var element in m_elementOf.Values) { Pend(element: element, owed: PublishMember | NotifyAlways); }
            }
            return Publish(components: components, context: in context, moved: out moved, refusal: out refusal, restamp: restamp);
        }

        // Adds every member that joined, with its amounts as the rows hold them now; a link that names one becomes
        // dirty, since nothing changed in the link's own cells.
        private void Join() {
            var joined = false;

            foreach (var key in CollectionsMarshal.AsSpan(list: m_joins)) {
                if (!TryId(id: out var id, key: key) || m_elementOf.ContainsKey(key: id)) { continue; }
                var element = m_freeElements[--m_freeElementCount];

                m_elementOf.Add(key: id, value: element);
                m_memberKey[element] = key;
                m_joinedAt[element] = m_firing;
                m_graph.AddElement(element: element, key: id);
                for (var sum = 0; (sum < m_sums); sum++) { m_graph.SetAmount(amount: sum, element: element, value: Amount(key: key, sum: sum)); }
                joined = true;
            }
            if (!joined) { return; }
            foreach (var link in m_linkOf.Values) {
                if (JoinedNow(id: m_linkFrom[link], has: ((m_linkHas[link] & HasFrom) != 0)) || JoinedNow(id: m_linkTo[link], has: ((m_linkHas[link] & HasTo) != 0))) {
                    DirtyLink(link: link);
                }
            }
        }
        private bool JoinedNow(long id, bool has) => (has && m_elementOf.TryGetValue(key: id, value: out var element) && (m_joinedAt[element] == m_firing));
        // Marks every member that left; each link it holds an edge for becomes dirty, and loses the edge below.
        private void Leave() {
            foreach (var key in CollectionsMarshal.AsSpan(list: m_leaves)) {
                if (!TryId(id: out var id, key: key) || !m_elementOf.TryGetValue(key: id, value: out var element) || (m_leftAt[element] == m_firing)) { continue; }
                m_leftAt[element] = m_firing;
                m_leaving.Add(item: element);
                foreach (var edge in m_graph.EdgesAt(element: element)) { DirtyLink(link: m_edgeLink[edge]); }
            }
        }
        // Re-evaluates every dirty link: every edge gained is added first, then every edge lost is cut, and the graph
        // settles once.
        private void Relink() {
            m_cutCount = 0;
            for (var index = 0; (index < m_dirtyLinkCount); index++) {
                var link = m_dirtyLinks[index];

                m_linkDirty[link] = false;
                Evaluate(link: link);
            }
            m_dirtyLinkCount = 0;
            for (var index = 0; (index < m_cutCount); index++) {
                m_graph.RemoveEdge(edge: m_cuts[index]);
                m_freeEdges[m_freeEdgeCount++] = m_cuts[index];
            }
            m_graph.Settle();
        }
        private void Evaluate(int link) {
            var has = m_linkHas[link];
            var first = None;
            var second = None;

            if (((has & (HasFrom | HasTo)) == (HasFrom | HasTo)) && ((m_shape.Active < 0) || (((has & HasActive) != 0) && (m_linkActive[link] > 0L))) &&
                (m_linkFrom[link] != m_linkTo[link]) && Standing(id: m_linkFrom[link], element: out first) && Standing(id: m_linkTo[link], element: out second)) {
            } else {
                first = None;
                second = None;
            }
            var edge = m_linkEdge[link];

            if ((edge != None) && (m_linkFirst[link] == first) && (m_linkSecond[link] == second)) { return; }
            if (edge != None) {
                m_cuts[m_cutCount++] = edge;
                m_linkEdge[link] = None;
            }
            if (first != None) {
                var added = m_freeEdges[--m_freeEdgeCount];

                m_graph.AddEdge(edge: added, first: first, second: second);
                m_edgeLink[added] = link;
                m_linkEdge[link] = added;
                m_linkFirst[link] = first;
                m_linkSecond[link] = second;
            }
            if ((m_linkHas[link] == 0) && (m_linkEdge[link] == None)) {
                _ = m_linkOf.Remove(key: m_linkKey[link]);
                m_freeLinks[m_freeLinkCount++] = link;
            }
        }
        private bool Standing(long id, out int element) => (m_elementOf.TryGetValue(key: id, value: out element) && (m_leftAt[element] != m_firing));
        // Removes the members that left, their edges cut, and retires their keys: whatever was published under them goes.
        private void Retire() {
            foreach (var element in CollectionsMarshal.AsSpan(list: m_leaving)) {
                var id = m_graph.Key(element: element);

                m_graph.RemoveElement(element: element);
                _ = m_elementOf.Remove(key: id);
                _ = m_retired.Add(item: m_memberKey[element]);
                m_freeElements[m_freeElementCount++] = element;
            }
        }
        private void Reweigh() {
            for (var index = 0; (index < m_dirtyAmountCount); index++) {
                var element = m_dirtyAmounts[index];

                m_amountDirty[element] = false;
                if (!m_graph.Contains(element: element)) { continue; }
                for (var sum = 0; (sum < m_sums); sum++) { m_graph.SetAmount(amount: sum, element: element, value: Amount(sum: sum, key: m_memberKey[element])); }
            }
            m_dirtyAmountCount = 0;
        }
        private bool Publish(in ArenaTransformContext context, ArenaTransform.Components components, bool restamp, out bool moved, out EffectRefusal refusal) {
            var count = 0;

            m_staged.Clear();
            m_notify.Clear();
            for (var index = 0; (index < m_pendingCount); index++) {
                var element = m_pendingList[index];

                if (m_pending[element] == 0) { continue; }
                if (!m_graph.Contains(element: element)) {
                    m_pending[element] = 0;
                    continue;
                }
                m_orderIds[count] = m_graph.Key(element: element);
                m_orderElements[count++] = element;
            }
            m_orderIds.AsSpan(length: count, start: 0).Sort(items: m_orderElements.AsSpan(length: count, start: 0));
            m_pendingCount = 0;
            for (var index = 0; (index < count); index++) {
                var element = m_orderElements[index];
                var owed = m_pending[element];
                var key = m_memberKey[element];
                var label = m_graph.LabelOf(element: element);
                var written = false;
                var notify = ((owed & NotifyAlways) != 0);

                if ((owed & (PublishMember | NotifyAlways)) != 0) {
                    var own = Stage(row: components.Labels, key: key, value: m_graph.Key(element: label));

                    for (var sum = 0; (sum < m_sums); sum++) {
                        if (components.Sums[sum].Held >= 0) { own |= Stage(row: components.Sums[sum].Held, key: key, value: m_graph.Amount(amount: sum, element: element)); }
                    }
                    notify |= own;
                    written |= own;
                }
                if ((owed & PublishComponent) != 0) {
                    var totals = false;

                    for (var sum = 0; (sum < m_sums); sum++) {
                        totals |= ((label == element)
                            ? Stage(row: components.Sums[sum].Into, key: key, value: m_graph.Total(amount: sum, element: element))
                            : Unstage(row: components.Sums[sum].Into, key: key));
                    }
                    if (totals && (label == element)) {
                        for (var member = m_graph.FirstMember(element: element); (member != None); member = m_graph.NextMember(member: member)) { Notify(element: member); }
                    }
                    written |= totals;
                }
                if (notify) { Notify(element: element); }
                m_pending[element] = (written ? (byte)(owed & ~NotifyAlways) : (byte)0);
                if (written) { m_pendingList[m_pendingCount++] = element; }
            }
            RetireKeys(components: components);
            if (components.Changed >= 0) { MarkChanged(changed: components.Changed); }
            moved = false;
            if ((m_staged.Count == 0) && !restamp) { return Applied(refusal: out refusal); }

            using var publish = new Publication(in context, slot: components.Slot, code: TransformRefusal.ComponentsPublication);

            foreach (var (row, key, _, removes) in CollectionsMarshal.AsSpan(list: m_staged)) {
                if (removes && !publish.TryRemoveAt(key: key, refusal: out refusal, row: row)) { return false; }
            }
            foreach (var (row, key, value, removes) in CollectionsMarshal.AsSpan(list: m_staged)) {
                if (!removes && !publish.TryCellAt(key: key, refusal: out refusal, row: row, wanted: value)) { return false; }
            }
            if (restamp && !publish.TryText(refusal: out refusal, row: components.Revision, text: components.RevisionText)) { return false; }
            return publish.Commit(moved: out moved, refusal: out refusal);
        }
        // Removes whatever is published under a key that is no member, in key order; such a key is marked changed once,
        // so the rules reading the changed row drop what they derived for it, and stays until its cells are gone.
        private void RetireKeys(ArenaTransform.Components components) {
            m_retiredOrder.Clear();
            foreach (var key in m_retired) { m_retiredOrder.Add(item: ((TryId(id: out var id, key: key) ? id : long.MaxValue), key)); }
            CollectionsMarshal.AsSpan(list: m_retiredOrder).Sort(comparison: static (a, b) => a.Order.CompareTo(value: b.Order));
            m_retired.Clear();
            foreach (var (order, key) in CollectionsMarshal.AsSpan(list: m_retiredOrder)) {
                var written = Unstage(row: components.Labels, key: key);

                for (var sum = 0; (sum < m_sums); sum++) {
                    written |= Unstage(row: components.Sums[sum].Into, key: key);
                    if (components.Sums[sum].Held >= 0) { written |= Unstage(row: components.Sums[sum].Held, key: key); }
                }
                if (!written) { continue; }
                _ = m_retired.Add(item: key);
                m_notify.Add(item: (order, key));
            }
        }
        // Marks the keys owed a mark in the changed row, in key order, as far as the row has room: a key already marked
        // takes none, and what finds none stays owed to a later firing, after the rules reading the row have taken what
        // they handled. So the row needs room for the members, not for a firing's leavers and joiners together.
        private void MarkChanged(int changed) {
            foreach (var key in m_retiredOwed) { m_notify.Add(item: ((TryId(id: out var id, key: key) ? id : long.MaxValue), key)); }
            m_retiredOwed.Clear();
            CollectionsMarshal.AsSpan(list: m_notify).Sort(comparison: static (a, b) => a.Order.CompareTo(value: b.Order));

            var room = (m_arena!.Catalog.Rows[changed].CellCeiling - m_arena.CellCount(rowOrdinal: changed));
            var previous = default(CellKey);
            var first = true;

            foreach (var (_, key) in CollectionsMarshal.AsSpan(list: m_notify)) {
                if (!first && (key == previous)) { continue; }
                (first, previous) = (false, key);
                if (m_arena.TryReadLiveNumber(key: key, rowOrdinal: changed, time: in m_time, value: out var held) && (held == 1L)) { continue; }
                if (room > 0) {
                    m_staged.Add(item: (changed, key, 1L, false));
                    room--;
                } else if (TryMember(element: out var owed, key: key)) {
                    Pend(element: owed, owed: NotifyAlways);
                } else {
                    _ = m_retiredOwed.Add(item: key);
                }
            }
        }
        private bool Stage(int row, CellKey key, long value) {
            if (m_arena!.TryReadLiveNumber(key: key, rowOrdinal: row, time: in m_time, value: out var held) && (held == value)) { return false; }
            m_staged.Add(item: (row, key, value, false));
            return true;
        }
        private bool Unstage(int row, CellKey key) {
            if (!m_arena!.TryReadLiveNumber(key: key, rowOrdinal: row, time: in m_time, value: out _)) { return false; }
            m_staged.Add(item: (row, key, 0L, true));
            return true;
        }
        private void Notify(int element) {
            if (m_notifiedAt[element] == m_firing) { return; }
            m_notifiedAt[element] = m_firing;
            m_notify.Add(item: (m_graph.Key(element: element), m_memberKey[element]));
        }
        private void Pend(int element, byte owed) {
            if (owed == 0) { return; }
            if (m_pending[element] == 0) { m_pendingList[m_pendingCount++] = element; }
            m_pending[element] |= owed;
        }
        private void DirtyLink(int link) {
            if (m_linkDirty[link]) { return; }
            m_linkDirty[link] = true;
            m_dirtyLinks[m_dirtyLinkCount++] = link;
        }
        private void DirtyAmount(int element) {
            if (m_amountDirty[element]) { return; }
            m_amountDirty[element] = true;
            m_dirtyAmounts[m_dirtyAmountCount++] = element;
        }
        private long Amount(int sum, CellKey key) =>
            (m_arena!.TryReadLiveNumber(key: key, rowOrdinal: m_shape.Sums[sum].Of, time: in m_time, value: out var value) ? value : 0L);
        // A member's id is its key's integer spelling, when positive.
        private bool TryId(CellKey key, out long id) => (m_arena!.Keys.TryKeyInteger(integer: out id, key: key) && (id > 0L));
        private bool TryMember(CellKey key, out int element) {
            element = None;
            return (TryId(id: out var id, key: key) && m_elementOf.TryGetValue(key: id, value: out element));
        }
        // A row's changes, as its mirror names them.
        private void Change(Role role, int index, CellKey key, bool removes, bool adds, long added) {
            switch (role) {
                case Role.Members:
                    if (adds && !removes) { m_joins.Add(item: key); } else if (removes && !adds) { m_leaves.Add(item: key); }
                    break;
                case Role.From or Role.To or Role.Active:
                    SetLinkCell(held: adds, key: key, role: role, value: added);
                    break;
                case Role.Amount:
                    if (TryMember(element: out var weighed, key: key)) { DirtyAmount(element: weighed); }
                    break;
                case Role.MemberOutput or Role.TotalOutput:
                    if (TryMember(element: out var published, key: key)) {
                        Pend(element: published, owed: ((role == Role.MemberOutput) ? PublishMember : PublishComponent));
                    } else {
                        _ = m_retired.Add(item: key);
                    }
                    break;
            }
        }
        // A row's cells whole: the difference from what the projection holds becomes changes.
        private void Rebuild(Role role, int index, ReadOnlySpan<CellKey> keys, ReadOnlySpan<long> values) {
            switch (role) {
                case Role.Members:
                    foreach (var key in keys) {
                        if (TryMember(element: out var stays, key: key)) { m_seenAt[stays] = m_firing; } else { m_joins.Add(item: key); }
                    }
                    foreach (var element in m_elementOf.Values) {
                        if (m_seenAt[element] != m_firing) { m_leaves.Add(item: m_memberKey[element]); }
                    }
                    break;
                case Role.From or Role.To or Role.Active: {
                        var cell = Cell(role: role);

                        foreach (var link in m_linkOf.Values) {
                            if ((m_linkHas[link] & cell) == 0) { continue; }
                            m_linkHas[link] &= ((byte)~cell);
                            DirtyLink(link: link);
                        }
                        for (var at = 0; (at < keys.Length); at++) { SetLinkCell(role: role, key: keys[at], held: true, value: values[at]); }
                        break;
                    }
                case Role.Amount:
                    foreach (var element in m_elementOf.Values) { DirtyAmount(element: element); }
                    break;
                case Role.MemberOutput or Role.TotalOutput: {
                        var owed = ((role == Role.MemberOutput) ? PublishMember : PublishComponent);

                        foreach (var element in m_elementOf.Values) { Pend(element: element, owed: owed); }
                        foreach (var key in keys) {
                            if (!TryMember(element: out _, key: key)) { _ = m_retired.Add(item: key); }
                        }
                        break;
                    }
            }
        }
        private void SetLinkCell(Role role, CellKey key, bool held, long value) {
            if (!m_linkOf.TryGetValue(key: key, value: out var link)) {
                if (!held) { return; }
                link = m_freeLinks[--m_freeLinkCount];
                m_linkOf.Add(key: key, value: link);
                m_linkKey[link] = key;
                m_linkHas[link] = 0;
            }
            var cell = Cell(role: role);

            if (held) {
                m_linkHas[link] |= cell;
                switch (role) {
                    case Role.From: m_linkFrom[link] = value; break;
                    case Role.To: m_linkTo[link] = value; break;
                    default: m_linkActive[link] = value; break;
                }
            } else {
                m_linkHas[link] &= ((byte)~cell);
            }
            DirtyLink(link: link);
        }
        private static byte Cell(Role role) => role switch {
            Role.From => HasFrom,
            Role.To => HasTo,
            _ => HasActive,
        };
        private static int[] Descending(int count) {
            var free = new int[count];

            for (var index = 0; (index < count); index++) { free[index] = ((count - 1) - index); }
            return free;
        }

        private enum Role : byte {
            Members,
            From,
            To,
            Active,
            Amount,
            MemberOutput,
            TotalOutput,
        }
        private sealed class Fold(ComponentProjection owner, Role role, int index) : IArenaRowFold {
            public void Rebuild(ReadOnlySpan<CellKey> keys, ReadOnlySpan<long> values) => owner.Rebuild(index: index, keys: keys, role: role, values: values);
            public bool TryChange(CellKey key, bool removes, long removed, bool adds, long added) {
                owner.Change(added: added, adds: adds, index: index, key: key, removes: removes, role: role);
                return true;
            }
        }
    }
}
