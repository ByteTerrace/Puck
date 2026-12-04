using Xunit;

using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <see cref="WorldTravelOrigins.Arrive"/>, the one fold of a traveller's way back. A crossing
/// through a door adds the door it came through; any other arrival adds nothing; landing in a world the way names ends
/// the way there, so two travellers that reached one world from two worlds hold two ways back, a return by any route
/// pops the way, and no way holds a loop. A way past <see cref="WorldTravelOrigins.MaxDepth"/> keeps its first door,
/// the way home.
/// </summary>
public sealed class TravelOriginsLawTests {
    [Fact]
    public void TwoTravellersFromTwoWorldsHoldTheirOwnWayBack() {
        var fromLab = WorldTravelOrigins.Arrive(door: "moon-door/glass", from: "lab", held: null, here: "moon");
        var fromDebug = WorldTravelOrigins.Arrive(door: "moon-door/glass", from: "debug", held: null, here: "moon");

        Assert.Equal(expected: new WorldTravelOrigin(Authority: "lab", Door: "moon-door/glass"), actual: fromLab!.Last!.Value);
        Assert.Equal(expected: new WorldTravelOrigin(Authority: "debug", Door: "moon-door/glass"), actual: fromDebug!.Last!.Value);
        // Each returns home through the origin door, and holds no way back there.
        Assert.Null(@object: WorldTravelOrigins.Arrive(door: "arrival/glass", from: "moon", held: fromLab, here: "lab"));
        Assert.Null(@object: WorldTravelOrigins.Arrive(door: "arrival/glass", from: "moon", held: fromDebug, here: "debug"));
    }

    [Fact]
    public void AnArrivalByNoDoorAddsNothing() {
        var held = WorldTravelOrigins.Arrive(door: "a/glass", from: "home", held: null, here: "moon");

        Assert.Null(@object: WorldTravelOrigins.Arrive(door: null, from: "home", held: null, here: "moon"));
        Assert.Equal(expected: held, actual: WorldTravelOrigins.Arrive(door: null, from: "moon", held: held, here: "far"));
    }

    [Fact]
    public void ReachingAWorldTheWayNamesEndsTheWayThere() {
        var way = WorldTravelOrigins.Arrive(door: "a/glass", from: "home", held: null, here: "b");

        way = WorldTravelOrigins.Arrive(door: "b/glass", from: "b", held: way, here: "c");
        way = WorldTravelOrigins.Arrive(door: "c/glass", from: "c", held: way, here: "d");

        // Walking from d straight back to b by a fixed door forgets the trip through c: the way from b is home's alone.
        var back = WorldTravelOrigins.Arrive(door: "d/glass", from: "d", held: way, here: "b");

        Assert.Equal(expected: new[] { new WorldTravelOrigin(Authority: "home", Door: "a/glass") }, actual: back!.Doors);
    }

    [Fact]
    public void ALongWayKeepsItsFirstDoor() {
        WorldTravelOrigins? way = null;

        for (var hop = 0; (hop < (WorldTravelOrigins.MaxDepth + 5)); hop++) {
            way = WorldTravelOrigins.Arrive(door: $"door-{hop}/glass", from: $"world-{hop}", held: way, here: $"world-{(hop + 1)}");
        }

        Assert.Equal(expected: WorldTravelOrigins.MaxDepth, actual: way!.Doors.Count);
        Assert.Equal(expected: "world-0", actual: way.Doors[0].Authority);
        Assert.Equal(expected: $"world-{(WorldTravelOrigins.MaxDepth + 4)}", actual: way.Last!.Value.Authority);
    }

