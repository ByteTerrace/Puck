using Puck.Abstractions.Memory;
using Puck.Assets;
using Puck.Commands;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Puck.Attestation;
using Puck.Networking;
using Puck.World.Protocol;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>The federation request kinds an authority accepts from an authenticated peer authority.</summary>
public enum WorldFederationRequest : byte {
    /// <summary>Attach as a projection observer and stream definition/snapshot records until the socket closes.</summary>
    Observe = 1,

    /// <summary>Ask the destination to hold capacity for a traveling cohort.</summary>
    Reserve = 2,

    /// <summary>Land a previously reserved cohort.</summary>
    Commit = 3,

    /// <summary>Release a reservation without landing it.</summary>
    Abort = 4,

    /// <summary>Forward one typed submission for a committed traveler.</summary>
    Submission = 5,

    /// <summary>Publish one per-tick intent image for a committed traveler.</summary>
    Intent = 6,

    /// <summary>Answer the connection challenge with a source authority and its proof.</summary>
    Authenticate = 7,

    /// <summary>Ask the destination's idempotent verdict for one transfer id.</summary>
    Status = 8,

    /// <summary>Resolve the final observable authority epoch behind a committed traveler.</summary>
    Route = 9,

    /// <summary>Open the persistent intent lane on this connection.</summary>
    IntentStream = 10,

    /// <summary>Close the intent lane as a deliberate route handoff rather than a dropped client.</summary>
    IntentStreamHandoff = 11,

    /// <summary>Confirm the source has consumed a committed transfer.</summary>
    AcknowledgeTransfer = 12,
    /// <summary>Stream the current owner's projection through a committed traveler credential.</summary>
    ObserveTraveler = 13,
    /// <summary>Fetch one prototype disclosed to this observer or traveler.</summary>
    Prototype = 14,
    /// <summary>Ask a companion's title authority whether a hop to the authenticated destination is currently
    /// granted.</summary>
    HopQuery = 15,
    /// <summary>Ask a companion's title authority to authorize the authenticated custodian's onward hop.</summary>
    HopRequest = 16,
    /// <summary>Ask a hop's destination, as the companion's authenticated title authority, what it holds under the
    /// hop's key.</summary>
    CustodyQuery = 17,
    /// <summary>Tell a companion's title authority that the authenticated custodian settled its hop.</summary>
    HopSettled = 18,
    /// <summary>Ask the destination's issuer, in place of authenticating, to vouch for the client's own per-run key
    /// after a sign-in (<see cref="WorldFederationCodec.EncodeIssuance"/>).</summary>
    Issue = 19,
    /// <summary>Tell the authority a traveler was handed on to whether the traveler's source still attends to it
    /// (<see cref="WorldFederationCodec.EncodePresence"/>): the body parks there when the source went away and resumes
    /// when it returned.</summary>
    Presence = 20,
    /// <summary>Tell the authority a traveler was handed on to that the traveler is gone for good: it drops the
    /// credential and every onward route it keeps for it. Carries the route's credential
    /// (<see cref="WorldFederationCodec.EncodeRouteCredential"/>).</summary>
    Retire = 21,
}
/// <summary>The federation response kinds an authority writes back.</summary>
public enum WorldFederationResponse : byte {
    /// <summary>A canonical world definition revision.</summary>
    Definition = 1,

    /// <summary>One per-tick projection record.</summary>
    Snapshot = 2,

    /// <summary>A reservation verdict.</summary>
    Reservation = 3,

    /// <summary>A commit verdict.</summary>
    Commit = 4,

    /// <summary>An empty acknowledgement.</summary>
    Ack = 5,

    /// <summary>A named refusal and its narration.</summary>
    Refusal = 6,

    /// <summary>A forwarded submission's downstream completion.</summary>
    Completion = 7,

    /// <summary>The connection's authentication challenge nonce.</summary>
    Challenge = 8,

    /// <summary>A transfer's idempotent status byte.</summary>
    Status = 9,

    /// <summary>A committed traveler's route description.</summary>
    Route = 10,
    /// <summary>The accepted application authentication and destination authority namespace.</summary>
    Authenticated = 11,
    /// <summary>The observed owner or disclosure policy changed; reopen through the original credential.</summary>
    ProjectionInvalidated = 12,
    /// <summary>A presentation-tier recipient's projection delta: the members that changed, its state clocks' anchors
    /// among them, merged over the projection it holds.</summary>
    ProjectionDelta = 13,
    /// <summary>The canonical bytes of one authorized prototype body.</summary>
    Prototype = 14,
    /// <summary>Home's answers to a hop confirmation question.</summary>
    HopQueryReply = 15,
    /// <summary>Home's answers to a hop request.</summary>
    HopAnswer = 16,
    /// <summary>A destination's custody answer.</summary>
    CustodyReply = 17,
    /// <summary>Whether home recorded a hop's settlement and acknowledges the notice.</summary>
    HopSettledAck = 18,
    /// <summary>A stream's cut or end: its stamp and whether the stream ends, with no content
    /// (<see cref="WorldFederationCodec.EncodeCut"/>). A generation that opens with its whole document is cut by that
    /// <see cref="Definition"/> record itself; this record opens only a generation no document carries.</summary>
    Cut = 19,
    /// <summary>Body changes relative to an acknowledged snapshot in this stream generation.</summary>
    SnapshotDelta = 20,
    /// <summary>Changed creation and shade rows over the replica definition already held.</summary>
    PresentationRows = 21,
    /// <summary>The issuer's two bindings vouching for the client's key (<see cref="WorldFederationCodec.EncodeIssued"/>).</summary>
    Issued = 22,
    /// <summary>The end of a segment that served a stream another authority's process started
    /// (<see cref="WorldTravelerObservation.Continuation"/>): the traveler moved on from here, and the authority that
    /// asked serves the stream's next segment. It carries no body, is read by that authority and never reaches the
    /// stream's recipient.</summary>
    ProjectionMoved = 23,
    /// <summary>A world's machines as their inputs (<see cref="WorldMachineRelay"/>): an image a client starts its copy
    /// of them from, one authoritative tick's calls into them, or why none can be run.</summary>
    Machines = 24,
    /// <summary>What each screen of the presented world observes (<see cref="WorldSessionRelay"/>): whether the stream's
    /// own picture is the screen's session's, or why the recipient is not shown it.</summary>
    Sessions = 25,
}
/// <summary>The stable names a federation authority refuses under. A refusal frame's text always opens with one of
/// these, so a peer and a read-back can both count refusals by name rather than by sentence.</summary>
public enum WorldFederationRefusal : byte {
    /// <summary>This authority carries no federation credentials, so it denies federation outright.</summary>
    AuthenticationUnconfigured,
    /// <summary>The current projection does not authorize the requested prototype.</summary>
    PrototypeUndisclosed,

    /// <summary>The presented source authority and proof did not verify against the issued challenge.</summary>
    AuthenticationFailed,

    /// <summary>The frame's prefix, kind, or leaf bytes did not decode.</summary>
    FrameMalformed,

    /// <summary>The frame's kind is declared but not accepted in this position on this connection.</summary>
    RequestUnsupported,

    /// <summary>The leaf's carried source authority is not the one this connection authenticated as.</summary>
    SourceAuthorityMismatch,

    /// <summary>A frame that must carry no payload carried one.</summary>
    PayloadUnexpected,

    /// <summary>The destination refused the reservation.</summary>
    ReservationRefused,

    /// <summary>The credential names no committed transfer body at this authority.</summary>
    CredentialUnknown,

    /// <summary>The traveler has neither a live body here nor a committed onward route.</summary>
    RouteUnknown,

    /// <summary>The forwarded submission did not reach a typed result.</summary>
    SubmissionRefused,

    /// <summary>The intent update named no live or forwarded transfer body.</summary>
    IntentRefused,

    /// <summary>The persistent lane to this peer is not carrying traffic.</summary>
    LaneUnavailable,

    /// <summary>This authority runs no issuer, or its issuer refused the sign-in or the key's proof of possession.</summary>
    IssuanceRefused,

    /// <summary>This authority holds nothing of the asking session: the traveler it asks after was retired when its
    /// reconnect grace ran out, or the authority was restored to a recovery point. Terminal for the traveler; the
    /// session takes its seat back and enters again.</summary>
    SessionEnded,

    /// <summary>This authority admits the asking source and holds no credential for the traveler it names: the
    /// traveler was retired here, so no route through this authority reaches it. An authority that forwards the
    /// traveler here retires its own route and credential on this answer.</summary>
    TravelerUnknown,
}
/// <summary>
/// The one authority-to-authority codec. It carries the same frame grammar, bounded reader, and named refusal
/// vocabulary every other World wire surface uses (<see cref="WireFrame"/>, <see cref="WireReader"/>,
/// <see cref="WireRefusal"/>) — a federated peer is untrusted input like any other, so every decoder here is
/// bounded and Try-shaped and none of them throws on hostile bytes. Local colocation invokes the same server methods
/// directly; this codec is only the transport underneath that contract.
/// </summary>
public static partial class WorldFederationCodec {
    /// <summary>The federation dialect's name, the ASCII spelling <c>PUCKFEDN</c> read big-endian, distinct from
    /// <see cref="WorldProtocol.WireProtocolKey"/> so one listener can route both dialects off the first eight bytes. A
    /// dialer opens every federation connection by writing it through <see cref="HandshakeWireFormat.WriteHelloAsync"/>
    /// — that is the only hello; the challenge/authenticate exchange that follows rides ordinary frames. It names the
    /// dialect, not the build: the peer handshake beneath it has already refused a peer whose wire identity
    /// (<see cref="WorldWire.Identity"/>) differs.</summary>
    public const ulong WireKey = 0x5055434B4645444EUL;
    /// <summary>The hard ceiling on any framed federation payload, applied before a frame body is allocated. The
    /// per-kind caps below refuse the rest by name.</summary>
    public const int MaxFrameBytes = ((32 * 1024) * 1024);
    /// <summary>The hard cap on one authenticated proof block — sized for a wrapped claim plus a two-hop chain
    /// (<see cref="AttestationChainEnvelope"/> around three ecdsa-p256-sha256 attestations) with comfortable
    /// headroom, never for one HMAC tag.</summary>
    public const int MaxProofBytes = (32 * 1024);
    /// <summary>The length of a document leaf's header, in bytes: the tier byte, then the document version's 16
    /// activation bytes and 8 sequence bytes, both little-endian. The document's payload starts here.</summary>
    public const int DocumentHeaderBytes = 25;
    /// <summary>The bytes a projection delta leaf carries before its delta: a document leaf's header
    /// (<see cref="DocumentHeaderBytes"/>), then the authoritative tick and engine tick the delta stands at, each an
    /// 8-byte little-endian count.</summary>
    public const int ProjectionDeltaHeaderBytes = (DocumentHeaderBytes + 16);

    // An entity's continuity head byte holds its kind in the low bits and, in this flag, whether the 32-byte carried
    // motion follows the smoothing window. The writer sets the flag from the data it holds and the reader decides from
    // the same byte through CarriesPose, so the two cannot disagree about which records hold a carry.
    private const byte CarryFlag = 0x80;

    private static bool CarriesPose(byte head) => ((head & CarryFlag) != 0);
    private static EntityContinuityKind ContinuityKindOf(byte head) => ((EntityContinuityKind)(head & ~CarryFlag));
    private static byte ContinuityHead(EntityContinuity continuity) => ((byte)(((byte)continuity.Kind) | ((continuity.Carried is null) ? 0 : CarryFlag)));
    // A cell delta names a state cell image exactly when both its row and cell address a real cell; every other delta
    // (a lattice cell, a row observation, a physical-region count) rides on its address alone.
    private static bool CarriesCellImage(int row, int cell) => ((row >= 0) && (cell >= 0));

