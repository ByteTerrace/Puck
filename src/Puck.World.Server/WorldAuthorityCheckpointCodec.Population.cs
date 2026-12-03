using Puck.Maths;
using Puck.Networking;
using Puck.Commands;
using Puck.Physics;

namespace Puck.World.Server;

public static partial class WorldAuthorityCheckpointCodec {
    /// <summary>Folds the simulation continuation of captured population entries: the value
    /// <see cref="WorldPopulation.AppendContinuationHash(ref ProbeHash, bool)"/> folds from the live slots the entries were
    /// captured from. Each slot's digest folds its sections' digests, the slots fold into segments, and what no slot
    /// digest holds (the resting bodies' contact-field observations and the profiles) folds beside the segments.</summary>
    /// <param name="hash">The hash to fold into.</param>
    /// <param name="entries">The entries, in slot order.</param>
    /// <param name="capacity">The population's slot count; every entry's index is below it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An entry's index is outside <paramref name="capacity"/>.</exception>
    public static void AppendPopulationEntries(ref ProbeHash hash, IReadOnlyList<WorldPopulationEntryCheckpoint> entries, int capacity) {
        ArgumentNullException.ThrowIfNull(argument: entries);

        var writer = new WireWriter();
        var digests = new ulong[capacity];
        var present = new bool[capacity];
        var beside = ContinuationBeside.Create();

        for (var index = 0; (index < entries.Count); index++) {
            var entry = entries[index];

            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(other: capacity, value: entry.Index);
            present[entry.Index] = true;
            digests[entry.Index] = ContinuationSlotDigest(entry: ref entry, held: 0U, heldDigests: default, work: null, writer: writer);
            beside.Add(entry: in entry, work: null, writer: writer);
        }
        FoldContinuationSegments(digests: digests, hash: ref hash, present: present);
        beside.Fold(hash: ref hash);
    }
    /// <summary>The digest of one section: its encoded bytes, hashed alone.</summary>
    /// <typeparam name="TSection">The section type.</typeparam>
    /// <param name="writer">The scratch writer the section is encoded into.</param>
    /// <param name="section">The section.</param>
    /// <returns>The digest.</returns>
    public static ulong SectionDigest<TSection>(WireWriter writer, in TSection section) where TSection : struct, IContinuationSection<TSection> {
        ArgumentNullException.ThrowIfNull(argument: writer);

        writer.Reset();
        TSection.Write(value: in section, writer: writer);
        return ProbeHash.Compute(values: writer.WrittenSpan);
    }
    /// <summary>Counts, for each section of a slot, the bytes its whole encoding and its delta against the slot's
    /// previous capture take, and checks that the delta reads back to the section exactly
    /// (<see cref="WorldTickWork.SectionDeltaBytes"/>). Nothing is sent: the counts are the trace a delta wire is
    /// sized by.</summary>
    /// <param name="writer">The scratch writer.</param>
    /// <param name="baseline">The slot's previous capture.</param>
    /// <param name="current">The slot's capture.</param>
    internal static void MeasureSectionDeltas(WireWriter writer, ref WorldPopulationEntryCheckpoint baseline, ref WorldPopulationEntryCheckpoint current) {
        var meter = new SectionDeltaMeter(writer: writer);

        WorldPopulationEntryCheckpoint.VisitSectionPairs(baseline: ref baseline, current: ref current, visitor: ref meter);
    }

