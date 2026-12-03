namespace Puck.World.Server;

/// <summary>What a slot's checkpoint carries beside its sections: state of the slot's continuation that no section
/// holds, because another store owns it or because it is a relation to the process that captured it. No slot digest
/// folds any of it; a continuation fold reads each part afresh beside the slots
/// (<see cref="WorldPopulation.AppendContinuationHash(ref Puck.Maths.ProbeHash, bool)"/>).</summary>
/// <param name="ContactFieldObservationCurrent">Whether a resting body had observed the contact field as it stood at
/// capture; always <see langword="true"/> for an awake body, which overwrites its observation before any read. The
/// counters behind it are process-local, so this relation is what a restore preserves.</param>
/// <param name="Profile">The profile the body is seated on, or <see langword="null"/> for a profileless body. The
/// identity owns it and can change it with no write to the body.</param>
/// <param name="Registers">The body's register file as the arena's slot lanes hold it: one raw value per slot of the
/// kit's compiled definitions. The arena owns the values and folds them itself.</param>
[Puck.Networking.WireRecord]
public readonly partial record struct WorldPopulationEntryTail(
    bool ContactFieldObservationCurrent,
    WorldIdentityProjection? Profile,
    [Puck.Networking.WireCap(WorldAuthorityCheckpointCodec.MaxCollectionCount)] ReadOnlyMemory<long> Registers
);
/// <summary>One entity-table slot's checkpointed simulation state (<see cref="WorldPopulation.Capture"/>): the slot's
/// sections, each encoded by its own static encoder, and a tail. Read-back-only outcome strings and the resolved look
/// row are left for the next write to the slot to set.</summary>
public struct WorldPopulationEntryCheckpoint {
    /// <summary>The slot's population index.</summary>
    public int Index;
    /// <summary>The sections the slot's body owns.</summary>
    public WorldBodySections Body;
    /// <summary>Who occupies the slot and under what admission.</summary>
    public EntryAdmissionSection Admission;
    /// <summary>The targets the occupant has designated.</summary>
    public EntryDesignationsSection Designations;
    /// <summary>How the occupant is drawn; captured and restored, never folded.</summary>
    public EntryLookSection Look;
    /// <summary>The producer and flock runtime.</summary>
    public EntryProducerSection Producer;
    /// <summary>The cached steering image.</summary>
    public EntrySteeringSection Steering;
    /// <summary>The motion and steering cadence.</summary>
    public EntryCadenceSection Cadence;
    /// <summary>The cached route.</summary>
    public EntryNavigationSection Navigation;
    /// <summary>The cached route's path.</summary>
    public EntryRouteSection Route;
    /// <summary>The state no section holds.</summary>
    public WorldPopulationEntryTail Tail;

    /// <summary>Visits every section of an entry in the continuation's order, through
    /// <see cref="VisitSectionPairs"/>: the checkpoint's writer and reader and the slot digest all walk it, so a
    /// section cannot be encoded without being digested, or read in another order than it was written.</summary>
    /// <typeparam name="TVisitor">The visitor type.</typeparam>
    /// <param name="entry">The entry.</param>
    /// <param name="visitor">The visitor.</param>
    public static void VisitSections<TVisitor>(ref WorldPopulationEntryCheckpoint entry, ref TVisitor visitor) where TVisitor : IContinuationSectionVisitor, allows ref struct {
        var single = new SingleSectionVisitor<TVisitor> { Inner = visitor };

        VisitSectionPairs(baseline: ref entry, current: ref entry, visitor: ref single);
        visitor = single.Inner;
    }
    /// <summary>Visits each section of two entries side by side, in the continuation's order: the one statement of
    /// that order and of which sections a slot has, which <see cref="VisitSections"/> walks with one entry.</summary>
    /// <typeparam name="TVisitor">The visitor type.</typeparam>
    /// <param name="baseline">The first entry.</param>
    /// <param name="current">The second entry.</param>
    /// <param name="visitor">The visitor.</param>
    public static void VisitSectionPairs<TVisitor>(ref WorldPopulationEntryCheckpoint baseline, ref WorldPopulationEntryCheckpoint current, ref TVisitor visitor) where TVisitor : IContinuationSectionPairVisitor, allows ref struct {
        visitor.Visit(baseline: ref baseline.Body.Pose, current: ref current.Body.Pose);
        visitor.Visit(baseline: ref baseline.Body.Motion, current: ref current.Body.Motion);
        visitor.Visit(baseline: ref baseline.Body.Clocks, current: ref current.Body.Clocks);
        visitor.Visit(baseline: ref baseline.Body.MotionRecency, current: ref current.Body.MotionRecency);
        visitor.Visit(baseline: ref baseline.Body.InputImages, current: ref current.Body.InputImages);
        visitor.Visit(baseline: ref baseline.Body.InputReadbacks, current: ref current.Body.InputReadbacks);
        visitor.Visit(baseline: ref baseline.Body.Action, current: ref current.Body.Action);
        visitor.Visit(baseline: ref baseline.Body.LaneRecency, current: ref current.Body.LaneRecency);
        visitor.Visit(baseline: ref baseline.Body.RegisterWrites, current: ref current.Body.RegisterWrites);
        visitor.Visit(baseline: ref baseline.Body.DurableInput, current: ref current.Body.DurableInput);
        visitor.Visit(baseline: ref baseline.Body.ScriptActors, current: ref current.Body.ScriptActors);
        visitor.Visit(baseline: ref baseline.Body.Tape, current: ref current.Body.Tape);
        visitor.Visit(baseline: ref baseline.Body.Program, current: ref current.Body.Program);
        visitor.Visit(baseline: ref baseline.Body.Contacts, current: ref current.Body.Contacts);
        visitor.Visit(baseline: ref baseline.Admission, current: ref current.Admission);
        visitor.Visit(baseline: ref baseline.Designations, current: ref current.Designations);
        visitor.Visit(baseline: ref baseline.Look, current: ref current.Look);
        visitor.Visit(baseline: ref baseline.Producer, current: ref current.Producer);
        visitor.Visit(baseline: ref baseline.Steering, current: ref current.Steering);
        visitor.Visit(baseline: ref baseline.Cadence, current: ref current.Cadence);
        visitor.Visit(baseline: ref baseline.Navigation, current: ref current.Navigation);
        visitor.Visit(baseline: ref baseline.Route, current: ref current.Route);
    }

    // Walks one entry through the paired walk: the current side is the entry, and the baseline side (the same entry)
    // is never read.
    private ref struct SingleSectionVisitor<TVisitor> : IContinuationSectionPairVisitor where TVisitor : IContinuationSectionVisitor, allows ref struct {
        internal TVisitor Inner;

        public void Visit<TSection>(ref TSection baseline, ref TSection current) where TSection : struct, IContinuationSection<TSection> =>
            Inner.Visit(section: ref current);
    }
}
