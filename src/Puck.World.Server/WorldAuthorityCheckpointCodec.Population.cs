using Puck.Maths;
using Puck.Networking;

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

    // One slot's continuation digest: the digests of its folded sections, in the continuation's order, and nothing
    // else. Nothing a section does not hold can reach it. A section a holder keeps (one bit of held per
    // WorldContinuationSectionKind) is folded by the digest its holder handed out, never encoded here; the entry's
    // value for it is not read.
    internal static ulong ContinuationSlotDigest(WireWriter writer, ref WorldPopulationEntryCheckpoint entry, WorldContinuationFoldWork? work, uint held, ReadOnlySpan<ulong> heldDigests) {
        var digester = new SectionDigester(hash: ProbeHash.Create(), held: held, heldDigests: heldDigests, work: work, writer: writer);

        WorldPopulationEntryCheckpoint.Walk(value: ref entry, visitor: ref digester);
        return digester.Hash.Value;
    }
    // The digest of what a slot's checkpoint carries beside its sections, for a fold that compares one body's whole
    // image (a replay scope's): encoded afresh, cached nowhere.
    internal static ulong ContinuationTailDigest(WireWriter writer, in WorldPopulationEntryTail tail, WorldContinuationFoldWork? work) {
        var digest = WorldPopulationEntryTail.Digest(scratch: writer, value: in tail);

        if (work is not null) { work.TailBytes += writer.WrittenSpan.Length; }
        return digest;
    }
    // The continuation's shape: the slot count, then one digest per segment of WorldPopulation.HashSegmentSlots slots,
    // each over its slots' presence and the present slots' digests.
    internal static void FoldContinuationSegments(ref ProbeHash hash, ReadOnlySpan<ulong> digests, ReadOnlySpan<bool> present) {
        hash.Add(value: ((uint)digests.Length));
        for (var first = 0; (first < digests.Length); first += WorldPopulation.HashSegmentSlots) {
            hash.Add(value: ContinuationSegment(digests: digests, first: first, present: present));
        }
    }
    // One segment's digest: its slots' presence and the present slots' digests, in slot order.
    internal static ulong ContinuationSegment(ReadOnlySpan<ulong> digests, ReadOnlySpan<bool> present, int first) {
        var segment = ProbeHash.Create();
        var end = Math.Min(val1: (first + WorldPopulation.HashSegmentSlots), val2: digests.Length);

        for (var index = first; (index < end); index++) {
            segment.Add(value: (present[index] ? ((byte)1) : ((byte)0)));
            if (present[index]) { segment.Add(value: digests[index]); }
        }
        return segment.Value;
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
        internal void Add(WireWriter writer, in WorldPopulationEntryCheckpoint entry, WorldContinuationFoldWork? work) => Add(
            clocks: in entry.Body.Clocks,
            index: entry.Index,
            observationCurrent: entry.Tail.ContactFieldObservationCurrent,
            profile: entry.Tail.Profile,
            work: work,
            writer: writer
        );
        // The same fold from what an entry's image would carry, read without building the image.
        internal void Add(WireWriter writer, int index, in BodyClocksSection clocks, bool observationCurrent, WorldIdentityProjection? profile, WorldContinuationFoldWork? work) {
            if (clocks.RigidSleepRootPlusOne != 0) {
                m_parkedObservationCurrent &= observationCurrent;
            } else if (clocks.AsleepSinceTick != 0UL) {
                m_asleepCount++;
                m_asleep.Add(value: ((uint)index));
                m_asleep.Add(value: (observationCurrent ? ((byte)1) : ((byte)0)));
            }
            if (profile is { } projection) {
                AddProfileDigest(digest: ProfileDigest(projection: in projection, work: work, writer: writer), index: index);
            }
        }
        // The same fold with a profile's digest already taken: a population that keeps each profiled slot's digest
        // until its identity's projection moves (WorldIdentity.ProjectionRevision) encodes no profile that stands.
        internal void Add(int index, in BodyClocksSection clocks, bool observationCurrent, ulong? profileDigest) {
            Add(clocks: in clocks, index: index, observationCurrent: observationCurrent, profile: null, work: null, writer: null!);
            if (profileDigest is { } digest) { AddProfileDigest(digest: digest, index: index); }
        }
        private void AddProfileDigest(int index, ulong digest) {
            m_profileCount++;
            m_profiles.Add(value: ((uint)index));
            m_profiles.Add(value: digest);
        }
        // A projection's digest: its wire form's.
        internal static ulong ProfileDigest(in WorldIdentityProjection projection, WireWriter writer, WorldContinuationFoldWork? work) {
            writer.Reset();
            WorldIdentityProjectionWire.Write(projection: projection, writer: writer);
            if (work is not null) {
                work.Profiles++;
                work.ProfileBytes += writer.WrittenSpan.Length;
            }
            return WireRecordSupport.Digest(writer: writer);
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
            Hash.Add(value: TSection.Digest(scratch: writer, value: in section));
            if (work is not null) {
                work.SectionEncodes[((int)TSection.Section)]++;
                work.SectionBytes[((int)TSection.Section)] += writer.WrittenSpan.Length;
            }
        }
    }

    // The parts of one body's continuation a prediction compares, in order: a digest per section (by section kind; zero
    // for a section the fold leaves out), then one per member of the tail, then the attached solid rows, then the
    // bodies carrying them. Two images whose parts agree restore to one body among the same carriers with the same
    // attached rows, and the parts that differ name what diverged.
    private static readonly int SectionKindCount = Enum.GetValues<WorldContinuationSectionKind>().Length;
    private static readonly int EntryPartCount = (SectionKindCount + WorldPopulationEntryTail.MemberCount);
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

        var rows = ProbeHash.Create();

        rows.Add(value: ((uint)attached.Count));
        for (var index = 0; (index < attached.Count); index++) {
            rows.Add(value: WorldAttachedSolidCheckpoint.Digest(scratch: writer, value: attached[index]));
        }
        parts[EntryPartCount] = rows.Value;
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
    // An entry's parts: a digest per section by kind, then one per member of its tail.
    internal static void EntryParts(WireWriter writer, ref WorldPopulationEntryCheckpoint entry, Span<ulong> parts) {
        var sections = new SectionPartDigester(parts: parts[..SectionKindCount], writer: writer);

        WorldPopulationEntryCheckpoint.Walk(value: ref entry, visitor: ref sections);
        WorldPopulationEntryTail.MemberDigests(scratch: writer, value: in entry.Tail, digests: parts[SectionKindCount..]);
    }
    // Digests each folded section, as a prediction compares it (IContinuationSection.Predicted), into its kind's place.
    private ref struct SectionPartDigester(Span<ulong> parts, WireWriter writer) : IContinuationSectionVisitor {
        private readonly Span<ulong> m_parts = parts;

        public readonly void Visit<TSection>(ref TSection section) where TSection : struct, IContinuationSection<TSection> =>
            m_parts[(int)TSection.Section] = (TSection.Folded ? TSection.Digest(scratch: writer, value: TSection.Predicted(value: in section)) : 0UL);
    }
}
