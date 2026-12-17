using Puck.Commands;
using System.Numerics;
using Puck.Networking;
using Puck.Physics.Motion;

namespace Puck.World.Protocol;

/// <summary>How an entity's pose changed across the tick a <see cref="WorldSnapshot"/> reports — the presentation hint
/// the client reads to interpolate, snap, or ease the on-screen pose toward the new authoritative one.</summary>
public enum EntityContinuityKind : byte {
    /// <summary>The pose advanced by ordinary integration — interpolate from the previous snapshot pose.</summary>
    Continuous,

    /// <summary>The pose was hard-teleported (warp/face/pose/model switch) — snap the render pose, never interpolate the jump.</summary>
    Teleport,

    /// <summary>A server correction snapped the sim pose — snap authority but ease the pre-snap render error to zero over
    /// <see cref="EntityContinuity.Seconds"/>.</summary>
    Correction,

    /// <summary>The body crossed a portal pair standing in its own world, moving through the rigid
    /// <see cref="EntityContinuity.Carried"/> motion and keeping its momentum — carry the previous pose and every
    /// latched presentation state through it, then interpolate as for <see cref="Continuous"/>.</summary>
    Carry,
}
/// <summary>The per-entity continuity hint a <see cref="EntitySnapshot"/> carries: whether the client interpolates
/// (<see cref="EntityContinuityKind.Continuous"/>), snaps (<see cref="EntityContinuityKind.Teleport"/>), or eases across
/// the tick's pose change (<see cref="EntityContinuityKind.Correction"/> with a smoothing window). It replaces the
/// per-body teleport/reconcile presentation bookkeeping — the render-error easer lives client-side, driven by this
/// flag.</summary>
/// <param name="Kind">The kind of pose change.</param>
/// <param name="Seconds">The smoothing window for <see cref="EntityContinuityKind.Correction"/>; zero otherwise.</param>
/// <param name="Carried">The rigid motion for <see cref="EntityContinuityKind.Carry"/>; <see langword="null"/>
/// otherwise.</param>
public readonly record struct EntityContinuity(EntityContinuityKind Kind, float Seconds = 0f, WorldPoseCarry? Carried = null) {
    /// <summary>Gets the ordinary-integration hint — the client interpolates from the previous snapshot pose.</summary>
    public static EntityContinuity Continuous => new(Kind: EntityContinuityKind.Continuous);
    /// <summary>Gets the hard-teleport hint — the client snaps the render pose without interpolating the jump.</summary>
    public static EntityContinuity Teleport => new(Kind: EntityContinuityKind.Teleport);

    /// <summary>Creates a server-correction hint — the client snaps authority but eases the pre-snap render error to zero over
    /// <paramref name="seconds"/>.</summary>
    /// <param name="seconds">The smoothing window.</param>
    public static EntityContinuity Correction(float seconds) => seconds > 0f
        ? new(Kind: EntityContinuityKind.Correction, Seconds: seconds)
        : Teleport;
    /// <summary>Creates an in-place crossing hint — the client carries its previous pose through
    /// <paramref name="carried"/> and interpolates on.</summary>
    /// <param name="carried">The rigid motion the crossing moved the body by.</param>
    public static EntityContinuity Carry(WorldPoseCarry carried) => new(
        Kind: EntityContinuityKind.Carry,
        Carried: carried
    );
    /// <summary>Returns the hint for this pose change followed by <paramref name="later"/> before any client saw
    /// either: two carries compose, a carry keeps an earlier snap or correction, and anything else is
    /// <paramref name="later"/> unless it is <see cref="EntityContinuityKind.Continuous"/>.</summary>
    /// <param name="later">The later pose change's hint.</param>
    /// <returns>The combined hint.</returns>
    public EntityContinuity Then(EntityContinuity later) => (later.Kind, Kind) switch {
        (EntityContinuityKind.Continuous, _) => this,
        (EntityContinuityKind.Carry, EntityContinuityKind.Carry) => Carry(carried: Carried!.Value.Then(later: later.Carried!.Value)),
        (EntityContinuityKind.Carry, EntityContinuityKind.Teleport or EntityContinuityKind.Correction) => this,
        _ => later,
    };
}
/// <summary>One entity's authoritative render state for a tick — the server's outbound currency for a single body. The
/// client draws from a run of these, interpolating (or snapping/easing per <see cref="Continuity"/>) between consecutive
/// snapshots. Poses flow OUT only: this is the sole channel a body's pose leaves the server on.</summary>
/// <param name="Index">The 0-based entity index (0..3 local seats, 4..4095 peers at the engine ceiling).</param>
/// <param name="Position">The authoritative world-space position.</param>
/// <param name="Orientation">The authoritative full 6DOF attitude.</param>
/// <param name="BodyColor">The avatar's material albedo (a pending seat's is already gray-lerped).</param>
/// <param name="Active">Whether the entity is drawn this tick.</param>
/// <param name="Kit">The entity's kit row index into the server-delivered definition (drives render selection, never
/// who is driving it).</param>
/// <param name="Look">The entity's LOOK row index into the server-delivered definition's look table (drives the
/// client's appearance resolution — catalog rig vs. creation stamp — PRESENTATION-ONLY, never who is driving it).</param>
/// <param name="Continuity">How the pose changed across this tick — the client's interpolate/snap/ease hint.</param>
/// <param name="Generation">The slot activation generation, paired with the snapshot authority and
/// <paramref name="Index"/> to form a durable <see cref="WorldEntityAddress"/>.</param>
/// <param name="PlacementId">The placement row this entity INHABITS, or <see langword="null"/> for a seat/peer. The
/// client renders an inhabitant's creation geometry (a body-rooted stamp riding this pose) instead of a catalog avatar —
/// PRESENTATION-ONLY, never who is driving it. No transport change (the loopback is a pass-through).</param>
/// <param name="Heading">The body's authoritative HEADING in radians about world up — the Turn role's integral, which
/// way "forward" is — as distinct from <paramref name="Orientation"/>, the attitude it is drawn in (under a World-frame
/// kit with facing snap the attitude turns to face the commanded travel while the heading holds). A seat moving in a
/// heading-framed channel pair composes against this, never against the drawn attitude.</param>
/// <param name="Facts">The body's authoritative per-tick fact mask — the same predicates the simulation's action
/// gates read, published so a client can key animation (a walk, a climb reach, a swim stroke) on the authority's own
/// answer. Derived, never authored.</param>
/// <param name="State">The body's action-state register file as it presents (raw <see cref="Puck.Maths.FixedQ4816"/>
/// bits per <see cref="WorldBodyStateReads.Presented"/>), one value per slot in register-file order (<c>state.body</c>,
/// then <c>state.identity</c>), so a render lane reads a slot the way a rule does. Like <paramref name="Facts"/> it
/// rides the entry, so an observer is delivered it only for a body it is disclosed. The memory is borrowed scratch
/// the next snapshot overwrites: a consumer copies what it keeps.</param>
/// <param name="Mount">The index of the body this body rides this tick (a kit's <c>mount</c> facet holds it at its
/// seat), or -1 when it rides nothing. A presentation frames a rider through the body it rides, and takes that body's
/// rider camera.</param>
/// <param name="Wears">The attachment cases the body's look composes it with
/// (<see cref="WorldLookAttachmentPlan.Choose"/>, read from its registers by the authority): one case index per choice of
/// the look, in the look's choice order, -1 for a choice that attaches nothing; empty for a look with no choices. Like
/// <paramref name="Look"/> it is the appearance the authority resolved, so every observer the body is disclosed to draws
/// it alike without reading the body's registers. The memory is borrowed scratch the next snapshot overwrites: a consumer
/// copies what it keeps.</param>
/// <remarks>The federation body sample embeds this shape in declaration order. Only the fields carried separately
/// by the table are local to the sample. Pose deltas difference the published IEEE words one axis at a time.</remarks>
public readonly record struct EntitySnapshot(
    [WireSent] int Index,
    [WireSent(Delta = WireDeltaForm.Difference)] Vector3 Position,
    [WireSent(Delta = WireDeltaForm.Difference)] Quaternion Orientation,
    [WireSent] Vector3 BodyColor,
    [WireSent] bool Active,
    [WireSent] byte Kit,
    [WireSent(SharesMask = true)] ushort Look,
    [WireLocal("Continuity travels once in the event table, outside the baseline.")] EntityContinuity Continuity,
    [WireSent(SharesMask = true)] int Generation = 0,
    [WireLocal("The sample carries a number into the table of placement names.")] string? PlacementId = null,
    [WireSent(Delta = WireDeltaForm.Difference)] float Heading = 0f,
    [WireSent] BodyFacts Facts = BodyFacts.None,
    [WireSent(Cap = StateCapacity.MaxBodySlots)] ReadOnlyMemory<long> State = default,
    [WireSent] int Mount = -1,
    [WireSent(Cap = WorldLookAttachments.MaxChoices)] ReadOnlyMemory<short> Wears = default
);
/// <summary>The server's outbound tick image — the whole entity table's authoritative render state plus a revision the
/// client watches to rebuild its avatar program (as the population/roster revisions drive it today). The client
/// consumes this and produces intents, commands, and session requests in return.</summary>
/// <param name="Tick">The simulation tick this snapshot reports.</param>
/// <param name="Revision">The declared-set/palette revision; a change drives the client program rebuild.</param>
/// <param name="StepTicks">The engine ticks the authority's clock advanced since the image before this one in its stream:
/// one step's width at full rate, the whole sampled interval from a stream sampled at a cadence, zero for a sampled
/// stream's image at the tick it already sent. The interval a reader's interpolation and easers span; one tick's width
/// comes from the world's simulation rate instead.</param>
/// <param name="Entries">The active entries this tick (one <see cref="EntitySnapshot"/> per drawn body). The memory is
/// borrowed scratch the next snapshot overwrites: a consumer copies what it keeps.</param>
/// <param name="Authority">The authority identity every entry belongs to.</param>
/// <param name="Fields">The field-lattice cells moved since the previous snapshot, as runs by field ordinal; a primer or
/// a resync carries every cell (<see cref="WorldFieldChanges.Full"/>). The columns are borrowed scratch the next snapshot
/// overwrites: a consumer copies what it keeps.</param>
/// <param name="DocumentCells">Typed document-cell values since the previous snapshot; a primer carries every streamed
/// document cell. The memory is borrowed scratch the next snapshot overwrites: a consumer copies what it keeps.</param>
/// <param name="EngineTick">The engine-tick coordinate <see cref="Tick"/> completed at — what a presentation-side
/// reader (a HUD binding, a gait driver) must pass to evaluate a <c>StateAdvance</c> row's live value; never derived
/// from <see cref="Tick"/> at a simulation rate.</param>
/// <param name="Inputs">Authority-issued input epochs and continuation decisions, disclosed only to their owner.</param>
/// <param name="SolidScales">The sizes contact sampled before this tick's body motion. The memory is borrowed scratch the
/// next snapshot overwrites: a consumer copies what it keeps.</param>
/// <param name="Cues">The one-shot rule effects disclosed to this recipient for this tick.</param>
/// <param name="MusicBoundary">The beat and bar boundaries the authority's music clock crossed this step, an engaged
/// instrument's beat folded in: the grid every listener's score steps on.</param>
/// <param name="MusicSenses">The ambient score conditions disclosed to this recipient, one bit per
/// <c>Puck.Audio.Simulation.MusicSenseFamily</c>.</param>
/// <param name="InputAnswers">The last input the authority answered for each owner, disclosed only to that owner.</param>
/// <param name="OwnBodies">The exact continuation of each remote owner's own body after this tick, disclosed only to
/// that owner, which predicts its body from it.</param>
/// <param name="Nets">The authority nets' nodes that moved this tick, or every node of every net when the snapshot primes
/// a reader (<see cref="WorldNetNode"/>). The memory is borrowed scratch the next snapshot overwrites: a consumer copies
/// what it keeps.</param>
/// <param name="Check">The digest the authority sealed this snapshot's whole tick image with, or zero for a snapshot it did
/// not seal: a reader that reconstructed the image from changes digests what it holds the same way and compares.</param>
/// <remarks>Machine engagement pads do not ride this snapshot: <c>Server.WorldEngagement.FoldTick</c>'s per-screen
/// pad fold is read directly by <c>Server.WorldMachineHost.Advance</c> (in <c>Puck.World.Machines</c>) inside <c>WorldServer.Step</c>, in-process,
/// since machine stepping runs server-side and needs no wire lane to a presentation-side consumer.</remarks>
public readonly record struct WorldSnapshot(
    ulong Tick,
    int Revision,
    ulong StepTicks,
    ReadOnlyMemory<EntitySnapshot> Entries,
    string Authority = "",
    WorldFieldChanges Fields = default,
    ReadOnlyMemory<DocumentCellDelta> DocumentCells = default,
    ulong EngineTick = 0UL,
    ReadOnlyMemory<WorldInputPublication> Inputs = default,
    ReadOnlyMemory<WorldSolidScale> SolidScales = default,
    ReadOnlyMemory<WorldGameplayCue> Cues = default,
    byte MusicBoundary = 0,
    byte MusicSenses = 0,
    ReadOnlyMemory<WorldInputAnswer> InputAnswers = default,
    ReadOnlyMemory<WorldOwnBody> OwnBodies = default,
    ReadOnlyMemory<WorldNetNode> Nets = default,
    ulong Check = 0UL
) {
    /// <summary>Finds an entity incarnation in this snapshot's own delivered body table.</summary>
    public bool TryFindEntity(int body, int generation, out EntitySnapshot entity) {
        foreach (ref readonly var entry in Entries.Span) {
            if (entry.Active && entry.Index == body && entry.Generation == generation) { entity = entry; return true; }
        }
        entity = default;
        return false;
    }
}
/// <summary>One typed document-cell write carried on a snapshot: a stored cell of a document row, or the header that
/// starts a replacement of the row's cells.</summary>
/// <param name="Row">The document row's catalog ordinal.</param>
/// <param name="Cell">The cell's position in the row, or -1 for a replacement header.</param>
/// <param name="Raw">A replacement header's cell count; zero for a stored cell.</param>
/// <param name="Image">The stored cell; default for a header.</param>
/// <param name="Observation">A restricted row header's observable count, backs and cell traits.</param>
public readonly record struct DocumentCellDelta(int Row, int Cell, long Raw = 0L, ArenaCellImage Image = default, WorldObservedRow? Observation = null);
/// <summary>One entity's submitted intent for a tick — the client's inbound movement currency for a body it drives (a
/// connection carries up to four per tick, one per local seat). The server resolves the intent against the body's live
/// tape and server-side producer in <c>NextIntent</c> precedence. Timed admission derives the held overlay from the
/// semantic batch; transport carries no second held image.</summary>
/// <param name="Tick">The tick this intent is submitted for.</param>
/// <param name="EntityIndex">The 0-based entity index the intent drives.</param>
/// <param name="Intent">The camera-projected movement image for the tick; semantic levels and events come from Input.</param>
/// <param name="Principal">The acting identity the submission is checked against — the server drops it (loud, once per
/// denial episode) unless the principal holds <see cref="WorldCapability.Drive"/> over the target body.</param>
/// <param name="MeasuredHoldTicks">An externally conditioned input-hold measurement in simulation ticks. No
/// simulation code samples a clock; this tick-stamped value is recorded with the intent.</param>
/// <param name="Input">The owner-scoped semantic batch, admitted at the simulation interval boundary.</param>
/// <param name="InputOwner">A local producer's admitted history session when distinct from its acting principal.
/// Its authority must resolve back to <paramref name="Principal"/> and this exact target; it grants no capability.</param>
/// <param name="TickSpace">For a batch a seat stamped for an authority in another process, the tick numbering its stamp
/// counts in: the <see cref="WorldInputPublication.TickSpace"/> of the publication its input reconciled with. An
/// authority takes a batch naming another for input of another owner's stream and drops it where it arrives
/// (<c>WorldTick.PublishFederatedIntent</c>). Zero for a batch no seat stamped (one this process admits), whose stamp an
/// authority does not hold it for.</param>
public readonly record struct IntentSubmission(
    ulong Tick,
    int EntityIndex,
    PlayerIntent Intent,
    Principal Principal,
    WorldInputBatch Input,
    int MeasuredHoldTicks = 0,
    Principal? InputOwner = null,
    ulong TickSpace = 0UL
);
/// <summary>Evaluates a <see cref="WorldObserverDisclosure"/> policy against an <see cref="EntitySnapshot"/> — kept
/// beside <see cref="EntitySnapshot"/> rather than on the policy record itself, since the policy is document data
/// (<c>Puck.World.Schema</c>) and this evaluation is a wire-delivery operation over this project's own snapshot
/// shape.</summary>
public static class WorldObserverDisclosureEvaluation {
    /// <summary>Returns whether an observer at <paramref name="observerIndex"/> is delivered <paramref name="entry"/>
    /// under <paramref name="disclosure"/>.</summary>
    /// <param name="disclosure">The disclosure policy.</param>
    /// <param name="entry">The candidate entity.</param>
    /// <param name="observerIndex">The observer's own 0-based body index, or a negative value when the observer has
    /// no body in this world.</param>
    /// <param name="observerPosition">The observer's own position; ignored unless
    /// <see cref="WorldObserverDisclosure.Mode"/> is <see cref="WorldObserverDisclosureMode.Radius"/>.</param>
    /// <returns><see langword="true"/> when the entity is delivered.</returns>
    public static bool Discloses(this WorldObserverDisclosure disclosure, in EntitySnapshot entry, int observerIndex, Vector3 observerPosition) {
        if (disclosure.Mode == WorldObserverDisclosureMode.All) {
            return true;
        }

        if (observerIndex < 0) {
            return false;
        }

        if (entry.Index == observerIndex) {
            return true;
        }

        return (
            (disclosure.Mode == WorldObserverDisclosureMode.Radius) &&
            (disclosure.Radius is { } radius) &&
            (Vector3.DistanceSquared(
            value1: entry.Position,
            value2: observerPosition
        ) <= (radius * radius))
        );
    }
}