    // One slot's continuation digest: the digests of its folded sections, in the continuation's order, and nothing
    // else. Nothing a section does not hold can reach it. A section a holder keeps (one bit of held per
    // WorldContinuationSectionKind) is folded by the digest its holder handed out, never encoded here; the entry's
    // value for it is not read.
    internal static ulong ContinuationSlotDigest(WireWriter writer, ref WorldPopulationEntryCheckpoint entry, WorldContinuationFoldWork? work, uint held, ReadOnlySpan<ulong> heldDigests) {
        var digester = new SectionDigester(hash: ProbeHash.Create(), held: held, heldDigests: heldDigests, work: work, writer: writer);

        WorldPopulationEntryCheckpoint.VisitSections(entry: ref entry, visitor: ref digester);
        return digester.Hash.Value;
    }
    // The digest of what a slot's checkpoint carries beside its sections, for a fold that compares one body's whole
    // image (a replay scope's): encoded afresh, cached nowhere.
    internal static ulong ContinuationTailDigest(WireWriter writer, in WorldPopulationEntryTail tail, WorldContinuationFoldWork? work) {
        writer.Reset();
        WorldPopulationEntryTail.Write(value: in tail, writer: writer);
        if (work is not null) { work.TailBytes += writer.WrittenSpan.Length; }
        return ProbeHash.Compute(values: writer.WrittenSpan);
    }
    // The continuation's shape: the slot count, then one digest per segment of WorldPopulation.HashSegmentSlots slots,
    // each over its slots' presence and the present slots' digests.
    internal static void FoldContinuationSegments(ref ProbeHash hash, ReadOnlySpan<ulong> digests, ReadOnlySpan<bool> present) {
        hash.Add(value: ((uint)digests.Length));
        for (var first = 0; (first < digests.Length); first += WorldPopulation.HashSegmentSlots) {
            var segment = ProbeHash.Create();
            var end = Math.Min(val1: (first + WorldPopulation.HashSegmentSlots), val2: digests.Length);

            for (var index = first; (index < end); index++) {
                segment.Add(value: (present[index] ? ((byte)1) : ((byte)0)));
                if (present[index]) { segment.Add(value: digests[index]); }
            }
            hash.Add(value: segment.Value);
        }
    }

    /// <summary>The parts of a population's continuation that no slot digest folds, accumulated slot by slot in slot
    /// order and folded once, beside the segments. Each is a value a body's own state cannot key: a relation to the
    /// process's contact-field counters, or a profile its identity can change with no write to the body.</summary>
    /// <remarks>The parked rigid bodies observe the field together, so they fold as one bit; an asleep kit body folds
    /// its own slot and bit; an awake body's observation is current by construction and folds nothing. A profiled
    /// slot folds its slot and its projection's digest, taken from the projection's content on every fold.</remarks>
    internal struct ContinuationBeside {
        private bool m_parkedObservationCurrent;
        private uint m_asleepCount;
        private ProbeHash m_asleep;
        private uint m_profileCount;
        private ProbeHash m_profiles;

        internal static ContinuationBeside Create() => new() {
            m_asleep = ProbeHash.Create(),
            m_parkedObservationCurrent = true,
            m_profiles = ProbeHash.Create(),
        };
        internal void Add(WireWriter writer, in WorldPopulationEntryCheckpoint entry, WorldContinuationFoldWork? work) {
            if (entry.Body.Clocks.RigidSleepRootPlusOne != 0) {
                m_parkedObservationCurrent &= entry.Tail.ContactFieldObservationCurrent;
            } else if (entry.Body.Clocks.AsleepSinceTick != 0UL) {
                m_asleepCount++;
                m_asleep.Add(value: ((uint)entry.Index));
                m_asleep.Add(value: (entry.Tail.ContactFieldObservationCurrent ? ((byte)1) : ((byte)0)));
            }
            if (entry.Tail.Profile is { } profile) {
                writer.Reset();
                WorldIdentityProjectionWire.Write(projection: profile, writer: writer);
                m_profileCount++;
                m_profiles.Add(value: ((uint)entry.Index));
                m_profiles.Add(value: ProbeHash.Compute(values: writer.WrittenSpan));
                if (work is not null) {
                    work.Profiles++;
                    work.ProfileBytes += writer.WrittenSpan.Length;
                }
            }
        }
        internal readonly void Fold(ref ProbeHash hash) {
            hash.Add(value: (m_parkedObservationCurrent ? ((byte)1) : ((byte)0)));
            hash.Add(value: m_asleepCount);
            hash.Add(value: m_asleep.Value);
            hash.Add(value: m_profileCount);
            hash.Add(value: m_profiles.Value);
        }
    }

