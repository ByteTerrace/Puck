using System.Numerics;
using Puck.Maths;
using Puck.Networking;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;
using Xunit;

namespace Puck.World.Presentation.Tests;

public sealed partial class FederationTransferLawTests {
    private static WorldTransferCommitMember Turned(FixedQ4816 travelTurn) => new(
        Profile: null,
        Arrival: WorldTransferArrival.Mapped,
        BodyMotionProgramName: "grounded",
        Position: default,
        YawRadians: default,
        PlanarVelocity: default,
        VerticalVelocity: default,
        TravelTurn: travelTurn
    );
    // A turn inside [-pi, pi] whose raw bits occur nowhere else in an encoded commit, so a law can encode a valid leaf
    // and then patch it to carry a turn no writer emits.
    private static readonly FixedQ4816 SentinelTurn = FixedQ4816.FromRawBits(value: 0x1_2D5AL);

    // Encodes with the sentinel turn, then replaces its raw bits with an unreduced turn the generated writer refuses.
    private static byte[] WithTurn(byte[] encoded, FixedQ4816 turn) {
        Span<byte> sentinel = stackalloc byte[sizeof(long)];

        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(destination: sentinel, value: SentinelTurn.Value);
        var at = encoded.AsSpan().IndexOf(value: sentinel);

        Assert.True(condition: (at >= 0), userMessage: "the sentinel turn is in the encoding");
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(destination: encoded.AsSpan(start: at), value: turn.Value);
        return encoded;
    }
    private static WorldAuthorityRouteDescription Route(FixedQ4816 travelTurn) => new(
        BodyColor: Vector3.Zero,
        Definition: Fixtures.BuildDocument(),
        Endpoint: "127.0.0.1:42001",
        Entity: new WorldEntityAddress(
            Authority: "world/onward",
            Generation: 1,
            Index: 0
        ),
        Kit: 0,
        Look: 0,
        Orientation: FixedQuaternion.Identity,
        PlacementId: null,
        Position: default,
        Tick: 1UL,
        TravelTurn: travelTurn,
        Version: new WorldDocumentVersion(Activation: Guid.NewGuid(), Sequence: 1L)
    );

