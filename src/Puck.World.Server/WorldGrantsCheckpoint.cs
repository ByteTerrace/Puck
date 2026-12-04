using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One admitted session as a checkpoint carries it: the principal it acts as, the verdict's templates and the
/// row that admitted it, the body an embodiment assigned it, whether its observer has already ended (its end then applies at the next step), and
/// the input its viewer last forwarded, which the rules read until the next forward replaces it. The presses kept since
/// the last settled step are not carried: every step settles them before it closes, so none stands at a checkpoint
/// boundary. The rows a session holds ride the grant tables beside every other grantee's.</summary>
/// <param name="Session">The session principal, carrying its ordinal and epoch.</param>
/// <param name="Templates">The admission verdict's grant templates.</param>
/// <param name="BodyIndex">The body an embodiment assigned, or <see langword="null"/> for an unembodied session.</param>
/// <param name="BodyGeneration">The generation of that body when it was assigned.</param>
/// <param name="ObserverEnded">Whether the session's observer faulted or detached itself, so it acts no more.</param>
/// <param name="Tier">The entitlement retained from admission.</param>
/// <param name="Input">The input the session's viewer last forwarded.</param>
/// <param name="Admission">The identity of the admission row that admitted the session, or <see langword="null"/> for a
/// session no row admitted.</param>
[WireRecord(Check = nameof(CheckSession))]
public sealed partial record WorldSessionCheckpoint(
    [WireSent] Principal Session,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<WorldAdmissionGrant> Templates,
    [WireSent] int? BodyIndex,
    [WireSent] int BodyGeneration,
    [WireSent] bool ObserverEnded,
    [WireSent] PlayerIntent Input,
    [WireSent] WorldDisclosureTier Tier = WorldDisclosureTier.Frames,
    [WireSent] WorldAdmissionTrustIdentity? Admission = null
) {
    private static void CheckSession(ref WireReader reader, in WorldSessionCheckpoint session) {
        if (session.Session.Kind != PrincipalKind.Session) {
            reader.Fail(detail: $"grants session {session.Session.Describe()} is not a session principal", refusal: WireRefusal.PayloadMalformed);
        }
    }
}
/// <summary>One handle table as a checkpoint carries it: the handles a guest holds name a slot index and generation,
/// so the slots, the generation counter and the grant revision the slots were projected at are state.</summary>
/// <param name="Principal">The addon or peer principal the table is for.</param>
/// <param name="Capability">The capability the table designates handles over.</param>
/// <param name="Slots">Each slot's designated subject and generation, in slot order.</param>
/// <param name="NextGeneration">The generation the next changed slot takes.</param>
/// <param name="BuiltAtRevision">The grant revision the slots were projected at; -1 for a table never projected.</param>
[WireRecord(Check = nameof(CheckTable))]
public sealed partial record WorldHandleTableCheckpoint(
    [WireSent] Principal Principal,
    [WireSent] WorldCapability Capability,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(GrantSubject Subject, int Generation)> Slots,
    [WireSent] int NextGeneration,
    [WireSent] int BuiltAtRevision
) {
    private static void CheckTable(ref WireReader reader, in WorldHandleTableCheckpoint table) {
        var next = table.NextGeneration;

        if ((table.Principal.Kind is not (PrincipalKind.Addon or PrincipalKind.Peer)) || table.Slots.Any(predicate: slot => ((slot.Generation < 0) || (slot.Generation >= next)))) {
            reader.Fail(detail: $"grants handle table {table.Principal.Describe()} {table.Capability} names a principal inside the trust boundary or a slot generation outside its counter {next}", refusal: WireRefusal.PayloadMalformed);
        }
    }
}
/// <summary>The grant table's own checkpointed state — every table this class owns, the admitted sessions and the
/// handle tables included.</summary>
/// <remarks>Its wire form refuses a session epoch that is not a non-negative ordinal with a positive epoch, one session
/// ordinal or handle table held twice, and a pool ceiling cell that names no channel.</remarks>
[WireRecord(Check = nameof(CheckTables))]
public sealed partial record WorldGrantsCheckpoint(
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<WorldGrantsGranteeCheckpoint> Grantees,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(WorldCapability Capability, GrantSubject Subject, Grantee Holder)> Exclusive,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(Grantee Grantee, WorldCapability Capability, GrantSubject Subject, ushort Budget)> Budgets,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(Grantee Grantee, WorldCapability Capability, GrantSubject Subject, ushort Budget)> EventBudgets,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(Grantee Grantee, WorldCapability Capability, GrantSubject Subject, long Ceiling)> HoldCeilings,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(Grantee Grantee, WorldCapability Capability, GrantSubject Subject, WorldChannelSelection Reach)> ChannelReach,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows, ElementCap = WorldInputCatalog.MaximumLogicalChannels, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<(Grantee Grantee, WorldCapability Capability, GrantSubject Subject, IReadOnlyList<(string Channel, long Ceiling)> Ceilings)> PoolCeilings,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(Grantee Grantee, WorldCapability Capability, GrantSubject Subject, UInt128 Bits)> KindMasks,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(Grantee Grantee, WorldCapability Capability, GrantSubject Subject, ulong Bits)> WriteMasks,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(Grantee Grantee, WorldCapability Capability, GrantSubject Subject)> SeededSections,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<(int BodyIndex, string Reason)> DriveGates,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<(int Ordinal, int Epoch)> SessionEpochs,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<WorldSessionCheckpoint> Sessions,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<WorldHandleTableCheckpoint> HandleTables,
    [WireSent] int Revision
) {
    /// <summary>The most rows one grant table holds. Every row is keyed by a grantee and a subject, and each names a
    /// body, an addon, a session or a group of the world, of which no world holds more than it has body indices
    /// (<see cref="WorldBodiesLimits.IndexLimit"/>).</summary>
    public const int MaxRows = WorldBodiesLimits.IndexLimit;

    private static void CheckTables(ref WireReader reader, in WorldGrantsCheckpoint grants) {
        if (grants.SessionEpochs.Any(predicate: static row => ((row.Ordinal < 0) || (row.Epoch <= 0)))) {
            reader.Fail(detail: "grants session epoch is not a non-negative ordinal with a positive epoch", refusal: WireRefusal.PayloadMalformed);
        } else if (grants.Sessions.Select(selector: static session => session.Session.Index).Distinct().Count() != grants.Sessions.Count) {
            reader.Fail(detail: "grants sessions hold one ordinal twice", refusal: WireRefusal.PayloadMalformed);
        } else if (grants.HandleTables.Select(selector: static table => (table.Principal, table.Capability)).Distinct().Count() != grants.HandleTables.Count) {
            reader.Fail(detail: "grants hold one handle table twice", refusal: WireRefusal.PayloadMalformed);
        } else if (grants.PoolCeilings.Any(predicate: static row => row.Ceilings.Any(predicate: static cell => string.IsNullOrEmpty(value: cell.Channel)))) {
            reader.Fail(detail: "grants pool ceiling cell names no channel", refusal: WireRefusal.PayloadMalformed);
        }
    }
}