    private ref struct SectionDigester(WireWriter writer, ProbeHash hash, WorldContinuationFoldWork? work, uint held, ReadOnlySpan<ulong> heldDigests) : IContinuationSectionVisitor {
        private readonly ReadOnlySpan<ulong> m_heldDigests = heldDigests;

        internal ProbeHash Hash = hash;

        public void Visit<TSection>(ref TSection section) where TSection : struct, IContinuationSection<TSection> {
            if (!TSection.Folded) { return; }
            if ((held & (1U << ((int)TSection.Section))) != 0U) {
                Hash.Add(value: m_heldDigests[((int)TSection.Section)]);
                return;
            }
            Hash.Add(value: SectionDigest(section: in section, writer: writer));
            if (work is not null) {
                work.SectionEncodes[((int)TSection.Section)]++;
                work.SectionBytes[((int)TSection.Section)] += writer.WrittenSpan.Length;
            }
        }
    }
    private readonly struct SectionWriter(WireWriter writer) : IContinuationSectionVisitor {
        public void Visit<TSection>(ref TSection section) where TSection : struct, IContinuationSection<TSection> =>
            TSection.Write(value: in section, writer: writer);
    }
    private readonly struct SectionDeltaMeter(WireWriter writer) : IContinuationSectionPairVisitor {
        public void Visit<TSection>(ref TSection baseline, ref TSection current) where TSection : struct, IContinuationSection<TSection> {
            var kind = (int)TSection.Section;
            var digest = SectionDigest(section: in current, writer: writer);
            var whole = writer.Length;

            writer.Reset();
            TSection.WriteDelta(baseline: in baseline, value: in current, writer: writer);

            var delta = writer.Length;
            var reader = new WireReader(bytes: writer.WrittenSpan);
            var read = TSection.ReadDelta(baseline: in baseline, reader: ref reader);
            var exact = reader.TryFinish(failure: out _) && (SectionDigest(section: in read, writer: writer) == digest);

            WorldTickWork.Process.Add(amount: whole, kind: WorldTickWork.SectionDeltaWholeBytes[kind]);
            WorldTickWork.Process.Add(amount: delta, kind: WorldTickWork.SectionDeltaBytes[kind]);
            if (!exact) { WorldTickWork.Process.Add(amount: 1L, kind: WorldTickWork.SectionDeltaMismatches); }
        }
    }
    private ref struct SectionReader : IContinuationSectionVisitor {
        internal WireReader Reader;

        public void Visit<TSection>(ref TSection section) where TSection : struct, IContinuationSection<TSection> =>
            section = TSection.Read(reader: ref Reader);
    }

    /// <summary>Encodes the exact continuation of one body a remote owner restores its prediction from
    /// (<see cref="Puck.World.Protocol.WorldOwnBody"/>): its population entry, the poses of the attached solids its step
    /// reads, and the entries of the bodies that carry those solids, each in the encoding a checkpoint holds them in.</summary>
    /// <param name="entry">The captured entry.</param>
    /// <param name="attached">The world's attached solid rows as the step left them.</param>
    /// <param name="carriers">The captured entries of the bodies carrying attached solid rows, ascending by index.</param>
    /// <returns>The encoded continuation.</returns>
    public static byte[] EncodeOwnBody(in WorldPopulationEntryCheckpoint entry, IReadOnlyList<WorldAttachedSolidCheckpoint> attached, IReadOnlyList<WorldPopulationEntryCheckpoint> carriers) {
        var writer = new WireWriter();

        WritePopulationEntry(entry: entry, writer: writer);
        WriteAttachedSolids(rows: attached, writer: writer);
        writer.WriteArray(items: carriers, writeItem: static (w, carrier) => WritePopulationEntry(entry: carrier, writer: w));
        return writer.ToArray();
    }
    /// <summary>Decodes a continuation <see cref="EncodeOwnBody"/> encoded, checking every section as a checkpoint's
    /// entries are checked.</summary>
    /// <param name="bytes">The encoded continuation.</param>
    /// <param name="entry">The entry, on success.</param>
    /// <param name="attached">The attached solid rows, on success.</param>
    /// <param name="carriers">The carrying bodies' entries, on success.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <returns><see langword="true"/> when the bytes decode to one whole continuation.</returns>
    public static bool TryDecodeOwnBody(ReadOnlySpan<byte> bytes, out WorldPopulationEntryCheckpoint entry, out WorldAttachedSolidCheckpoint[] attached, out WorldPopulationEntryCheckpoint[] carriers, out string reason) {
        var reader = new WireReader(bytes: bytes);

        entry = ReadPopulationEntry(reader: ref reader);
        attached = ReadAttachedSolids(reader: ref reader);
        carriers = reader.ReadArray(field: "attached solid carriers", maximum: MaxCollectionCount, readItem: static (ref WireReader r) => ReadPopulationEntry(reader: ref r));
        if (!reader.TryFinish(failure: out var failure)) {
            entry = default;
            attached = [];
            carriers = [];
            reason = $"own body: {failure}";
            return false;
        }

        reason = string.Empty;
        return true;
    }
    // The parts of one body's continuation a prediction compares, in order: a digest per section (by section kind; zero
    // for a section the fold leaves out), then the tail's contact-field observation, profile and registers, then the
    // attached solid rows, then the bodies carrying them. Two images whose parts agree restore to one body among the same
    // carriers with the same attached rows, and the parts that differ name what diverged.
    private static readonly int SectionKindCount = Enum.GetValues<WorldContinuationSectionKind>().Length;
    private static readonly int EntryPartCount = (SectionKindCount + 3);
    private static readonly string[] PredictedBodyPartNames = [.. Enum.GetNames<WorldContinuationSectionKind>(), "contact observation", "profile", "registers", "attached rows", "carriers"];