    // A snapshot's lattice runs: a flags byte (bit 0 a full image, bit 1 a catalog follows), the catalog when one does
    // (its count, then each address's region and field), and the runs (their count, then each run's field ordinal, cell
    // count and a dense flag, then its cells). A dense run spells each value as its zigzag difference from the value
    // before it in the run, the first from zero; a sparse run spells each cell as its gap after the cell before it (the
    // first as its index), followed by its value spelled the same way. Smooth fields therefore cost a byte or two a cell.
    // A document cell spells its row, position and raw value and an observation block's length at least.
    private const int DocumentCellBytes = (sizeof(int) + sizeof(int) + sizeof(long) + sizeof(int));
    private const byte FieldsFullFlag = 1;
    private const byte FieldsCatalogFlag = 2;

    private static void WriteFieldChanges(WireWriter writer, in WorldFieldChanges fields) {
        writer.WriteByte(value: (byte)((fields.Full ? FieldsFullFlag : 0) | ((fields.Catalog is not null) ? FieldsCatalogFlag : 0)));
        if (fields.Catalog is { } catalog) {
            writer.WriteVarCount(value: catalog.Count);
            foreach (var address in catalog.Addresses) {
                writer.WriteString(value: address.Region);
                writer.WriteString(value: address.Field);
            }
        }

        var cells = fields.Cells.Span;
        var values = fields.Values.Span;

        writer.WriteVarCount(value: fields.Runs.Length);
        foreach (ref readonly var run in fields.Runs.Span) {
            writer.WriteVarCount(value: run.Field);
            writer.WriteVarCount(value: run.Count);
            writer.WriteBoolean(value: run.Dense);

            var previousCell = -1;
            var previousValue = 0L;

            for (var index = 0; (index < run.Count); index++) {
                if (!run.Dense) {
                    var cell = cells[(run.CellStart + index)];

                    writer.WriteVarCount(value: (cell - previousCell - 1));
                    previousCell = cell;
                }
                var value = values[(run.ValueStart + index)];

                writer.WriteZigZag(value: unchecked(value - previousValue));
                previousValue = value;
            }
        }
    }
    private static WorldFieldChanges ReadFieldChanges(ref WireReader reader) {
        var flags = reader.ReadBits(count: 2, field: "snapshot field flags");
        WorldFieldCatalog? catalog = null;

        if ((flags & FieldsCatalogFlag) != 0) {
            // Every field is a state row, and each address spells two length-prefixed names.
            var count = reader.ReadVarCount(field: "snapshot field catalog", maximum: Math.Min(val1: StateCapacity.MaxRows, val2: (reader.Remaining / 4)));
            var addresses = new WorldFieldAddress[count];

            for (var ordinal = 0; (ordinal < count); ordinal++) {
                addresses[ordinal] = new WorldFieldAddress(Region: reader.ReadRequiredString(field: "snapshot field region"), Field: reader.ReadRequiredString(field: "snapshot field identity"));
            }
            catalog = new WorldFieldCatalog(addresses: addresses);
        }

        // Each run spells at least three bytes and each cell at least one, so neither count can pass what remains.
        var runCount = reader.ReadVarCount(field: "snapshot field runs", maximum: (reader.Remaining / 3));
        var runs = new WorldFieldRun[runCount];
        int[] cells = [];
        long[] values = [];
        var cellCount = 0;
        var valueCount = 0;

        for (var index = 0; (!reader.Failed && (index < runCount)); index++) {
            var field = reader.ReadVarCount(field: "snapshot field ordinal", maximum: (StateCapacity.MaxRows - 1));
            var count = reader.ReadVarCount(field: "snapshot field run cells", maximum: Math.Min(val1: WorldFieldCapacity.MaxCells, val2: reader.Remaining));
            var dense = reader.ReadBoolean();
            var previousCell = -1;
            var previousValue = 0L;

            if (reader.Failed) { break; }
            runs[index] = new WorldFieldRun(CellStart: (dense ? -1 : cellCount), Count: count, Field: field, ValueStart: valueCount);
            ArrayCapacity.EnsureLength(ref values, checked(valueCount + count));
            if (!dense) { ArrayCapacity.EnsureLength(ref cells, checked(cellCount + count)); }
            for (var at = 0; (!reader.Failed && (at < count)); at++) {
                if (!dense) {
                    var cell = ((long)previousCell + 1L + reader.ReadVarCount(field: "snapshot field cell", maximum: WorldFieldCapacity.MaxCells));

                    if (cell >= WorldFieldCapacity.MaxCells) { reader.Fail(detail: "snapshot field cell is outside its capacity", refusal: WireRefusal.PayloadMalformed); break; }
                    previousCell = (int)cell;
                    cells[cellCount++] = previousCell;
                }
                previousValue = unchecked(previousValue + reader.ReadZigZag());
                values[valueCount++] = previousValue;
            }
        }
        return reader.Failed
            ? default
            : new WorldFieldChanges(Catalog: catalog, Cells: cells.AsMemory(start: 0, length: cellCount), Full: ((flags & FieldsFullFlag) != 0), Runs: runs, Values: values.AsMemory(start: 0, length: valueCount));
    }
    private static bool Finish(ref WireReader reader, out WireFailure failure) => reader.TryFinish(failure: out failure);
    private static EntitySnapshot ReadEntity(ref WireReader reader, int ordinal) {
        var index = reader.ReadInt32();
        var position = reader.ReadFiniteVector(field: $"snapshot entity {ordinal} position");
        var orientation = reader.ReadFiniteQuaternion(field: $"snapshot entity {ordinal} orientation");
        var heading = reader.ReadSingle();
        var bodyColor = reader.ReadFiniteVector(field: $"snapshot entity {ordinal} body color");
        var active = reader.ReadBoolean();
        var kit = reader.ReadByte();
        var look = reader.ReadUInt16();
        var continuityHead = reader.ReadByte();
        var continuityKind = ContinuityKindOf(head: continuityHead);

        if (!Enum.IsDefined(value: continuityKind)) {
            reader.Fail(
                detail: $"snapshot entity {ordinal} continuity kind {((byte)continuityKind)} is not declared",
                refusal: WireRefusal.EnumValueUnknown
            );
        } else if ((continuityKind == EntityContinuityKind.Carry) && !CarriesPose(head: continuityHead)) {
            reader.Fail(
                detail: $"snapshot entity {ordinal} reports a carry continuity without its carried motion",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        var seconds = reader.ReadSingle();
        WorldPoseCarry? carried = (CarriesPose(head: continuityHead)
            ? new WorldPoseCarry(
                Rotation: reader.ReadFiniteQuaternion(field: $"snapshot entity {ordinal} carry rotation"),
                Translation: reader.ReadFiniteVector(field: $"snapshot entity {ordinal} carry translation"),
                Scale: reader.ReadSingle()
            )
            : null
        );

        if (
            (carried is { Scale: var carriedScale }) &&
            !(float.IsFinite(f: carriedScale) && (carriedScale > 0f))
        ) {
            reader.Fail(
                detail: $"snapshot entity {ordinal} carry scale {carriedScale} is not a positive finite multiplier",
                refusal: WireRefusal.PayloadMalformed
            );
        }
        var generation = reader.ReadInt32();
        var mount = reader.ReadInt32();

        // A body rides another body of the same table or nothing; an index outside it would be read as a slot.
        if ((mount < -1) || (mount >= WorldBodiesLimits.IndexLimit) || (mount == index)) {
            reader.Fail(
                detail: $"snapshot entity {ordinal} rides body {mount}, which is neither -1 nor another body's index",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        var placementId = reader.ReadNullableString(field: $"snapshot entity {ordinal} placement id");
        // Read wide and test wide: narrowing to the enum first would drop the very bits the admission test exists to
        // catch.
        var factBits = reader.ReadUInt32();

        if ((factBits & ~((uint)BodyFacts.All)) != 0U) {
            reader.Fail(
                detail: $"snapshot entity {ordinal} facts 0x{factBits:x8} carries bits outside the declared set",
                refusal: WireRefusal.EnumValueUnknown
            );
        }

        var facts = ((BodyFacts)((ushort)(factBits & ((uint)BodyFacts.All))));
        var stateCount = reader.ReadCount(
            field: $"snapshot entity {ordinal} body-state slot count",
            maximum: StateCapacity.MaxBodySlots,
            minimum: 0
        );
        var state = new long[(reader.Failed
            ? 0
            : stateCount)];

        for (var slot = 0; (slot < state.Length); slot++) {
            state[slot] = reader.ReadInt64();
        }

        var wearCount = reader.ReadCount(
            field: $"snapshot entity {ordinal} attachment case count",
            maximum: WorldLookAttachments.MaxChoices,
            minimum: 0
        );
        var wears = ((reader.Failed || (wearCount == 0)) ? [] : new short[wearCount]);

        for (var choice = 0; (choice < wears.Length); choice++) {
            wears[choice] = unchecked((short)reader.ReadUInt16());
            if (wears[choice] < -1) {
                reader.Fail(
                    detail: $"snapshot entity {ordinal} attachment choice {choice} names case {wears[choice]}, which is neither -1 nor a case index",
                    refusal: WireRefusal.PayloadMalformed
                );
            }
        }

        return new EntitySnapshot(
            index,
            position,
            orientation,
            bodyColor,
            active,
            kit,
            look,
            new EntityContinuity(
                Carried: carried,
                Kind: continuityKind,
                Seconds: seconds
            ),
            generation,
            placementId,
            heading,
            facts,
            state,
            mount,
            ((wears.Length == 0) ? default : wears)
        );
    }
    // A replica's document crosses as a manifest and is a delivery: assembled over the document its recipient holds,
    // every member read as untrusted input, the content it names by pin fetched before its rows are checked, and
    // validated as what a recipient presents.
    private static bool TryAssembleDefinition(ReadOnlySpan<byte> manifest, string field, out WorldDefinition? definition, out WireFailure failure, WorldProjectionHold? hold, Func<ContentPin, byte[]?>? fetch, ContentAddressedStore? content) {
        try {
            if (!((hold is not null)
                ? hold.TryHoldReplica(definition: out definition, manifest: manifest, reason: out var reason)
                : WorldDocumentManifest.TryAssemble(
                    basis: null,
                    definition: out definition,
                    held: assembled => WorldContentIndex.Fetch(definition: assembled, fetch: fetch, held: content),
                    manifest: manifest,
                    reason: out reason,
                    resolve: WorldDocumentManifest.Resolve(content: content, fetch: fetch)
                ))) {
                definition = null;
                failure = new WireFailure(
                    Refusal: WireRefusal.PayloadMalformed,
                    Detail: $"{field} does not assemble — {reason}"
                );

                return false;
            }
            failure = default;

            return true;
        } catch (Exception exception) when ((exception is JsonException or InvalidDataException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)) {
            definition = null;
            failure = new WireFailure(
                Refusal: WireRefusal.PayloadMalformed,
                Detail: $"{field} does not decode — {exception.Message.ReplaceLineEndings(replacementText: " ")}"
            );

            return false;
        }
    }
    private static bool TryReadReservationMember(ref WireReader reader, int ordinal, out WorldTransferReservationMember member, out WireFailure failure) {
        member = default;

        var preferred = reader.ReadInt32();
        var mobility = WorldMobilityIdentity.Read(reader: ref reader);

        if (
            !reader.Failed &&
            (string.IsNullOrWhiteSpace(value: mobility.Incarnation.Authority) || (mobility.Incarnation.Index < 0) || (mobility.Incarnation.Generation <= 0))
        ) {
            reader.Fail(
                detail: $"traveler {(ordinal + 1)} mobility incarnation is invalid",
                refusal: WireRefusal.PayloadMalformed
            );
        }
        if (
            !reader.Failed &&
            (string.IsNullOrWhiteSpace(value: mobility.DepartedFrom.Authority) || (mobility.DepartedFrom.Index < 0) || (mobility.DepartedFrom.Generation <= 0))
        ) {
            reader.Fail(
                detail: $"traveler {(ordinal + 1)} mobility departure slot is invalid",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        var source = WorldWireCodec.ReadIntentSource(reader: ref reader);
        var bodyColor = reader.ReadFiniteVector(field: $"traveler {(ordinal + 1)} body color");
        var identity = WorldIdentityProjectionWire.ReadOptional(reader: ref reader);
        var remoteHuman = reader.ReadBoolean();

        var (memberId, companion) = WorldWireLeaves.ReadMemberIdentity(reader: ref reader);

        if (reader.Failed) {
            failure = reader.Failure;

            return false;
        }

        member = new WorldTransferReservationMember(
            Companion: companion,
            MemberId: memberId,
            Principal: Principal.Console,
            PreferredSlot: preferred,
            Identity: identity,
            Source: source,
            BodyColor: bodyColor,
            Mobility: mobility,
            RemoteHuman: remoteHuman
        );
        failure = default;

        return true;
    }

    /// <summary>Encodes the challenge proof sent before every federation operation. Carries no claimed source
    /// namespace — the door derives that from the verified proof itself (<see cref="WorldAttestedAuthenticator"/>),
    /// never from anything the wire asserts.</summary>
    /// <param name="proof">The challenge proof.</param>
    /// <param name="challenge">The client's fresh nonce for the reciprocal destination proof.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeAuthentication(ReadOnlySpan<byte> proof, ReadOnlySpan<byte> challenge) {
        var writer = new WireWriter();

        writer.WriteBlock(value: challenge);
        writer.WriteBlock(value: proof);
        return writer.ToArray();
    }
    /// <summary>Encodes a cohort commit.</summary>
    /// <param name="sourceAuthority">The authenticated source namespace.</param>
    /// <param name="transferId">The transfer id.</param>
    /// <param name="members">The detached cohort.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="members"/> is <see langword="null"/>.</exception>
    public static byte[] EncodeCommit(string sourceAuthority, ulong transferId, IReadOnlyList<WorldTransferCommitMember> members) {
        ArgumentNullException.ThrowIfNull(argument: members);

        var writer = new WireWriter(capacity: 4096);

        WorldTransferKey.Write(writer: writer, value:new(SourceAuthority: sourceAuthority, TransferId: transferId));
        writer.WriteInt32(value: members.Count);

        foreach (var member in members) {
            WorldTransferCommitMember.Write(writer: writer, value: member);
        }

        return writer.ToArray();
    }
    /// <summary>Encodes a commit verdict: one status byte, then the detail.</summary>
    /// <param name="status">The destination's verdict: <see cref="WorldTransferStatus.Committed"/>,
    /// <see cref="WorldTransferStatus.Uncertain"/>, <see cref="WorldTransferStatus.Ended"/>, or
    /// <see cref="WorldTransferStatus.Missing"/> for a refusal.</param>
    /// <param name="reason">The refusal or uncertainty narration; empty on a commit.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is
    /// <see cref="WorldTransferStatus.Reserved"/> or undeclared, which no commit answers.</exception>
    public static byte[] EncodeCommitReply(WorldTransferStatus status, string reason) {
        if (!IsCommitVerdict(status: status)) {
            throw new ArgumentOutOfRangeException(
                actualValue: status,
                message: "a commit answers Committed, Uncertain, Ended, or Missing",
                paramName: nameof(status)
            );
        }
        var writer = new WireWriter();

        writer.WriteByte(value: ((byte)status));
        writer.WriteString(value: reason);

        return writer.ToArray();
    }
    /// <summary>Encodes what <paramref name="tier"/> authorizes a peer to receive of the authority's document: a
    /// <c>puck.world.projection.v1</c> document at <see cref="WorldDisclosureTier.Presentation"/>, the definition
    /// verbatim at <see cref="WorldDisclosureTier.Replica"/>. The leading byte is the tier, so a receiver names what
    /// it was handed rather than inferring it from the content; the document's version follows it, 16 activation bytes
    /// and an 8-byte sequence, both little-endian.</summary>
    /// <param name="definition">The authority's live document.</param>
    /// <param name="version">The version of <paramref name="definition"/>, or <see langword="default"/> for a document
    /// that is not a delivery (a reservation's preview), which a receiver holds as a placeholder.</param>
    /// <param name="tier">The tier the admission door decided for this peer.</param>
    /// <param name="authority">The composing authority's addressable namespace.</param>
    /// <param name="revision">The document revision this composition names.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tier"/> is
    /// <see cref="WorldDisclosureTier.Frames"/>, which carries no document at all.</exception>
    /// <param name="arena">The live store, or null at an export boundary for a detached document.</param>
    /// <param name="recipient">The authenticated recipient, or null for public observation.</param>
    /// <param name="time">The authoritative tick the composition stands at, which a projection's state clocks are
    /// anchored at.</param>
    public static byte[] EncodeDocument(WorldDefinition definition, WorldDocumentVersion version, WorldDisclosureTier tier, string authority, int revision, in ArenaTime time, Principal? recipient = null, StateArena? arena = null) {
        // The document being encoded is whatever the caller holds — a traveller's destination world as often as
        // this authority's own — so its store is loaded here through the one import door rather than borrowed from
        // a server that may not own it.
        if (arena is null) { WorldStateReader.TryBoundArena(arena: out arena, definition: definition); }
        if ((arena is null) && !StateArena.TryCreate(
            arena: out arena,
            catalog: definition.StateCatalog,
            options: null,
            reason: out var reason,
            section: definition.StateRaw,
            time: in time
        )) {
            throw new InvalidOperationException(message: $"the document's state section does not load into a store: {reason}");
        }

        var payload = ((WorldProjection.Compose(
            arena: arena,
            authority: authority,
            definition: definition,
            recipient: recipient,
            revision: revision,
            tier: tier,
            time: in time
        ) is { } projection)
            ? WorldProjection.SerializeCompact(projection: projection)
            : ((tier == WorldDisclosureTier.Replica)
                ? WorldDocumentManifest.Encode(definition: WorldStateDisclosure.Disclose(definition, arena!, recipient).Definition, source: null)
                : throw new ArgumentOutOfRangeException(
                    paramName: nameof(tier),
                    actualValue: tier,
                    message: "a frames-tier peer receives no document"
                )
        ));

        return DocumentLeaf(
            payload: payload,
            tier: tier,
            version: version
        );
    }
    /// <summary>The bytes a stream stamp occupies at the head of a stamped observation record: the stream's identity, its
    /// generation and the record's ordinal, each eight bytes little-endian.</summary>
    public const int StreamStampBytes = 24;

    /// <summary>Frames an observation record's body behind its stream stamp: a definition, projection delta or snapshot
    /// record crosses as <see cref="StreamStampBytes"/> of stamp and then the body its own leaf encodes.</summary>
    /// <param name="stream">The record's stamp.</param>
    /// <param name="body">The record's encoded body.</param>
    /// <returns>The stamped record.</returns>
    public static byte[] Stamped(in WorldStreamStamp stream, ReadOnlySpan<byte> body) {
        var bytes = new byte[(StreamStampBytes + body.Length)];

        WriteStamp(destination: bytes, stream: in stream);
        body.CopyTo(destination: bytes.AsSpan(start: StreamStampBytes));

        return bytes;
    }
    /// <summary>Reads a stamped observation record's stamp and the body behind it.</summary>
    /// <param name="record">The stamped record.</param>
    /// <param name="stream">The record's stamp on success.</param>
    /// <param name="body">The body behind the stamp on success.</param>
    /// <param name="failure">The named refusal when the record is too short to carry a stamp or its stamp is not one a
    /// cursor issues.</param>
    /// <param name="issuedOnly">Whether only a stamp a cursor issues is accepted, as on the wire; a report rendering a
    /// recorded transcript, which can hold the unspanned fan-out's records, reads any stamp.</param>
    /// <returns><see langword="true"/> when the record carries a stamp, one a cursor could have issued when
    /// <paramref name="issuedOnly"/> is set.</returns>
    public static bool TryReadStamped(ReadOnlySpan<byte> record, out WorldStreamStamp stream, out ReadOnlySpan<byte> body, out WireFailure failure, bool issuedOnly = true) {
        if (record.Length < StreamStampBytes) {
            stream = default;
            body = default;
            failure = new WireFailure(Detail: "an observation record carries no stream stamp", Refusal: WireRefusal.PayloadTruncated);

            return false;
        }
        stream = ReadStamp(source: record);
        body = record[StreamStampBytes..];
        if (issuedOnly && !IsIssued(stream: in stream)) {
            failure = new WireFailure(Detail: "an observation record's stream stamp is not one a cursor issues", Refusal: WireRefusal.PayloadMalformed);

            return false;
        }
        failure = default;

        return true;
    }
    // Whether a stamp read from the wire is one a delivery cursor issues: every observation stream is spanned (the
    // unspanned fan-out never leaves its process), its generation counts up from zero and its ordinals from one.
    private static bool IsIssued(in WorldStreamStamp stream) => stream.IsSpanned && (stream.Generation >= 0L) && (stream.Ordinal > 0L);
    /// <summary>Encodes a stream's cut or end: its stamp, then one byte that is one when the stream ends.</summary>
    /// <param name="stream">The record's stamp.</param>
    /// <param name="terminal">Whether the stream ends.</param>
    /// <returns>The encoded record.</returns>
    public static byte[] EncodeCut(in WorldStreamStamp stream, bool terminal) {
        var bytes = new byte[(StreamStampBytes + 1)];

        WriteStamp(destination: bytes, stream: in stream);
        bytes[StreamStampBytes] = (terminal ? (byte)1 : (byte)0);

        return bytes;
    }
    /// <summary>Decodes a stream's cut or end.</summary>
    /// <param name="body">The record bytes.</param>
    /// <param name="stream">The record's stamp on success.</param>
    /// <param name="terminal">Whether the stream ends, on success.</param>
    /// <returns><see langword="true"/> when the record is exactly a spanned stamp a cursor could have issued and a
    /// terminal byte of zero or one.</returns>
    public static bool TryDecodeCut(ReadOnlySpan<byte> body, out WorldStreamStamp stream, out bool terminal) {
        if ((body.Length != (StreamStampBytes + 1)) || (body[StreamStampBytes] > 1) || !IsIssued(stream: ReadStamp(source: body))) {
            stream = default;
            terminal = false;

            return false;
        }
        stream = ReadStamp(source: body);
        terminal = (body[StreamStampBytes] == 1);

        return true;
    }
    private static void WriteStamp(Span<byte> destination, in WorldStreamStamp stream) {
        BinaryPrimitives.WriteUInt64LittleEndian(destination: destination, value: stream.Stream);
        BinaryPrimitives.WriteInt64LittleEndian(destination: destination[8..], value: stream.Generation);
        BinaryPrimitives.WriteInt64LittleEndian(destination: destination[16..], value: stream.Ordinal);
    }
    private static WorldStreamStamp ReadStamp(ReadOnlySpan<byte> source) => new(
        Generation: BinaryPrimitives.ReadInt64LittleEndian(source: source[8..]),
        Ordinal: BinaryPrimitives.ReadInt64LittleEndian(source: source[16..]),
        Stream: BinaryPrimitives.ReadUInt64LittleEndian(source: source)
    );
    /// <summary>Frames an already serialized document payload as a document leaf: the tier byte, the version, then the
    /// payload (<see cref="DocumentHeaderBytes"/>).</summary>
    /// <param name="payload">The serialized document or projection.</param>
    /// <param name="tier">The tier the payload was composed at.</param>
    /// <param name="version">The version of the document the payload carries.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] DocumentLeaf(ReadOnlySpan<byte> payload, WorldDisclosureTier tier, WorldDocumentVersion version) {
        var bytes = new byte[(payload.Length + DocumentHeaderBytes)];

        bytes[0] = ((byte)tier);
        _ = version.Activation.TryWriteBytes(
            bigEndian: false,
            bytesWritten: out _,
            destination: bytes.AsSpan(
                length: 16,
                start: 1
            )
        );
        BinaryPrimitives.WriteInt64LittleEndian(
            destination: bytes.AsSpan(start: 17),
            value: version.Sequence
        );
        payload.CopyTo(destination: bytes.AsSpan(start: DocumentHeaderBytes));

        return bytes;
    }

    internal static bool TryDecodePresentationRows(ReadOnlySpan<byte> body, WorldDefinition held,
        out WorldPresentationRows? rows, out WorldDefinition? definition, out WorldDocumentVersion version) {
        rows = null;
        definition = null;
        version = default;
        if (body.Length < DocumentHeaderBytes || body.Length > WireLimits.MaxDocumentBytes ||
            body[0] != (byte)WorldDisclosureTier.Replica ||
            !WorldPresentationRows.TryDeserialize(body[DocumentHeaderBytes..], out var patch) ||
            !patch.TryApply(held, out var candidate)) { return false; }
        version = ReadDocumentVersion(body);
        if (!version.IsDelivered || version.Sequence < 0) { return false; }
        var creations = patch.Creations;
        for (var index = 0; index < creations.Length; index++) {
            var row = creations[index];
            if (!WorldStateDocumentValues.TryResolveGraph(candidate, row.Row, out var resolved, out _)) { return false; }
            creations[index] = row with { Row = resolved };
        }
        if (!patch.TryApply(held, out definition)) { return false; }
        rows = patch;
        return true;
    }
    private static WorldDocumentVersion ReadDocumentVersion(ReadOnlySpan<byte> body) => new(
        Activation: new Guid(body.Slice(1, 16), bigEndian: false),
        Sequence: BinaryPrimitives.ReadInt64LittleEndian(body[17..]));
    /// <summary>Frames a presentation-tier recipient's projection delta: a document leaf's header naming the version the
    /// delta brings the recipient to, the authoritative tick and engine tick it stands at, then the delta
    /// (<see cref="ProjectionDeltaHeaderBytes"/>).</summary>
    /// <param name="delta">The serialized delta.</param>
    /// <param name="version">The version of the document the delta's projection was composed from.</param>
    /// <param name="tick">The authoritative simulation tick.</param>
    /// <param name="engineTick">The engine tick that simulation tick stands at.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeProjectionDelta(ReadOnlySpan<byte> delta, WorldDocumentVersion version, ulong tick, ulong engineTick) {
        var header = DocumentLeaf(
            payload: [],
            tier: WorldDisclosureTier.Presentation,
            version: version
        );
        var bytes = new byte[(delta.Length + ProjectionDeltaHeaderBytes)];

        header.CopyTo(array: bytes, index: 0);
        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes.AsSpan(start: DocumentHeaderBytes),
            value: tick
        );
        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes.AsSpan(start: (DocumentHeaderBytes + 8)),
            value: engineTick
        );
        delta.CopyTo(destination: bytes.AsSpan(start: ProjectionDeltaHeaderBytes));

        return bytes;
    }
    /// <summary>Decodes a projection delta leaf and merges its delta over the projection the recipient holds.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="hold">The recipient's hold.</param>
    /// <param name="definition">The definition hydrated from the merged projection on success.</param>
    /// <param name="version">The version the leaf names.</param>
    /// <param name="stamp">The tick and engine tick the delta stands at; every row moved unless the delta changes the
    /// timeline alone, since a projection's rows are not the authority's.</param>
    /// <param name="valuesOnly">Whether the delta changes values alone, so the recipient takes it as a state
    /// delivery.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded and merged; the hold is unchanged otherwise.</returns>
    public static bool TryDecodeProjectionDelta(ReadOnlySpan<byte> body, WorldProjectionHold hold, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? definition, out WorldDocumentVersion version, out WorldStateStamp stamp, out bool valuesOnly, out WireFailure failure) {
        ArgumentNullException.ThrowIfNull(argument: hold);

        definition = null;
        version = default;
        stamp = default;
        valuesOnly = false;

        if (body.Length < ProjectionDeltaHeaderBytes) {
            failure = new WireFailure(
                Detail: "a projection delta leaf carries no header",
                Refusal: WireRefusal.PayloadTruncated
            );

            return false;
        }

        if (body.Length > (WireLimits.MaxDocumentBytes + ProjectionDeltaHeaderBytes)) {
            failure = new WireFailure(
                Detail: $"projection delta is {body.Length} bytes; cap is {(WireLimits.MaxDocumentBytes + ProjectionDeltaHeaderBytes)}",
                Refusal: WireRefusal.PayloadTooLarge
            );

            return false;
        }

        if (((WorldDisclosureTier)body[0]) != WorldDisclosureTier.Presentation) {
            failure = new WireFailure(
                Detail: $"a projection delta names tier {body[0]}; only a presentation-tier projection travels as deltas",
                Refusal: WireRefusal.PayloadMalformed
            );

            return false;
        }

        version = ReadDocumentVersion(body);

        if (!version.IsDelivered || (version.Sequence < 0L)) {
            failure = new WireFailure(
                Detail: $"projection delta version {version.Activation}/{version.Sequence} is no delivery",
                Refusal: WireRefusal.PayloadMalformed
            );
            version = default;

            return false;
        }

        var tick = BinaryPrimitives.ReadUInt64LittleEndian(source: body[DocumentHeaderBytes..]);
        var engineTick = BinaryPrimitives.ReadUInt64LittleEndian(source: body[(DocumentHeaderBytes + 8)..]);

        if (!hold.TryApply(
            definition: out definition,
            reason: out var reason,
            timelineOnly: out var timelineOnly,
            utf8Json: body[ProjectionDeltaHeaderBytes..],
            valuesOnly: out valuesOnly
        )) {
            failure = new WireFailure(
                Detail: reason,
                Refusal: WireRefusal.PayloadMalformed
            );

            return false;
        }

        stamp = new WorldStateStamp(
            EngineTick: engineTick,
            Everything: !timelineOnly,
            MovedRows: default,
            Tick: tick
        );
        failure = default;

        return true;
    }
    /// <summary>Encodes a transferred body's per-tick intent with its lease credential.</summary>
    /// <param name="sourceAuthority">The authenticated source namespace.</param>
    /// <param name="mobility">The traveler credential.</param>
    /// <param name="submission">The intent image.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeIntent(string sourceAuthority, in WorldMobilityIdentity mobility, in IntentSubmission submission) {
        if ((submission.InputOwner is { } owner) && (owner != submission.Principal)) {
            throw new ArgumentException(message: "a local controller session cannot cross an authority; admit its producer at the destination", paramName: nameof(submission));
        }
        var writer = new WireWriter(capacity: 1024);

        WriteCredential(mobility: in mobility, sourceAuthority: sourceAuthority, writer: writer);
        writer.WriteUInt64(value: submission.Tick);
        writer.WriteUInt64(value: submission.TickSpace);
        writer.WriteInt32(value: submission.MeasuredHoldTicks);

        WorldWireCodec.WriteIntent(
            intent: submission.Intent,
            writer: writer
        );
        if (!WorldWireCodec.TryWriteInputBatch(writer, submission.Input)) { throw new ArgumentException(message: "invalid timed input batch", paramName: nameof(submission)); }

        return writer.ToArray();
    }
    /// <summary>Encodes a reservation including each traveler's identity projection
    /// (<see cref="WorldIdentityProjectionWire"/>), never the owned-world document behind it. The leaf carries no
    /// admission field, so <see cref="WorldTransferReservationRequest.PeerAdmission"/> never reaches the wire.</summary>
    /// <param name="request">The reservation request.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A traveler carries no mobility identity.</exception>
    public static byte[] EncodeReservation(WorldTransferReservationRequest request) {
        ArgumentNullException.ThrowIfNull(argument: request);

        var writer = new WireWriter(capacity: 8192);

        writer.WriteUInt64(value: request.TransferId);
        writer.WriteString(value: request.SourceAuthority);
        writer.WriteInt32(value: request.SourceRateHz);
        writer.WriteUInt64(value: request.SourceTick);
        writer.WriteUInt64(value: request.DeadlineSourceTick);
        writer.WriteString(value: request.Border);
        writer.WriteBoolean(value: request.BorderCapacity.HasValue);

        if (request.BorderCapacity is { } capacity) {
            writer.WriteInt32(value: capacity);
        }

        writer.WriteBoolean(value: request.PartyAllOrNothing);
        writer.WriteUInt64(value: request.SourceFloor);
        writer.WriteNullableString(value: request.Counterpart);
        writer.WriteBoolean(value: request.ReturnsToOrigin);
        writer.WriteInt32(value: request.Members.Count);

        foreach (var member in request.Members) {
            writer.WriteInt32(value: member.PreferredSlot);

            if (member.Mobility is not { } mobility) {
                throw new InvalidOperationException(message: "federated reservation traveler has no mobility identity");
            }

            WorldMobilityIdentity.Write(
                value: mobility,
                writer: writer
            );
            WorldWireCodec.WriteIntentSource(
                writer: writer,
                source: member.Source
            );
            writer.WriteVector(value: member.BodyColor);
            WorldIdentityProjectionWire.WriteOptional(
                projection: member.Identity,
                writer: writer
            );
            writer.WriteBoolean(value: member.RemoteHuman);
            WorldWireLeaves.WriteMemberIdentity(
                companion: member.Companion,
                memberId: member.MemberId,
                writer: writer
            );
        }

        return writer.ToArray();
    }
    /// <summary>Encodes a reservation verdict. It carries no document: a mapped arrival's door is answered as its frame
    /// (<see cref="WorldTransferReservationReply.CounterpartFrame"/>), and the destination's own document reaches a
    /// recipient only through its observation stream, where disclosure is applied.</summary>
    /// <param name="reply">The verdict.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is <see langword="null"/>.</exception>
    public static byte[] EncodeReservationReply(WorldTransferReservationReply reply) {
        ArgumentNullException.ThrowIfNull(argument: reply);

        var writer = new WireWriter(capacity: 4096);

        writer.WriteBoolean(value: reply.Accepted);
        writer.WriteString(value: reply.Reason);
        writer.WriteBoolean(value: reply.Transient);
        writer.WriteUInt64(value: reply.DeadlineDestinationTick);
        writer.WriteInt32(value: reply.BodyIndices.Count);

        foreach (var slot in reply.BodyIndices) {
            writer.WriteInt32(value: slot);
        }
        writer.WriteOptionalClass(
            value: reply.AcceptedMembers,
            writeValue: static (w, ids) => w.WriteArray(
                items: ids,
                writeItem: static (i, id) => i.WriteInt32(value: id)
            )
        );
        writer.WriteArray(
            items: reply.Refusals,
            writeItem: static (w, refusal) => {
                w.WriteInt32(value: refusal.MemberId);
                w.WriteByte(value: ((byte)refusal.Reason));
                w.WriteString(value: refusal.Detail);
            }
        );
        writer.WriteOptional(
            value: reply.CounterpartFrame,
            writeValue: static (w, frame) => WorldFaceFrame.Write(writer: w, value: frame)
        );

        return writer.ToArray();
    }
    /// <summary>Encodes the final observable authority epoch for one traveler. It names the version of the document
    /// the route was composed against and carries no document: the document reaches the traveler through its
    /// observation stream alone, where disclosure is applied.</summary>
    /// <param name="route">The route description.</param>
    /// <param name="tier">The tier the admission door decided for the asking peer.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeRoute(in WorldAuthorityRouteDescription route, WorldDisclosureTier tier) {
        var writer = new WireWriter(capacity: 4096);