    // THE LAW: a seat follows its traveler through a door an authority elsewhere hands it on through as it follows it
    // through one this host maps. The onward authority's commit carries the traveler's accumulated arrival turn over
    // the wire, the destination keeps it on the occupant, and the route it describes carries it back. The route is the
    // seat's new claim, and its view keeps its place around the body through the turn the body was seen to take, so it
    // looks along what the seam's window showed. The seam is turned (37 against 250 degrees). The red leg is the view
    // before it observes the new claim: its camera looks away from what the seam's window showed.
    [Fact]
    public void ARouteHandedOnThroughATurnedSeamTurnsTheSeatThatFollowsIt() {
        using var fixture = Fixtures.FreshServer();
        var source = WindowCrossingFixtures.Face(
            origin: new Vector3(x: 0f, y: 1.5f, z: -6f),
            yawDegrees: 37f
        );
        var destination = WindowCrossingFixtures.Face(
            origin: new Vector3(x: 3f, y: 1.5f, z: -10f),
            yawDegrees: 250f
        );
        var sourceFrame = WindowCrossingFixtures.Frame(face: source);
        var destinationFrame = WindowCrossingFixtures.Frame(face: destination);
        var position = new Vector3(x: 0.4f, y: 0f, z: -5.8f);
        var yaw = FixedQ4816.FromDouble(value: 2.9);
        var arrival = WorldFrameIsometry.MapArrival(
            destination: in destinationFrame,
            source: in sourceFrame,
            travelerPlanarVelocity: FixedVector3.Zero,
            travelerPosition: FixedVector3.FromVector3(value: position),
            travelerVerticalVelocity: FixedQ4816.Zero,
            travelerYawRadians: yaw
        );
        var held = WorldFrameIsometry.AccumulateTurn(
            arrivalYaw: FixedQ4816.FromDouble(value: (0.4 + Math.PI)),
            departureYaw: FixedQ4816.FromDouble(value: 0.4),
            travelTurn: FixedQ4816.Zero
        );
        var request = Reservation(
            border: "onward",
            sourceAuthority: "machine-b/boot",
            transferId: 41
        );
        var reservation = fixture.Server.ReserveTransfer(request: request);

        Assert.True(
            condition: reservation.Accepted,
            userMessage: reservation.Reason
        );

        var encodedCommit = WorldFederationCodec.EncodeCommit(
            members: [new WorldTransferCommitMember(
                Profile: null,
                Arrival: WorldTransferArrival.Mapped,
                BodyMotionProgramName: "grounded",
                Position: arrival.Position,
                YawRadians: arrival.YawRadians,
                PlanarVelocity: arrival.PlanarVelocity,
                VerticalVelocity: arrival.VerticalVelocity,
                TravelTurn: WorldFrameIsometry.AccumulateTurn(
                    arrivalYaw: arrival.YawRadians,
                    departureYaw: yaw,
                    travelTurn: held
                )
            )],
            sourceAuthority: request.SourceAuthority,
            transferId: request.TransferId
        );

        Assert.True(
            condition: WorldFederationCodec.TryDecodeCommit(
                body: encodedCommit,
                failure: out var commitFailure,
                members: out var members,
                sourceAuthority: out _,
                transferId: out _
            ),
            userMessage: commitFailure.ToString()
        );
        Assert.True(
            condition: (fixture.Server.CommitTransfer(
                members: members,
                reason: out var commitReason,
                sourceAuthority: request.SourceAuthority,
                transferId: request.TransferId
            ) == WorldTransferStatus.Committed),
            userMessage: commitReason
        );

        var described = fixture.Server.ExecuteAuthorityOperation(operation: () => WorldLocalForwardedAuthority.DescribeRoute(
            bodyIndex: reservation.BodyIndices[0],
            endpoint: "machine-c/boot",
            server: fixture.Server
        ));

        Assert.True(
            condition: WorldFederationCodec.TryDecodeRoute(
                held: described.Definition,
                body: WorldFederationCodec.EncodeRoute(
                    route: in described,
                    tier: WorldDisclosureTier.Replica
                ),
                failure: out var routeFailure,
                route: out var route
            ),
            userMessage: routeFailure.ToString()
        );

        Assert.Equal(
            actual: route.TravelTurn,
            expected: WorldFrameIsometry.AccumulateTurn(
                arrivalYaw: arrival.YawRadians,
                departureYaw: yaw,
                travelTurn: held
            )
        );

        // The seat's camera before the handoff, off behind the body, and what the seam's window shows of it.
        var definition = Fixtures.BuildDocument();
        var mirror = new WorldStateMirror(view: new WorldDocumentStateView(definition: () => definition));
        var view = new WorldSeatViewState();

        _ = view.ObserveBody(
            control: definition.Views.SeatControl,
            heading: ((float)yaw),
            keptTurn: out _,
            poseEpoch: 1,
            routeEpoch: 1UL
        );
        view.RecenterLook(
            targetYaw: 0.9f,
            views: definition.Views
        );

        var (eye, target) = WindowCameraFixtures.Camera(
            definition: definition,
            mirror: mirror,
            orientation: WindowCameraFixtures.Heading(yaw: yaw),
            position: position,
            view: view
        );
        var windowDirection = WorldWindowProjectionMath.MapVector(
            destination: destination,
            source: source,
            vector: Vector3.Normalize(value: (target - eye))
        );

        Vector3 ArrivedDirection() {
            var (arrivedEye, arrivedTarget) = WindowCameraFixtures.Camera(
                definition: definition,
                mirror: mirror,
                orientation: route.Orientation.ToQuaternion(),
                position: route.Position.ToVector3(),
                view: view
            );

            return Vector3.Normalize(value: (arrivedTarget - arrivedEye));
        }

        Assert.True(
            condition: (Vector3.Distance(value1: ArrivedDirection(), value2: windowDirection) > 0.1f),
            userMessage: "a view that has not observed the new claim already looks along the seam's window"
        );

        // The route is the seat's new claim: the view keeps its place around the body through the turn it was seen to
        // take, which is the seam's.
        Assert.True(condition: view.ObserveBody(
            control: definition.Views.SeatControl,
            heading: ((float)arrival.YawRadians),
            keptTurn: out var kept,
            poseEpoch: 1,
            routeEpoch: 2UL
        ));
        Assert.Equal(
            expected: ((float)WorldFrameIsometry.TurnBetween(after: arrival.YawRadians, before: yaw)),
            actual: kept!.Value,
            tolerance: 1e-4f
        );
        WindowCameraFixtures.Near(
            actual: ArrivedDirection(),
            expected: windowDirection,
            what: "camera direction after the handoff"
        );
    }
    // THE LAW: an accumulated arrival turn is reduced by FixedQ4816.WrapAngle to the closed [-pi, pi], so a reader
    // refuses any other value by name: the federation commit and route leaves, and the destination's escrow for a
    // colocated commit. Both ends are accepted; one raw beyond either is refused.
    [Fact]
    public void AnUnreducedArrivalTurnIsRefusedByEveryReader() {
        using var fixture = Fixtures.FreshServer();
        var pi = FixedQ4816.Pi;
        var beyond = FixedQ4816.FromRawBits(value: (pi.Value + 1L));

        foreach (var turn in new[] { beyond, -beyond, FixedQ4816.FromInteger(value: 4), -FixedQ4816.FromInteger(value: 4) }) {
            Assert.Throws<InvalidOperationException>(testCode: () => WorldFederationCodec.EncodeCommit(members: [Turned(travelTurn: turn)], sourceAuthority: "machine-b/boot", transferId: 51));
            Assert.False(condition: WorldFederationCodec.TryDecodeCommit(
                body: WithTurn(encoded: WorldFederationCodec.EncodeCommit(
                    members: [Turned(travelTurn: SentinelTurn)],
                    sourceAuthority: "machine-b/boot",
                    transferId: 51
                ), turn: turn),
                failure: out var commitFailure,
                members: out _,
                sourceAuthority: out _,
                transferId: out _
            ));
            Assert.Equal(
                actual: commitFailure.Refusal,
                expected: WireRefusal.PayloadMalformed
            );
            Assert.Contains(
                actualString: commitFailure.Detail,
                comparisonType: StringComparison.Ordinal,
                expectedSubstring: "TravelTurn"
            );

            var route = Route(travelTurn: turn);

            Assert.False(condition: WorldFederationCodec.TryDecodeRoute(
                held: route.Definition,
                body: WorldFederationCodec.EncodeRoute(
                    route: in route,
                    tier: WorldDisclosureTier.Replica
                ),
                failure: out var routeFailure,
                route: out _
            ));
            Assert.Equal(
                actual: routeFailure.Refusal,
                expected: WireRefusal.PayloadMalformed
            );
            Assert.Contains(
                actualString: routeFailure.Detail,
                comparisonType: StringComparison.Ordinal,
                expectedSubstring: "route travel turn"
            );
        }

        var request = Reservation(
            border: "onward",
            sourceAuthority: "machine-b/boot",
            transferId: 52
        );

        Assert.True(condition: fixture.Server.ReserveTransfer(request: request).Accepted);
        Assert.Equal(
            actual: fixture.Server.CommitTransfer(
                members: [Turned(travelTurn: beyond)],
                reason: out var reason,
                sourceAuthority: request.SourceAuthority,
                transferId: request.TransferId
            ),
            expected: WorldTransferStatus.Missing
        );
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "unreduced arrival turn"
        );