    // THE LAW: the way back crosses the federation wire both ways: the reservation that returns a traveller says it
    // comes back the way it came, its record names the authority and door it left, and the destination answers the door
    // it sets the traveller down out of.
    [Fact]
    public void TheWayBackCrossesTheWire() {
        var way = WorldTravelOrigins.Arrive(door: "moon-door/glass", from: "lab", held: null, here: "moon");
        var traveller = new WorldEntityAddress(Authority: "lab", Generation: 3, Index: 0);
        var request = Request(counterpart: "moon-door/glass", incarnation: traveller, returnsToOrigin: true) with {
            Members = [Member(incarnation: traveller) with { Mobility = new WorldMobilityIdentity(DepartedFrom: traveller, Epoch: 1, Incarnation: traveller, Origins: way) }],
        };

        Assert.True(condition: WorldFederationCodec.TryDecodeReservation(body: WorldFederationCodec.EncodeReservation(request: request), failure: out var failure, request: out var decoded), userMessage: failure.ToString());
        Assert.Equal(expected: "moon-door/glass", actual: decoded!.Counterpart);
        Assert.True(condition: decoded.ReturnsToOrigin);
        Assert.Equal(expected: way, actual: decoded.Members[0].Mobility!.Value.Origins);

        var frame = new WorldFaceFrame(Origin: FixedVector3.UnitX, Right: FixedVector3.UnitZ, Up: FixedVector3.UnitY, Normal: FixedVector3.UnitX, HalfWidth: FixedQ4816.One, HalfHeight: FixedQ4816.One, HalfDepth: FixedQ4816.One);
        var reply = new WorldTransferReservationReply(Accepted: true, BodyIndices: [4], CounterpartFrame: frame, DeadlineDestinationTick: 9, DestinationDefinition: null, Reason: string.Empty);

        Assert.True(condition: WorldFederationCodec.TryDecodeReservationReply(body: WorldFederationCodec.EncodeReservationReply(reply: reply), failure: out failure, reply: out var answered), userMessage: failure.ToString());
        Assert.Equal(expected: frame, actual: answered!.CounterpartFrame);
    }

