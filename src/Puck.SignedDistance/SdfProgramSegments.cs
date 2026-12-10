namespace Puck.SignedDistance;

/// <summary>The retained segments a program is composed from, and the seats they hold. Each owner (an emitter) names its
/// segments by key in an emission pass (<see cref="Emit{TState}"/>): one whose revision stands is kept as it was emitted,
/// one that is new or moved is emitted alone, and one the pass does not name is dropped. A segment's seat is the range
/// of instance ordinals and the range of material ids it was emitted at; a seat is taken first-fit from the lowest free
/// range and stands for as long as its segment's sizes do, so a segment coming, going or changing moves no other
/// segment's ordinals or ids, and one that leaves and returns at the same sizes lands where it was while nothing lower
/// has room for it. A pass therefore costs the segments it emits, never the program.</summary>
/// <remarks>One thread runs passes and takes compositions (<see cref="Compose"/>); a composition is immutable and links
/// on any thread.</remarks>
public sealed class SdfProgramSegments {
    /// <summary>What one emission pass did to the segments.</summary>
    /// <param name="Emitted">The segments emitted: new ones, and ones whose revision moved.</param>
    /// <param name="Kept">The segments kept as they were emitted.</param>
    /// <param name="Dropped">The segments no owner named, which left the composition.</param>
    public readonly record struct Pass(int Emitted, int Kept, int Dropped) {
        /// <summary>Gets whether the pass changed what the composition holds.</summary>
        public bool Changed => ((Emitted + Dropped) > 0);
        /// <summary>Gets whether the pass emitted everything it holds: a whole emission, as a first pass is.</summary>
        public bool Whole => (Kept == 0);
    }

    /// <summary>The segments a program links, in link order, with the owner of each. Immutable.</summary>
    public sealed class Composition {
        internal Composition(SdfProgramBuilder.Segment[] segments, int[] owners) {
            Segments = segments;
            Owners = owners;
        }

        /// <summary>Gets each segment's owner, in step with <see cref="Segments"/>.</summary>
        public IReadOnlyList<int> Owners { get; }
        /// <summary>Gets the segments, in the order a builder links them.</summary>
        public IReadOnlyList<SdfProgramBuilder.Segment> Segments { get; }

        /// <summary>Returns what differs between the program linked from <paramref name="from"/> and the one linked from
        /// this composition, read with the two built programs, whose step scales decide what a segment both hold reads
        /// (<see cref="SdfProgramChanges"/>).</summary>
        /// <param name="from">The earlier composition.</param>
        /// <param name="fromProgram">The program built from <paramref name="from"/>.</param>
        /// <param name="program">The program built from this composition.</param>
        /// <returns>The instance ordinals, material ids and slots of every segment only one of the two holds, and of every
        /// segment both hold whose shapes take other step scales in the two programs.</returns>
        /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
        public SdfProgramChanges ChangesFrom(Composition from, SdfProgram fromProgram, SdfProgram program) {
            ArgumentNullException.ThrowIfNull(argument: from);
            ArgumentNullException.ThrowIfNull(argument: fromProgram);
            ArgumentNullException.ThrowIfNull(argument: program);
            return SdfProgramChanges.Between(from: from, fromProgram: fromProgram, to: this, toProgram: program);
        }
        /// <summary>Clears <paramref name="builder"/> and links every segment into it, ready to build.</summary>
        /// <param name="builder">The builder that composes the program.</param>
        public void Link(SdfProgramBuilder builder) {
            ArgumentNullException.ThrowIfNull(argument: builder);
            builder.Clear();
            for (var index = 0; (index < Segments.Count); index++) { builder.AppendSegment(segment: Segments[index]); }
        }
    }

    private sealed class Held {
        public required SdfProgramBuilder.Segment Content;
        public required long Key;
        public required int Owner;
        public int Epoch;
        public int Pass;
        public long Revision;
        public long Sequence;
    }

    // A range space with holes: free runs below Top sorted by start and coalesced, none touching Top.
    private sealed class Seats {
        private readonly List<(int Start, int Length)> m_free = [];

        public int FreeCount { get; private set; }
        public int FreeRuns => m_free.Count;
        public int Top { get; private set; }
        // Whether the holes outweigh what is held, past a floor a few comings and goings leave.
        public bool Sparse => (FreeCount > Math.Max(val1: SparseFloor, val2: (Top - FreeCount)));

