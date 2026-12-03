using Puck.Commands;
using Puck.World.Protocol;

using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Laws for the one free test every door that picks a body index reads
/// (<see cref="WorldPopulation.IsFreeSlot"/>): a pending crossing's leased reservation holds its index, so a socket
/// admission between the reservation and its commit takes another body and the commit still lands.</summary>
public sealed class CrossingLeaseFreeSlotLawTests {
    private const string SourceAuthority = "player-world/source";
    private const ulong TransferId = 8_303UL;

    private static WorldTransferReservationRequest ArrivalReservation() => new(
        TransferId: TransferId,
        SourceAuthority: SourceAuthority,
        SourceRateHz: 240,
        SourceTick: 0,
        DeadlineSourceTick: 60,
        Border: "east",
        BorderCapacity: null,
        PartyAllOrNothing: true,
        PeerAdmission: true,
        Members: [new WorldTransferReservationMember(
            Principal: Principal.Console,
            PreferredSlot: WorldBodiesLimits.LocalSeatCount,
            Identity: null,
            Source: IntentSource.Live,
            BodyColor: default,
            Mobility: new WorldMobilityIdentity(
                DepartedFrom: new WorldEntityAddress(Authority: "origin/world", Generation: 7, Index: WorldBodiesLimits.LocalSeatCount),
                Epoch: 0,
                Incarnation: new WorldEntityAddress(Authority: "origin/world", Generation: 7, Index: WorldBodiesLimits.LocalSeatCount)
            )
        )]
    );

    // THE LAW: the reserved index is not free while its lease stands; a socket admission takes the next free visitor
    // body, never the reserved one; and the crossing's commit lands in the index it reserved.
    [Fact]
    public void ASocketAdmissionNeverTakesTheIndexAPendingCrossingReserved() {
        using var fixture = Fixtures.FreshServer(definition: Fixtures.PeerPopulationDocument(networkPlayers: 2));
        var reservation = fixture.Server.ReserveTransfer(request: ArrivalReservation());

        Assert.True(condition: reservation.Accepted, userMessage: reservation.Reason);

        var reserved = Assert.Single(collection: reservation.BodyIndices);

        Assert.False(condition: fixture.Server.Population.IsActive(index: reserved));
        Assert.False(condition: fixture.Server.Population.IsFreeSlot(index: reserved));
        Assert.True(
            condition: fixture.Server.Population.TryAdmitRemotePeer(
                source: IntentSource.Live,
                grantTemplates: [],
                identityDomain: string.Empty,
                identitySubject: string.Empty,
                admitted: out var admitted,
                refusal: out var refusal
            ),
            userMessage: refusal
        );
        Assert.NotEqual(expected: reserved, actual: admitted.BodyIndex);
        Assert.Equal(
            expected: WorldTransferStatus.Committed,
            actual: fixture.Server.CommitTransfer(
                members: [new WorldTransferCommitMember(
                    Profile: null,
                    Arrival: WorldTransferArrival.Spawn,
                    BodyMotionProgramName: "grounded",
                    Position: default,
                    YawRadians: default,
                    PlanarVelocity: default,
                    VerticalVelocity: default
                )],
                reason: out var reason,
                sourceAuthority: SourceAuthority,
                transferId: TransferId
            )
        );
        Assert.True(condition: fixture.Server.Population.IsActive(index: reserved), userMessage: reason);
    }
}
