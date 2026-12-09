namespace Puck.Abstractions.Collections;

/// <summary>What changed about an element of a <see cref="DynamicComponents"/> since its marks were last cleared.</summary>
[Flags]
public enum DynamicComponentMarks : byte {
    /// <summary>Nothing.</summary>
    None = 0,
    /// <summary>The element joined, or its component's label changed.</summary>
    Label = 1,
    /// <summary>One of the element's own amounts changed.</summary>
    Amount = 2,
    /// <summary>The element holds, or held, its component's label, and that component's label, members or totals
    /// changed: whatever is published under the element's key for its component is stale.</summary>
    Component = 4,
}
/// <summary>
/// The connected components of an undirected multigraph whose elements and edges come and go, each component labelled by
/// the element with the least key and carrying, for each of a fixed number of amounts, the sum of its elements' amounts.
/// Elements and edges are numbered by the caller in <c>[0, capacity)</c>; every table is sized once, from the capacities,
/// so nothing allocates after construction.
/// </summary>
/// <remarks>
/// <para>A spanning forest certifies each component. Joining two components relabels the smaller one's elements, so an
/// element is relabelled at most log2(n) times while edges only arrive. Removing an edge outside the forest changes
/// nothing; removing a forest edge breaks its component until <see cref="Settle"/>, which repairs each broken component
/// once however many of its edges a batch removed. A component broken by one cut is probed from both ends through its
/// forest under a small budget: the side that finishes first is either reattached by any edge leaving it or split off by
/// itself, so a large component that loses a small piece never walks the rest. Anything else walks the component once
/// from its label, keeping the label for what that walk reaches.</para>
/// <para>Labels and totals are functions of the graph alone, whatever order the edges arrived and left in; which forest
/// edges certify a component is not. Marks (<see cref="Marked"/>) name what an incremental reader must look at again,
/// and may name more than changed. Queries settle first. An instance is not safe for concurrent use.</para>
/// </remarks>
public sealed class DynamicComponents {
    private const byte EdgeAbsent = 0;
    private const byte EdgeForest = 2;
    private const byte EdgeLive = 1;
    private const int None = -1;
    private const int Several = -2;
    // A single cut is probed from both ends under this budget (a visited element costs one plus its edge ends), and only
    // in a component at least this large: below it the whole walk is as cheap.
    private const int ProbeBudget = 32;
    private const int ProbeMinMembers = 32;

    private readonly int m_amounts;
    // Elements.
    private readonly long[] m_key;
    private readonly int[] m_component;
    private readonly int[] m_nextMember;
    private readonly int[] m_previousMember;
    private readonly int[] m_firstHalf;
    private readonly long[] m_amount;
    private readonly int[] m_seen;
    private readonly byte[] m_marks;
    private readonly int[] m_marked;

    private int m_markedCount;

    // Edges, as two halves: half 2e sits in the list of the edge's first end and points at its second, half 2e + 1 the
    // reverse.
    private readonly int[] m_target;
    private readonly int[] m_nextHalf;
    private readonly int[] m_previousHalf;
    private readonly byte[] m_edge;
    // Components.
    private readonly int[] m_head;
    private readonly int[] m_count;
    private readonly int[] m_least;
    private readonly long[] m_total;
    private readonly int[] m_cut;
    private readonly int[] m_free;

    private int m_freeCount;

    private readonly int[] m_broken;

    private int m_brokenCount;

    // Walks.
    private readonly int[] m_queue;
    private readonly int[] m_pieces;

    private readonly int[] m_left = new int[(ProbeBudget + 2)];
    private readonly int[] m_right = new int[(ProbeBudget + 2)];

    private int m_epoch;