        // Whether a free range below the top holds count.
        public bool Fits(int count) {
            for (var index = 0; (index < m_free.Count); index++) {
                if (m_free[index].Length >= count) { return true; }
            }
            return false;
        }
        public void Clear() {
            m_free.Clear();
            (FreeCount, Top) = (0, 0);
        }
        // The lowest free range that holds count, or the top.
        public int Take(int count) {
            if (count == 0) { return Top; }
            for (var index = 0; (index < m_free.Count); index++) {
                var (start, length) = m_free[index];

                if (length < count) { continue; }
                if (length == count) { m_free.RemoveAt(index: index); } else { m_free[index] = ((start + count), (length - count)); }
                FreeCount -= count;
                return start;
            }
            var top = Top;

            Top = checked((top + count));
            return top;
        }
        public void TakeTop(int count) => Top = checked((Top + count));
        public void Free(int start, int count) {
            if (count == 0) { return; }
            if ((start + count) == Top) {
                Top = start;
                if ((m_free.Count > 0) && ((m_free[^1].Start + m_free[^1].Length) == Top)) {
                    Top = m_free[^1].Start;
                    FreeCount -= m_free[^1].Length;
                    m_free.RemoveAt(index: (m_free.Count - 1));
                }
                return;
            }
            var at = 0;

            FreeCount += count;
            while ((at < m_free.Count) && (m_free[at].Start < start)) { at++; }
            if ((at > 0) && ((m_free[(at - 1)].Start + m_free[(at - 1)].Length) == start)) {
                at--;
                start = m_free[at].Start;
                count += m_free[at].Length;
                m_free.RemoveAt(index: at);
            }
            if ((at < m_free.Count) && (m_free[at].Start == (start + count))) {
                count += m_free[at].Length;
                m_free.RemoveAt(index: at);
            }
            m_free.Insert(index: at, item: (start, count));
        }
    }

    // The most segment sizes remembered for keys the composition no longer holds.
    private const int RememberedSizes = 4096;
    // The free ordinals or ids a range space holds before its holes count as sparse (Seats.Sparse).
    private const int SparseFloor = 1024;
    // The top past which sparse seats that cannot settle are given up for a whole emission (MustReseat): three quarters of
    // the least ceiling a program holds its instance ordinals and material ids under.
    private static readonly int ReseatTop = ((3 * Math.Min(val1: SdfProgramBuilder.MaxInstances, val2: SdfProgramBuilder.ScreenMaterialId)) / 4);

    private readonly Dictionary<(int Owner, long Key), Held> m_held = [];
    private readonly Dictionary<(int Owner, long Key), (int Instances, int Materials)> m_sizes = [];
    private readonly Seats m_instances = new();
    private readonly Seats m_materials = new();
    private readonly SdfProgramBuilder m_scratch = new();
    private readonly List<int> m_ownerEpochs = [];
    private readonly List<int> m_ownerKept = [];
    // The epoch each owner's segments were last emitted under, or negative before its first pass.
    private readonly List<int> m_ownerEmitted = [];
    private readonly List<(int Owner, long Key)> m_dropping = [];
    private Composition? m_composition;
    private int m_pass;
    private int m_owner = -1;
    private bool m_ownerScoped;
    private bool m_emitting;
    private long m_sequence;
    private int m_passEmitted;
    private bool m_passSettled;

