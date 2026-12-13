using Puck.Commands;
using Puck.Networking;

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
[WireRecord(Deltas = true)]
public readonly partial record struct WorldPopulationEntryTail(
    [WireSent] bool ContactFieldObservationCurrent,
    [WireSent] WorldIdentityProjection? Profile,
    [WireSent(Cap = Puck.State.StateCapacity.MaxBodySlots)] ReadOnlyMemory<long> Registers
);
/// <summary>One entity-table slot's checkpointed simulation state (<see cref="WorldPopulation.Capture"/>): the slot's
/// sections and a tail. Read-back-only outcome strings and the resolved look row are left for the next write to the
/// slot to set.</summary>
/// <remarks>The field order is the continuation's order: the generated codec writes and reads the fields in it, and
/// the generated <see cref="Walk"/> visits the sections in it, so a section cannot be encoded without being digested,
/// or read in another order than it was written.</remarks>
[WireRecord(Deltas = true, Walk = typeof(IContinuationSectionVisitor), Check = nameof(CheckActors))]
public partial struct WorldPopulationEntryCheckpoint {
    /// <summary>The slot's population index.</summary>
    [WireSent] public int Index;
    /// <summary>The sections the slot's body owns.</summary>
    [WireSent] public WorldBodySections Body;
    /// <summary>Who occupies the slot and under what admission.</summary>
    [WireSent] public EntryAdmissionSection Admission;
    /// <summary>The targets the occupant has designated.</summary>
    [WireSent] public EntryDesignationsSection Designations;
    /// <summary>How the occupant is drawn; captured and restored, never folded.</summary>
    [WireSent] public EntryLookSection Look;
    /// <summary>The producer and flock runtime.</summary>
    [WireSent] public EntryProducerSection Producer;
    /// <summary>The cached steering image.</summary>
    [WireSent] public EntrySteeringSection Steering;
    /// <summary>The motion and steering cadence.</summary>
    [WireSent] public EntryCadenceSection Cadence;
    /// <summary>The cached route.</summary>
    [WireSent] public EntryNavigationSection Navigation;
    /// <summary>The cached route's path.</summary>
    [WireSent] public EntryRouteSection Route;
    /// <summary>The state no section holds.</summary>
    [WireSent] public WorldPopulationEntryTail Tail;

    // What is consistent only across sections: every live scripted duration names the actor who authorized it.
    private static void CheckActors(ref WireReader reader, in WorldPopulationEntryCheckpoint entry) {
        // A press is live exactly while its base is not zero (BodyActionSection.TimerBaseTicks), whether or not a
        // timer span runs.
        ReadOnlySpan<ulong> timerTicks = entry.Body.Action.TimerBaseTicks;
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
        foreach (var segment in (entry.Body.Tape.Segments.IsDefault ? [] : entry.Body.Tape.Segments.AsSpan())) {
            if (segment.Actor == default(Principal)) { reader.Fail(detail: "scripted tape segment has no actor", refusal: WireRefusal.PayloadMalformed); }
        }
    }
}
