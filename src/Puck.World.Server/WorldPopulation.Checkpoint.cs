using Puck.Maths;
using Puck.Networking;
using Puck.Physics.Navigation;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldPopulation {
    /// <summary>The slots one continuation hash segment holds: the population's continuation digest folds one digest per
    /// segment of this many consecutive entity indices, each over its active slots' own digests.</summary>
    /// <remarks>It is the parallel tick's body partition, so a partitioned fold takes whole segments.</remarks>
    public const int HashSegmentSlots = 32;

    /// <summary>Folds the population's simulation continuation, excluding the rendered look, so state the pose hash
    /// does not read (a velocity, an integration remainder, a channel timer) still separates two runs. Called where
    /// <see cref="Capture"/> may be, between a completed step and the next; the authoritative hash takes it on every
    /// tick a replay records or a history captures. Each active slot's digest folds the digests of its sections
    /// (<see cref="WorldPopulationEntryCheckpoint.Walk"/>), each section encoded by its own generated encoder
    /// from a view of the live slot; every slot folds into its segment of <see cref="HashSegmentSlots"/>, and the
    /// segments into the hash. What no slot digest holds is folded beside the segments, read afresh on every fold:
    /// the resting bodies' contact-field observations and each profiled slot's projection, by content. The register
    /// values are the arena's, whose own component folds them. The fold writes into scratch the population reuses,
    /// so it allocates nothing once that scratch has grown to the population's shape.</summary>
    /// <param name="hash">The hash to fold into.</param>
    /// <param name="recompute">Whether to encode every section afresh and read no holder's cached digest: the fold a
    /// cached one is checked against.</param>
    /// <remarks>A section a body keeps behind a holder (<see cref="WorldBody.HeldDigests"/>) folds by the digest its
    /// holder hands out, which is cached while the section is unchanged. The larger sections the step writes directly
    /// fold through the slot's <see cref="WorldContinuationMemo"/>, which encodes one only when its content differs
    /// from the content its cached digest was taken from; the rest encode afresh on every fold. A recompute reads
    /// neither cache.</remarks>
    /// <exception cref="InvalidOperationException">A pending-output list is non-empty.</exception>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    public void AppendContinuationHash(ref ProbeHash hash, bool recompute = false) {
        // A fold reads every slot whole, so it never runs while a partitioned phase is open and still writing them.
        ThrowIfPartitioned();
        RequireCapturePoint();
        WorldTickWork.Process.Add(amount: 1L, kind: WorldTickWork.ContinuationFolds);
        _ = m_slotNotes.Publish();

        var digests = ((m_foldDigests.Length == Capacity) ? m_foldDigests : (m_foldDigests = new ulong[Capacity]));
        var present = ((m_foldPresent.Length == Capacity) ? m_foldPresent : (m_foldPresent = new bool[Capacity]));
        var writer = (m_continuationWriter ??= new WireWriter());
        var work = (m_foldWork ??= new WorldContinuationFoldWork());
        var beside = WorldAuthorityCheckpointCodec.ContinuationBeside.Create();
        var versions = m_slotNotes.Versions;

        if (m_foldSlotVersions.Length != Capacity) {
            m_foldSlotVersions = new ulong[Capacity];
            m_foldSlotEpochs = new long[Capacity];
            m_foldSlotDigests = new ulong[Capacity];
        }
        WorldTickWork.Process.Add(amount: Capacity, kind: WorldTickWork.ContinuationSlots);

        var segmentCount = ((Capacity + (HashSegmentSlots - 1)) / HashSegmentSlots);

        if ((m_foldSegmentDigests.Length != segmentCount) || (m_foldPresentBefore.Length != Capacity)) {
            m_foldSegmentDigests = new ulong[segmentCount];
            m_foldSegmentEpochs = new long[segmentCount];
            m_foldSegmentMoved = new bool[segmentCount];
            m_foldPresentBefore = new bool[Capacity];
        }
        Array.Clear(array: m_foldSegmentMoved);
        for (var index = 0; (index < Capacity); index++) {
            var entry = m_entries[index];

            present[index] = (entry is { Active: true, Body: not null });
            // A segment refolds when a slot in it changed presence or refolded its digest; otherwise its digest stands.
            if (present[index] != m_foldPresentBefore[index]) { m_foldSegmentMoved[index / HashSegmentSlots] = true; }
            m_foldPresentBefore[index] = present[index];
            digests[index] = 0UL;
            if (entry is { Active: true, Body: { } body }) {
                // A slot nothing noted since its digest was taken, under the same cache epoch, folds that digest: every
                // write to what the slot digest reads passes a door that notes the slot (the body's holders, the
                // entry's doors, a change of occupant).
                var cached = (!recompute && (m_foldSlotEpochs[index] == m_foldEpoch) && (m_foldSlotVersions[index] == versions[index]));

                if (cached) {
                    digests[index] = m_foldSlotDigests[index];
                    work.CachedSlots++;
                } else {
                    digests[index] = SlotDigest(body: body, entry: entry, index: index, recompute: recompute, work: work, writer: writer);
                    m_foldSegmentMoved[index / HashSegmentSlots] = true;
                    work.Slots++;
                    if (!recompute) {
                        m_foldSlotDigests[index] = digests[index];
                        m_foldSlotVersions[index] = versions[index];
                        m_foldSlotEpochs[index] = m_foldEpoch;
                    }
                }
                beside.Add(
                    clocks: in body.ClocksImage,
                    index: index,
                    observationCurrent: ContactFieldObservationCurrent(body: body),
                    profileDigest: ProfileDigest(body: body, index: index, recompute: recompute, work: work, writer: writer)
                );
            }
        }
        if (m_slotNotes.Checked && !recompute) { CheckCachedSlotDigests(work: work, writer: writer); }
        FoldCachedSegments(digests: digests, hash: ref hash, present: present, recompute: recompute);
        beside.Fold(hash: ref hash);
        work.Publish();
    }
    // The segments' fold (WorldAuthorityCheckpointCodec.FoldContinuationSegments) from cached segment digests: a segment
    // none of whose slots refolded or changed presence since its digest was taken, under the same fold epoch, folds that
    // digest. The rotating sample's middle level: a checked fold re-takes one cached segment a fold from its slots'
    // digests (beside the slots' own sample below it and each holder's checked digest within a slot).
    private void FoldCachedSegments(ref ProbeHash hash, ReadOnlySpan<ulong> digests, ReadOnlySpan<bool> present, bool recompute) {
        hash.Add(value: ((uint)digests.Length));
        for (var segment = 0; (segment < m_foldSegmentDigests.Length); segment++) {
            var first = (segment * HashSegmentSlots);
            ulong digest;

            if (!recompute && (m_foldSegmentEpochs[segment] == m_foldEpoch) && !m_foldSegmentMoved[segment]) {
                digest = m_foldSegmentDigests[segment];
            } else {
                digest = WorldAuthorityCheckpointCodec.ContinuationSegment(digests: digests, first: first, present: present);
                if (!recompute) {
                    m_foldSegmentDigests[segment] = digest;
                    m_foldSegmentEpochs[segment] = m_foldEpoch;
                }
            }
            hash.Add(value: digest);
        }
        if (m_slotNotes.Checked && !recompute && (m_foldSegmentDigests.Length > 0)) {
            var segment = (int)(m_foldSegmentSampleCursor++ % (ulong)m_foldSegmentDigests.Length);

            if ((m_foldSegmentEpochs[segment] == m_foldEpoch) && !m_foldSegmentMoved[segment]) {
                var fresh = WorldAuthorityCheckpointCodec.ContinuationSegment(digests: digests, first: (segment * HashSegmentSlots), present: present);

                if (fresh != m_foldSegmentDigests[segment]) {
                    m_slotNotes.ReportStale(fault: $"segment {segment}: the cached segment digest {m_foldSegmentDigests[segment]:X16} differs from its slots' fold {fresh:X16}");
                    m_foldSegmentDigests[segment] = fresh;
                }
            }
        }
    }
    private ulong[] m_foldSegmentDigests = [];
    private long[] m_foldSegmentEpochs = [];
    private bool[] m_foldSegmentMoved = [];
    private bool[] m_foldPresentBefore = [];
    private ulong m_foldSegmentSampleCursor;
    // One slot's digest, encoded from its sections: the holders' digests, the memo's, and the rest afresh.
    private ulong SlotDigest(Entry entry, WorldBody body, int index, bool recompute, WorldContinuationFoldWork work, WireWriter writer) {
        var held = (recompute ? 0U : body.HeldDigests(digests: work.HeldDigests, work: work.Held, writer: writer));

        EntryCheckpoint(alias: true, body: body, entry: entry, held: (held != 0U), image: out var image, index: index);
        if (!recompute) { held |= FoldMemo(index: index).Digest(checkedNotes: m_slotNotes, digests: work.HeldDigests, image: ref image, work: work.Held, writer: writer); }
        return WorldAuthorityCheckpointCodec.ContinuationSlotDigest(entry: ref image, held: held, heldDigests: work.HeldDigests, work: work, writer: writer);
    }
    // The checked fold's rotating sample: a few cached slot digests each fold are encoded afresh and compared, so a write
    // that reached a slot's state without noting it is reported by name within a bounded number of folds.
    private void CheckCachedSlotDigests(WorldContinuationFoldWork work, WireWriter writer) {
        const int Sample = 4;

        for (var checkedCount = 0; (checkedCount < Math.Min(val1: Sample, val2: Capacity)); checkedCount++) {
            var index = (int)(m_foldSampleCursor++ % (ulong)Capacity);

            if ((m_foldSlotEpochs[index] != m_foldEpoch) || (m_entries[index] is not { Active: true, Body: { } body } entry)) {
                continue;
            }

            var fresh = SlotDigest(body: body, entry: entry, index: index, recompute: true, work: work, writer: writer);

            if (fresh != m_foldSlotDigests[index]) {
                m_slotNotes.ReportStale(fault: $"slot {index}: the cached continuation digest {m_foldSlotDigests[index]:X16} differs from its fresh encoding's {fresh:X16}, so a write reached the slot without noting it");
                m_foldSlotDigests[index] = fresh;
            }
        }
    }
    // A profiled slot's projection digest, kept until the identity behind the slot changes or its projection moves
    // (WorldIdentity.ProjectionRevision): a parked or idle profiled body encodes no profile that stands. A recompute, and
    // the checked fold's sample of one slot a fold, take it afresh.
    private ulong? ProfileDigest(WorldBody body, int index, bool recompute, WorldContinuationFoldWork work, WireWriter writer) {
        if (m_slotNotes.Checked && ((body.Profile is not null) != m_profiledSlots.Contains(item: index))) {
            m_slotNotes.ReportStale(fault: $"slot {index}: the profiled-slot set disagrees with the body's profile, so a profile changed without its door");
        }
        if (!recompute && !m_profiledSlots.Contains(item: index)) { return null; }
        if (body.Profile is not { } identity) { return null; }
        if (m_profileDigests.Length != Capacity) {
            m_profileDigests = new ulong[Capacity];
            m_profileDigestRevisions = new long[Capacity];
            m_profileDigestIdentities = new WorldIdentity?[Capacity];
        }
        if (!recompute && ReferenceEquals(objA: m_profileDigestIdentities[index], objB: identity) && (m_profileDigestRevisions[index] == identity.ProjectionRevision)) {
            if (!m_slotNotes.Checked || ((m_profileSampleCursor++ % (ulong)Capacity) != (ulong)index)) { return m_profileDigests[index]; }

            var fresh = WorldAuthorityCheckpointCodec.ContinuationBeside.ProfileDigest(projection: identity.Project(), work: work, writer: writer);

            if (fresh != m_profileDigests[index]) {
                m_slotNotes.ReportStale(fault: $"slot {index}: the cached profile digest {m_profileDigests[index]:X16} differs from its fresh projection's {fresh:X16}, so a projected identity field changed without moving its revision");
                m_profileDigests[index] = fresh;
            }
            return fresh;
        }

        var digest = WorldAuthorityCheckpointCodec.ContinuationBeside.ProfileDigest(projection: identity.Project(), work: work, writer: writer);

        if (!recompute) {
            m_profileDigests[index] = digest;
            m_profileDigestRevisions[index] = identity.ProjectionRevision;
            m_profileDigestIdentities[index] = identity;
        }
        return digest;
    }
    // The slots whose body is seated on a profile, kept by WorldBody.Profile's door and the body's population binding:
    // the continuation fold reads a profile digest for these slots alone.
    private readonly HashSet<int> m_profiledSlots = [];
    internal void ProfileChanged(int index, bool profiled) {
        if (profiled) { _ = m_profiledSlots.Add(item: index); } else { _ = m_profiledSlots.Remove(item: index); }
    }
    private ulong[] m_profileDigests = [];
    private long[] m_profileDigestRevisions = [];
    private WorldIdentity?[] m_profileDigestIdentities = [];
    private ulong m_profileSampleCursor;
    // Whether a slot's body observed the contact field as it stands: the image's tail, read without building the image.
    private bool ContactFieldObservationCurrent(WorldBody body) => ((body.RigidSleepRootPlusOne != 0)
        ? (m_sleepFieldVersion == ContactFieldVersion)
        : ((body.AsleepSinceTick == 0UL) || (body.LastContactFieldVersion == ContactFieldVersion)));
    // Moves the fold's cache epoch: every cached slot digest is taken again. Anything that changes what a slot digest
    // reads without noting the slot (a rebuild that resets the notes, a restore) moves it.
    private void InvalidateFoldCache() => m_foldEpoch++;
    private ulong[] m_foldSlotVersions = [];
    private long[] m_foldSlotEpochs = [];
    private ulong[] m_foldSlotDigests = [];
    private long m_foldEpoch = 1L;
    private ulong m_foldSampleCursor;
    /// <summary>Folds the simulation continuation of the named slots that hold an active body: their count, then, in
    /// the order given, each one's slot digest (the fold of its sections' digests, as
    /// <see cref="AppendContinuationHash(ref ProbeHash, bool)"/> takes it) and the digest of its tail, encoded afresh. A
    /// scope compares one body's whole image and not the arena or the population, so its fold reads the register
    /// values, the profile and the body's own contact-field observation with the body. The fold visits the named
    /// slots alone, never the rest of the population.</summary>
    /// <param name="hash">The hash to fold into.</param>
    /// <param name="bodies">The slots to fold, ascending.</param>
    /// <exception cref="InvalidOperationException">A pending-output list is non-empty.</exception>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    public void AppendContinuationHash(ref ProbeHash hash, ReadOnlySpan<int> bodies) {
        RequireCapturePoint();
        WorldTickWork.Process.Add(amount: 1L, kind: WorldTickWork.ContinuationFolds);
        WorldTickWork.Process.Add(amount: bodies.Length, kind: WorldTickWork.ContinuationSlots);

        var count = 0;
        var writer = (m_continuationWriter ??= new WireWriter());
        var work = (m_foldWork ??= new WorldContinuationFoldWork());

        foreach (var index in bodies) {
            if ((((uint)index) < ((uint)Capacity)) && (m_entries[index] is { Active: true, Body: not null })) { count++; }
        }
        hash.Add(value: ((uint)count));
        foreach (var index in bodies) {
            if ((((uint)index) < ((uint)Capacity)) && (m_entries[index] is { Active: true, Body: { } body } entry)) {
                var held = body.HeldDigests(digests: work.HeldDigests, work: work.Held, writer: writer);
                var memo = FoldMemo(index: index);

                EntryCheckpoint(alias: true, body: body, entry: entry, held: (held != 0U), image: out var image, index: index);
                held |= memo.Digest(checkedNotes: m_slotNotes, digests: work.HeldDigests, image: ref image, work: work.Held, writer: writer);
                hash.Add(value: WorldAuthorityCheckpointCodec.ContinuationSlotDigest(entry: ref image, held: held, heldDigests: work.HeldDigests, work: work, writer: writer));
                hash.Add(value: memo.DigestTail(checkedNotes: m_slotNotes, slot: index, tail: in image.Tail, work: work, writer: writer));
                work.Slots++;
            }
        }
        work.Publish();
    }

    // Which slots were written since the last fold: every body's holders note through a binding to these. The fold
    // publishes them; nothing follows the versions yet.
    private readonly SlotNotes m_slotNotes;

    /// <summary>Gets the notes the bodies' state holders note their writes in.</summary>
    internal SlotNotes SlotNotes => m_slotNotes;

    // The fold's per-slot scratch and its work counts, reused from one fold to the next.
    private ulong[] m_foldDigests = [];
    private bool[] m_foldPresent = [];
    private WorldContinuationFoldWork? m_foldWork;
    // Each slot's digests of the sections no body holder keeps, cached over equal content (WorldContinuationMemo).
    private WorldContinuationMemo?[] m_foldMemos = [];

    // The slot's memo, made on its first fold. A memo answers by content alone, so it serves a slot's next occupant too.
    private WorldContinuationMemo FoldMemo(int index) {
        if (m_foldMemos.Length < Capacity) { Array.Resize(array: ref m_foldMemos, newSize: Capacity); }
        return (m_foldMemos[index] ??= new WorldContinuationMemo());
    }

    /// <summary>Captures every active slot's simulation state. Asserts the per-tick pending-output lists are empty —
    /// guaranteed by <see cref="WorldServer.TryCaptureCheckpoint"/>'s capture point sitting between a completed
    /// <c>Step</c> and the next, never inside one.</summary>
    /// <exception cref="InvalidOperationException">A pending-output list is non-empty.</exception>
    public WorldPopulationCheckpoint Capture() =>
        new(
            Entries: CaptureEntries(),
            Generations: m_entries.Select(selector: entry => entry.Admission.Generation).ToArray(),
            EventBodies: m_eventBodies.ToArray(),
            SleepingGravity: [.. m_sleepGravity.OrderBy(keySelector: static pair => pair.Key).Select(selector: static pair => (pair.Key, pair.Value))],
            AttachedSolids: MovingSolids?.CaptureAttached(),
            Nets: m_nets.Capture(),
            Revision: m_revision,
            SeatKit: m_seatKit,
            SimulatedCount: m_simulatedCount
        );

    // Every active slot's checkpoint entry, in slot order: the part of a population checkpoint a body owns.
    private List<WorldPopulationEntryCheckpoint> CaptureEntries() {
        RequireCapturePoint();

        var entries = new List<WorldPopulationEntryCheckpoint>(capacity: Capacity);

        for (var index = 0; (index < Capacity); index++) {
            var entry = m_entries[index];

            if (entry is { Active: true, Body: { } body }) {
                EntryCheckpoint(alias: false, body: body, entry: entry, held: false, image: out var image, index: index);
                entries.Add(item: image);
            }
        }

        return entries;
    }
    /// <summary>Captures the checkpoint entries of the named slots only, in the order given, as <see cref="Capture"/>
    /// would hold them. The work is the named slots', never the whole population's.</summary>
    /// <param name="indices">The slots to capture.</param>
    /// <param name="entries">The entries, one for each slot, when every slot is active.</param>
    /// <returns><see langword="false"/>, capturing nothing, when a named slot holds no active body.</returns>
    /// <exception cref="InvalidOperationException">A pending-output list is non-empty.</exception>
    public bool TryCaptureEntries(ReadOnlySpan<int> indices, out WorldPopulationEntryCheckpoint[] entries) {
        RequireCapturePoint();
        foreach (var index in indices) {
            if (((uint)index >= (uint)Capacity) || (m_entries[index] is not { Active: true, Body: not null })) {
                entries = [];
                return false;
            }
        }
        entries = new WorldPopulationEntryCheckpoint[indices.Length];
        for (var position = 0; (position < indices.Length); position++) {
            var index = indices[position];
            var entry = m_entries[index];

            EntryCheckpoint(alias: false, body: entry.Body!, entry: entry, held: false, image: out entries[position], index: index);
        }
        return true;
    }
    /// <summary>Captures the exact continuation of every remote human's own body after a tick, each named by the owner
    /// the authority answers that body's input under, for the owner's prediction of it. Allocates nothing when no remote
    /// human stands in the world, and captures nothing between a step and its completion.</summary>
    /// <param name="tick">The completed tick the continuations are taken after.</param>
    /// <param name="engineTick">The engine-tick boundary <paramref name="tick"/> completed at.</param>
    /// <returns>One continuation a remote human, in slot order.</returns>
    public Puck.World.Protocol.WorldOwnBody[] CaptureOwnBodies(ulong tick, ulong engineTick) {
        if ((CountRemoteHumans() == 0) || !m_outputs.IsEmpty || (m_durableStateOutputs.Count != 0)) {
            return [];
        }

        var bodies = new List<Puck.World.Protocol.WorldOwnBody>();
        WorldAttachedSolidCheckpoint[]? attached = null;
        WorldPopulationEntryCheckpoint[]? carriers = null;

        for (var index = 0; (index < Capacity); index++) {
            var entry = m_entries[index];

            if (entry is not { Active: true, Admission.RemoteHuman: true, Parked: false, Body: { } body }) {
                continue;
            }

            EntryCheckpoint(alias: false, body: body, entry: entry, held: false, image: out var image, index: index);
            attached ??= (MovingSolids?.CaptureAttached() ?? []);
            carriers ??= CaptureCarriers();
            bodies.Add(item: new(
                Body: index,
                EngineTick: engineTick,
                Entry: WorldOwnBodyContinuation.Create(image: new WorldOwnBodyImage(Attached: attached, Carriers: carriers, Entry: image)).Memory,
                Generation: entry.Admission.Generation,
                Owner: PeerPrincipal(index: index),
                Tick: tick
            ));
        }

        return [.. bodies];
    }
    // The entries of the bodies carrying attached solid rows, which a prediction steps beside its own body so the rows
    // move as they do here. A body a human occupies is never one of them: its entry is its owner's alone to receive.
    private WorldPopulationEntryCheckpoint[] CaptureCarriers() {
        if (MovingSolids is not { } moving) {
            return [];
        }

        var indices = new List<int>();

        moving.CollectCarriers(carriers: indices, population: this);
        indices.RemoveAll(match: index => (IsHumanOccupied(bodyIndex: index) || (m_entries[index].Body is null)));

        var carriers = new WorldPopulationEntryCheckpoint[indices.Count];

        for (var position = 0; (position < indices.Count); position++) {
            var index = indices[position];

            EntryCheckpoint(alias: false, body: m_entries[index].Body!, entry: m_entries[index], held: false, image: out carriers[position], index: index);
        }

        return carriers;
    }
    private void RequireCapturePoint() {
        if (
            (!m_outputs.IsEmpty) ||
            (m_durableStateOutputs.Count != 0)
        ) {
            throw new InvalidOperationException(message: "a population checkpoint requires every pending-output list to be empty — capture only between a completed Step and the next StepInstances.");
        }
    }
    // The one statement of what a slot's checkpoint entry holds: the body's sections, the entry's sections and the
    // tail. A fold's view may leave out the sections the body's holders digest (held). A capture copies every table; a view aliases the slot's live tables and assembles the rest into scratch
    // the body and the population reuse, valid until the next view.
    [System.Runtime.CompilerServices.SkipLocalsInit]
    private void EntryCheckpoint(int index, Entry entry, WorldBody body, bool alias, bool held, out WorldPopulationEntryCheckpoint image) {
        IReadOnlyList<(WorldCapability, GrantSubject)> revokedKeys;

        if (alias && (entry.AdmissionRevokedKeys.Count == 0)) {
            revokedKeys = [];
        } else {
            List<(WorldCapability, GrantSubject)> sorted;

            if (alias) {
                (sorted = (m_viewRevokedKeys ??= [])).Clear();
            } else {
                sorted = new List<(WorldCapability, GrantSubject)>(capacity: entry.AdmissionRevokedKeys.Count);
            }

            foreach (var key in entry.AdmissionRevokedKeys) {
                sorted.Add(item: (key.Capability, key.Subject));
            }
            sorted.Sort(comparison: static (left, right) => {
                var capability = Comparer<WorldCapability>.Default.Compare(x: left.Item1, y: right.Item1);

                return ((capability != 0) ? capability : WorldGrants.CompareSubjects(a: left.Item2, b: right.Item2));
            });
            revokedKeys = sorted;
        }

        image.Index = index;
        body.CaptureSections(alias: alias, held: held, registers: out var registers, sections: out image.Body);
        image.Admission = new(
            Facts: entry.Admission,
            InstalledGrantTemplates: (alias
                ? entry.AdmissionInstalledGrantTemplates
                : [.. entry.AdmissionInstalledGrantTemplates]),
            KitIndex: entry.KitIndex,
            Mobility: entry.Mobility,
            MobilityGeneration: entry.MobilityGeneration,
            Parked: entry.Parked,
            ParkedUntilTick: entry.ParkedUntilTick,
            ParkStands: entry.ParkStands,
            ParkedGrants: (alias
                ? entry.ParkedGrants
                : [.. entry.ParkedGrants]),
            RevokedKeys: revokedKeys,
            SelectedKit: entry.SelectedKit,
            SpawnPosition: entry.SpawnPosition,
            SpawnYaw: entry.SpawnYaw,
            Titled: entry.Titled
        );
        image.Designations = new(Targets: (alias
            ? entry.Designations
            : entry.Designations.AsSpan().ToArray()));
        if (held) {
            System.Runtime.CompilerServices.Unsafe.SkipInit(value: out image.Look);
        } else {
            image.Look = new(
                BodyColor: entry.BodyColor,
                SelectedLook: entry.SelectedLook
            );
        }
        image.Producer = new(
            AcquiredTarget: entry.Producer.AcquiredTarget,
            ActiveCurveIndex: entry.Producer.ActiveProducerCurveIndex,
            ActiveName: entry.Producer.ActiveProducerName,
            ActiveNavigationDomainIndex: entry.Producer.ActiveProducerNavigationDomainIndex,
            ActivityPhase: entry.Producer.ActivityPhase,
            ActivityPhaseRemainder: entry.Producer.ActivityPhaseRemainder,
            ActivityRate: entry.Producer.ActivityRate,
            CurveArcRaw: entry.Producer.CurveArcRaw,
            CurveArcRemainder: entry.Producer.CurveArcRemainder,
            Flock: new WorldPopulationFlockCheckpoint(
                Desired: entry.Producer.FlockDesired,
                Generation: entry.Producer.FlockGeneration,
                RemainingTicks: entry.Producer.FlockRemainingTicks,
                SampleOrdinal: entry.Producer.FlockSampleOrdinal,
                Seeded: entry.Producer.FlockSeeded,
                Target: entry.Producer.FlockTarget
            ),
            Phase: entry.Producer.Phase,
            PhaseRemainder: entry.Producer.PhaseRemainder,
            PreferredAltitude: entry.Producer.PreferredAltitude,
            WeaveFrequency: entry.Producer.WeaveFrequency,
            StandDown: entry.Producer.StandDown
        );
        image.Steering = new(
            Intent: entry.Autonomy.SteeringIntent,
            Seeded: entry.Autonomy.SteeringSeeded
        );
        image.Cadence = new(
            Frozen: entry.Autonomy.CadenceFrozen,
            MotionBatchBaseTicks: entry.Autonomy.MotionBatchBaseTicks,
            MotionBatchStartEngineTick: entry.Autonomy.MotionBatchStartEngineTick,
            MotionDueEngineTick: entry.Autonomy.MotionDueEngineTick,
            MotionPeriodTicks: entry.Autonomy.MotionPeriodTicks,
            Rate: entry.Autonomy.CadenceRate,
            SteeringBatchBaseTicks: entry.Autonomy.SteeringBatchBaseTicks,
            SteeringBatchStartEngineTick: entry.Autonomy.SteeringBatchStartEngineTick,
            SteeringDueEngineTick: entry.Autonomy.SteeringDueEngineTick,
            SteeringPeriodTicks: entry.Autonomy.SteeringPeriodTicks
        );
        image.Navigation = new(
            DomainIndex: entry.NavigationState.DomainIndex,
            ExpandedLast: entry.NavigationState.ExpandedLast,
            GoalCell: entry.NavigationState.GoalCell,
            Status: entry.NavigationState.Status,
            Waypoint: entry.NavigationState.Waypoint
        );

        var path = entry.NavigationState.Path[..entry.NavigationState.PathLength];

        if (alias) {
            // The route's holder hands out no memory, so a view copies the path into the population's scratch.
            path.CopyTo(destination: Puck.Abstractions.Memory.ArrayCapacity.EnsureScratch(array: ref m_viewRoute, required: path.Length));
            image.Route = new(Path: m_viewRoute.AsMemory(length: path.Length, start: 0));
        } else {
            image.Route = new(Path: path.ToArray());
        }
        // Only a parked rigid body or an asleep one compares its observation with the field, to decide whether to wake;
        // an awake body overwrites it (ParkRigidIsland, UpdateSleepEligibility) before any read. Its observation is
        // current by construction, so the image never carries a stale stamp that would tie a body's continuation to
        // field changes elsewhere in the world (a scoped replay compares that image across drives). The parked rigid
        // bodies observe the field together, through the population's own observation, which a bounded change that
        // reaches none of them advances without visiting any. The versions compared are process-local rebuild
        // counters, so the image keeps only whether they agreed.
        image.Tail = new(
            ContactFieldObservationCurrent: ((image.Body.Clocks.RigidSleepRootPlusOne != 0)
                ? (m_sleepFieldVersion == ContactFieldVersion)
                : ((image.Body.Clocks.AsleepSinceTick == 0UL) || (body.LastContactFieldVersion == ContactFieldVersion))),
            Profile: body.Profile?.Project(),
            Registers: registers
        );
    }

    /// <summary>Restores every entity-table slot from a previously captured checkpoint. Every slot is cleared first —
    /// this replaces the live table wholesale rather than merging onto it. A captured entry that is
    /// <see cref="WorldAdmissionFacts.RemoteHuman"/> and not already <see cref="Entry.Parked"/> is parked as of
    /// <paramref name="tick"/>, exactly as <see cref="ApplyPeerDisconnected"/> parks a live disconnect — the
    /// connection that occupied it does not survive a restore (<see cref="WorldOutputHub"/>/<see cref="WorldPeerHost"/>
    /// state is excluded from the checkpoint). A validated captured federation continuation instead preserves its
    /// logical input episode; its socket lease is not restored, and a new attachment resets that episode. Only the BODY parks;
    /// the generation's grant rows are released by <c>WorldServer.RestoreCheckpoint</c> right after the grant table
    /// restores, on the same argument the disconnect arm applies.</summary>
    /// <param name="checkpoint">The captured state to restore.</param>
    /// <param name="definition">The document the checkpoint restores into: its player defaults resolve a restored profiled
    /// body's colors, and its placements key the table a <c>placement:&lt;id&gt;</c> reference reads (rebuilt from the restored
    /// entries, so no slot keeps the inhabitant it held before the restore).</param>
    /// <param name="tick">The restored current tick — the basis a freshly parked <see cref="Entry.ParkedUntilTick"/>
    /// is stamped from.</param>
    /// <param name="continuingFederatedBodies">Validated body indices whose captured federation input resumes.</param>
    public void Restore(WorldPopulationCheckpoint checkpoint, WorldDefinition definition, ulong tick, IReadOnlySet<int>? continuingFederatedBodies = null) {
        ArgumentNullException.ThrowIfNull(argument: checkpoint);
        ArgumentNullException.ThrowIfNull(argument: definition);
        InvalidateFoldCache();

        var defaults = definition.PlayerDefaults;

        ValidateCheckpoint(checkpoint: checkpoint);
        // The nets first: a net row's colliders are posed from its nodes as the attached rows restore.
        m_nets.Restore(checkpoints: (checkpoint.Nets ?? []));
        if (MovingSolids is { } attached) { attached.RestoreAttached(rows: (checkpoint.AttachedSolids ?? [])); }

        // Restore is replacement. All caller-controlled entry and route addresses were preflighted above, before
        // this destructive phase starts.
        m_activeCarryCount = 0;
        m_restoredParks.Clear();
        for (var index = 0; (index < Capacity); index++) {
            var entry = m_entries[index];

            // A slot the checkpoint holds no entry for stays as Retire leaves it; a captured entry overwrites it below.
            entry.Retire(clearAdmission: true);
            entry.Admission = (entry.Admission with { Generation = checkpoint.Generations[index] });
            entry.ProducerEdit = BodyProducerState.Fresh;
            entry.AutonomyEdit.Clear();
            entry.Titled = false;
            entry.Mobility = null;
            entry.MobilityGeneration = 0;
            entry.NavigationState.Clear();
            ClearDesignations(entry: entry);
        }

        foreach (var captured in checkpoint.Entries) {
            var entry = m_entries[captured.Index];

            RestoreEntryBody(captured: in captured, defaults: defaults, index: captured.Index, seatKit: checkpoint.SeatKit);

            RestoreEntrySections(captured: in captured, entry: entry, seatKit: checkpoint.SeatKit);

            if (
                entry.Admission.RemoteHuman &&
                !entry.Parked &&
                !(continuingFederatedBodies?.Contains(item: captured.Index) ?? false)
            ) {
                if (m_reconnectGraceTicks.IsZero) {
                    entry.Retire(clearAdmission: true);
                } else {
                    entry.Parked = true;
                    entry.ParkedUntilTick = (m_reconnectGraceTicks.IsNever
                        ? null
                        : unchecked((((long)tick) + m_reconnectGraceTicks.Ticks)));
                    m_restoredParks.Add(item: captured.Index);
                }
            }
        }

        m_simulatedCount = checkpoint.SimulatedCount;
        m_seatKit = checkpoint.SeatKit;
        m_revision = checkpoint.Revision;
        RebuildCarryRelationships();
        RestoreSleepingIslands(checkpoint: checkpoint);
        // The placement table derives from the entries, which the restore replaced: a placement whose inhabitant left
        // after the checkpoint (a companion away with its owner) names its restored body again.
        RebuildPlacementOrdinalTable(definition: definition);
        m_bodyCellDefinition = null;
        m_factAllSlotsDirty = true;
        // The cell-driven counts' cache describes the counts the replaced entries were reconciled to, not the restored
        // ones: the next count pass resolves every count cell afresh against the restored arena and bodies.
        Live().InvalidateCountCache();
    }

    // Writes a captured entry's own sections into its slot's entry: the entry half of a restore, beside the body half
    // (RestoreEntryBody), shared by a whole checkpoint's restore and a client's prediction of one body.
    private void RestoreEntrySections(Entry entry, in WorldPopulationEntryCheckpoint captured, byte seatKit) {
        var admission = captured.Admission;
        var producer = captured.Producer;
        var navigation = captured.Navigation;
        var route = captured.Route.Path.Span;

        captured.Designations.Targets.Span[..Math.Min(val1: captured.Designations.Targets.Length, val2: entry.Designations.Length)].CopyTo(destination: entry.Designations);
        entry.KitIndex = admission.KitIndex;
        entry.SelectedKit = admission.SelectedKit;
        entry.SelectedLook = captured.Look.SelectedLook;
        entry.BodyColor = captured.Look.BodyColor;
        entry.Admission = admission.Facts;
        entry.Mobility = admission.Mobility;
        entry.MobilityGeneration = admission.MobilityGeneration;
        entry.Parked = admission.Parked;
        entry.ParkedUntilTick = admission.ParkedUntilTick;
        entry.ParkStands = admission.ParkStands;
        entry.ParkedGrants = admission.ParkedGrants;
        entry.Titled = admission.Titled;
        entry.SpawnPosition = admission.SpawnPosition;
        entry.SpawnYaw = admission.SpawnYaw;
        entry.AdmissionInstalledGrantTemplates = admission.InstalledGrantTemplates;
        entry.SetAdmissionRevokedKeys(keys: admission.RevokedKeys.Select(selector: static key => (key.Capability, key.Subject)));
        entry.ProducerEdit = new BodyProducerState {
            AcquiredTarget = producer.AcquiredTarget,
            ActiveProducerCurveIndex = producer.ActiveCurveIndex,
            ActiveProducerName = producer.ActiveName,
            ActiveProducerNavigationDomainIndex = producer.ActiveNavigationDomainIndex,
            ActivityPhase = producer.ActivityPhase,
            ActivityPhaseRemainder = producer.ActivityPhaseRemainder,
            ActivityRate = producer.ActivityRate,
            CurveArcRaw = producer.CurveArcRaw,
            CurveArcRemainder = producer.CurveArcRemainder,
            FlockDesired = producer.Flock.Desired,
            FlockGeneration = producer.Flock.Generation,
            FlockRemainingTicks = producer.Flock.RemainingTicks,
            FlockSampleOrdinal = producer.Flock.SampleOrdinal,
            FlockSeeded = producer.Flock.Seeded,
            FlockTarget = producer.Flock.Target,
            Phase = producer.Phase,
            PhaseRemainder = producer.PhaseRemainder,
            PreferredAltitude = producer.PreferredAltitude,
            StandDown = producer.StandDown,
            WeaveFrequency = producer.WeaveFrequency,
        };
        entry.AutonomyEdit = new BodyAutonomyState {
            CadenceFrozen = captured.Cadence.Frozen,
            CadenceRate = captured.Cadence.Rate,
            MotionBatchBaseTicks = captured.Cadence.MotionBatchBaseTicks,
            MotionBatchStartEngineTick = captured.Cadence.MotionBatchStartEngineTick,
            MotionDueEngineTick = captured.Cadence.MotionDueEngineTick,
            MotionPeriodTicks = captured.Cadence.MotionPeriodTicks,
            SteeringBatchBaseTicks = captured.Cadence.SteeringBatchBaseTicks,
            SteeringBatchStartEngineTick = captured.Cadence.SteeringBatchStartEngineTick,
            SteeringDueEngineTick = captured.Cadence.SteeringDueEngineTick,
            SteeringIntent = captured.Steering.Intent,
            SteeringPeriodTicks = captured.Cadence.SteeringPeriodTicks,
            SteeringSeeded = captured.Steering.Seeded,
        };
        if (
            (producer.ActiveName is { } activeName) &&
            m_kits[CapturedKitIndex(captured: captured, seatKit: seatKit)].Producers.TryGetValue(
            key: activeName,
            value: out var binding
        )
        ) {
            entry.FlockBinding = binding;
        }
        entry.NavigationState.DomainIndex = navigation.DomainIndex;
        entry.NavigationState.GoalCell = navigation.GoalCell;
        entry.NavigationState.Waypoint = navigation.Waypoint;
        entry.NavigationState.ExpandedLast = navigation.ExpandedLast;
        entry.NavigationState.Status = navigation.Status;
        entry.NavigationState.PathLength = route.Length;
        if (route.Length != 0) {
            route.CopyTo(destination: entry.NavigationState.WritablePath());
        }
        if (navigation.DomainIndex >= 0) {
            // Even a failed search retains its domain, goal, and status. The source baked that domain
            // before searching; preserve the same retention proof after restore, including an empty path.
            m_navigation[navigation.DomainIndex].EnsureBaked();
        }
    }
    /// <summary>Preflights caller-controlled population shape, counts, kits, cadence, and route addresses without mutating live state.</summary>
    // Builds a slot's body from a captured entry and writes the entry's body sections and registers into it: the body
    // half of a restore, shared by a whole checkpoint's restore and a client's prediction of its own body, which
    // restores an entry another authority captured at that entry's own index.
    private WorldBody RestoreEntryBody(in WorldPopulationEntryCheckpoint captured, WorldPlayerDefaults defaults, int index, byte seatKit) {
        var entry = m_entries[index];
        var profile = ((captured.Tail.Profile is { } projection)
            ? WorldIdentity.FromProjection(
                defaults: defaults,
                projection: projection
            )
            : null
        );
        var body = BuildBodyForKit(
            index: index,
            kitIndex: CapturedKitIndex(captured: captured, seatKit: seatKit),
            profile: profile
        );

        body.SetContactConfiguration(
            field: m_contactField,
            upPolicy: m_bodyUpPolicy,
            walkableThreshold: m_walkableThreshold, contactSkin: m_contactSkin
        );
        body.SetGravityField(field: m_gravityField);
        // Reconstruct live geometry before restoring latches. The next register catch-up must be a no-op
        // when scale/selection already matched at capture, and a real change when a write was still pending.
        body.SetScale(value: captured.Body.Pose.Scale);
        body.Pose(
            position: captured.Body.Pose.Position,
            yawRadians: captured.Body.Pose.Yaw,
            pitchRadians: FixedQ4816.Zero,
            rollRadians: FixedQ4816.Zero
        );
        // The slot is marked occupied before its body's state is written: occupancy admits the action-state
        // lane ordinal, and the captured registers are written into it.
        entry.Body = body;
        entry.Active = true;
        body.RestoreSections(
            contactFieldObservationCurrent: captured.Tail.ContactFieldObservationCurrent,
            contactFieldVersion: ContactFieldVersion,
            registers: captured.Tail.Registers.Span,
            sections: in captured.Body
        );
        ApplyRigidContactImages(index: index, images: captured.Body.Contacts.Slots.Span);
        return body;
    }
    /// <summary>Restores the body another authority captured, at its own index and with its whole entry (admission,
    /// producer, cadence, route and the rest), together with the bodies that carry the world's attached solids, for a
    /// client's prediction of that body: the population then holds those bodies alone, as the capturing authority held
    /// them, so the authority's own step (<see cref="StepBodies"/>) steps the body and moves the attached solids down the
    /// same path. Every other slot is released. The population must be one no authority steps.</summary>
    /// <param name="captured">The captured entry, in this population's document, whose index names a slot of this
    /// population.</param>
    /// <param name="definition">The document this population was built from, whose player defaults an identity
    /// projection resolves against and whose placements the carriers inhabit.</param>
    /// <param name="attached">The world's attached solid rows as the capturing authority's step left them, which the
    /// body's step reads where it stands on or against one.</param>
    /// <param name="carriers">The captured entries of the bodies carrying attached solid rows, each at another index.</param>
    /// <returns>The restored body.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/>, <paramref name="attached"/> or
    /// <paramref name="carriers"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A captured index names no slot of this population.</exception>
    /// <exception cref="InvalidOperationException">Two captured entries share an index, or an entry or the attached rows
    /// do not fit this population.</exception>
    public WorldBody RestorePredicted(in WorldPopulationEntryCheckpoint captured, WorldDefinition definition, IReadOnlyList<WorldAttachedSolidCheckpoint> attached, IReadOnlyList<WorldPopulationEntryCheckpoint> carriers) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: attached);
        ArgumentNullException.ThrowIfNull(argument: carriers);
        ArgumentOutOfRangeException.ThrowIfNegative(value: captured.Index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: captured.Index, other: Capacity);
        for (var position = 0; (position < carriers.Count); position++) {
            ArgumentOutOfRangeException.ThrowIfNegative(value: carriers[position].Index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: carriers[position].Index, other: Capacity);
            if ((carriers[position].Index == captured.Index) || ((position > 0) && (carriers[position].Index <= carriers[position - 1].Index))) {
                throw new InvalidOperationException(message: "a predicted body's carriers must stand at distinct ascending indices other than the body's.");
            }
        }
        if ((MovingSolids is { } moving) && (attached.Count != 0)) {
            moving.ValidateAttached(rows: attached);
            moving.RestoreAttached(rows: attached);
        }
        for (var index = 0; (index < Capacity); index++) {
            if (m_entries[index].Active || (m_entries[index].Body is not null)) { m_entries[index].Retire(clearAdmission: true); }
        }
        foreach (var carrier in carriers) {
            _ = RestoreEntryBody(captured: in carrier, defaults: definition.PlayerDefaults, index: carrier.Index, seatKit: m_seatKit);
            RestoreEntrySections(captured: in carrier, entry: m_entries[carrier.Index], seatKit: m_seatKit);
        }

        var body = RestoreEntryBody(captured: in captured, defaults: definition.PlayerDefaults, index: captured.Index, seatKit: m_seatKit);

        RestoreEntrySections(captured: in captured, entry: m_entries[captured.Index], seatKit: m_seatKit);
        RebuildPlacementOrdinalTable(definition: definition);
        RebuildCarryRelationships();
        foreach (var carrier in carriers) {
            AdoptRestoredIsland(index: carrier.Index, rootPlusOne: carrier.Body.Clocks.RigidSleepRootPlusOne);
        }
        AdoptRestoredIsland(index: captured.Index, rootPlusOne: captured.Body.Clocks.RigidSleepRootPlusOne);
        return body;
    }

    /// <summary>Gets the parts of a body's continuation a prediction compares
    /// (<see cref="PredictedBodyParts(int, ReadOnlySpan{int}, Span{ulong})"/>): one digest per continuation section, by
    /// <see cref="WorldContinuationSectionKind"/>, then the tail's contact-field observation, its profile and its
    /// registers, then the attached solid rows, then the bodies carrying them.</summary>
    public static int PredictedBodyPartCount => WorldAuthorityCheckpointCodec.PredictedBodyPartCount;

    /// <summary>Returns the name of one part of a body's continuation (<see cref="PredictedBodyPartCount"/>): a section
    /// kind's name, <c>contact observation</c>, <c>profile</c>, <c>registers</c>, <c>attached rows</c> or
    /// <c>carriers</c>.</summary>
    /// <param name="part">The 0-based part.</param>
    /// <returns>The part's name.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="part"/> names no part.</exception>
    public static string PredictedBodyPartName(int part) => WorldAuthorityCheckpointCodec.PredictedBodyPartName(part: part);

    /// <summary>Digests, part by part, the body a slot holds now and the bodies at the carrier slots
    /// (<see cref="PredictedBodyPartCount"/>), as
    /// <see cref="PredictedBodyParts(in WorldPopulationEntryCheckpoint, IReadOnlyList{WorldAttachedSolidCheckpoint}, IReadOnlyList{WorldPopulationEntryCheckpoint}, Span{ulong})"/>
    /// digests a continuation: equal parts mean the slots hold the bodies <see cref="RestorePredicted"/> restores from
    /// that continuation. What the population holds outside those slots and the attached rows is not digested. Taken
    /// between a completed step and the next.</summary>
    /// <param name="index">The slot's 0-based population index.</param>
    /// <param name="carriers">The carrier slots, ascending, as <see cref="RestorePredicted"/> filled them.</param>
    /// <param name="parts">The destination, one digest per part.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> or a carrier names no slot, or
    /// <paramref name="parts"/> holds other than <see cref="PredictedBodyPartCount"/> values.</exception>
    /// <exception cref="InvalidOperationException">The slot holds no active body.</exception>
    public void PredictedBodyParts(int index, ReadOnlySpan<int> carriers, Span<ulong> parts) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: index, other: Capacity);
        if (m_entries[index] is not { Active: true, Body: { } body } entry) {
            throw new InvalidOperationException(message: $"slot {index} holds no active body.");
        }

        var writer = (m_continuationWriter ??= new WireWriter());
        var folded = ProbeHash.Create();

        folded.Add(value: ((uint)carriers.Length));
        foreach (var carrier in carriers) {
            ArgumentOutOfRangeException.ThrowIfNegative(value: carrier);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: carrier, other: Capacity);
            if (m_entries[carrier] is { Active: true, Body: { } carried } carrierEntry) {
                EntryCheckpoint(alias: true, body: carried, entry: carrierEntry, held: false, image: out var carrierImage, index: carrier);
                WorldAuthorityCheckpointCodec.AddCarrier(carriers: ref folded, entry: ref carrierImage, writer: writer);
            } else {
                folded.Add(value: ((uint)carrier));
            }
        }
        EntryCheckpoint(alias: true, body: body, entry: entry, held: false, image: out var image, index: index);
        WorldAuthorityCheckpointCodec.PredictedBodyParts(
            attached: (MovingSolids?.CaptureAttached() ?? []),
            carriers: folded.Value,
            entry: ref image,
            parts: parts,
            writer: writer
        );
    }
    /// <summary>Gets the parts of one entry a carrier's digest folds (<see cref="PredictedEntryParts(int, Span{ulong})"/>):
    /// the first parts of <see cref="PredictedBodyPartCount"/>, without the attached rows and the carriers, named alike.</summary>
    public static int PredictedEntryPartCount => WorldAuthorityCheckpointCodec.PredictedEntryPartCount;

    /// <summary>Digests the entry one slot holds part by part (<see cref="PredictedEntryPartCount"/>), as a carrier's
    /// part of a prediction's comparison folds it: what names the part of a carrying body that differed.</summary>
    /// <param name="index">The slot's 0-based population index.</param>
    /// <param name="parts">The destination, one digest per part.</param>
    /// <returns><see langword="false"/>, writing nothing, when the slot holds no active body.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="parts"/> holds other than
    /// <see cref="PredictedEntryPartCount"/> values.</exception>
    public bool PredictedEntryParts(int index, Span<ulong> parts) {
        ArgumentOutOfRangeException.ThrowIfNotEqual(value: parts.Length, other: PredictedEntryPartCount);
        if (((uint)index >= (uint)Capacity) || (m_entries[index] is not { Active: true, Body: { } body } entry)) {
            return false;
        }

        EntryCheckpoint(alias: true, body: body, entry: entry, held: false, image: out var image, index: index);
        WorldAuthorityCheckpointCodec.EntryParts(entry: ref image, parts: parts, writer: (m_continuationWriter ??= new WireWriter()));
        return true;
    }
    /// <summary>Digests a captured entry part by part (<see cref="PredictedEntryPartCount"/>), as
    /// <see cref="PredictedEntryParts(int, Span{ulong})"/> digests a slot.</summary>
    /// <param name="captured">The captured entry.</param>
    /// <param name="parts">The destination, one digest per part.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="parts"/> holds other than
    /// <see cref="PredictedEntryPartCount"/> values.</exception>
    public void PredictedEntryParts(in WorldPopulationEntryCheckpoint captured, Span<ulong> parts) {
        ArgumentOutOfRangeException.ThrowIfNotEqual(value: parts.Length, other: PredictedEntryPartCount);

        var image = captured;

        WorldAuthorityCheckpointCodec.EntryParts(entry: ref image, parts: parts, writer: (m_continuationWriter ??= new WireWriter()));
    }
    /// <summary>Digests a captured continuation part by part (<see cref="PredictedBodyPartCount"/>), as
    /// <see cref="PredictedBodyParts(int, ReadOnlySpan{int}, Span{ulong})"/> digests the slots
    /// <see cref="RestorePredicted"/> fills from it.</summary>
    /// <param name="captured">The captured entry.</param>
    /// <param name="attached">The attached solid rows the continuation carries.</param>
    /// <param name="carriers">The carrying bodies' entries the continuation carries, ascending by index.</param>
    /// <param name="parts">The destination, one digest per part.</param>
    /// <exception cref="ArgumentNullException"><paramref name="attached"/> or <paramref name="carriers"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="parts"/> holds other than
    /// <see cref="PredictedBodyPartCount"/> values.</exception>
    public void PredictedBodyParts(in WorldPopulationEntryCheckpoint captured, IReadOnlyList<WorldAttachedSolidCheckpoint> attached, IReadOnlyList<WorldPopulationEntryCheckpoint> carriers, Span<ulong> parts) {
        ArgumentNullException.ThrowIfNull(argument: attached);
        ArgumentNullException.ThrowIfNull(argument: carriers);

        var writer = (m_continuationWriter ??= new WireWriter());
        var folded = ProbeHash.Create();

        folded.Add(value: ((uint)carriers.Count));
        foreach (var carrier in carriers) {
            var carrierImage = carrier;

            WorldAuthorityCheckpointCodec.AddCarrier(carriers: ref folded, entry: ref carrierImage, writer: writer);
        }

        var image = captured;

        WorldAuthorityCheckpointCodec.PredictedBodyParts(attached: attached, carriers: folded.Value, entry: ref image, parts: parts, writer: writer);
    }
    internal void ValidateCheckpoint(WorldPopulationCheckpoint checkpoint) {
        ArgumentNullException.ThrowIfNull(argument: checkpoint);
        if (MovingSolids is { } attached) { attached.ValidateAttached(rows: (checkpoint.AttachedSolids ?? [])); }
        m_nets.Validate(checkpoints: (checkpoint.Nets ?? []));
        if ((checkpoint.Entries is null) || (checkpoint.EventBodies is null) || (checkpoint.SleepingGravity is null)) {
            throw new InvalidOperationException(message: "population checkpoint entries are null.");
        }
        // An empty document has no kits and retains the constructor's zero selection sentinel.
        // It can round-trip only an empty population; any actual body still requires a compiled kit.
        var emptyKitSelection = ((m_kits.Length == 0) && (checkpoint.SeatKit == 0) && (checkpoint.Entries.Count == 0) && (checkpoint.SimulatedCount == 0));

        if (
            !emptyKitSelection &&
            (((uint)checkpoint.SeatKit) >= ((uint)m_kits.Length))
        ) {
            throw new InvalidOperationException(message: $"population checkpoint seat kit {checkpoint.SeatKit} lies outside {m_kits.Length} compiled kits.");
        }
        if (
            (checkpoint.SimulatedCount < 0) ||
            (checkpoint.SimulatedCount > PeerCapacity)
        ) {
            throw new InvalidOperationException(message: $"population checkpoint simulated count {checkpoint.SimulatedCount} lies outside 0..{PeerCapacity}.");
        }
        if (
            (checkpoint.Generations is null) ||
            (checkpoint.Generations.Length != Capacity) ||
            checkpoint.Generations.Any(predicate: generation => (generation < 0))
        ) {
            throw new InvalidOperationException(message: "population checkpoint must carry every slot's nonnegative generation.");
        }

        var restored = new WorldPopulationEntryCheckpoint?[Capacity];

        foreach (var captured in checkpoint.Entries) {
            if (((uint)captured.Index) >= ((uint)Capacity)) {
                throw new InvalidOperationException(message: $"population checkpoint entry index {captured.Index} lies outside capacity {Capacity}.");
            }
            if (restored[captured.Index] is not null) {
                throw new InvalidOperationException(message: $"population checkpoint repeats entry index {captured.Index}.");
            }
            restored[captured.Index] = captured;
            if (((uint)captured.Admission.KitIndex) >= ((uint)m_kits.Length)) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} names kit {captured.Admission.KitIndex} outside {m_kits.Length} compiled kits.");
            }
            if ((captured.Admission.SelectedKit < -1) || (captured.Admission.SelectedKit >= m_kits.Length) || (captured.Body.Pose.Scale <= FixedQ4816.Zero)) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} has invalid selected geometry.");
            }
            if (captured.Admission.Facts.Generation != checkpoint.Generations[captured.Index]) {
                throw new InvalidOperationException(message: "population checkpoint entry generation disagrees with the slot image.");
            }
            var flock = captured.Producer.Flock;

            if (
                (flock.RemainingTicks > (120UL * FixedTickConversion.TicksPerSecond)) ||
                (flock.Desired.Length > FixedQ4816.FromDouble(value: 3.0001)) ||
                (flock.Seeded && (flock.Generation != captured.Admission.Facts.Generation))
            ) {
                throw new InvalidOperationException(message: "population checkpoint carries invalid flock steering or cadence state.");
            }
            if (
                (flock.Target is { } observed) &&
                ((((uint)observed.Index) >= ((uint)Capacity)) || (observed.Index == captured.Index) || (observed.Generation < 0) ||
                 (observed.Generation > checkpoint.Generations[observed.Index]))
            ) {
                throw new InvalidOperationException(message: "population checkpoint carries an invalid flock target observation.");
            }
            if (
                (captured.Body.Motion.Carrying < -1) ||
                (captured.Body.Motion.Carrying >= Capacity) ||
                (captured.Body.Motion.Carrying == captured.Index)
            ) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} carries an invalid carry index {captured.Body.Motion.Carrying}.");
            }
            if (
                (captured.Body.Motion.CarriedBy < -1) ||
                (captured.Body.Motion.CarriedBy >= Capacity) ||
                (captured.Body.Motion.CarriedBy == captured.Index)
            ) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} names an invalid carrier index {captured.Body.Motion.CarriedBy}.");
            }
            // A flight's thrower is a slot and the generation of the occupant that threw, which the slot image holds as
            // its newest: a later generation names an occupant the checkpoint never admitted.
            if ((captured.Body.Motion.Strike.Owner is { Index: >= 0 } owner) &&
                ((owner.Index >= Capacity) || (owner.Generation > checkpoint.Generations[owner.Index]))) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} carries a strike owned by slot {owner.Index} at generation {owner.Generation}, which the slot image never admitted.");
            }
            static bool OutsideSecond(long remainder) => ((remainder <= -((long)FixedTickConversion.TicksPerSecond)) || (remainder >= ((long)FixedTickConversion.TicksPerSecond)));

            if (OutsideSecond(remainder: captured.Producer.PhaseRemainder) || OutsideSecond(remainder: captured.Producer.ActivityPhaseRemainder)) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} carries a producer phase remainder outside one engine second.");
            }
            var bodyKitIndex = CapturedKitIndex(captured: captured, seatKit: checkpoint.SeatKit);

            ValidateAutonomyCheckpoint(
                state: in captured.Cadence,
                kit: in m_kits[bodyKitIndex],
                steering: in captured.Steering
            );
            ValidateNavigationCheckpoint(activeProducerDomainIndex: captured.Producer.ActiveNavigationDomainIndex, path: captured.Route.Path.Span, state: in captured.Navigation);
        }

        var previousEvent = -1;

        foreach (var index in checkpoint.EventBodies) {
            if ((index <= previousEvent) || (((uint)index) >= ((uint)Capacity))) {
                throw new InvalidOperationException(message: "population checkpoint has invalid event discovery work.");
            }
            previousEvent = index;
        }
        var previousGravity = -1;
        var sleepingCount = checkpoint.Entries.Count(predicate: static entry => (entry.Body.Clocks.RigidSleepRootPlusOne > 0));

        if (checkpoint.SleepingGravity.Count != sleepingCount) {
            throw new InvalidOperationException(message: "population checkpoint must retain every sleeper's solved gravity.");
        }
        foreach (var row in checkpoint.SleepingGravity) {
            if ((row.Body <= previousGravity) || (((uint)row.Body) >= ((uint)Capacity)) ||
                (restored[row.Body] is not { Body.Clocks.RigidSleepRootPlusOne: > 0 })) {
                throw new InvalidOperationException(message: "population checkpoint has invalid sleeping gravity.");
            }
            previousGravity = row.Body;
        }
        foreach (var captured in checkpoint.Entries) {
            ValidateRigidContactImages(captured: captured, restored: restored, seatKit: checkpoint.SeatKit);
        }

        foreach (var captured in checkpoint.Entries) {
            var carrying = captured.Body.Motion.Carrying;
            var carriedBy = captured.Body.Motion.CarriedBy;
            var sleeping = captured.Body.Clocks.RigidSleepRootPlusOne;

            if ((sleeping < 0) || (sleeping > Capacity) ||
                ((sleeping > 0) && ((sleeping > (captured.Index + 1)) ||
                    (restored[(sleeping - 1)] is not { } root) || (root.Body.Clocks.RigidSleepRootPlusOne != sleeping) ||
                    !captured.Body.Motion.RigidResting || (carriedBy >= 0) ||
                    (m_kits[CapturedKitIndex(captured: captured, seatKit: checkpoint.SeatKit)].Rigid is null)))) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} has an invalid sleeping rigid island.");
            }

            if (
                (carrying >= 0) &&
                (carriedBy >= 0)
            ) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} cannot be both a carrier and carried.");
            }

            if (carrying >= 0) {
                if (
                    (restored[carrying] is not { } target) ||
                    (target.Body.Motion.CarriedBy != captured.Index) ||
                    (target.Body.Motion.Carrying >= 0) ||
                    (m_kits[CapturedKitIndex(captured: captured, seatKit: checkpoint.SeatKit)].Carry is null) ||
                    (m_kits[CapturedKitIndex(captured: target, seatKit: checkpoint.SeatKit)].Rigid is null)
                ) {
                    throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} carries body {carrying} without one valid mirrored carry relationship.");
                }
            }

            if (carriedBy >= 0) {
                if (
                    (restored[carriedBy] is not { } carrier) ||
                    (carrier.Body.Motion.Carrying != captured.Index) ||
                    (carrier.Body.Motion.CarriedBy >= 0) ||
                    (m_kits[CapturedKitIndex(captured: carrier, seatKit: checkpoint.SeatKit)].Carry is null) ||
                    (m_kits[CapturedKitIndex(captured: captured, seatKit: checkpoint.SeatKit)].Rigid is null)
                ) {
                    throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} names carrier {carriedBy} without one valid mirrored carry relationship.");
                }
            }
        }
    }

    private byte CapturedKitIndex(in WorldPopulationEntryCheckpoint captured, byte seatKit) => ((captured.Admission.SelectedKit >= 0)
        ? checked((byte)captured.Admission.SelectedKit) : (((captured.Index < LocalSeatCount) || captured.Admission.Facts.RemoteHuman) ? seatKit : captured.Admission.KitIndex));
    private static void ValidateAutonomyCheckpoint(in EntryCadenceSection state, in EntrySteeringSection steering, in FixedWorldKit kit) {
        var maximum = FixedTickConversion.TicksPerSecond;

        // A cadence with no period holds nothing. A frozen one holds the local ticks left (1 to its period) and a batch
        // shorter than its period; a running one a due at or after its batch's start and a batch base shorter than its
        // period.
        static bool ValidCadence(ulong period, ulong batchStart, ulong due, ulong batchBase, bool frozen, ulong maximum) => ((period == 0UL)
            ? ((batchStart == 0UL) && (due == 0UL) && (batchBase == 0UL))
            : ((period <= maximum) && (batchBase < period) && (frozen
                ? ((batchStart == 0UL) && (due >= 1UL) && (due <= period))
                : (due >= batchStart)))
        );

        if (
            !ValidCadence(
            state.MotionPeriodTicks,
            state.MotionBatchStartEngineTick,
            state.MotionDueEngineTick,
            state.MotionBatchBaseTicks,
            state.Frozen,
            maximum
        ) ||
            !ValidCadence(
            state.SteeringPeriodTicks,
            state.SteeringBatchStartEngineTick,
            state.SteeringDueEngineTick,
            state.SteeringBatchBaseTicks,
            state.Frozen,
            maximum
        )
        ) {
            throw new InvalidOperationException(message: "population checkpoint carries invalid autonomous cadence state.");
        }
        if (
            ((state.MotionPeriodTicks != 0UL) && (state.MotionPeriodTicks != kit.AutonomousMotionTicks) && (state.MotionPeriodTicks != kit.AutonomousFar?.MotionTicks)) ||
            ((state.SteeringPeriodTicks != 0UL) && (state.SteeringPeriodTicks != kit.AutonomousSteeringTicks) && (state.SteeringPeriodTicks != kit.AutonomousFar?.SteeringTicks))
        ) {
            throw new InvalidOperationException(message: "population checkpoint autonomous cadence does not match its compiled kit.");
        }
        if (
            steering.Seeded &&
            (state.MotionPeriodTicks == 0UL) &&
            (state.SteeringPeriodTicks == 0UL)
        ) {
            throw new InvalidOperationException(message: "population checkpoint carries cached autonomous steering without an authored cadence.");
        }
        if (
            !steering.Seeded &&
            (steering.Intent != default)
        ) {
            throw new InvalidOperationException(message: "population checkpoint carries an unseeded autonomous steering image.");
        }
    }
    private void ValidateNavigationCheckpoint(in EntryNavigationSection state, ReadOnlySpan<int> path, int activeProducerDomainIndex) {
        if (!Enum.IsDefined(value: state.Status)) {
            throw new InvalidOperationException(message: $"population checkpoint navigation status '{state.Status}' is not defined.");
        }
        if (
            (activeProducerDomainIndex < -1) ||
            (activeProducerDomainIndex >= m_navigation.Count)
        ) {
            throw new InvalidOperationException(message: $"population checkpoint producer navigation domain {activeProducerDomainIndex} lies outside the compiled domain table.");
        }
        if (
            (state.DomainIndex < -1) ||
            (state.DomainIndex >= m_navigation.Count)
        ) {
            throw new InvalidOperationException(message: $"population checkpoint navigation domain {state.DomainIndex} lies outside the compiled domain table.");
        }
        if (path.Length > WorldNavigationCapacity.MaxPathNodes) {
            throw new InvalidOperationException(message: $"population checkpoint navigation path carries {path.Length} nodes; the maximum is {WorldNavigationCapacity.MaxPathNodes}.");
        }
        if (state.DomainIndex < 0) {
            if (
                (state.GoalCell != -1) ||
                (path.Length != 0) ||
                (state.Waypoint != 0) ||
                (state.ExpandedLast != 0)
            ) {
                throw new InvalidOperationException(message: "population checkpoint navigation state carries route data without a domain.");
            }
            if (state.Status is not (NavigationStatus.None or NavigationStatus.NoTarget or NavigationStatus.OutsideDomain)) {
                throw new InvalidOperationException(message: $"population checkpoint navigation status '{state.Status}' requires a domain.");
            }
            return;
        }

        var domain = m_navigation[state.DomainIndex];

        if (activeProducerDomainIndex != state.DomainIndex) {
            throw new InvalidOperationException(message: $"population checkpoint route domain {state.DomainIndex} does not match active producer domain {activeProducerDomainIndex}.");
        }
        // A goal-field follower holds no route, goal cell or search work of its own: its next read derives everything
        // from its pose and its goal.
        if (domain.Tuning.Shared) {
            if ((state.GoalCell != -1) || (path.Length != 0) || (state.Waypoint != 0) || (state.ExpandedLast != 0)) {
                throw new InvalidOperationException(message: $"population checkpoint goal-field follower of domain '{domain.Name}' carries route data.");
            }
            if (state.Status is not (NavigationStatus.Active or NavigationStatus.Arrived or NavigationStatus.Unreachable)) {
                throw new InvalidOperationException(message: $"population checkpoint goal-field follower cannot carry status '{state.Status}'.");
            }
            return;
        }
        if (((uint)state.GoalCell) >= ((uint)domain.CellCount)) {
            throw new InvalidOperationException(message: $"population checkpoint navigation goal {state.GoalCell} lies outside domain '{domain.Name}'.");
        }
        if (
            (state.ExpandedLast < 0) ||
            (state.ExpandedLast > domain.Tuning.MaxExpandedNodes)
        ) {
            throw new InvalidOperationException(message: $"population checkpoint navigation expansion count {state.ExpandedLast} exceeds domain '{domain.Name}' budget {domain.Tuning.MaxExpandedNodes}.");
        }
        if (path.Length > domain.Tuning.MaxPathNodes) {
            throw new InvalidOperationException(message: $"population checkpoint navigation path carries {path.Length} nodes; domain '{domain.Name}' permits {domain.Tuning.MaxPathNodes}.");
        }
        if (
            (state.Waypoint < 0) ||
            (state.Waypoint > path.Length)
        ) {
            throw new InvalidOperationException(message: $"population checkpoint navigation waypoint {state.Waypoint} lies outside its {path.Length}-node path.");
        }
        if (path.Length == 0) {
            if (state.Status is not (NavigationStatus.Unreachable or NavigationStatus.SearchLimit or NavigationStatus.PathLimit)) {
                throw new InvalidOperationException(message: $"population checkpoint navigation status '{state.Status}' requires a stored path.");
            }
        } else {
            if (state.Waypoint == 0) {
                throw new InvalidOperationException(message: "population checkpoint navigation path has not advanced past its start node.");
            }
            if (state.Status is not (NavigationStatus.Active or NavigationStatus.Arrived)) {
                throw new InvalidOperationException(message: $"population checkpoint stored path cannot carry status '{state.Status}'.");
            }
        }
        for (var index = 0; (index < path.Length); index++) {
            if (((uint)path[index]) >= ((uint)domain.CellCount)) {
                throw new InvalidOperationException(message: $"population checkpoint navigation path node {path[index]} at index {index} lies outside domain '{domain.Name}'.");
            }
        }
        if (
            (path.Length != 0) &&
            (path[^1] != state.GoalCell)
        ) {
            throw new InvalidOperationException(message: $"population checkpoint navigation path ends at {path[^1]}, not goal {state.GoalCell}.");
        }
    }
}