        foreach (var end in new[] { -pi, pi }) {
            var closed = Route(travelTurn: end);

            Assert.True(condition: WorldFederationCodec.TryDecodeRoute(
                held: closed.Definition,
                body: WorldFederationCodec.EncodeRoute(
                    route: in closed,
                    tier: WorldDisclosureTier.Replica
                ),
                failure: out var closedFailure,
                route: out var decoded
            ), userMessage: closedFailure.ToString());
            Assert.Equal(
                actual: decoded.TravelTurn,
                expected: end
            );
        }
    }
    [Fact]
    public void RouteWire_PreservesOneCompleteAuthorityEpoch() {
        var expected = new WorldAuthorityRouteDescription(
            Endpoint: "127.0.0.1:42001",
            Entity: new WorldEntityAddress(
                Authority: "world/corner-sw",
                Generation: 23,
                Index: 17
            ),
            Tick: 987654321UL,
            Position: new FixedVector3(
                X: FixedQ4816.FromDouble(value: -12.25),
                Y: FixedQ4816.FromDouble(value: 3.5),
                Z: FixedQ4816.FromDouble(value: 0.125)
            ),
            Orientation: FixedQuaternion.FromAxisAngle(
                axis: new FixedVector3(
                    X: FixedQ4816.Zero,
                    Y: FixedQ4816.One,
                    Z: FixedQ4816.Zero
                ),
                angle: FixedQ4816.FromDouble(value: 1.75)
            ),
            BodyColor: new Vector3(x: 0.25f, y: 0.5f, z: 0.75f),
            Kit: 0,
            Look: 0,
            TravelTurn: FixedQ4816.FromDouble(value: -2.25),
            PlacementId: "traveler-shell",
            Definition: Fixtures.BuildDocument(),
            Version: new WorldDocumentVersion(Activation: Guid.NewGuid(), Sequence: 42L)
        );

        var encoded = WorldFederationCodec.EncodeRoute(
            route: in expected,
            tier: WorldDisclosureTier.Replica
        );

        Assert.True(
            condition: WorldFederationCodec.TryDecodeRoute(
                held: expected.Definition,
                body: encoded,
                failure: out var failure,
                route: out var actual
            ),
            userMessage: failure.ToString()
        );
        Assert.Equal(
            expected: expected.Endpoint,
            actual: actual.Endpoint
        );
        Assert.Equal(
            expected: expected.Entity,
            actual: actual.Entity
        );
        Assert.Equal(
            expected: expected.Tick,
            actual: actual.Tick
        );
        Assert.Equal(actual: actual.Version, expected: expected.Version);
        Assert.Equal(
            expected: expected.Position,
            actual: actual.Position
        );
        Assert.Equal(
            expected: expected.Orientation,
            actual: actual.Orientation
        );
        Assert.Equal(
            expected: expected.BodyColor,
            actual: actual.BodyColor
        );
        Assert.Equal(
            expected: expected.Kit,
            actual: actual.Kit
        );
        Assert.Equal(
            expected: expected.Look,
            actual: actual.Look
        );
        Assert.Equal(
            expected: expected.TravelTurn,
            actual: actual.TravelTurn
        );
        Assert.Equal(
            expected: expected.PlacementId,
            actual: actual.PlacementId
        );
        Assert.Equal(
            expected: expected.Definition.DocumentId,
            actual: actual.Definition.DocumentId
        );
    }
}