    internal static int PredictedBodyPartCount => PredictedBodyPartNames.Length;

    internal static string PredictedBodyPartName(int part) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: part);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: part, other: PredictedBodyPartNames.Length);
        return PredictedBodyPartNames[part];
    }
    // Fills a body's parts: its entry's, the attached rows' and the carriers' digest (CarrierDigests).
    internal static void PredictedBodyParts(WireWriter writer, ref WorldPopulationEntryCheckpoint entry, IReadOnlyList<WorldAttachedSolidCheckpoint> attached, ulong carriers, Span<ulong> parts) {
        ArgumentOutOfRangeException.ThrowIfNotEqual(value: parts.Length, other: PredictedBodyPartNames.Length);
        EntryParts(entry: ref entry, parts: parts[..EntryPartCount], writer: writer);
        writer.Reset();
        WriteAttachedSolids(rows: attached, writer: writer);
        parts[EntryPartCount] = ProbeHash.Compute(values: writer.WrittenSpan);
        parts[EntryPartCount + 1] = carriers;
    }
    // Folds one carrying body's whole entry, its index first, into the carriers' digest a caller started with their count.
    [System.Runtime.CompilerServices.SkipLocalsInit]
    internal static void AddCarrier(WireWriter writer, ref WorldPopulationEntryCheckpoint entry, ref ProbeHash carriers) {
        Span<ulong> parts = stackalloc ulong[EntryPartCount];

        EntryParts(entry: ref entry, parts: parts, writer: writer);
        carriers.Add(value: ((uint)entry.Index));
        foreach (var part in parts) { carriers.Add(value: part); }
    }
    internal static int PredictedEntryPartCount => EntryPartCount;
    // An entry's parts: a digest per section by kind, then its contact observation, profile and registers.
    internal static void EntryParts(WireWriter writer, ref WorldPopulationEntryCheckpoint entry, Span<ulong> parts) {
        var sections = new SectionPartDigester(parts: parts[..SectionKindCount], writer: writer);

        WorldPopulationEntryCheckpoint.VisitSections(entry: ref entry, visitor: ref sections);
        parts[SectionKindCount] = (entry.Tail.ContactFieldObservationCurrent ? 1UL : 0UL);
        writer.Reset();
        WorldIdentityProjectionWire.WriteOptional(projection: entry.Tail.Profile, writer: writer);
        parts[SectionKindCount + 1] = ProbeHash.Compute(values: writer.WrittenSpan);
        writer.Reset();
        WriteLongs(values: entry.Tail.Registers.Span, writer: writer);
        parts[SectionKindCount + 2] = ProbeHash.Compute(values: writer.WrittenSpan);
    }
    // Digests each folded section into its kind's place.
    private ref struct SectionPartDigester(Span<ulong> parts, WireWriter writer) : IContinuationSectionVisitor {
        private readonly Span<ulong> m_parts = parts;

        public readonly void Visit<TSection>(ref TSection section) where TSection : struct, IContinuationSection<TSection> =>
            m_parts[(int)TSection.Section] = (TSection.Folded ? SectionDigest(section: in section, writer: writer) : 0UL);
    }
    private static void WriteAttachedSolids(WireWriter writer, IReadOnlyList<WorldAttachedSolidCheckpoint> rows) =>
        writer.WriteArray(items: rows, writeItem: static (w, row) => WorldAttachedSolidCheckpoint.Write(writer: w, value: row));
    private static WorldAttachedSolidCheckpoint[] ReadAttachedSolids(ref WireReader reader) => reader.ReadArray(field: "attached solids", maximum: MaxCollectionCount,
        readItem: static (ref WireReader r) => WorldAttachedSolidCheckpoint.Read(reader: ref r));
    private static void WritePopulationEntry(WireWriter writer, WorldPopulationEntryCheckpoint entry) {
        var sections = new SectionWriter(writer: writer);

        writer.WriteInt32(value: entry.Index);
        WorldPopulationEntryCheckpoint.VisitSections(entry: ref entry, visitor: ref sections);
        WorldPopulationEntryTail.Write(value: in entry.Tail, writer: writer);
    }
    private static WorldPopulationEntryCheckpoint ReadPopulationEntry(ref WireReader reader) {
        var entry = default(WorldPopulationEntryCheckpoint);

        entry.Index = reader.ReadInt32();

        var sections = new SectionReader { Reader = reader };

        WorldPopulationEntryCheckpoint.VisitSections(entry: ref entry, visitor: ref sections);
        reader = sections.Reader;
        entry.Tail = WorldPopulationEntryTail.Read(reader: ref reader);
        if (reader.Failed) {
            return entry;
        }

        // What is consistent only across sections: every live scripted duration names the actor who authorized it.
        ReadOnlySpan<ulong> timerTicks = entry.Body.Action.TimerTicks;
        ReadOnlySpan<bool> pendingPress = entry.Body.Action.PendingPress;
        var timerActors = entry.Body.ScriptActors.Timers.AsSpan();
        var pendingActors = entry.Body.ScriptActors.Pending.AsSpan();

        for (var ordinal = 0; (ordinal < timerTicks.Length); ordinal++) {
            if ((timerTicks[ordinal] > 0UL) && (timerActors[ordinal] == default(Principal))) {
                reader.Fail(detail: "live scripted timer has no actor", refusal: WireRefusal.PayloadMalformed);
            }
            if (pendingPress[ordinal] && (pendingActors[ordinal] == default(Principal))) {
                reader.Fail(detail: "pending scripted press has no actor", refusal: WireRefusal.PayloadMalformed);
            }
        }
        foreach (ref readonly var segment in entry.Body.Tape.Segments.Span) {
            if (segment.Actor == default(Principal)) { reader.Fail(detail: "scripted tape segment has no actor", refusal: WireRefusal.PayloadMalformed); }
        }

        return entry;
    }
    private static byte[] EncodePopulation(WorldPopulationCheckpoint section) {
        var writer = new WireWriter();

        writer.WriteInt32(value: section.SimulatedCount);
        writer.WriteInt32(value: section.Revision);
        writer.WriteByte(value: section.SeatKit);
        writer.WriteArray(
            items: section.Generations,
            writeItem: static (w, generation) => w.WriteInt32(value: generation)
        );
        writer.WriteArray(
            items: section.Entries,
            writeItem: WritePopulationEntry
        );
        writer.WriteArray(items: section.EventBodies, writeItem: static (w, index) => w.WriteInt32(value: index));
        writer.WriteArray(items: section.SleepingGravity, writeItem: static (w, row) => {
            w.WriteInt32(value: row.Body);
            w.WriteOptional(value: row.Acceleration, writeValue: static (v, acceleration) => v.WriteFixedVector(value: acceleration));
        });
        WriteAttachedSolids(rows: (section.AttachedSolids ?? []), writer: writer);
        writer.WriteArray(items: (section.Nets ?? []), writeItem: static (w, net) => {
            w.WriteString(value: net.Placement);
            w.WriteUInt16(net.TimeFraction);
            w.WriteUInt64(net.LastStepTicks);
            w.WriteBoolean(value: net.State.Awake);
            w.WriteUInt64(value: net.State.StillTicks);
            w.WriteUInt64(value: net.State.Touch);
            w.WriteArray(items: net.State.Offsets, writeItem: static (v, offset) => v.WriteFixedVector(value: offset));
            w.WriteArray(items: net.State.Velocities, writeItem: static (v, velocity) => v.WriteFixedVector(value: velocity));
            w.WriteArray(items: net.State.SliceVelocities, writeItem: static (v, velocity) => v.WriteFixedVector(value: velocity));
            w.WriteInt64(value: net.State.Openness.Value);
            w.WriteBoolean(value: net.State.Opening);
        });

        return writer.ToArray();
    }
    private static bool TryDecodePopulation(byte[] bytes, out string reason, out WorldPopulationCheckpoint section) => TryDecodeSection(
        bytes: bytes,
        name: "population",
        read: ReadPopulation,
        reason: out reason,
        section: out section
    );
    private static WorldPopulationCheckpoint ReadPopulation(ref WireReader reader) {
        var simulatedCount = reader.ReadInt32();
        var revision = reader.ReadInt32();
        var seatKit = reader.ReadByte();
        var generations = reader.ReadArray(
            field: "population slot generations",
            readItem: static (ref WireReader r) => r.ReadInt32(),
            maximum: WorldBodiesLimits.IndexLimit
        );
        var entries = reader.ReadArray(
            field: "population entries",
            readItem: static (ref WireReader r) => ReadPopulationEntry(reader: ref r),
            maximum: MaxCollectionCount
        );
        var eventBodies = reader.ReadArray(field: "population event bodies", maximum: WorldBodiesLimits.IndexLimit,
            readItem: static (ref WireReader r) => r.ReadInt32());
        var gravity = reader.ReadArray(field: "population sleeping gravity", maximum: WorldBodiesLimits.IndexLimit,
            readItem: static (ref WireReader r) => (r.ReadInt32(), r.ReadOptional(readValue: static (ref WireReader v) => v.ReadFixedVector())));
        var attached = ReadAttachedSolids(reader: ref reader);
        var nets = reader.ReadArray(field: "population nets", maximum: MaxCollectionCount, readItem: static (ref WireReader r) => {
            var placement = r.ReadRequiredString(field: "net placement");
            var fraction = r.ReadUInt16();
            var lastStep = r.ReadUInt64();
            var awake = r.ReadBoolean();
            var still = r.ReadUInt64();
            var touch = r.ReadUInt64();
            var offsets = r.ReadArray(field: "net offsets", maximum: (WorldPlacementNet.MaxNodesPerEdge * WorldPlacementNet.MaxNodesPerEdge),
                readItem: static (ref WireReader v) => v.ReadFixedVector());
            var velocities = r.ReadArray(field: "net velocities", maximum: (WorldPlacementNet.MaxNodesPerEdge * WorldPlacementNet.MaxNodesPerEdge),
                readItem: static (ref WireReader v) => v.ReadFixedVector());
            var slices = r.ReadArray(field: "net slice velocities", maximum: (WorldPlacementNet.MaxNodesPerEdge * WorldPlacementNet.MaxNodesPerEdge),
                readItem: static (ref WireReader v) => v.ReadFixedVector());

            var openness = FixedQ4816.FromRawBits(value: r.ReadInt64());
            var opening = r.ReadBoolean();

            return new WorldNetCheckpoint(Placement: placement, TimeFraction: fraction, LastStepTicks: lastStep, State: new FixedNetState(Offsets: offsets, Velocities: velocities, SliceVelocities: slices, Awake: awake, StillTicks: still, Touch: touch,
                Openness: openness, Opening: opening));
        });

        return new WorldPopulationCheckpoint(
            AttachedSolids: attached,
            Nets: nets,
            Entries: entries,
            EventBodies: eventBodies,
            Generations: generations,
            Revision: revision,
            SeatKit: seatKit,
            SimulatedCount: simulatedCount,
            SleepingGravity: gravity
        );
    }
    // ---- grants section ----

}
