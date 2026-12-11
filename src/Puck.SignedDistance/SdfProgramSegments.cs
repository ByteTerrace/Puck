namespace Puck.SignedDistance;

/// <summary>The retained segments a program is composed from, and the seats they hold. Each owner (an emitter) names its
/// segments by key in an emission pass (<see cref="Emit{TState}"/>): one whose revision stands is kept as it was emitted,
/// one that is new or moved is emitted alone, and one the pass does not name is dropped. A segment holds a seat in each of
/// six range spaces: its instance ordinals and material ids, which its emission writes, and its rows of the packed stream
/// (instruction rows, directory rows, field heap vectors and appearance vectors), where the program packs its words
/// (<see cref="Composition"/>). A seat is taken first-fit from the lowest free range and stands for as long as its
/// segment's sizes do, so a segment coming, going or changing moves no other segment's ordinals, ids or words, and one
/// that leaves and returns at the same sizes lands where it was while nothing lower has room for it. A pass therefore
/// costs the segments it emits, never the program.</summary>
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

    /// <summary>One range space's extent: the top of what its seats hold, the free runs below it, and the room the packed
    /// stream declares for it.</summary>
    /// <param name="Top">One past the highest unit a seat holds.</param>
    /// <param name="FreeRuns">The free runs below <paramref name="Top"/>.</param>
    /// <param name="Room">The units the packed stream holds room for; it grows by a quarter again past the top, and
    /// the stream is laid again only then.</param>
    public readonly record struct Space(int Top, int FreeRuns, int Room);

    /// <summary>The segments a program links, in link order, with the owner of each. Immutable.</summary>
    public sealed class Composition {
        internal Composition(SdfProgramBuilder.Segment[] segments, int[] owners, SdfProgramPlacement? placement) {
            Segments = segments;
            Owners = owners;
            Placement = placement;
        }

        /// <summary>Gets each segment's owner, in step with <see cref="Segments"/>.</summary>
        public IReadOnlyList<int> Owners { get; }
        /// <summary>Gets the segments, in the order a builder links them.</summary>
        public IReadOnlyList<SdfProgramBuilder.Segment> Segments { get; }
        /// <summary>Gets whether the program linked from this composition packs each segment's words at the segment's
        /// seats (<see cref="SdfProgram.Seated"/>): every segment's instructions belong to its instances. A composition
        /// holding instructions no instance owns packs at the program's own counts.</summary>
        public bool Seated => (Placement is not null);
        internal SdfProgramPlacement? Placement { get; }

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
        /// <summary>Clears <paramref name="builder"/> and links every segment into it, ready to build, with the seats
        /// the program packs each segment's words at.</summary>
        /// <param name="builder">The builder that composes the program.</param>
        public void Link(SdfProgramBuilder builder) {
            ArgumentNullException.ThrowIfNull(argument: builder);
            builder.Clear();
            for (var index = 0; (index < Segments.Count); index++) { builder.AppendSegment(segment: Segments[index]); }
            builder.Place(placement: Placement);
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
        // The segment's seats in the four lanes of the packed stream, valid while Laned.
        public bool Laned;
        public int RowBase;
        public int DirectoryBase;
        public int HeapBase;
        public int AppearanceBase;
    }

    // A range space with holes: free runs below Top sorted by start and coalesced, none touching Top.
    private sealed class Seats(int sparseFloor) {
        private readonly List<(int Start, int Length)> m_free = [];

        public int FreeCount { get; private set; }
        public int FreeRuns => m_free.Count;
        public int Top { get; private set; }
        public int Held => (Top - FreeCount);
        // Whether the holes outweigh what is held, past a floor a few comings and goings leave.
        public bool Sparse => (FreeCount > Math.Max(val1: sparseFloor, val2: Held));
        // Whether the holes outweigh what is held three times over, past the floor: a space no settling brings down that
        // far is started over (MustReseat).
        public bool Overgrown => (FreeCount > Math.Max(val1: sparseFloor, val2: (3 * Held)));
        public (int Start, int Length) this[int index] => m_free[index];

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
        // Takes [start, start + count), which lies in one free run or at or past the top: the one door a seat at a
        // chosen place is taken through, so no two seats ever share a unit.
        public void TakeAt(int start, int count) {
            if (count == 0) { return; }
            if (start >= Top) {
                if (start > Top) {
                    m_free.Add(item: (Top, (start - Top)));
                    FreeCount += (start - Top);
                }
                Top = checked((start + count));
                return;
            }
            for (var index = 0; (index < m_free.Count); index++) {
                var (runStart, length) = m_free[index];

                if ((start < runStart) || ((start + count) > (runStart + length))) { continue; }
                var before = (start - runStart);
                var after = ((runStart + length) - (start + count));

                if ((before > 0) && (after > 0)) {
                    m_free[index] = (runStart, before);
                    m_free.Insert(index: (index + 1), item: ((start + count), after));
                } else if (before > 0) {
                    m_free[index] = (runStart, before);
                } else if (after > 0) {
                    m_free[index] = ((start + count), after);
                } else {
                    m_free.RemoveAt(index: index);
                }
                FreeCount -= count;
                return;
            }
            throw new InvalidOperationException(message: $"Seat [{start}, {start + count}) is not free.");
        }
        // Whether [start, start + count) lies in one free run or at or past the top.
        public bool IsFree(int start, int count) {
            if ((count == 0) || (start >= Top)) { return true; }
            for (var index = 0; (index < m_free.Count); index++) {
                var (runStart, length) = m_free[index];

                if ((start >= runStart) && ((start + count) <= (runStart + length))) { return true; }
            }
            return false;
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
    // The free rows or vectors a lane of the packed stream holds before its holes count as sparse: a lane's unit is a row
    // or a vector, of which a segment holds tens to thousands.
    private const int LaneSparseFloor = 16384;
    // The least room a lane of the packed stream declares.
    private const int LeastRoom = 64;
    // The top past which sparse seats that cannot settle are given up for a whole emission (MustReseat): three quarters of
    // the least ceiling a program holds its instance ordinals and material ids under.
    private static readonly int ReseatTop = ((3 * Math.Min(val1: SdfProgramBuilder.MaxInstances, val2: SdfProgramBuilder.ScreenMaterialId)) / 4);

    private readonly Dictionary<(int Owner, long Key), Held> m_held = [];
    private readonly Dictionary<(int Owner, long Key), (int Instances, int Materials, int Directory)> m_sizes = [];
    private readonly Seats m_instances = new(sparseFloor: SparseFloor);
    private readonly Seats m_materials = new(sparseFloor: SparseFloor);
    private readonly Seats m_rows = new(sparseFloor: LaneSparseFloor);
    private readonly Seats m_directory = new(sparseFloor: LaneSparseFloor);
    private readonly Seats m_heap = new(sparseFloor: LaneSparseFloor);
    private readonly Seats m_appearance = new(sparseFloor: LaneSparseFloor);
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
    // The rooms the packed stream declares for each lane, grown in Compose and kept until Reseat.
    private int m_rowRoom;
    private int m_directoryRoom;
    private int m_instanceRoom;
    private int m_heapRoom;
    private int m_materialRoom;
    private int m_appearanceRoom;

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
    /// <summary>Gets the instruction rows of the packed stream the seats span, with their room.</summary>
    public Space Rows => new(FreeRuns: m_rows.FreeRuns, Room: m_rowRoom, Top: m_rows.Top);
    /// <summary>Gets the segment directory rows of the packed stream the seats span, with their room.</summary>
    public Space DirectoryRows => new(FreeRuns: m_directory.FreeRuns, Room: m_directoryRoom, Top: m_directory.Top);
    /// <summary>Gets the field heap vectors of the packed stream the seats span, with their room.</summary>
    public Space HeapVectors => new(FreeRuns: m_heap.FreeRuns, Room: m_heapRoom, Top: m_heap.Top);
    /// <summary>Gets the appearance heap vectors of the packed stream the seats span, with their room.</summary>
    public Space AppearanceVectors => new(FreeRuns: m_appearance.FreeRuns, Room: m_appearanceRoom, Top: m_appearance.Top);
    /// <summary>Gets the segments emitted over every pass.</summary>
    public long SegmentsEmitted { get; private set; }
    /// <summary>Gets the segments kept over every pass.</summary>
    public long SegmentsKept { get; private set; }
    /// <summary>Gets the segments dropped over every pass.</summary>
    public long SegmentsDropped { get; private set; }
    /// <summary>Gets the segments emitted again to move them into a lower seat, over every pass; each is counted among
    /// <see cref="SegmentsEmitted"/> too.</summary>
    public long SegmentsSettled { get; private set; }
    /// <summary>Gets the seats of the packed stream's rows, heap vectors and appearance vectors moved into a lower hole
    /// without an emission, over every pass: the topmost seat of a sparse lane, one a lane a pass.</summary>
    public long SeatsMoved { get; private set; }
    /// <summary>Gets the times the stream's rooms grew past a top, over every pass: each lays the packed stream again.</summary>
    public long RoomsGrown { get; private set; }
    /// <summary>Gets the owner of a segment that would settle if its owner were asked now: the topmost segment of a
    /// range space whose holes outweigh what it holds, when a hole below fits it. Negative when none would. A composer
    /// asks that owner in its next pass whatever its revisions say, so the seats' top comes down a segment a pass.</summary>
    public int SettlingOwner {
        get {
            if (!m_instances.Sparse && !m_materials.Sparse && !m_directory.Sparse) { return -1; }
            foreach (var held in m_held.Values) {
                if (Settles(held: held)) { return held.Owner; }
            }
            return -1;
        }
    }
    /// <summary>Gets whether the seats are sparse, no segment can settle and a top nears the most a program holds, or a
    /// lane of the packed stream holds three times its seats in holes: the composer then starts the seats over
    /// (<see cref="Reseat"/>), which costs one emission of everything.</summary>
    public bool MustReseat =>
        ((((m_instances.Sparse || m_materials.Sparse) && (Math.Max(val1: m_instances.Top, val2: m_materials.Top) > ReseatTop)) ||
        m_rows.Overgrown || m_directory.Overgrown || m_heap.Overgrown || m_appearance.Overgrown) && (SettlingOwner < 0));

    /// <summary>Lets go of every segment and every seat, so the next pass emits each segment it names at the lowest seats
    /// and the packed stream is laid again at rooms its new tops call for.</summary>
    /// <exception cref="InvalidOperationException">A pass is open.</exception>
    public void Reseat() {
        if (m_owner != -1) { throw new InvalidOperationException(message: "Reseat was called with a pass open."); }
        m_held.Clear();
        m_sizes.Clear();
        m_instances.Clear();
        m_materials.Clear();
        m_rows.Clear();
        m_directory.Clear();
        m_heap.Clear();
        m_appearance.Clear();
        (m_rowRoom, m_directoryRoom, m_instanceRoom, m_heapRoom, m_materialRoom, m_appearanceRoom) = (0, 0, 0, 0, 0, 0);
        m_composition = null;
        for (var owner = 0; (owner < m_ownerEpochs.Count); owner++) { m_ownerEpochs[owner]++; }
    }
    // The directory rows a segment takes: those of its instances. A segment of no instances holds instructions only when
    // they are the world's, whose composition packs at its own counts, so it takes none.
    private static int DirectoryOf(SdfProgramBuilder.Segment content) => ((content.InstanceCount > 0) ? content.DirectoryRows : 0);
    // Whether a held segment is the topmost of a sparse range space and a hole below fits it, its directory rows in order.
    private bool Settles(Held held) {
        var content = held.Content;
        var topmost = ((content.InstanceCount > 0) && ((content.InstanceBase + content.InstanceCount) == m_instances.Top));

        return ((topmost && (m_instances.Sparse || m_directory.Sparse) && (InstanceHoleFor(count: content.InstanceCount, directory: DirectoryOf(content: content), moving: held) >= 0)) ||
            (m_materials.Sparse && (content.MaterialCount > 0) && ((content.MaterialBase + content.MaterialCount) == m_materials.Top) && m_materials.Fits(count: content.MaterialCount)));
    }
    // The directory rows free for a segment at an instance ordinal: past the directory of every held segment with instances
    // below it and before that of every one above it, so the segment directory ascends with the instance ordinals
    // (SdfProgramPlacement's invariant). The segment `moving` is left out, and so is one that takes no directory row, which
    // stands nowhere in the directory. An upper end of int.MaxValue has none above.
    private (int Lower, int Upper) DirectoryGap(int instanceBase, Held? moving) {
        var (lower, upper) = (0, int.MaxValue);

        foreach (var held in m_held.Values) {
            if (ReferenceEquals(objA: held, objB: moving) || !held.Laned || (DirectoryOf(content: held.Content) == 0)) { continue; }
            if (held.Content.InstanceBase < instanceBase) {
                lower = Math.Max(val1: lower, val2: (held.DirectoryBase + DirectoryOf(content: held.Content)));
            } else {
                upper = Math.Min(val1: upper, val2: held.DirectoryBase);
            }
        }
        return (lower, upper);
    }
    // The lowest free run of instance ordinals below the top that holds count and whose directory gap holds directory, or
    // negative for none.
    private int InstanceHoleFor(int count, int directory, Held? moving) {
        for (var index = 0; (index < m_instances.FreeRuns); index++) {
            var (start, length) = m_instances[index];

            if (length < count) { continue; }
            var (lower, upper) = DirectoryGap(instanceBase: start, moving: moving);

            if ((((long)upper) - lower) >= directory) { return start; }
        }
        return -1;
    }
    // Takes count instance ordinals at the lowest hole whose directory gap holds directory, or at the top.
    private int TakeInstances(int count, int directory, Held? moving) {
        if (count == 0) { return m_instances.Top; }
        var start = InstanceHoleFor(count: count, directory: directory, moving: moving);

        if (start < 0) { start = m_instances.Top; }
        m_instances.TakeAt(count: count, start: start);
        return start;
    }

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
        var settles = (known && !m_passSettled && Settles(held: held!));

        if (known && !settles && (held!.Revision == revision) && (held.Epoch == m_ownerEpochs[m_owner])) {
            held.Pass = m_pass;
            return false;
        }
        // The rows a known segment held in the stream go back to their spaces; it takes them again once its content is
        // known, where they stood when they still fit. Its directory rows leave first, so the gap its instance seat
        // opens counts them.
        var previous = (known ? ReleaseLanes(held: held!) : default);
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
            instanceBase = TakeInstances(count: instances, directory: DirectoryOf(content: held.Content), moving: held);
            materialBase = m_materials.Take(count: materials);
        } else if (known) {
            (instances, materials, instanceBase, materialBase) = (held!.Content.InstanceCount, held.Content.MaterialCount, held.Content.InstanceBase, held.Content.MaterialBase);
        } else if (m_sizes.TryGetValue(key: id, value: out var size)) {
            (instances, materials) = (size.Instances, size.Materials);
            instanceBase = TakeInstances(count: instances, directory: size.Directory, moving: null);
            materialBase = m_materials.Take(count: materials);
        } else {
            (instances, materials, instanceBase, materialBase, seated) = (0, 0, m_instances.Top, m_materials.Top, false);
        }
        SdfProgramBuilder.Segment content;

        m_composition = null;
        try {
            content = Run(emit: emit, instanceBase: instanceBase, materialBase: materialBase, state: state);
            if (seated && ((content.InstanceCount > instances) || (content.MaterialCount > materials) || !DirectoryFits(content: content, moving: held))) {
                // It outgrew its seat, or its directory rows do not fit between its instance neighbours': give the seat
                // back and emit it again at the top.
                m_instances.Free(count: instances, start: instanceBase);
                m_materials.Free(count: materials, start: materialBase);
                seated = false;
                content = Run(emit: emit, instanceBase: m_instances.Top, materialBase: m_materials.Top, state: state);
            }
        } catch {
            // The emission failed: the segment holds nothing and its seats are free, so the pass that retries emits it anew.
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
        TakeLanes(held: held, previous: previous);
        held.Epoch = m_ownerEpochs[m_owner];
        held.Pass = m_pass;
        held.Revision = revision;
        held.Sequence = m_sequence++;
        m_passEmitted++;
        return true;
    }
    // Whether a segment's directory rows fit the gap between its instance neighbours' at the seat it was emitted at.
    private bool DirectoryFits(SdfProgramBuilder.Segment content, Held? moving) {
        var directory = DirectoryOf(content: content);

        if (directory == 0) { return true; }
        var (lower, upper) = DirectoryGap(instanceBase: content.InstanceBase, moving: moving);

        return ((((long)upper) - lower) >= directory);
    }
    // A segment's seats in the stream's lanes, as it held them.
    private readonly record struct Lanes(bool Laned, int RowBase, int DirectoryBase, int HeapBase, int AppearanceBase);

    // Gives back the lanes a held segment holds and returns where they stood.
    private Lanes ReleaseLanes(Held held) {
        if (!held.Laned) { return default; }
        var content = held.Content;

        m_rows.Free(count: content.InstructionCount, start: held.RowBase);
        m_directory.Free(count: DirectoryOf(content: content), start: held.DirectoryBase);
        m_heap.Free(count: content.HeapVectors, start: held.HeapBase);
        m_appearance.Free(count: content.AppearanceVectors, start: held.AppearanceBase);
        held.Laned = false;
        return new Lanes(AppearanceBase: held.AppearanceBase, DirectoryBase: held.DirectoryBase, HeapBase: held.HeapBase, Laned: true, RowBase: held.RowBase);
    }
    // Seats a segment whose content is final in the stream's lanes: where it stood when that still fits, otherwise
    // first-fit; its directory rows in the gap between its instance neighbours', which DirectoryFits proved holds them.
    private void TakeLanes(Held held, Lanes previous) {
        var content = held.Content;
        var directory = DirectoryOf(content: content);

        held.RowBase = TakeIn(seats: m_rows, count: content.InstructionCount, previous: (previous.Laned ? previous.RowBase : -1));
        held.HeapBase = TakeIn(seats: m_heap, count: content.HeapVectors, previous: (previous.Laned ? previous.HeapBase : -1));
        held.AppearanceBase = TakeIn(seats: m_appearance, count: content.AppearanceVectors, previous: (previous.Laned ? previous.AppearanceBase : -1));
        if (directory == 0) {
            held.DirectoryBase = 0;
        } else {
            var (lower, upper) = DirectoryGap(instanceBase: content.InstanceBase, moving: held);
            var start = ((previous.Laned && (previous.DirectoryBase >= lower) && ((((long)previous.DirectoryBase) + directory) <= upper)) ? previous.DirectoryBase : lower);

            m_directory.TakeAt(count: directory, start: start);
            held.DirectoryBase = start;
        }
        held.Laned = true;
    }
    private static int TakeIn(Seats seats, int count, int previous) {
        if (count == 0) { return 0; }
        if ((previous >= 0) && seats.IsFree(count: count, start: previous)) {
            seats.TakeAt(count: count, start: previous);
            return previous;
        }
        return seats.Take(count: count);
    }
    /// <summary>Abandons the open pass after an emission threw: every segment the pass did not reach stands as it was, and
    /// the one whose emission failed is gone, so the next pass emits it.</summary>
    public void AbandonPass() {
        m_owner = -1;
        m_emitting = false;
    }
    /// <summary>Ends the pass, dropping every segment whose owner was asked and did not name it, and moving the topmost
    /// seat of each sparse lane of the packed stream into a lower hole that fits it.</summary>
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
            var dropped = m_held[id];
            var content = dropped.Content;

            if (m_sizes.Count >= RememberedSizes) { m_sizes.Clear(); }
            m_sizes[id] = (content.InstanceCount, content.MaterialCount, DirectoryOf(content: content));
            _ = ReleaseLanes(held: dropped);
            m_instances.Free(count: content.InstanceCount, start: content.InstanceBase);
            m_materials.Free(count: content.MaterialCount, start: content.MaterialBase);
            _ = m_held.Remove(key: id);
        }
        if (m_dropping.Count > 0) { m_composition = null; }
        MoveTopmost(seats: m_rows, lane: static held => (held.RowBase, held.Content.InstructionCount), move: static (held, start) => held.RowBase = start);
        MoveTopmost(seats: m_heap, lane: static held => (held.HeapBase, held.Content.HeapVectors), move: static (held, start) => held.HeapBase = start);
        MoveTopmost(seats: m_appearance, lane: static held => (held.AppearanceBase, held.Content.AppearanceVectors), move: static (held, start) => held.AppearanceBase = start);
        var pass = new Pass(Dropped: m_dropping.Count, Emitted: m_passEmitted, Kept: (m_held.Count - m_passEmitted));

        SegmentsDropped += pass.Dropped;
        SegmentsEmitted += pass.Emitted;
        SegmentsKept += pass.Kept;
        m_owner = -1;
        return pass;
    }
    // Moves the segment whose seat ends at a sparse lane's top into the lowest hole below that fits it. The lane's words
    // carry no seat of their own, so the segment is not emitted again: the next program packs its words at the new seat.
    private void MoveTopmost(Seats seats, Func<Held, (int Start, int Count)> lane, Action<Held, int> move) {
        if (!seats.Sparse) { return; }
        foreach (var held in m_held.Values) {
            if (!held.Laned) { continue; }
            var (start, count) = lane(arg: held);

            if ((count == 0) || ((start + count) != seats.Top) || !seats.Fits(count: count)) { continue; }
            seats.Free(count: count, start: start);
            move(arg1: held, arg2: seats.Take(count: count));
            SeatsMoved++;
            m_composition = null;
            return;
        }
    }
    /// <summary>Returns the segments held, in link order: ascending by first instance ordinal, a segment of no instances
    /// before one that begins where it stands, and by age among those, with the seats each holds in the packed stream.
    /// The same composition is returned until a pass changes what is held. A room a top outgrew grows by a quarter again
    /// past the top, which lays the stream again.</summary>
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
        var spans = new SdfProgramPlacement.Span[held.Length];
        var seatable = true;

        for (var index = 0; (index < held.Length); index++) {
            var entry = held[index];
            var content = entry.Content;

            segments[index] = content;
            owners[index] = entry.Owner;
            seatable &= (entry.Laned && !content.HoldsWorld);
            spans[index] = new SdfProgramPlacement.Span(
                AppearanceBase: entry.AppearanceBase,
                AppearanceVectors: content.AppearanceVectors,
                DirectoryBase: entry.DirectoryBase,
                DirectoryRows: DirectoryOf(content: content),
                HeapBase: entry.HeapBase,
                HeapVectors: content.HeapVectors,
                InstanceBase: content.InstanceBase,
                InstanceCount: content.InstanceCount,
                MaterialBase: content.MaterialBase,
                MaterialCount: content.MaterialCount,
                RowBase: entry.RowBase,
                Rows: content.InstructionCount
            );
        }
        SdfProgramPlacement? placement = null;

        if (seatable) {
            var grown = false;

            grown |= Grow(room: ref m_rowRoom, top: m_rows.Top, ceiling: ((int)SdfProgram.RigidLeafShapeMask));
            grown |= Grow(room: ref m_directoryRoom, top: m_directory.Top, ceiling: int.MaxValue);
            grown |= Grow(room: ref m_instanceRoom, top: m_instances.Top, ceiling: SdfProgramBuilder.MaxInstances);
            grown |= Grow(room: ref m_heapRoom, top: m_heap.Top, ceiling: int.MaxValue);
            grown |= Grow(room: ref m_materialRoom, top: m_materials.Top, ceiling: SdfProgramBuilder.ScreenMaterialId);
            grown |= Grow(room: ref m_appearanceRoom, top: m_appearance.Top, ceiling: int.MaxValue);
            if (grown) { RoomsGrown++; }
            placement = new SdfProgramPlacement {
                AppearanceVectors = m_appearanceRoom,
                DirectoryRows = m_directoryRoom,
                HeapVectors = m_heapRoom,
                Instances = m_instanceRoom,
                Materials = m_materialRoom,
                Rows = m_rowRoom,
                Spans = spans,
            };
        }
        return (m_composition = new Composition(owners: owners, placement: placement, segments: segments));
    }
    // Grows a lane's room past its top by a quarter again, never past the ceiling; true when it grew. The quarter bounds
    // what the reserve costs the stream against how often a growing world lays it again.
    private static bool Grow(ref int room, int top, int ceiling) {
        if (top <= room) { return false; }
        if (top > ceiling) { throw new SdfProgramCapacityException(capacity: "packed stream rows", limit: ceiling, message: $"A composed program's packed stream holds at most {ceiling} units in a lane; its seats reach {top}."); }
        room = ((int)Math.Min(val1: ceiling, val2: Math.Max(val1: LeastRoom, val2: (((long)top) + (top / 4)))));
        return true;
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