        writer.WriteString(value: route.Endpoint);
        WorldEntityAddress.Write(
            writer: writer,
            value: route.Entity
        );
        writer.WriteUInt64(value: route.Tick);
        writer.WriteFixedVector(value: route.Position);
        writer.WriteFixedQuaternion(value: route.Orientation);
        writer.WriteVector(value: route.BodyColor);
        writer.WriteByte(value: route.Kit);
        writer.WriteUInt16(value: route.Look);
        writer.WriteFixed(value: route.TravelTurn);
        writer.WriteNullableString(value: route.PlacementId);
        writer.WriteBlock(value: DocumentLeaf(payload: [], tier: tier, version: route.Version));

        return writer.ToArray();
    }
    // The credential every routed leaf opens with: the source namespace that handed the traveler on, then the traveler.
    private static void WriteCredential(WireWriter writer, string sourceAuthority, in WorldMobilityIdentity mobility) {
        writer.WriteString(value: sourceAuthority);
        WorldMobilityIdentity.Write(
            value: mobility,
            writer: writer
        );
    }
    private static void ReadCredential(ref WireReader reader, string field, out string sourceAuthority, out WorldMobilityIdentity mobility) {
        sourceAuthority = reader.ReadRequiredString(field: field);
        mobility = WorldMobilityIdentity.Read(reader: ref reader);
    }
    /// <summary>Encodes a committed-transfer credential without a gameplay payload.</summary>
    /// <param name="sourceAuthority">The authenticated source namespace.</param>
    /// <param name="mobility">The traveler's incarnation and committed epoch.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeRouteCredential(string sourceAuthority, in WorldMobilityIdentity mobility) {
        var writer = new WireWriter();

        WriteCredential(mobility: in mobility, sourceAuthority: sourceAuthority, writer: writer);

        return writer.ToArray();
    }
    /// <summary>Encodes whether a handed-on traveler's source still attends to it.</summary>
    /// <param name="sourceAuthority">The authenticated source namespace.</param>
    /// <param name="mobility">The traveler's incarnation and committed epoch.</param>
    /// <param name="present">Whether the source attends to the traveler.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodePresence(string sourceAuthority, in WorldMobilityIdentity mobility, bool present) {
        var writer = new WireWriter();

        WriteCredential(mobility: in mobility, sourceAuthority: sourceAuthority, writer: writer);
        writer.WriteBoolean(value: present);

        return writer.ToArray();
    }
    /// <summary>Encodes one per-tick projection record.</summary>
    /// <param name="snapshot">The snapshot.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeSnapshot(in WorldSnapshot snapshot) {
        var writer = WriteWholeSnapshot(snapshot: in snapshot);

        ThrowIfOverCap(kind: WorldFederationResponse.Snapshot, length: (StreamStampBytes + writer.WrittenMemory.Length));
        return writer.ToArray();
    }
    private static WireWriter WriteWholeSnapshot(in WorldSnapshot snapshot) {
        var writer = new WireWriter(capacity: (256 + (snapshot.Entries.Length * 64)));

        WriteSnapshotHeader(writer, snapshot, snapshot.Entries.Length);
        foreach (ref readonly var entry in snapshot.Entries.Span) { WriteEntity(writer, entry); }
        WriteSnapshotTail(writer, snapshot);

        return writer;
    }
    /// <summary>Digests one tick's whole image as the wire writes it: the authority seals a snapshot it sends with the
    /// digest of the image it composed (<see cref="WorldSnapshot.Check"/>), and the receiver, once it has rebuilt the whole
    /// image from the changes the record carried, digests what it holds and compares. The same writer encodes both
    /// images, so a member the wire does not carry is absent from both.</summary>
    /// <param name="snapshot">The whole tick image.</param>
    /// <returns>A non-zero digest of the image, which does not depend on <see cref="WorldSnapshot.Check"/>.</returns>
    public static ulong SnapshotDigest(in WorldSnapshot snapshot) =>
        (Puck.Maths.ProbeHash.Compute(values: WriteWholeSnapshot(snapshot: (snapshot with { Check = 0UL })).WrittenMemory.Span) | 1UL);
    /// <summary>Reports whether a response record of <paramref name="length"/> bytes is within the cap its receiver
    /// holds it to (<see cref="MaxResponseBytes"/>), so an encoder refuses what a decoder would.</summary>
    /// <param name="kind">The response kind.</param>
    /// <param name="length">The record's body bytes, its stream stamp included.</param>
    /// <returns><see langword="true"/> when the receiver admits the record.</returns>
    public static bool WithinResponseCap(WorldFederationResponse kind, long length) => (length <= MaxResponseBytes(kind: kind));
    private static void ThrowIfOverCap(WorldFederationResponse kind, long length) {
        if (!WithinResponseCap(kind: kind, length: length)) {
            throw new ArgumentException(message: $"{kind} record is {length} bytes; the receiver's cap is {MaxResponseBytes(kind: kind)}");
        }
    }

    internal static void WriteSnapshotHeader(WireWriter writer, in WorldSnapshot snapshot, int count) {
        writer.WriteUInt64(value: snapshot.Tick);
        writer.WriteInt32(value: snapshot.Revision);
        writer.WriteUInt64(value: snapshot.StepTicks);
        writer.WriteString(value: snapshot.Authority);
        writer.WriteInt32(value: count);
    }

    internal static void WriteEntity(WireWriter writer, in EntitySnapshot entry) {
        writer.WriteInt32(value: entry.Index);
        writer.WriteVector(value: entry.Position);
        writer.WriteQuaternion(value: entry.Orientation);
        writer.WriteSingle(value: entry.Heading);
        writer.WriteVector(value: entry.BodyColor);
        writer.WriteBoolean(value: entry.Active);
        writer.WriteByte(value: entry.Kit);
        writer.WriteUInt16(value: entry.Look);
        var continuityHead = ContinuityHead(continuity: entry.Continuity);

        writer.WriteByte(value: continuityHead);
        writer.WriteSingle(value: entry.Continuity.Seconds);
        if (CarriesPose(head: continuityHead)) {
            var carried = entry.Continuity.Carried!.Value;

            writer.WriteQuaternion(value: carried.Rotation);
            writer.WriteVector(value: carried.Translation);
            writer.WriteSingle(value: carried.Scale);
        }
        writer.WriteInt32(value: entry.Generation);
        writer.WriteInt32(value: entry.Mount);
        writer.WriteNullableString(value: entry.PlacementId);
        writer.WriteUInt32(value: ((uint)entry.Facts));
        writer.WriteInt32(value: entry.State.Length);

        foreach (var value in entry.State.Span) {
            writer.WriteInt64(value: value);
        }
        writer.WriteInt32(value: entry.Wears.Length);
        foreach (var worn in entry.Wears.Span) {
            writer.WriteUInt16(value: unchecked((ushort)worn));
        }
    }

    internal static void WriteSnapshotTail(WireWriter writer, in WorldSnapshot snapshot) {
        WriteFieldChanges(writer: writer, fields: snapshot.Fields);
        writer.WriteInt32(value: snapshot.DocumentCells.Length);

        foreach (var delta in snapshot.DocumentCells.Span) {
            writer.WriteInt32(value: delta.Row);
            writer.WriteInt32(value: delta.Cell);
            writer.WriteInt64(value: delta.Raw);
            writer.WriteBlock(value: ((delta.Observation is { } observation)
                ? JsonSerializer.SerializeToUtf8Bytes(new[] { observation }, WorldJsonContext.Default.WorldObservedRowArray) : []));
            if (CarriesCellImage(row: delta.Row, cell: delta.Cell)) {
                writer.WriteString(value: delta.Image.Key.Value);
                var value = delta.Image.Value;

                writer.WriteByte(value: ((byte)value.Kind));
                if (value.Kind == CellKind.Text) { writer.WriteString(value: value.AsText); } else if (value.Kind == CellKind.Vector) {
                    writer.WriteInt32(value: value.AsVector.Length);
                    foreach (var component in value.AsVector.Span) { writer.WriteByte(value: unchecked((byte)component)); }
                } else { writer.WriteInt64(value: value.Raw); }
                writer.WriteByte(value: ((byte)delta.Image.Behavior));
                writer.WriteBoolean(value: (delta.Image.Clock is not null));
                if (delta.Image.Clock is { } clock) {
                    writer.WriteInt64(value: clock.EpochTick); writer.WriteInt64(value: clock.EpochEngineTick);
                    writer.WriteInt64(value: clock.Y0); writer.WriteInt64(value: clock.V0); writer.WriteInt64(value: clock.SubstepTicks);
                }
            }
        }

        writer.WriteUInt64(value: snapshot.EngineTick);
        writer.WriteInt32(value: snapshot.SolidScales.Length);
        foreach (var size in snapshot.SolidScales.Span) { writer.WriteString(value: size.Placement); writer.WriteInt64(value: size.Scale.Value); }
        if (!WorldWireCodec.TryWriteInputPublications(writer, snapshot.Inputs.Span)) { throw new ArgumentException(message: "snapshot input publication exceeds wire bounds", paramName: nameof(snapshot)); }
        if (!WorldWireCodec.TryWriteInputAnswers(writer, snapshot.InputAnswers.Span)) { throw new ArgumentException(message: "snapshot input answers exceed wire bounds", paramName: nameof(snapshot)); }
        if (!WorldWireCodec.TryWriteOwnBodies(writer, snapshot.OwnBodies.Span)) { throw new ArgumentException(message: "snapshot own bodies exceed wire bounds", paramName: nameof(snapshot)); }
        ArgumentOutOfRangeException.ThrowIfGreaterThan(snapshot.Cues.Length, WorldRuleCapacity.MaxDeliveredCues);
        writer.WriteInt32(value: snapshot.Nets.Length);
        foreach (var node in snapshot.Nets.Span) { writer.WriteString(value: node.Placement); writer.WriteInt32(value: node.Node); writer.WriteFixedVector(value: node.Offset); }
        writer.WriteByte(snapshot.MusicBoundary);
        writer.WriteByte(snapshot.MusicSenses);
        writer.WriteInt32(snapshot.Cues.Length);
        foreach (ref readonly var cue in snapshot.Cues.Span) {
            writer.WriteString(cue.Name);
            writer.WriteNullableString(cue.Payload);
            writer.WriteBoolean(cue.Argument.HasValue);
            if (cue.Argument is { } argument) { writer.WriteInt64(argument); }
            writer.WriteInt32(cue.Body ?? -1);
            writer.WriteInt32(cue.Generation);
        }
        writer.WriteUInt64(value: snapshot.Check);
    }
    /// <summary>Encodes one forwarded submission frame behind its traveler credential.</summary>
    /// <param name="sourceAuthority">The authenticated source namespace.</param>
    /// <param name="mobility">The traveler credential.</param>
    /// <param name="frame">The canonical <see cref="Puck.World.Protocol.WorldFrameCodec"/> frame.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeSubmission(string sourceAuthority, in WorldMobilityIdentity mobility, ReadOnlySpan<byte> frame) {
        var writer = new WireWriter(capacity: (frame.Length + 256));

        WriteCredential(mobility: in mobility, sourceAuthority: sourceAuthority, writer: writer);
        writer.WriteBytes(value: frame);

        return writer.ToArray();
    }
    /// <summary>Encodes a transfer key.</summary>
    /// <param name="sourceAuthority">The authenticated source namespace.</param>
    /// <param name="transferId">The transfer id inside that namespace.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeTransferKey(string sourceAuthority, ulong transferId) {
        var writer = new WireWriter();

        WorldTransferKey.Write(writer: writer, value:new(SourceAuthority: sourceAuthority, TransferId: transferId));

        return writer.ToArray();
    }
    /// <summary>Returns the hard body cap for a declared request kind.</summary>
    /// <param name="kind">The request kind.</param>
    /// <returns>The maximum body bytes accepted.</returns>
    public static int MaxRequestBytes(WorldFederationRequest kind) => kind switch {
        WorldFederationRequest.Prototype => (5 * WireLimits.MaxStringBytes),
        WorldFederationRequest.Observe => 0,
        WorldFederationRequest.IntentStream => 0,
        WorldFederationRequest.IntentStreamHandoff => 0,
        WorldFederationRequest.Authenticate => ((MaxProofBytes + MaxChallengeBytes) + (2 * sizeof(int))),
        WorldFederationRequest.Issue => (((MaxProofBytes + AttestationResourceLimits.SubjectPublicKeyInfoBytes) + AttestationResourceLimits.SignatureBytes) + (3 * sizeof(int))),
        WorldFederationRequest.Abort => (2 * WireLimits.MaxStringBytes),
        WorldFederationRequest.Status => (2 * WireLimits.MaxStringBytes),
        WorldFederationRequest.HopQuery => MaxFrameBytes,
        WorldFederationRequest.HopRequest => MaxFrameBytes,
        WorldFederationRequest.CustodyQuery => (4 * WireLimits.MaxStringBytes),
        WorldFederationRequest.HopSettled => (4 * WireLimits.MaxStringBytes),
        WorldFederationRequest.AcknowledgeTransfer => (2 * WireLimits.MaxStringBytes),
        WorldFederationRequest.Route => (4 * WireLimits.MaxStringBytes),
        WorldFederationRequest.Presence => (4 * WireLimits.MaxStringBytes),
        WorldFederationRequest.Retire => (4 * WireLimits.MaxStringBytes),
        WorldFederationRequest.ObserveTraveler => (4 * WireLimits.MaxStringBytes),
        WorldFederationRequest.Intent => (64 * 1024),
        WorldFederationRequest.Submission => (WireLimits.MaxDocumentBytes + (64 * 1024)),
        WorldFederationRequest.Reserve => MaxFrameBytes,
        WorldFederationRequest.Commit => ((4 * 1024) * 1024),
        _ => 0,
    };
    /// <summary>Returns the hard body cap for a declared response kind.</summary>
    /// <param name="kind">The response kind.</param>
    /// <returns>The maximum body bytes accepted.</returns>
    public static int MaxResponseBytes(WorldFederationResponse kind) => kind switch {
        WorldFederationResponse.Prototype => WireLimits.MaxDocumentBytes,
        WorldFederationResponse.Ack => 0,
        WorldFederationResponse.ProjectionInvalidated => WireLimits.MaxStringBytes,
        WorldFederationResponse.Authenticated => (((2 * sizeof(int)) + WireLimits.MaxStringBytes) + MaxProofBytes),
        WorldFederationResponse.Status => ((2 + sizeof(int)) + (sizeof(int) * WorldBodiesLimits.IndexLimit)),
        WorldFederationResponse.HopQueryReply => MaxFrameBytes,
        WorldFederationResponse.HopAnswer => MaxFrameBytes,
        WorldFederationResponse.CustodyReply => sizeof(byte),
        WorldFederationResponse.HopSettledAck => sizeof(byte),
        WorldFederationResponse.Challenge => MaxChallengeBytes,
        WorldFederationResponse.Issued => ((2 * AttestationResourceLimits.AttestationBytes) + (2 * sizeof(int))),
        WorldFederationResponse.Refusal => WireLimits.MaxStringBytes,
        WorldFederationResponse.Commit => (2 * WireLimits.MaxStringBytes),
        // A primer's cells may take WorldFieldCapacity.MaxSnapshotBytes and the rest of the frame is the population,
        // state and envelope, so a snapshot may fill the frame ceiling the transport already admits.
        WorldFederationResponse.Snapshot or WorldFederationResponse.SnapshotDelta => MaxFrameBytes,
        WorldFederationResponse.Cut => (StreamStampBytes + 1),
        WorldFederationResponse.Completion => (1024 * 1024),
        WorldFederationResponse.Definition => (WireLimits.MaxDocumentBytes + StreamStampBytes),
        WorldFederationResponse.PresentationRows => (WireLimits.MaxDocumentBytes + StreamStampBytes),
        WorldFederationResponse.ProjectionDelta => ((WireLimits.MaxDocumentBytes + ProjectionDeltaHeaderBytes) + StreamStampBytes),
        WorldFederationResponse.Reservation => MaxFrameBytes,
        WorldFederationResponse.Route => MaxFrameBytes,
        WorldFederationResponse.Machines => MaxFrameBytes,
        WorldFederationResponse.Sessions => MaxFrameBytes,
        _ => 0,
    };
    /// <summary>Reads one framed request, refusing an undeclared kind or an over-cap body by name.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The frame, or a named refusal.</returns>
    public static Task<WireFrameRead> ReadRequestAsync(Stream stream, CancellationToken ct) => ReadFrameAsync<RequestHalf, WorldFederationRequest>(
        ct: ct,
        stream: stream
    );
    /// <summary>Reads one framed response, refusing an undeclared kind or an over-cap body by name.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The frame, or a named refusal.</returns>
    public static Task<WireFrameRead> ReadResponseAsync(Stream stream, CancellationToken ct) => ReadFrameAsync<ResponseHalf, WorldFederationResponse>(
        ct: ct,
        stream: stream
    );

    // The one framed-read shape both directions share: read the frame, refuse an undeclared kind by its wire number,
    // then refuse a body over that kind's own cap. Only the enum and its cap table differ; the half names itself in the
    // refusal text. The half rides as a static-abstract witness rather than a pair of delegates so every frame's kind
    // widen and cap lookup compiles to a direct call — this sits on the per-frame path of every federated session.
    private static async Task<WireFrameRead> ReadFrameAsync<THalf, TKind>(Stream stream, CancellationToken ct)
        where THalf : struct, IFederationHalf<TKind>
        where TKind : struct, Enum {
        var read = await WireFrame.ReadAsync(
            ct: ct,
            maxFrameBytes: MaxFrameBytes,
            stream: stream
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (!read.Ok) {
            return read;
        }

        var kind = THalf.ToKind(wire: read.Kind);

        if (!Enum.IsDefined(value: kind)) {
            return WireFrameRead.Refused(
                refusal: WireRefusal.FrameKindUnknown,
                detail: $"federation {THalf.Direction} kind {read.Kind} is not declared"
            );
        }

        var capacity = THalf.Cap(kind: kind);

        return ((read.Body.Length > capacity)
            ? WireFrameRead.Refused(
                refusal: WireRefusal.PayloadTooLarge,
                detail: $"{kind} body is {read.Body.Length} bytes; cap is {capacity}"
            )
            : read
        );
    }

    /// <summary>Decodes an authentication leaf. The proof's own shape is <see cref="Puck.Networking.IAuthenticator.VerifyAsync"/>'s
    /// call to make, never this decode's — a fixed length here would bind the wire to one authenticator scheme.
    /// Carries no source-authority field: the identity the proof establishes comes back only
    /// from a successful verify, never from a claimed label alongside it.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="proof">The presented proof.</param>
    /// <param name="challenge">The client's fresh nonce for the reciprocal destination proof.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeAuthentication(ReadOnlySpan<byte> body, out byte[] proof, out byte[] challenge, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        challenge = reader.ReadBlock(field: "client challenge", maxBytes: MaxChallengeBytes);
        proof = reader.ReadBlock(field: "client proof", maxBytes: MaxProofBytes);
        if (challenge.Length == 0) {
            reader.Fail(detail: "client challenge is empty", refusal: WireRefusal.PayloadMalformed);
        }
        return reader.TryFinish(failure: out failure);
    }
    /// <summary>Decodes a cohort commit.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="sourceAuthority">The claimed source namespace.</param>
    /// <param name="transferId">The transfer id.</param>
    /// <param name="members">The landing cohort.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeCommit(ReadOnlySpan<byte> body, out string sourceAuthority, out ulong transferId, out WorldTransferCommitMember[] members, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        var key = WorldTransferKey.Read(reader: ref reader);

        sourceAuthority = key.SourceAuthority;
        transferId = key.TransferId;
        members = [];

        var count = reader.ReadCount(
            field: "commit member count",
            maximum: WorldBodiesLimits.IndexLimit,
            minimum: 1
        );

        if (reader.Failed) {
            return Finish(
                failure: out failure,
                reader: ref reader
            );
        }

        members = new WorldTransferCommitMember[count];

        for (var index = 0; (index < count); index++) {
            members[index] = WorldTransferCommitMember.Read(reader: ref reader);
        }

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes a commit verdict.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="status">The destination's verdict.</param>
    /// <param name="reason">The refusal or uncertainty narration.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly and names a verdict a commit can answer.</returns>
    public static bool TryDecodeCommitReply(ReadOnlySpan<byte> body, out WorldTransferStatus status, out string reason, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        status = ((WorldTransferStatus)reader.ReadByte());
        reason = reader.ReadString(field: "commit reply reason");
        if (!Finish(
            failure: out failure,
            reader: ref reader
        )) {
            return false;
        }
        if (!IsCommitVerdict(status: status)) {
            failure = new WireFailure(
                Detail: $"commit reply names verdict {((byte)status)}, which no commit answers",
                Refusal: WireRefusal.PayloadMalformed
            );
            return false;
        }
        return true;
    }

    private static bool IsCommitVerdict(WorldTransferStatus status) => (status is WorldTransferStatus.Committed or WorldTransferStatus.Uncertain or WorldTransferStatus.Missing or WorldTransferStatus.Ended);

    /// <summary>Decodes a tier-tagged document leaf, hydrating a projection into a locally-valid definition.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="definition">The definition on success.</param>
    /// <param name="version">The version the leaf declared for its document.</param>
    /// <param name="tier">The tier the leaf declared.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <param name="hold">The recipient's hold a projection is held in, so a later projection delta merges over it,
    /// or <see langword="null"/> for a document no delta follows.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    /// <param name="fetch">The authorized fetch door for uncached prototype bodies.</param>
    /// <param name="content">The store the sender's content is kept in, or <see langword="null"/> for the process's.</param>
    public static bool TryDecodeDocument(ReadOnlySpan<byte> body, out WorldDefinition? definition, out WorldDocumentVersion version, out WorldDisclosureTier tier, out WireFailure failure, WorldProjectionHold? hold = null, Func<ContentPin, byte[]?>? fetch = null, ContentAddressedStore? content = null) {
        definition = null;
        version = default;
        tier = WorldDisclosureTier.Frames;

        if (body.Length < DocumentHeaderBytes) {
            failure = new WireFailure(
                Detail: "a document leaf carries no disclosure tier and version header",
                Refusal: WireRefusal.PayloadTruncated
            );

            return false;
        }

        if (body.Length > (WireLimits.MaxDocumentBytes + DocumentHeaderBytes)) {
            failure = new WireFailure(
                Refusal: WireRefusal.PayloadTooLarge,
                Detail: $"document is {body.Length} bytes; cap is {(WireLimits.MaxDocumentBytes + DocumentHeaderBytes)}"
            );

            return false;
        }

        tier = ((WorldDisclosureTier)body[0]);

        if (!Enum.IsDefined(value: tier)) {
            failure = new WireFailure(
                Refusal: WireRefusal.EnumValueUnknown,
                Detail: $"document disclosure tier {body[0]} is not declared"
            );

            return false;
        }

        version = ReadDocumentVersion(body);

        // A delivered document names its activation and a non-negative install ordinal; only a document that is not a
        // delivery (a reservation's preview) carries the empty version, whole.
        if ((version.Sequence < 0L) || (!version.IsDelivered && (version != default))) {
            failure = new WireFailure(
                Detail: $"document version {version.Activation}/{version.Sequence} is malformed",
                Refusal: WireRefusal.PayloadMalformed
            );
            version = default;

            return false;
        }

        var payload = body[DocumentHeaderBytes..];

        if (tier == WorldDisclosureTier.Replica) {
            return TryAssembleDefinition(
                content: content,
                definition: out definition,
                failure: out failure,
                fetch: fetch,
                field: "definition",
                hold: hold,
                manifest: payload
            );
        }

        if (tier == WorldDisclosureTier.Frames) {
            failure = new WireFailure(
                Detail: "a frames-tier leaf carries a document body",
                Refusal: WireRefusal.PayloadMalformed
            );

            return false;
        }

        if (hold is not null) {
            if (!hold.TryHold(
                definition: out definition,
                reason: out var holdReason,
                utf8Json: payload
            )) {
                failure = new WireFailure(
                    Detail: holdReason,
                    Refusal: WireRefusal.PayloadMalformed
                );

                return false;
            }

            failure = default;

            return true;
        }

        if (
            !WorldProjection.TryDeserialize(
            projection: out var projection,
            reason: out var reason,
            utf8Json: payload
        ) ||
            (projection is null)
        ) {
            failure = new WireFailure(
                Detail: reason,
                Refusal: WireRefusal.PayloadMalformed
            );

            return false;
        }

        if (!WorldProjection.TryToDefinition(
            content: content,
            fetch: fetch,
            definition: out definition,
            projection: projection,
            reason: out var hydrationReason
        )) {
            failure = new WireFailure(
                Detail: hydrationReason,
                Refusal: WireRefusal.PayloadMalformed
            );

            return false;
        }

        failure = default;

        return true;
    }
    /// <summary>Decodes a transferred body's per-tick intent.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="sourceAuthority">The claimed source namespace.</param>
    /// <param name="mobility">The traveler credential.</param>
    /// <param name="submission">The intent image.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeIntent(ReadOnlySpan<byte> body, out string sourceAuthority, out WorldMobilityIdentity mobility, out IntentSubmission submission, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        ReadCredential(field: "intent source authority", mobility: out mobility, reader: ref reader, sourceAuthority: out sourceAuthority);

        var tick = reader.ReadUInt64();
        var tickSpace = reader.ReadUInt64();
        var measured = reader.ReadInt32();
        var intent = WorldWireCodec.ReadIntent(reader: ref reader);
        var input = WorldWireCodec.ReadInputBatch(maximumEvents: ushort.MaxValue, maximumSources: WorldInputCatalog.MaximumSources, reader: ref reader);

        submission = new IntentSubmission(
            tick,
            -1,
            intent,
            Principal.Console,
            input,
            measured,
            TickSpace: tickSpace
        );

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes an untrusted reservation, rebuilding identities through the canonical document codec. A
    /// federated reservation is always a peer admission: the leaf has no field that could ask for a local seat, whose
    /// incarnation claim a peer cannot prove.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="request">The reservation on success.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeReservation(ReadOnlySpan<byte> body, out WorldTransferReservationRequest? request, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        request = null;

        var transferId = reader.ReadUInt64();
        var sourceAuthority = reader.ReadRequiredString(field: "reservation source authority");
        var sourceRate = reader.ReadInt32();
        var sourceTick = reader.ReadUInt64();
        var deadline = reader.ReadUInt64();
        var border = reader.ReadString(field: "reservation border");
        int? capacity = (reader.ReadBoolean()
            ? reader.ReadInt32()
            : null
        );
        var party = reader.ReadBoolean();
        var floor = reader.ReadUInt64();
        var counterpart = reader.ReadNullableString(field: "reservation counterpart");
        var returnsToOrigin = reader.ReadBoolean();
        var count = reader.ReadCount(
            field: "reservation traveler count",
            maximum: WorldBodiesLimits.IndexLimit,
            minimum: 1
        );

        if (reader.Failed) {
            return Finish(
                failure: out failure,
                reader: ref reader
            );
        }

        var members = new WorldTransferReservationMember[count];

        for (var index = 0; (index < count); index++) {
            if (!TryReadReservationMember(
                reader: ref reader,
                ordinal: index,
                member: out members[index],
                failure: out failure
            )) {
                return false;
            }
        }

        request = new WorldTransferReservationRequest(
            Border: border,
            BorderCapacity: capacity,
            Counterpart: counterpart,
            DeadlineSourceTick: deadline,
            Members: members,
            PartyAllOrNothing: party,
            PeerAdmission: true,
            ReturnsToOrigin: returnsToOrigin,
            SourceAuthority: sourceAuthority,
            SourceFloor: floor,
            SourceRateHz: sourceRate,
            SourceTick: sourceTick,
            TransferId: transferId
        );

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes a reservation verdict, which carries no document
    /// (<see cref="WorldTransferReservationReply.DestinationDefinition"/> is <see langword="null"/>).</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="reply">The verdict on success.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeReservationReply(ReadOnlySpan<byte> body, out WorldTransferReservationReply? reply, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        reply = null;

        var accepted = reader.ReadBoolean();
        var reason = reader.ReadString(field: "reservation reply reason");
        var transient = reader.ReadBoolean();
        var deadline = reader.ReadUInt64();
        var count = reader.ReadCount(
            field: "reservation reply body count",
            maximum: WorldBodiesLimits.IndexLimit,
            minimum: 0
        );

        if (reader.Failed) {
            return Finish(
                failure: out failure,
                reader: ref reader
            );
        }

        var slots = new int[count];

        for (var index = 0; (index < count); index++) {
            slots[index] = reader.ReadInt32();
        }

        var acceptedMembers = reader.ReadOptionalClass(readValue: static (ref WireReader r) => r.ReadArray(
            field: "reservation reply accepted members",
            readItem: static (ref WireReader i) => i.ReadInt32(),
            maximum: WorldBodiesLimits.IndexLimit
        ));
        var refusals = reader.ReadArray(
            field: "reservation reply refusals",
            readItem: static (ref WireReader r) => {
                var memberId = r.ReadInt32();
                var why = r.ReadByte();

                if (!r.Failed && !Enum.IsDefined(value: ((WorldCompanionRefusal)why))) {
                    r.Fail(
                        detail: $"companion refusal {why} is not declared",
                        refusal: WireRefusal.EnumValueUnknown
                    );
                }

                return new WorldMemberRefusal(
                    Detail: r.ReadString(field: "companion refusal detail"),
                    MemberId: memberId,
                    Reason: ((WorldCompanionRefusal)why)
                );
            },
            maximum: WorldBodiesLimits.IndexLimit
        );
        var counterpartFrame = reader.ReadOptional(readValue: static (ref WireReader r) => WorldFaceFrame.Read(reader: ref r));

        if (!reader.Failed && (acceptedMembers is { } leased) && (leased.Length != count)) {
            reader.Fail(
                detail: $"reservation reply binds {count} body index(es) to {leased.Length} accepted member(s)",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        if (reader.Failed) {
            return Finish(
                failure: out failure,
                reader: ref reader
            );
        }

        reply = new WorldTransferReservationReply(
            Accepted: accepted,
            AcceptedMembers: acceptedMembers,
            BodyIndices: slots,
            CounterpartFrame: counterpartFrame,
            DeadlineDestinationTick: deadline,
            DestinationDefinition: null,
            Reason: reason,
            Refusals: refusals
        ) {
            Transient = transient,
        };

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes a route description and checks it against the document its receiver holds for the authority.
    /// A route names its document's version and carries no document, so the decoded route's
    /// <see cref="WorldAuthorityRouteDescription.Definition"/> is <paramref name="held"/>.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="held">The document the receiver holds for the route's authority: its own copy of the world, or
    /// the one the authority's observation stream last delivered.</param>
    /// <param name="route">The route on success.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="held"/> is <see langword="null"/>.</exception>
    public static bool TryDecodeRoute(ReadOnlySpan<byte> body, WorldDefinition held, out WorldAuthorityRouteDescription route, out WireFailure failure) {
        ArgumentNullException.ThrowIfNull(argument: held);

        var reader = new WireReader(bytes: body);

        route = default;

        var endpoint = reader.ReadRequiredString(field: "route endpoint");
        var entity = WorldEntityAddress.Read(reader: ref reader);
        var tick = reader.ReadUInt64();
        var position = reader.ReadFixedVector();
        var orientation = reader.ReadFixedQuaternion();
        var bodyColor = reader.ReadFiniteVector(field: "route body color");
        var kit = reader.ReadByte();
        var look = reader.ReadUInt16();
        var travelTurn = WorldWireLeaves.ReadTravelTurn(
            field: "route travel turn",
            reader: ref reader
        );
        var placementId = reader.ReadNullableString(field: "route placement id");
        var versionBytes = reader.ReadBlock(
            field: "route document version",
            maxBytes: DocumentHeaderBytes
        );

        if (!reader.Failed && (versionBytes.Length != DocumentHeaderBytes)) {
            reader.Fail(detail: "a route names its document's version and carries no document", refusal: WireRefusal.PayloadMalformed);
        }
        if (reader.Failed) {
            return Finish(
                failure: out failure,
                reader: ref reader
            );
        }

        // The route is read against the document its receiver holds for the authority; the authority's own document
        // arrives on the observation stream.
        var definition = held;
        var version = ReadDocumentVersion(versionBytes);

        if (!version.IsDelivered) {
            failure = new WireFailure(
                Detail: "a route's document carries no delivered version",
                Refusal: WireRefusal.PayloadMalformed
            );

            return false;
        }

        if (
            (((uint)entity.Index) >= ((uint)WorldBodiesLimits.IndexLimit)) ||
            (entity.Generation < 0)
        ) {
            reader.Fail(
                detail: $"route entity {entity.Index}/{entity.Generation} is outside the admitted population address space",
                refusal: WireRefusal.PayloadMalformed
            );
        } else if (
            (kit >= definition.Kits.Count) ||
            (look >= Math.Max(
            val1: definition.Looks.Count,
            val2: 1
        ))
        ) {
            reader.Fail(
                detail: $"route kit/look {kit}/{look} is outside the carried definition's authored sets",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        route = new WorldAuthorityRouteDescription(
            BodyColor: bodyColor,
            Definition: definition,
            Endpoint: endpoint,
            Entity: entity,
            Kit: kit,
            Look: look,
            Orientation: orientation,
            PlacementId: placementId,
            Position: position,
            Tick: tick,
            TravelTurn: travelTurn,
            Version: version
        );

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes a committed-transfer credential.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="sourceAuthority">The claimed source namespace.</param>
    /// <param name="mobility">The traveler credential.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeRouteCredential(ReadOnlySpan<byte> body, out string sourceAuthority, out WorldMobilityIdentity mobility, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        ReadCredential(field: "route credential source authority", mobility: out mobility, reader: ref reader, sourceAuthority: out sourceAuthority);

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes whether a handed-on traveler's source still attends to it.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="sourceAuthority">The claimed source namespace.</param>
    /// <param name="mobility">The traveler credential.</param>
    /// <param name="present">Whether the source attends to the traveler.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodePresence(ReadOnlySpan<byte> body, out string sourceAuthority, out WorldMobilityIdentity mobility, out bool present, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        ReadCredential(field: "presence source authority", mobility: out mobility, reader: ref reader, sourceAuthority: out sourceAuthority);
        present = reader.ReadBoolean();

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes one per-tick projection record. The entry count is bounded by the admitted population
    /// ceiling before any entry array is allocated for it.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="snapshot">The snapshot on success.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeSnapshot(ReadOnlySpan<byte> body, out WorldSnapshot snapshot, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        var tick = reader.ReadUInt64();
        var revision = reader.ReadInt32();
        var stepTicks = reader.ReadUInt64();
        var authority = reader.ReadString(field: "snapshot authority");
        var count = reader.ReadCount(
            field: "snapshot entry count",
            maximum: WorldBodiesLimits.IndexLimit,
            minimum: 0
        );

        if (reader.Failed) {
            snapshot = default;

            return Finish(
                failure: out failure,
                reader: ref reader
            );
        }

        var entries = new EntitySnapshot[count];

        for (var index = 0; (index < count); index++) {
            entries[index] = ReadEntity(
                ordinal: index,
                reader: ref reader
            );
        }

        var fields = ReadFieldChanges(reader: ref reader);
        var deltaCount = reader.ReadCount(
            field: "snapshot document cell count",
            maximum: (WorldFieldCapacity.MaxSnapshotBytes / DocumentCellBytes),
            minimum: 0
        );

        if (!reader.Failed && (deltaCount > (reader.Remaining / DocumentCellBytes))) {
            reader.Fail(detail: "snapshot cell count exceeds its payload", refusal: WireRefusal.PayloadTruncated);
        }

        if (reader.Failed) {
            snapshot = default;

            return Finish(
                failure: out failure,
                reader: ref reader
            );
        }

        var deltas = new DocumentCellDelta[deltaCount];

        for (var index = 0; (index < deltaCount); index++) {
            var row = reader.ReadInt32();
            var cell = reader.ReadInt32();
            var raw = reader.ReadInt64();
            var observationBytes = reader.ReadBlock(field: "snapshot row observation", maxBytes: WorldFieldCapacity.MaxSnapshotBytes);
            WorldObservedRow? observation = null;

            if (observationBytes.Length != 0) {
                try {
                    var observations = JsonSerializer.Deserialize(observationBytes, WorldJsonContext.Untrusted.WorldObservedRowArray);

                    if ((observations is not { Length: 1 }) || (cell != -1)) { reader.Fail(detail: "invalid snapshot row observation", refusal: WireRefusal.PayloadMalformed); } else { observation = observations[0]; }
                } catch (JsonException) { reader.Fail(detail: "invalid snapshot row observation", refusal: WireRefusal.PayloadMalformed); }
            }
            var image = default(ArenaCellImage);

            if ((row < 0) || (row >= StateCapacity.MaxRows) || (cell < -1) ||
                (cell >= StateCapacity.MaxCellsPerRow) || ((cell == -1) && ((raw < 0) || (raw > StateCapacity.MaxCellsPerRow)))) {
                reader.Fail(detail: "snapshot cell address is outside its capacity", refusal: WireRefusal.PayloadMalformed);
                break;
            }
            if (CarriesCellImage(row: row, cell: cell)) {
                var name = reader.ReadRequiredString(field: "snapshot cell key");

                if (!CellName.TryParse(candidate: name, name: out var key, reason: out _)) {
                    reader.Fail(detail: "snapshot cell key is invalid", refusal: WireRefusal.PayloadMalformed); break;
                }
                var kind = ((CellKind)reader.ReadByte());
                var value = default(CellValue);

                if (kind == CellKind.Text) { value = CellValue.Text(value: reader.ReadString(field: "snapshot state text", maxBytes: (StateCapacity.MaxTextValueLength * 4))); } else if (kind == CellKind.Vector) {
                    var length = reader.ReadCount(field: "snapshot vector dimensions", maximum: StateCapacity.MaxVectorDimensions, minimum: StateCapacity.MinVectorDimensions);
                    var components = new sbyte[length];

                    for (var component = 0; (component < length); component++) { components[component] = unchecked((sbyte)reader.ReadByte()); }
                    value = CellValue.Vector(components: components);
                } else if (kind is CellKind.Bool or CellKind.Int or CellKind.Fixed) { value = CellValue.FromNumber(kind: kind, raw: reader.ReadInt64()); } else { reader.Fail(detail: "snapshot cell kind is invalid", refusal: WireRefusal.EnumValueUnknown); break; }
                var behavior = ((StateCellBehavior)reader.ReadByte());
                var clock = (reader.ReadBoolean() ? new StateCellClock(EpochTick: reader.ReadInt64(), EpochEngineTick: reader.ReadInt64(),
                    Y0: reader.ReadInt64(), V0: reader.ReadInt64(), SubstepTicks: reader.ReadInt64()) : null);

                if ((value.Kind == CellKind.Text) && (value.AsText.Length > StateCapacity.MaxTextValueLength)) {
                    reader.Fail(detail: "snapshot state text exceeds the cell limit", refusal: WireRefusal.PayloadTooLarge); break;
                }
                image = new ArenaCellImage(Behavior: behavior, Clock: clock, Key: key, Value: value);
            }
            deltas[index] = new DocumentCellDelta(Cell: cell, Image: image, Observation: observation, Raw: raw, Row: row);
        }

        var engineTick = reader.ReadUInt64();
        var sizes = reader.ReadArray(field: "solid sizes", maximum: (WireLimits.MaxDocumentBytes / 12),
            readItem: static (ref WireReader r) => new WorldSolidScale(Placement: r.ReadString(field: "solid placement"), Scale: Puck.Maths.FixedQ4816.FromRawBits(value: r.ReadInt64())));
        var inputs = WorldWireCodec.ReadInputPublications(reader: ref reader);
        var answers = WorldWireCodec.ReadInputAnswers(reader: ref reader);
        var ownBodies = WorldWireCodec.ReadOwnBodies(reader: ref reader);
        var nets = reader.ReadArray(field: "net nodes", maximum: (WireLimits.MaxDocumentBytes / 32),
            readItem: static (ref WireReader r) => new WorldNetNode(Placement: r.ReadString(field: "net placement"), Node: r.ReadInt32(), Offset: r.ReadFixedVector()));
        var musicBoundary = reader.ReadByte();
        var musicSenses = reader.ReadByte();
        if ((musicBoundary & ~3) != 0 || (musicSenses & ~7) != 0) { reader.Fail(WireRefusal.EnumValueUnknown, "invalid snapshot music flags"); }
        var cueCount = reader.ReadCount(field: "snapshot cues", maximum: WorldRuleCapacity.MaxDeliveredCues, minimum: 0);
        var cues = cueCount == 0 ? [] : new WorldGameplayCue[cueCount];
        for (var index = 0; index < cueCount; index++) {
            var name = reader.ReadString(field: "cue name", maxBytes: WorldRuleCapacity.MaxCueNameLength);
            var payload = reader.ReadNullableString(field: "cue payload", maxBytes: WorldRuleCapacity.MaxCuePayloadLength * 4);
            long? argument = reader.ReadBoolean() ? reader.ReadInt64() : null;
            var target = reader.ReadInt32();
            var generation = reader.ReadInt32();
            if (!WorldGameplayCue.IsValidName(name) || payload?.Length > WorldRuleCapacity.MaxCuePayloadLength ||
                target < -1 || target >= WorldBodiesLimits.IndexLimit || generation < 0 || (target == -1 && generation != 0)) {
                reader.Fail(WireRefusal.PayloadMalformed, "invalid snapshot cue");
            }
            cues[index] = new(name, payload, target < 0 ? null : target, tick, argument, generation);
        }
        var check = reader.ReadUInt64();

        snapshot = new WorldSnapshot(
            Authority: authority,
            Check: check,
            Cues: cues,
            EngineTick: engineTick,
            Entries: entries,
            DocumentCells: deltas,
            Fields: fields,
            InputAnswers: answers,
            Inputs: inputs,
            OwnBodies: ownBodies,
            MusicBoundary: musicBoundary,
            MusicSenses: musicSenses,
            Nets: nets,
            Revision: revision,
            SolidScales: sizes,
            StepTicks: stepTicks,
            Tick: tick
        );

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes one forwarded submission frame.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="sourceAuthority">The claimed source namespace.</param>
    /// <param name="mobility">The traveler credential.</param>
    /// <param name="frame">The carried submission frame.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeSubmission(ReadOnlySpan<byte> body, out string sourceAuthority, out WorldMobilityIdentity mobility, out byte[] frame, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        ReadCredential(field: "submission source authority", mobility: out mobility, reader: ref reader, sourceAuthority: out sourceAuthority);
        frame = reader.ReadRest(
            field: "submission frame",
            maxBytes: WorldPeerWireFormat.MaxUpstreamFrameBytes
        );

        if (
            !reader.Failed &&
            (frame.Length < Puck.Networking.FrameCodec.PrefixBytes)
        ) {
            reader.Fail(
                refusal: WireRefusal.PayloadTruncated,
                detail: $"submission frame is {frame.Length} bytes; at least {Puck.Networking.FrameCodec.PrefixBytes} are required"
            );
        }

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Decodes a transfer key.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="sourceAuthority">The claimed source namespace.</param>
    /// <param name="transferId">The transfer id.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeTransferKey(ReadOnlySpan<byte> body, out string sourceAuthority, out ulong transferId, out WireFailure failure) {
        var reader = new WireReader(bytes: body);

        var key = WorldTransferKey.Read(reader: ref reader);

        sourceAuthority = key.SourceAuthority;
        transferId = key.TransferId;

        return Finish(
            failure: out failure,
            reader: ref reader
        );
    }
    /// <summary>Writes a named refusal frame.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="refusal">The stable refusal name.</param>
    /// <param name="detail">The refusal narration.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The write task.</returns>
    public static Task WriteRefusalAsync(Stream stream, WorldFederationRefusal refusal, string detail, CancellationToken ct) =>
        WriteResponseAsync(
            stream: stream,
            kind: WorldFederationResponse.Refusal,
            body: Encoding.UTF8.GetBytes(s: $"{refusal}: {detail}"),
            ct: ct
        );
    /// <summary>Returns whether a refusal frame's body opens with one refusal's name, as
    /// <see cref="WriteRefusalAsync"/> writes it. A reader decides on the name this way and never on the sentence that
    /// follows it.</summary>
    /// <param name="body">The body of a <see cref="WorldFederationResponse.Refusal"/> frame.</param>
    /// <param name="refusal">The refusal to look for.</param>
    /// <returns><see langword="true"/> when the body names <paramref name="refusal"/>.</returns>
    public static bool NamesRefusal(ReadOnlySpan<byte> body, WorldFederationRefusal refusal) {
        Span<byte> name = stackalloc byte[64];
        var text = refusal.ToString();

        if (!Encoding.UTF8.TryGetBytes(chars: text, bytes: name, bytesWritten: out var length) || (length >= name.Length)) {
            return false;
        }
        name[length] = ((byte)':');
        return body.StartsWith(value: name[..(length + 1)]);
    }
    /// <summary>Writes one framed request.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="kind">The request kind.</param>
    /// <param name="body">The encoded leaf.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The write task.</returns>
    public static Task WriteRequestAsync(Stream stream, WorldFederationRequest kind, ReadOnlyMemory<byte> body, CancellationToken ct) =>
        WireFrame.WriteAsync(
            body: body,
            ct: ct,
            kind: ((byte)kind),
            stream: stream
        );
    /// <summary>Writes one framed response.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="kind">The response kind.</param>
    /// <param name="body">The encoded leaf.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The write task.</returns>
    public static Task WriteResponseAsync(Stream stream, WorldFederationResponse kind, ReadOnlyMemory<byte> body, CancellationToken ct) =>
        WireFrame.WriteAsync(
            body: body,
            ct: ct,
            kind: ((byte)kind),
            stream: stream
        );

    // One half of the framed conversation: its enum, that enum's cap table, and the word its refusals narrate with.
    private interface IFederationHalf<TKind> where TKind : struct, Enum {
        static abstract string Direction { get; }

        static abstract int Cap(TKind kind);
        static abstract TKind ToKind(byte wire);
    }
    private readonly struct RequestHalf : IFederationHalf<WorldFederationRequest> {
        public static string Direction => "request";

        public static int Cap(WorldFederationRequest kind) => MaxRequestBytes(kind: kind);
        public static WorldFederationRequest ToKind(byte wire) => ((WorldFederationRequest)wire);
    }
    private readonly struct ResponseHalf : IFederationHalf<WorldFederationResponse> {
        public static string Direction => "response";

        public static int Cap(WorldFederationResponse kind) => MaxResponseBytes(kind: kind);
        public static WorldFederationResponse ToKind(byte wire) => ((WorldFederationResponse)wire);
    }
}
