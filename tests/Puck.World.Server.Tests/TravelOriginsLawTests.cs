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

    // THE LAW: the way back carries the address that reaches its world on another host, through the federation wire
    // both ways: a door records where the authority it left said it is reached, the reservation that returns a traveller
    // there says it comes back the way it came, and the destination answers the door it sets the traveller down out of.
    [Fact]
    public void TheWayBackCarriesItsAddressAcrossTheWire() {
        var way = WorldTravelOrigins.Arrive(door: "moon-door/glass", endpoint: "10.0.0.7:7800", from: "lab", held: null, here: "moon");
        var traveller = new WorldEntityAddress(Authority: "lab", Generation: 3, Index: 0);
        var request = Request(counterpart: "moon-door/glass", incarnation: traveller, returnsToOrigin: true, sourceEndpoint: "10.0.0.9:7801") with {
            Members = [Member(incarnation: traveller) with { Mobility = new WorldMobilityIdentity(DepartedFrom: traveller, Epoch: 1, Incarnation: traveller, Origins: way) }],
        };

        Assert.Equal(expected: new WorldTravelOrigin(Authority: "lab", Door: "moon-door/glass", Endpoint: "10.0.0.7:7800"), actual: way!.Last!.Value);
        Assert.True(condition: WorldFederationCodec.TryDecodeReservation(body: WorldFederationCodec.EncodeReservation(request: request), failure: out var failure, request: out var decoded), userMessage: failure.ToString());
        Assert.Equal(expected: "moon-door/glass", actual: decoded!.Counterpart);
        Assert.Equal(expected: "10.0.0.9:7801", actual: decoded.SourceEndpoint);
        Assert.True(condition: decoded.ReturnsToOrigin);
        Assert.Equal(expected: way, actual: decoded.Members[0].Mobility!.Value.Origins);

        var frame = new WorldFaceFrame(Origin: FixedVector3.UnitX, Right: FixedVector3.UnitZ, Up: FixedVector3.UnitY, Normal: FixedVector3.UnitX, HalfWidth: FixedQ4816.One, HalfHeight: FixedQ4816.One, HalfDepth: FixedQ4816.One);
        var reply = new WorldTransferReservationReply(Accepted: true, BodyIndices: [4], CounterpartFrame: frame, DeadlineDestinationTick: 9, DestinationDefinition: null, Reason: string.Empty);

        Assert.True(condition: WorldFederationCodec.TryDecodeReservationReply(body: WorldFederationCodec.EncodeReservationReply(reply: reply), failure: out failure, reply: out var answered), userMessage: failure.ToString());
        Assert.Equal(expected: frame, actual: answered!.CounterpartFrame);
    }

    // THE LAW: the one door a way back lands by. A world lands a traveller as a return to its origin only if it held that
    // traveller, so a way back forged to name a world that never sent the traveller is refused there, by name, however
    // honest the host that sends it; a traveller minted there comes back. The same traveller crossing by an ordinary door
    // is the destination's admission's to decide, and a door this world's document does not hold is refused by name.
    [Fact]
    public void AWorldLandsAReturnOnlyForATravellerItHeld() {
        var stranger = new WorldEntityAddress(Authority: "elsewhere/world", Generation: 7, Index: 0);

        using (var ordinary = Fixtures.FreshServer()) {
            var crossed = ordinary.Server.ReserveTransfer(request: Request(incarnation: stranger, returnsToOrigin: false));

            Assert.True(condition: crossed.Accepted, userMessage: crossed.Reason);
        }

        using var fixture = Fixtures.FreshServer();
        var native = new WorldEntityAddress(Authority: fixture.Server.AuthorityIdentity, Generation: 7, Index: 3);
        var forged = fixture.Server.ReserveTransfer(request: Request(incarnation: stranger, returnsToOrigin: true, transferId: 1));

        Assert.False(condition: forged.Accepted, userMessage: "a return naming a world that never held the traveller was expected to refuse");
        Assert.Contains(actualString: forged.Reason, expectedSubstring: "never held");

        var nowhere = fixture.Server.ReserveTransfer(request: Request(counterpart: "nowhere/glass", incarnation: native, returnsToOrigin: true, transferId: 2));

        Assert.False(condition: nowhere.Accepted, userMessage: "a counterpart naming no face here was expected to refuse");
        Assert.Contains(actualString: nowhere.Reason, expectedSubstring: "nowhere");

        var home = fixture.Server.ReserveTransfer(request: Request(incarnation: native, returnsToOrigin: true, transferId: 3));

        Assert.True(condition: home.Accepted, userMessage: home.Reason);
    }

    private static WorldTransferReservationMember Member(WorldEntityAddress incarnation) => new(
        Principal: Principal.Console,
        PreferredSlot: 0,
        Identity: null,
        Source: default,
        BodyColor: default,
        Mobility: new WorldMobilityIdentity(DepartedFrom: incarnation, Epoch: 0, Incarnation: incarnation)
    );
    private static WorldTransferReservationRequest Request(WorldEntityAddress incarnation, bool returnsToOrigin, ulong transferId = 1, string? counterpart = null, string? sourceEndpoint = null) => new(
        TransferId: transferId,
        SourceAuthority: "origin/world",
        SourceRateHz: 30,
        SourceTick: 0,
        DeadlineSourceTick: 60,
        Border: "painting/glass",
        BorderCapacity: null,
        PartyAllOrNothing: true,
        PeerAdmission: false,
        Members: [Member(incarnation: incarnation)],
        Counterpart: counterpart,
        SourceEndpoint: sourceEndpoint,
        ReturnsToOrigin: returnsToOrigin
    );
}