    /// <summary>Initializes a new instance of the <see cref="DynamicComponents"/> class with no elements.</summary>
    /// <param name="elements">How many elements it can hold.</param>
    /// <param name="edges">How many edges it can hold.</param>
    /// <param name="amounts">How many amounts each element carries.</param>
    /// <exception cref="ArgumentOutOfRangeException">A capacity is negative.</exception>
    public DynamicComponents(int elements, int edges, int amounts) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: elements);
        ArgumentOutOfRangeException.ThrowIfNegative(value: edges);
        ArgumentOutOfRangeException.ThrowIfNegative(value: amounts);
        m_amounts = amounts;
        m_key = new long[elements];
        m_component = new int[elements];
        m_nextMember = new int[elements];
        m_previousMember = new int[elements];
        m_firstHalf = new int[elements];
        m_amount = new long[checked((elements * amounts))];
        m_seen = new int[elements];
        m_marks = new byte[elements];
        m_marked = new int[elements];
        m_target = new int[checked((edges * 2))];
        m_nextHalf = new int[m_target.Length];
        m_previousHalf = new int[m_target.Length];
        m_edge = new byte[edges];
        m_head = new int[elements];
        m_count = new int[elements];
        m_least = new int[elements];
        m_total = new long[m_amount.Length];
        m_cut = new int[elements];
        m_free = new int[elements];
        m_broken = new int[elements];
        m_queue = new int[elements];
        m_pieces = new int[elements];
        Array.Fill(array: m_component, value: None);
        Array.Fill(array: m_cut, value: None);
        // Handles are taken lowest first, so two instances fed the same calls number their components alike.
        for (var handle = 0; (handle < elements); handle++) { m_free[handle] = ((elements - 1) - handle); }
        m_freeCount = elements;
    }

    /// <summary>Gets how many elements it can hold.</summary>
    public int ElementCapacity => m_key.Length;
    /// <summary>Gets how many edges it can hold.</summary>
    public int EdgeCapacity => m_edge.Length;
    /// <summary>Gets how many amounts each element carries.</summary>
    public int Amounts => m_amounts;
    /// <summary>Gets the elements marked since the marks were last cleared, each once, in the order first marked.</summary>
    public ReadOnlySpan<int> Marked => m_marked.AsSpan(length: m_markedCount, start: 0);

    /// <summary>Returns whether an element is present.</summary>
    /// <param name="element">The element.</param>
    /// <returns>Whether it was added and not removed since.</returns>
    public bool Contains(int element) => (m_component[element] != None);
    /// <summary>Returns an element's key.</summary>
    /// <param name="element">A present element.</param>
    /// <returns>The key it was added with.</returns>
    public long Key(int element) => m_key[element];
    /// <summary>Returns one of an element's amounts.</summary>
    /// <param name="element">A present element.</param>
    /// <param name="amount">The amount's index.</param>
    /// <returns>The amount, zero until set.</returns>
    public long Amount(int element, int amount) => m_amount[((element * m_amounts) + amount)];
    /// <summary>Returns the element that labels an element's component: the member with the least key.</summary>
    /// <param name="element">A present element.</param>
    /// <returns>The labelling element.</returns>
    public int LabelOf(int element) {
        Settle();
        return m_least[m_component[element]];
    }
    /// <summary>Returns one total of an element's component.</summary>
    /// <param name="element">A present element.</param>
    /// <param name="amount">The amount's index.</param>
    /// <returns>The sum of that amount over the component's members.</returns>
    public long Total(int element, int amount) {
        Settle();
        return m_total[((m_component[element] * m_amounts) + amount)];
    }
    /// <summary>Returns how many elements an element's component holds.</summary>
    /// <param name="element">A present element.</param>
    /// <returns>The member count.</returns>
    public int CountOf(int element) {
        Settle();
        return m_count[m_component[element]];
    }
    /// <summary>Returns the first member of an element's component; <see cref="NextMember"/> walks the rest.</summary>
    /// <param name="element">A present element.</param>
    /// <returns>A member.</returns>
    public int FirstMember(int element) {
        Settle();
        return m_head[m_component[element]];
    }
    /// <summary>Returns the member after one in its component's walk.</summary>
    /// <param name="member">A member returned by <see cref="FirstMember"/> or this.</param>
    /// <returns>The next member, or -1 after the last.</returns>
    public int NextMember(int member) => m_nextMember[member];
    /// <summary>Returns what changed about an element since the marks were last cleared.</summary>
    /// <param name="element">The element.</param>
    /// <returns>Its marks.</returns>
    public DynamicComponentMarks MarksOf(int element) => ((DynamicComponentMarks)m_marks[element]);
    /// <summary>Clears every mark.</summary>
    public void ClearMarks() {
        foreach (var element in Marked) { m_marks[element] = 0; }
        m_markedCount = 0;
    }
    /// <summary>Returns whether an edge is present.</summary>
    /// <param name="edge">The edge.</param>
    /// <returns>Whether it was added and not removed since.</returns>
    public bool HasEdge(int edge) => (m_edge[edge] != EdgeAbsent);
    /// <summary>Returns the edges at an element, each once (a loop twice).</summary>
    /// <param name="element">A present element.</param>
    /// <returns>The edges, which must not be added or removed while the enumeration runs.</returns>
    public IncidentEdges EdgesAt(int element) => new(owner: this, first: m_firstHalf[element]);
    /// <summary>Adds an element as a component of its own.</summary>
    /// <param name="element">An absent element.</param>
    /// <param name="key">Its key, which labels its component while no member's key is less; keys are distinct.</param>
    /// <exception cref="InvalidOperationException">The element is present.</exception>
    public void AddElement(int element, long key) {
        if (Contains(element: element)) { throw new InvalidOperationException(message: $"element {element} is present"); }
        var component = m_free[--m_freeCount];

        m_component[element] = component;
        m_key[element] = key;
        m_firstHalf[element] = None;
        m_nextMember[element] = None;
        m_previousMember[element] = None;
        m_amount.AsSpan(length: m_amounts, start: (element * m_amounts)).Clear();
        m_head[component] = element;
        m_count[component] = 1;
        m_least[component] = element;
        m_total.AsSpan(length: m_amounts, start: (component * m_amounts)).Clear();
        Mark(element: element, marks: DynamicComponentMarks.Label | DynamicComponentMarks.Component);
    }
    /// <summary>Removes an element, which no edge may still reach.</summary>
    /// <param name="element">A present element with no edges.</param>
    /// <exception cref="InvalidOperationException">An edge still reaches the element.</exception>
    public void RemoveElement(int element) {
        Settle();
        if (m_firstHalf[element] != None) { throw new InvalidOperationException(message: $"element {element} still has edges"); }
        var component = m_component[element];

        m_component[element] = None;
        m_free[m_freeCount++] = component;
    }
    /// <summary>Sets one of an element's amounts, moving its component's total by the difference.</summary>
    /// <param name="element">A present element.</param>
    /// <param name="amount">The amount's index.</param>
    /// <param name="value">The amount.</param>
    public void SetAmount(int element, int amount, long value) {
        ref var held = ref m_amount[((element * m_amounts) + amount)];

        if (held == value) { return; }
        var component = m_component[element];

        m_total[((component * m_amounts) + amount)] += (value - held);
        held = value;
        Mark(element: element, marks: DynamicComponentMarks.Amount);
        Mark(element: m_least[component], marks: DynamicComponentMarks.Component);
    }
    /// <summary>Adds an edge between two present elements, joining their components.</summary>
    /// <param name="edge">An absent edge.</param>
    /// <param name="first">One end.</param>
    /// <param name="second">The other end, which may be the first.</param>
    /// <exception cref="InvalidOperationException">The edge is present.</exception>
    public void AddEdge(int edge, int first, int second) {
        Settle();
        if (HasEdge(edge: edge)) { throw new InvalidOperationException(message: $"edge {edge} is present"); }
        var half = (edge * 2);

        m_target[half] = second;
        m_target[(half + 1)] = first;
        LinkHalf(element: first, half: half);
        LinkHalf(element: second, half: (half + 1));
        m_edge[edge] = EdgeLive;

        var a = m_component[first];
        var b = m_component[second];

        if (a == b) { return; }
        m_edge[edge] = EdgeForest;
        Join(a: a, b: b);
    }
    /// <summary>Removes an edge. A component it certified stays broken until <see cref="Settle"/> or the next query.</summary>
    /// <param name="edge">A present edge.</param>
    /// <exception cref="InvalidOperationException">The edge is absent.</exception>
    public void RemoveEdge(int edge) {
        var state = m_edge[edge];

        if (state == EdgeAbsent) { throw new InvalidOperationException(message: $"edge {edge} is absent"); }
        var half = (edge * 2);
        var first = m_target[(half + 1)];

        UnlinkHalf(element: first, half: half);
        UnlinkHalf(element: m_target[half], half: (half + 1));
        m_edge[edge] = EdgeAbsent;
        if (state != EdgeForest) { return; }
        var component = m_component[first];

        if (m_cut[component] == None) {
            m_cut[component] = edge;
            m_broken[m_brokenCount++] = component;
        } else {
            m_cut[component] = Several;
        }
    }
    /// <summary>Repairs every component an edge removal broke, once each.</summary>
    public void Settle() {
        for (var index = 0; (index < m_brokenCount); index++) {
            var component = m_broken[index];
            var cut = m_cut[component];

            m_cut[component] = None;
            if ((cut >= 0) && (m_count[component] >= ProbeMinMembers) && TryRepairCut(component: component, cut: cut)) { continue; }
            Repair(component: component);
        }
        m_brokenCount = 0;
    }

    // Joins two components, the smaller into the larger, keeping the least key's element as the label.
    private void Join(int a, int b) {
        var (into, from) = ((m_count[a] >= m_count[b]) ? (a, b) : (b, a));
        var intoLeast = m_least[into];
        var fromLeast = m_least[from];
        var intoKeeps = (m_key[intoLeast] < m_key[fromLeast]);
        var tail = None;

        for (var member = m_head[from]; (member != None); member = m_nextMember[member]) {
            m_component[member] = into;
            if (intoKeeps) { Mark(element: member, marks: DynamicComponentMarks.Label); }
            tail = member;
        }
        if (!intoKeeps) {
            for (var member = m_head[into]; (member != None); member = m_nextMember[member]) { Mark(element: member, marks: DynamicComponentMarks.Label); }
            m_least[into] = fromLeast;
        }
        m_nextMember[tail] = m_head[into];
        m_previousMember[m_head[into]] = tail;
        m_head[into] = m_head[from];
        m_count[into] += m_count[from];
        for (var amount = 0; (amount < m_amounts); amount++) { m_total[((into * m_amounts) + amount)] += m_total[((from * m_amounts) + amount)]; }
        Mark(element: intoLeast, marks: DynamicComponentMarks.Component);
        Mark(element: fromLeast, marks: DynamicComponentMarks.Component);
        m_free[m_freeCount++] = from;
    }
    // Probes a component broken by one forest cut from both of the cut's ends through its forest, alternately, under the
    // budget. The side that finishes first is the whole of its part of the forest: an edge leaving it joins the forest in
    // the cut's place, and with none it is a component of its own, split off unless it holds the label. Changes nothing
    // when it returns false.
    private bool TryRepairCut(int component, int cut) {
        var left = NextEpoch();
        var right = NextEpoch();
        var half = (cut * 2);
        var leftProbe = StartProbe(epoch: left, start: m_target[(half + 1)], queue: m_left);
        var rightProbe = StartProbe(epoch: right, start: m_target[half], queue: m_right);

        while (!leftProbe.Exhausted || !rightProbe.Exhausted) {
            if (Step(probe: ref leftProbe)) { return Finish(component: component, side: ref leftProbe); }
            if (Step(probe: ref rightProbe)) { return Finish(component: component, side: ref rightProbe); }
        }
        return false;
    }
    private Probe StartProbe(int epoch, int start, int[] queue) {
        queue[0] = start;
        m_seen[start] = epoch;
        return new Probe { Budget = ProbeBudget, Count = 1, Epoch = epoch, Queue = queue };
    }
    // Visits the probe's next element, queueing its unseen forest neighbours; true when the probe has visited its whole
    // side.
    private bool Step(ref Probe probe) {
        if (probe.Exhausted) { return false; }
        var element = probe.Queue[probe.Cursor++];
        var ends = 0;

        for (var half = m_firstHalf[element]; (half != None); half = m_nextHalf[half]) { ends++; }
        probe.Budget -= (1 + ends);
        if (probe.Budget < 0) {
            probe.Exhausted = true;
            return false;
        }
        for (var half = m_firstHalf[element]; (half != None); half = m_nextHalf[half]) {
            var target = m_target[half];

            if ((m_edge[(half >> 1)] == EdgeForest) && (m_seen[target] != probe.Epoch)) {
                m_seen[target] = probe.Epoch;
                probe.Queue[probe.Count++] = target;
            }
        }
        return (probe.Cursor == probe.Count);
    }
    private bool Finish(int component, ref Probe side) {
        for (var index = 0; (index < side.Count); index++) {
            for (var half = m_firstHalf[side.Queue[index]]; (half != None); half = m_nextHalf[half]) {
                if (m_seen[m_target[half]] != side.Epoch) {
                    m_edge[(half >> 1)] = EdgeForest;
                    return true;
                }
            }
        }
        var label = m_least[component];

        if (m_seen[label] == side.Epoch) { return false; }
        var piece = m_free[--m_freeCount];
        var least = side.Queue[0];

        m_head[piece] = None;
        m_count[piece] = side.Count;
        m_total.AsSpan(length: m_amounts, start: (piece * m_amounts)).Clear();
        for (var index = 0; (index < side.Count); index++) {
            var element = side.Queue[index];

            MoveMember(element: element, from: component, into: piece);
            if (m_key[element] < m_key[least]) { least = element; }
            for (var amount = 0; (amount < m_amounts); amount++) { m_total[((piece * m_amounts) + amount)] += m_amount[((element * m_amounts) + amount)]; }
            Mark(element: element, marks: DynamicComponentMarks.Label);
        }
        m_least[piece] = least;
        m_count[component] -= side.Count;
        for (var amount = 0; (amount < m_amounts); amount++) { m_total[((component * m_amounts) + amount)] -= m_total[((piece * m_amounts) + amount)]; }
        Mark(element: label, marks: DynamicComponentMarks.Component);
        Mark(element: least, marks: DynamicComponentMarks.Component);
        return true;
    }
    // Walks a broken component from its label over every edge, rebuilding its forest; whatever the walk does not reach
    // splits into components of their own, one walk each.
    private void Repair(int component) {
        for (var member = m_head[component]; (member != None); member = m_nextMember[member]) {
            for (var half = m_firstHalf[member]; (half != None); half = m_nextHalf[half]) {
                if (m_edge[(half >> 1)] == EdgeForest) { m_edge[(half >> 1)] = EdgeLive; }
            }
        }
        var epoch = NextEpoch();
        var label = m_least[component];

        m_total.AsSpan(length: m_amounts, start: (component * m_amounts)).Clear();
        var reached = Walk(component: component, epoch: epoch, moves: false, start: label);

        if (reached == m_count[component]) { return; }
        var pieces = 0;

        for (var member = m_head[component]; (member != None); member = m_nextMember[member]) {
            if (m_seen[member] != epoch) { m_pieces[pieces++] = member; }
        }
        for (var index = 0; (index < pieces); index++) {
            var start = m_pieces[index];

            if (m_seen[start] == epoch) { continue; }
            var piece = m_free[--m_freeCount];

            m_head[piece] = None;
            m_least[piece] = start;
            m_total.AsSpan(length: m_amounts, start: (piece * m_amounts)).Clear();
            m_count[piece] = Walk(component: piece, epoch: epoch, moves: true, start: start);
            Mark(element: m_least[piece], marks: DynamicComponentMarks.Component);
        }
        m_count[component] = reached;
        Mark(element: label, marks: DynamicComponentMarks.Component);
    }
    // A breadth-first walk over every edge from one element, adding each element it reaches to the component's totals
    // and each edge that first reaches an element to the forest. Moving, it also moves each element into the component
    // and keeps its least key as the label.
    private int Walk(int start, int component, int epoch, bool moves) {
        var count = 1;

        m_seen[start] = epoch;
        m_queue[0] = start;
        for (var cursor = 0; (cursor < count); cursor++) {
            var element = m_queue[cursor];

            if (moves) {
                MoveMember(element: element, from: m_component[element], into: component);
                if (m_key[element] < m_key[m_least[component]]) { m_least[component] = element; }
                Mark(element: element, marks: DynamicComponentMarks.Label);
            }
            for (var amount = 0; (amount < m_amounts); amount++) { m_total[((component * m_amounts) + amount)] += m_amount[((element * m_amounts) + amount)]; }
            for (var half = m_firstHalf[element]; (half != None); half = m_nextHalf[half]) {
                var target = m_target[half];

                if (m_seen[target] == epoch) { continue; }
                m_seen[target] = epoch;
                m_edge[(half >> 1)] = EdgeForest;
                m_queue[count++] = target;
            }
        }
        return count;
    }
    private void MoveMember(int element, int from, int into) {
        var next = m_nextMember[element];
        var previous = m_previousMember[element];

        if (previous == None) { m_head[from] = next; } else { m_nextMember[previous] = next; }
        if (next != None) { m_previousMember[next] = previous; }
        m_component[element] = into;
        m_previousMember[element] = None;
        m_nextMember[element] = m_head[into];
        if (m_head[into] != None) { m_previousMember[m_head[into]] = element; }
        m_head[into] = element;
    }
    private void LinkHalf(int element, int half) {
        var first = m_firstHalf[element];

        m_nextHalf[half] = first;
        m_previousHalf[half] = None;
        if (first != None) { m_previousHalf[first] = half; }
        m_firstHalf[element] = half;
    }
    private void UnlinkHalf(int element, int half) {
        var next = m_nextHalf[half];
        var previous = m_previousHalf[half];

        if (previous == None) { m_firstHalf[element] = next; } else { m_nextHalf[previous] = next; }
        if (next != None) { m_previousHalf[next] = previous; }
    }
    private void Mark(int element, DynamicComponentMarks marks) {
        if (m_marks[element] == 0) { m_marked[m_markedCount++] = element; }
        m_marks[element] |= ((byte)marks);
    }
    private int NextEpoch() {
        if (m_epoch == int.MaxValue) {
            Array.Clear(array: m_seen);
            m_epoch = 0;
        }
        return ++m_epoch;
    }

    // One side of a probed cut: the elements it has queued, its own epoch in the seen marks, and what is left of its
    // budget.
    private struct Probe {
        public int Epoch;
        public int[] Queue;
        public int Cursor;
        public int Count;
        public int Budget;
        public bool Exhausted;
    }

    /// <summary>The edges at one element, enumerated without allocating.</summary>
    public ref struct IncidentEdges {
        private readonly DynamicComponents m_owner;

        private int m_next;

        internal IncidentEdges(DynamicComponents owner, int first) {
            m_owner = owner;
            m_next = first;
            Current = None;
        }

        /// <summary>Gets the current edge.</summary>
        public int Current { get; private set; }

        /// <summary>Returns this enumerator.</summary>
        /// <returns>This enumerator.</returns>
        public readonly IncidentEdges GetEnumerator() => this;
        /// <summary>Moves to the next edge.</summary>
        /// <returns>Whether there is one.</returns>
        public bool MoveNext() {
            if (m_next == None) { return false; }
            Current = (m_next >> 1);
            m_next = m_owner.m_nextHalf[m_next];
            return true;
        }
    }
}