    /// <summary>Gets the number of segments held.</summary>
    public int Count => m_held.Count;
    /// <summary>Gets whether every segment the open owner holds is stale (<see cref="Invalidate"/>), a first pass
    /// included, so the owner is about to emit each segment it names whatever revision it names: an owner that keeps
    /// state across its segments starts that state anew.</summary>
    public bool Invalidated => ((m_owner >= 0) && (m_ownerEmitted[m_owner] != m_ownerEpochs[m_owner]));
    /// <summary>Gets the serial of the latest pass begun, which no segment emitted before it carries as a revision: a
    /// segment named at it is emitted in every pass that names it.</summary>
    public long PassSerial => m_pass;
    /// <summary>Gets the instance ordinals the seats span: one past the highest a segment holds.</summary>
    public int InstanceTop => m_instances.Top;
    /// <summary>Gets the free runs of instance ordinals below <see cref="InstanceTop"/>.</summary>
    public int InstanceFreeRuns => m_instances.FreeRuns;
    /// <summary>Gets the material ids the seats span: one past the highest a segment holds.</summary>
    public int MaterialTop => m_materials.Top;
    /// <summary>Gets the free runs of material ids below <see cref="MaterialTop"/>.</summary>
    public int MaterialFreeRuns => m_materials.FreeRuns;
    /// <summary>Gets the segments emitted over every pass.</summary>
    public long SegmentsEmitted { get; private set; }
    /// <summary>Gets the segments kept over every pass.</summary>
    public long SegmentsKept { get; private set; }
    /// <summary>Gets the segments dropped over every pass.</summary>
    public long SegmentsDropped { get; private set; }
    /// <summary>Gets the segments emitted again to move them into a lower seat, over every pass; each is counted among
    /// <see cref="SegmentsEmitted"/> too.</summary>
    public long SegmentsSettled { get; private set; }
    /// <summary>Gets the owner of a segment that would settle if its owner were asked now: the topmost segment of a
    /// range space whose holes outweigh what it holds, when a hole below fits it. Negative when none would. A composer
    /// asks that owner in its next pass whatever its revisions say, so the seats' top comes down a segment a pass.</summary>
    public int SettlingOwner {
        get {
            if (!m_instances.Sparse && !m_materials.Sparse) { return -1; }
            foreach (var held in m_held.Values) {
                if (Settles(content: held.Content)) { return held.Owner; }
            }
            return -1;
        }
    }
    /// <summary>Gets whether the seats are sparse, no segment can settle and a top nears the most a program holds: the
    /// composer then starts the seats over (<see cref="Reseat"/>), which costs one emission of everything, before an
    /// emission at the top would pass the ceiling.</summary>
    public bool MustReseat => ((m_instances.Sparse || m_materials.Sparse) && (Math.Max(val1: m_instances.Top, val2: m_materials.Top) > ReseatTop) && (SettlingOwner < 0));

    /// <summary>Lets go of every segment and every seat, so the next pass emits each segment it names at the lowest seats.</summary>
    /// <exception cref="InvalidOperationException">A pass is open.</exception>
    public void Reseat() {
        if (m_owner != -1) { throw new InvalidOperationException(message: "Reseat was called with a pass open."); }
        m_held.Clear();
        m_sizes.Clear();
        m_instances.Clear();
        m_materials.Clear();
        m_composition = null;
        for (var owner = 0; (owner < m_ownerEpochs.Count); owner++) { m_ownerEpochs[owner]++; }
    }
    // Whether a held segment is the topmost of a sparse range space and a hole below fits it.
    private bool Settles(SdfProgramBuilder.Segment content) =>
        ((m_instances.Sparse && (content.InstanceCount > 0) && ((content.InstanceBase + content.InstanceCount) == m_instances.Top) && m_instances.Fits(count: content.InstanceCount)) ||
        (m_materials.Sparse && (content.MaterialCount > 0) && ((content.MaterialBase + content.MaterialCount) == m_materials.Top) && m_materials.Fits(count: content.MaterialCount)));