    // THE LAW: the one door a way back lands by. A world lands a traveller as a return to its origin only if it recorded
    // that traveller's departure and the traveller comes back at a later epoch than it left at. A way back forged to name
    // a world that never sent the traveller is refused there, by name, however honest the host that sends it: one for a
    // stranger, one for an incarnation in this world's own namespace it never sent away (a namespace is no evidence), and
    // one replaying the very epoch the traveller left at. The same stranger crossing by an ordinary door is the
    // destination's admission's to decide, a door this world's document does not hold is refused by name, and the
    // traveller this world sent away comes back.
    [Fact]
    public void AWorldLandsAReturnOnlyForATravellerItSentAway() {
        var stranger = new WorldEntityAddress(Authority: "elsewhere/world", Generation: 7, Index: 0);

        using (var ordinary = Fixtures.FreshServer()) {
            var crossed = ordinary.Server.ReserveTransfer(request: Request(incarnation: stranger, returnsToOrigin: false));

            Assert.True(condition: crossed.Accepted, userMessage: crossed.Reason);
        }

        using var fixture = Fixtures.FreshServer();
        var server = fixture.Server;

        Assert.True(condition: server.ApplySession(request: new SessionRequest.Join(IdentityName: null, Principal: Principal.Seat(slot: 0), Slot: 0)).Accepted);

        var departed = server.ExecuteAuthorityOperation(operation: () => server.DetachForTransfer(slot: 0, transferId: 40))!.Mobility;
        var unsent = new WorldEntityAddress(Authority: server.AuthorityIdentity, Generation: 7, Index: 3);
        var forged = server.ReserveTransfer(request: Request(incarnation: stranger, returnsToOrigin: true, transferId: 1));

        Assert.False(condition: forged.Accepted, userMessage: "a return naming a world that never held the traveller was expected to refuse");
        Assert.Contains(actualString: forged.Reason, expectedSubstring: "never held");

        var native = server.ReserveTransfer(request: Request(epoch: 1, incarnation: unsent, returnsToOrigin: true, transferId: 2));

        Assert.False(condition: native.Accepted, userMessage: "a return of an incarnation in this namespace that never left here was expected to refuse");
        Assert.Contains(actualString: native.Reason, expectedSubstring: "never held");

        var stale = server.ReserveTransfer(request: Request(epoch: departed.Epoch, incarnation: departed.Incarnation, returnsToOrigin: true, transferId: 3));

        Assert.False(condition: stale.Accepted, userMessage: "a return at the epoch the traveller left at was expected to refuse");
        Assert.Contains(actualString: stale.Reason, expectedSubstring: "never held");

        var nowhere = server.ReserveTransfer(request: Request(counterpart: "nowhere/glass", epoch: (departed.Epoch + 1), incarnation: departed.Incarnation, returnsToOrigin: true, transferId: 4));

        Assert.False(condition: nowhere.Accepted, userMessage: "a counterpart naming no face here was expected to refuse");
        Assert.Contains(actualString: nowhere.Reason, expectedSubstring: "nowhere");

        var home = server.ReserveTransfer(request: Request(epoch: (departed.Epoch + 1), incarnation: departed.Incarnation, returnsToOrigin: true, transferId: 5));

        Assert.True(condition: home.Accepted, userMessage: home.Reason);
    }
    // THE LAW: where another authority is reached comes only from a row naming that one authority: a signsDirectly pin's
    // subject or an exact federatedAuthority domain. A row for another authority, or the any-authority row, vouches for
    // no endpoint, so a way back to an authority nothing here names takes its door's fallback.
    [Fact]
    public void AnEndpointIsVouchedOnlyByARowNamingItsAuthority() {
        IReadOnlyList<WorldAdmissionEntry> rows = [
            new WorldAdmissionEntry(Domain: WorldAdmissionEntry.AnyAuthority, Mode: WorldAdmissionTrustMode.FederatedAuthority, Grants: [], Endpoint: "10.0.0.1:1"),
            new WorldAdmissionEntry(Domain: "lab/world", Mode: WorldAdmissionTrustMode.FederatedAuthority, Grants: [], Endpoint: "10.0.0.7:7800"),
            new WorldAdmissionEntry(Domain: new string(c: 'a', count: 64), Mode: WorldAdmissionTrustMode.SignsDirectly, Grants: [], Subject: "moon/world", Endpoint: "10.0.0.9:7801"),
        ];

        Assert.Equal(expected: "10.0.0.7:7800", actual: WorldAdmissionEntry.ReachedAt(authority: "lab/world", rows: rows));
        Assert.Equal(expected: "10.0.0.9:7801", actual: WorldAdmissionEntry.ReachedAt(authority: "moon/world", rows: rows));
        Assert.Null(@object: WorldAdmissionEntry.ReachedAt(authority: "forged/world", rows: rows));
        Assert.Null(@object: WorldAdmissionEntry.ReachedAt(authority: "lab/world", rows: null));
    }

    private static WorldTransferReservationMember Member(WorldEntityAddress incarnation, ulong epoch = 0) => new(
        Principal: Principal.Console,
        PreferredSlot: 0,
        Identity: null,
        Source: default,
        BodyColor: default,
        Mobility: new WorldMobilityIdentity(DepartedFrom: incarnation, Epoch: epoch, Incarnation: incarnation)
    );
    private static WorldTransferReservationRequest Request(WorldEntityAddress incarnation, bool returnsToOrigin, ulong transferId = 1, string? counterpart = null, ulong epoch = 0) => new(
        TransferId: transferId,
        SourceAuthority: "origin/world",
        SourceRateHz: 30,
        SourceTick: 0,
        DeadlineSourceTick: 60,
        Border: "painting/glass",
        BorderCapacity: null,
        PartyAllOrNothing: true,
        PeerAdmission: false,
        Members: [Member(epoch: epoch, incarnation: incarnation)],
        Counterpart: counterpart,
        ReturnsToOrigin: returnsToOrigin
    );
}
