using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The rule host's surface contacts: the <c>forEach: $contacts:&lt;screen&gt;</c> sweep and its
/// <c>contact(each, …)</c> reads, over the contact events each participant's input owner admitted this tick
/// (<see cref="WorldInputOwner.ContactsAt"/>).</summary>
public sealed partial class WorldRuleHost : IWorldSurfaceContacts {
    /// <inheritdoc/>
    public void CollectContacts(WorldContactIteration sweep, List<CellKey> into) {
        ArgumentNullException.ThrowIfNull(argument: sweep);
        ArgumentNullException.ThrowIfNull(argument: into);

        for (var participant = 0; (participant < sweep.Participants); participant++) {
            var contacts = ParticipantContacts(participant: participant, principal: out var principal);

            if (
                contacts.IsEmpty ||
                !Host.GrantTable.Allows(
                    capability: WorldCapability.Control,
                    principal: principal,
                    subject: sweep.Subject
                ).IsAllowed
            ) {
                continue;
            }

            for (var index = 0; (index < contacts.Length); index++) {
                if (
                    Lands(contact: in contacts[index], sweep: sweep) &&
                    Arena.Keys.TryResolveIndex(index: WorldContactIteration.Encode(eventIndex: index, participant: participant), key: out var key)
                ) {
                    into.Add(item: key);
                }
            }
        }
    }
    // Whether a contact event reaches a sweep: on a pointer surface where its ray maps onto the source; on a tabletop
    // where its ray meets the board, and every lift and cancel wherever it lands, so a press begun on the board ends there.
    private bool Lands(in SurfaceContact contact, WorldContactIteration sweep) => ((sweep.Board is { } board)
        ? ((contact.Phase is ContactPhase.Up or ContactPhase.Cancel) || (BoardCell(placementId: board, ray: contact.Ray) >= 0))
        : sweep.Mapping!.MapRay(ray: contact.Ray).IsOnSource);
    // The cell of a tabletop's board a ray meets, as board(pointer, …) reads a pointer ray, or -1 off it.
    private long BoardCell(string placementId, in SourceRay ray) => ((WorldTabletopFrame.TryFindBoard(definition: Host.Definition, placementId: placementId, surface: out var surface, topology: out var topology) &&
        WorldTabletopFrame.TryPointerCell(cell: out var cell, ray: in ray, surface: FixedQ4816.FromDouble(surface), topology: topology))
        ? cell
        : -1L);
    /// <inheritdoc/>
    public long ContactGeneration(CellKey key) => checked(((long)Host.Input.Interval.Tick) + 1L);
    /// <inheritdoc/>
    public Fact Read(ContactOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        if (!Arena.Keys.TryCandidateIndex(key: BoundEachKey, index: out var index)) {
            return Fact.Absent(kind: operand.ValueKind);
        }

        var (participant, eventIndex) = WorldContactIteration.Decode(index: index);
        var contacts = ParticipantContacts(participant: participant, principal: out var principal);

        if (eventIndex >= contacts.Length) {
            return Fact.Absent(kind: operand.ValueKind);
        }

        // Which chair touched: the one the participant's control set holds at the surface's tabletop (the compiler
        // admits the read only on a placement whose board authors chairs); and where on a tabletop's board it landed.
        return Fact.Finite(kind: operand.ValueKind, value: operand.Facet switch {
            ContactFacet.Side => Host.Engagement.HeldChair(placementId: (operand.Sweep.Subject.Id ?? string.Empty), principal: principal),
            ContactFacet.Cell => BoardCell(placementId: operand.Sweep.Board!, ray: contacts[eventIndex].Ray),
            _ => operand.Read(contact: in contacts[eventIndex], seat: (participant + 1)),
        });
    }

    // The contact events one participant slot admitted this tick: a local seat a human occupies, then the live
    // sessions by ordinal after the local seats. An empty slot, or a session ordinal past the slots the document
    // prices, admits none.
    private ReadOnlySpan<SurfaceContact> ParticipantContacts(int participant, out Principal principal) {
        var local = Host.Population.LocalSeatCount;

        principal = default;

        if (participant < local) {
            if (!Host.Population.IsHumanOccupied(bodyIndex: participant)) {
                return [];
            }

            principal = Principal.Seat(slot: participant);
        } else if (!Host.GrantTable.TryReadSessionPointer(ordinal: (participant - local), ray: out _, session: out principal)) {
            return [];
        }

        return (Host.Input.TryGet(input: out var owner, principal: principal)
            ? owner!.ContactsAt(tick: Host.Input.Interval.Tick)
            : []);
    }
}