    /// <summary>Begins an emission pass. Every owner is then either kept (<see cref="KeepOwner"/>) or asked for its
    /// segments (<see cref="BeginOwner"/>) before <see cref="EndPass"/>.</summary>
    /// <exception cref="InvalidOperationException">A pass is open.</exception>
    public void BeginPass() {
        if (m_owner != -1) { throw new InvalidOperationException(message: "BeginPass was called with a pass open."); }
        m_pass++;
        m_owner = -2;
        m_passEmitted = 0;
        m_passSettled = false;
    }
    /// <summary>Keeps every segment of an owner as it stands, without asking the owner.</summary>
    /// <param name="owner">The owner's index.</param>
    public void KeepOwner(int owner) {
        RequirePass();
        Owner(owner: owner);
        m_ownerKept[owner] = m_pass;
    }
    /// <summary>Makes every segment an owner holds stale, so the owner's next pass emits each again whatever revision it
    /// names: what the owner bakes into all of them (a slot base, the emitting code) moved.</summary>
    /// <param name="owner">The owner's index.</param>
    public void Invalidate(int owner) {
        Owner(owner: owner);
        m_ownerEpochs[owner]++;
    }
    /// <summary>Begins an owner's segments in the open pass: the ones <see cref="Emit{TState}"/> names until the next owner
    /// or the pass's end are the owner's, and the ones it held and does not name are dropped.</summary>
    /// <param name="owner">The owner's index.</param>
    /// <param name="materialScope">Whether each of the owner's segments is emitted in a material scope of its own
    /// (<see cref="SdfProgramBuilder.BeginMaterialScope"/>).</param>
    public void BeginOwner(int owner, bool materialScope) {
        RequirePass();
        Owner(owner: owner);
        CloseOwner();
        m_owner = owner;
        m_ownerScoped = materialScope;
    }
    // The owner that was open has named its segments under its epoch.
    private void CloseOwner() {
        if (m_owner >= 0) { m_ownerEmitted[m_owner] = m_ownerEpochs[m_owner]; }
    }
    /// <summary>Names a segment of the open owner, emitting it when the composition holds none under
    /// <paramref name="key"/> at <paramref name="revision"/>. The emission runs against a builder that hands out the
    /// segment's own material ids and instance ordinals (<see cref="SdfProgramBuilder.BeginSegment"/>); it runs a second
    /// time, at other seats, when a segment known under the key outgrew the seat it held, so it must record nothing it
    /// cannot record again.</summary>
    /// <typeparam name="TState">The state the emission reads.</typeparam>
    /// <param name="key">The segment's key, unique among the owner's segments in a pass.</param>
    /// <param name="revision">The revision of everything the segment's emission reads.</param>
    /// <param name="state">The state passed to <paramref name="emit"/>.</param>
    /// <param name="emit">Emits the segment.</param>
    /// <returns>Whether the segment was emitted; <see langword="false"/> when it was kept.</returns>
    /// <exception cref="InvalidOperationException">No owner is open, a segment is being emitted, or the owner named
    /// <paramref name="key"/> already in this pass.</exception>
    public bool Emit<TState>(long key, long revision, TState state, Action<SdfProgramBuilder, TState> emit) {
        ArgumentNullException.ThrowIfNull(argument: emit);
        if ((m_owner < 0) || m_emitting) { throw new InvalidOperationException(message: "A segment is emitted inside an owner of an open pass, one at a time."); }
        var id = (m_owner, key);
        var known = m_held.TryGetValue(key: id, value: out var held);

        if (known && (held!.Pass == m_pass)) { throw new InvalidOperationException(message: $"Owner {m_owner} named segment {key} twice in one pass."); }
        // One segment a pass settles: the topmost of a sparse range space moves into a hole that fits it, so the top
        // comes down as holes are left, a segment's emission at a time.
        var settles = (known && !m_passSettled && Settles(content: held!.Content));

        if (known && !settles && (held!.Revision == revision) && (held.Epoch == m_ownerEpochs[m_owner])) {
            held.Pass = m_pass;
            return false;
        }
        // A segment held keeps its seat while it fits; one remembered, or one that settles, takes the lowest range its
        // sizes fit; one never seen is emitted at the top, where anything fits.
        var seated = true;
        int instances, materials, instanceBase, materialBase;

        if (settles) {
            m_passSettled = true;
            SegmentsSettled++;
            (instances, materials) = (held!.Content.InstanceCount, held.Content.MaterialCount);
            m_instances.Free(count: instances, start: held.Content.InstanceBase);
            m_materials.Free(count: materials, start: held.Content.MaterialBase);
            instanceBase = m_instances.Take(count: instances);
            materialBase = m_materials.Take(count: materials);
        } else if (known) {
            (instances, materials, instanceBase, materialBase) = (held!.Content.InstanceCount, held.Content.MaterialCount, held.Content.InstanceBase, held.Content.MaterialBase);
        } else if (m_sizes.TryGetValue(key: id, value: out var size)) {
            (instances, materials) = size;
            instanceBase = m_instances.Take(count: instances);
            materialBase = m_materials.Take(count: materials);
        } else {
            (instances, materials, instanceBase, materialBase, seated) = (0, 0, m_instances.Top, m_materials.Top, false);
        }
        SdfProgramBuilder.Segment content;

        m_composition = null;
        try {
            content = Run(emit: emit, instanceBase: instanceBase, materialBase: materialBase, state: state);
            if (seated && ((content.InstanceCount > instances) || (content.MaterialCount > materials))) {
                // It outgrew its seat: give the seat back and emit it again at the top.
                m_instances.Free(count: instances, start: instanceBase);
                m_materials.Free(count: materials, start: materialBase);
                seated = false;
                content = Run(emit: emit, instanceBase: m_instances.Top, materialBase: m_materials.Top, state: state);
            }
        } catch {
            // The emission failed: the segment holds nothing and its seat is free, so the pass that retries emits it anew.
            if (seated) {
                m_instances.Free(count: instances, start: instanceBase);
                m_materials.Free(count: materials, start: materialBase);
            }
            if (known) { _ = m_held.Remove(key: id); }
            throw;
        }
        if (seated) {
            m_instances.Free(count: (instances - content.InstanceCount), start: (instanceBase + content.InstanceCount));
            m_materials.Free(count: (materials - content.MaterialCount), start: (materialBase + content.MaterialCount));
        } else {
            m_instances.TakeTop(count: content.InstanceCount);
            m_materials.TakeTop(count: content.MaterialCount);
        }
        if (known) {
            held!.Content = content;
        } else {
            held = new Held { Content = content, Key = key, Owner = m_owner };
            m_held.Add(key: id, value: held);
        }
        held.Epoch = m_ownerEpochs[m_owner];
        held.Pass = m_pass;
        held.Revision = revision;
        held.Sequence = m_sequence++;
        m_passEmitted++;
        return true;
    }
    /// <summary>Abandons the open pass after an emission threw: every segment the pass did not reach stands as it was, and
    /// the one whose emission failed is gone, so the next pass emits it.</summary>
    public void AbandonPass() {
        m_owner = -1;
        m_emitting = false;
    }
    /// <summary>Ends the pass, dropping every segment whose owner was asked and did not name it.</summary>
    /// <returns>What the pass did.</returns>
    public Pass EndPass() {
        RequirePass();
        if (m_emitting) { throw new InvalidOperationException(message: "EndPass was called while a segment was being emitted."); }
        CloseOwner();
        m_dropping.Clear();
        foreach (var (id, held) in m_held) {
            if ((held.Pass != m_pass) && (m_ownerKept[held.Owner] != m_pass)) { m_dropping.Add(item: id); }
        }
        foreach (var id in m_dropping) {
            var content = m_held[id].Content;

            if (m_sizes.Count >= RememberedSizes) { m_sizes.Clear(); }
            m_sizes[id] = (content.InstanceCount, content.MaterialCount);
            Release(content: content);
            _ = m_held.Remove(key: id);
        }
        if (m_dropping.Count > 0) { m_composition = null; }
        var pass = new Pass(Dropped: m_dropping.Count, Emitted: m_passEmitted, Kept: (m_held.Count - m_passEmitted));

        SegmentsDropped += pass.Dropped;
        SegmentsEmitted += pass.Emitted;
        SegmentsKept += pass.Kept;
        m_owner = -1;
        return pass;
    }
    /// <summary>Returns the segments held, in link order: ascending by first instance ordinal, a segment of no instances
    /// before one that begins where it stands, and by age among those. The same composition is returned until a pass
    /// changes what is held.</summary>
    /// <returns>The composition.</returns>
    public Composition Compose() {
        if (m_composition is { } standing) { return standing; }
        var held = new Held[m_held.Count];

        m_held.Values.CopyTo(array: held, index: 0);
        Array.Sort(array: held, comparison: static (left, right) => {
            var order = left.Content.InstanceBase.CompareTo(value: right.Content.InstanceBase);

            if (order == 0) { order = (left.Content.InstanceCount == 0).CompareTo(value: (right.Content.InstanceCount == 0)) * -1; }
            return ((order != 0) ? order : left.Sequence.CompareTo(value: right.Sequence));
        });
        var segments = new SdfProgramBuilder.Segment[held.Length];
        var owners = new int[held.Length];

        for (var index = 0; (index < held.Length); index++) {
            segments[index] = held[index].Content;
            owners[index] = held[index].Owner;
        }
        return (m_composition = new Composition(owners: owners, segments: segments));
    }

    private SdfProgramBuilder.Segment Run<TState>(Action<SdfProgramBuilder, TState> emit, int instanceBase, int materialBase, TState state) {
        m_emitting = true;
        try {
            m_scratch.BeginSegment(instanceBase: instanceBase, materialBase: materialBase);
            if (m_ownerScoped) {
                using var scope = m_scratch.BeginMaterialScope();

                emit(arg1: m_scratch, arg2: state);
            } else {
                emit(arg1: m_scratch, arg2: state);
            }
            return m_scratch.EndSegment();
        } finally {
            m_emitting = false;
        }
    }
    private void Release(SdfProgramBuilder.Segment content) {
        m_instances.Free(count: content.InstanceCount, start: content.InstanceBase);
        m_materials.Free(count: content.MaterialCount, start: content.MaterialBase);
    }
    private void Owner(int owner) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: owner);
        while (m_ownerEpochs.Count <= owner) {
            m_ownerEpochs.Add(item: 0);
            m_ownerKept.Add(item: 0);
            m_ownerEmitted.Add(item: -1);
        }
    }
    private void RequirePass() {
        if (m_owner == -1) { throw new InvalidOperationException(message: "No emission pass is open."); }
    }
}
