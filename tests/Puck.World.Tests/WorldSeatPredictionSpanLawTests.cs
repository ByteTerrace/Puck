using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;
using Xunit;

namespace Puck.World.Tests;

/// <summary>
/// THE LAW: a seat's prediction never carries anything across a replaced delivery span. A seat plays at an authority
/// whose clock is not its own, as a traveller: its input is admitted there under the traveller principal the authority
/// stamps, its batches are published as federated packets, and its prediction is timed by the answers. The authority
/// then restores a checkpoint that keeps the traveller's body, which replaces the span the seat's mirror holds while the
/// endpoint, the body's address and the seat's clock stand. At the next prediction the cached answer, the trail of tips,
/// the correction, the leads, the sent batches and the seat clock's anchors are all gone: no correction is shown and
/// none snaps, no miss is measured against a tip of the replaced timeline, and prediction resumes against the new span
/// once the new span answers the seat's input.
/// </summary>
public sealed class WorldSeatPredictionSpanLawTests {
    private const int Slot = 0;
    private const int Body = WorldBodiesLimits.LocalSeatCount;
    private const long Lease = 41L;

    // The traveller's door at its authority, as a forwarding authority makes it: every submission is stamped with the
    // traveller principal the authority answers the body's input under (WorldLocalForwardedAuthority.StampPrincipal), and
    // each batch is published as the traveller's federated packet.
    private sealed class TravellerLink(WorldServer server, Principal traveller) : IServerLink {
        private readonly LoopbackTransport m_inner = new(server: server);

        public void Query(WorldQuery query, Principal principal, Action<QueryAnswer> completion) => m_inner.Query(completion: completion, principal: traveller, query: query);
        public long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal) =>
            m_inner.SubmitEnvelope(payload: WorldLocalForwardedAuthority.StampPrincipal(payload: payload, principal: traveller), principal: traveller);
        public long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal, Guid operationId, Action<WorldSubmissionResult>? completion) => m_inner.SubmitEnvelope(
            completion: completion,
            operationId: operationId,
            payload: WorldLocalForwardedAuthority.StampPrincipal(payload: payload, principal: traveller),
            principal: traveller
        );
        public int Published { get; private set; }
        public IntentSubmission Last { get; private set; }
        public void SubmitIntent(in IntentSubmission submission) {
            Published++;
            Last = submission;
            server.PublishFederatedIntent(leaseId: Lease, submission: (submission with { EntityIndex = traveller.Index, Principal = traveller }));
        }
        public void SubmitSession(SessionRequest request, Action<SessionReply> completion) => m_inner.SubmitSession(completion: completion, request: request);
    }

    // One remote seat over one authority: the client, its seat table and route, and the prediction of its body.
    private sealed class RemoteSeat : IDisposable {
        private readonly WorldFixture m_fixture;
        private readonly WorldSeatBindings m_bindings;
        private readonly WorldSeatAuthorityRouter m_routes = new();
        private readonly float m_step;
        private int m_ticks;

        public RemoteSeat(WorldFixture fixture, WorldDefinition definition, Principal traveller) {
            m_fixture = fixture;
            m_bindings = new WorldSeatBindings(definition: definition);
            m_step = (1f / definition.SimulationRateHz);
            Link = new TravellerLink(server: fixture.Server, traveller: traveller);
            Endpoint = new WorldAuthorityEndpoint(
                adjacencies: static () => null,
                clockOwnedHere: false,
                definition: () => definition,
                identity: "north",
                nextInputTick: () => fixture.Server.NextInputTick,
                observe: fixture.Server.AttachSink,
                submissions: Link
            );
            Client = new WorldClient(
                composition: new WorldCompositionState(),
                definition: definition,
                roster: new PlayerRoster(definition: definition, link: new SilentLink(), seatBindings: m_bindings),
                seatRouter: m_routes
            );
            Assert.True(condition: Client.Roster.OccupySeat(profile: null, slot: Slot));
            _ = m_routes.Publish(endpoint: Endpoint, entity: Endpoint.Mirror.Address(index: Body), slot: Slot);
            Prediction = new WorldSeatPrediction(client: Client, packageDocument: static _ => null);
        }

        public TravellerLink Link { get; }
        public WorldAuthorityEndpoint Endpoint { get; }
        public WorldClient Client { get; }
        public WorldSeatPrediction Prediction { get; }
        public bool Predicted { get; private set; }
        public WorldPredictedBody Last;

        public void Dispose() => Endpoint.Dispose();
        // One host step: the seat follows its route and walks, its clock advances, it sends to its authority, the
        // authority steps and delivers, and the seat predicts. The stick turns on and off, so the seat's input carries
        // events the authority answers.
        public void Observe(bool walking) {
            m_bindings.SyncRoute(client: Client, routes: m_routes, slot: Slot);
            var move = new FixedVector2(X: FixedQ4816.Zero, Y: (walking ? FixedQ4816.One : FixedQ4816.Zero));

            // The move router's door (PlayerCommandModule's MoveRouter): the seat holds the stick, and its input observes
            // it for the authority.
            Client.Roster.RouteMove(actingPrincipal: Principal.Seat(slot: Slot), behavior: SeatMoveBehavior.LiveCamera, slot: Slot, value: move);
            Client.Roster.Seat(slot: Slot)?.Input?.ObserveMove(context: default, tick: Endpoint.NextInputTick, value: move);
        }
        public void Send() => Client.SubmitAuthorityIntents(endpoint: Endpoint, tick: Endpoint.NextInputTick);

        public void Step() {
            Observe(walking: ((m_ticks++ / 6) % 2) == 0);
            Client.AdvanceSeatViews(carried: static _ => false, deltaSeconds: m_step);
            Send();
            m_fixture.Step();
            Predicted = Prediction.TryPredict(body: out Last, slot: Slot);
        }
        // Steps until the seat predicts, waiting between steps while its private population is built off the pump.
        public void StepUntilPredicted(int ticks) {
            for (var tick = 0; (tick < ticks); tick++) {
                Step();
                if (Predicted) {
                    return;
                }
                if (Prediction.Describe(slot: Slot).Contains(value: "being built", comparisonType: StringComparison.Ordinal)) {
                    Thread.Sleep(millisecondsTimeout: 10);
                }
            }
            Assert.Fail(message: $"the seat never predicted: {Prediction.Describe(slot: Slot)}");
        }
    }

    private static RemoteSeat Admit(WorldFixture fixture) {

        fixture.Server.Population.ApplyPeerAdmitted(grantTemplates: [], peer: new WorldPeerEventEntry(
            Admission: (WorldAdmissionFacts.Empty with { Generation = 1, IdentityDomain = "test", IdentitySubject = "traveller", RemoteHuman = true }),
            BodyIndex: Body,
            Source: IntentSource.Live
        ));
        var traveller = fixture.Server.Population.PeerPrincipal(index: Body);

        fixture.Server.Grant(actor: Principal.Console, grant: new WorldGrant(traveller, WorldCapability.Drive, GrantSubject.Body(index: Body), false, Budget: 64));
        fixture.Step();
        return new RemoteSeat(definition: fixture.Server.Definition, fixture: fixture, traveller: traveller);
    }

    [Fact]
    public void HeldStickDoesNotQueueOnAPausedAuthorityAndChangesAreSentImmediately() {
        using var fixture = Fixtures.FreshServer(Fixtures.PeerPopulationDocument(networkPlayers: 1));
        using var seat = Admit(fixture);
        for (var i = 0; i < 8 && !seat.Client.IsSeatInputAdmitted(Slot); i++) {
            seat.Observe(walking: false);
            seat.Send();
            fixture.Step();
        }
        Assert.True(seat.Client.IsSeatInputAdmitted(Slot));
        seat.Observe(walking: false);
        seat.Send();
        var neutral = seat.Link.Published;
        var tick = fixture.Server.NextInputTick;
        seat.Observe(walking: true);
        seat.Send();
        Assert.Equal(neutral + 1, seat.Link.Published);
        Assert.Equal(tick, seat.Link.Last.Tick);
        Assert.False(seat.Link.Last.Input.Events.IsEmpty);
        fixture.Step();
        Assert.True(seat.Client.IsSeatMoveAnswered(Slot, tick));
        Assert.Equal(1UL, seat.Client.SeatMoveLagTicks(Slot, tick));

        // Stop the authority clock while the remote seat keeps sampling its device.
        seat.Observe(walking: true);
        seat.Send();
        var held = seat.Link.Published;
        for (var i = 0; i < 240; i++) {
            seat.Observe(walking: true);
            seat.Send();
        }
        Assert.Equal(held, seat.Link.Published);
        Assert.Equal(tick, fixture.Server.CompletedTick);
        // A release and re-press leave the motion request identical. Only the unpublished events force a send.
        seat.Observe(walking: false);
        seat.Observe(walking: true);
        seat.Send();
        Assert.Equal(held + 1, seat.Link.Published);
        Assert.True(seat.Link.Last.Input.Events.Length >= 2);
        seat.Send();
        Assert.Equal(held + 1, seat.Link.Published);
        fixture.Step();
        Assert.True(seat.Client.IsSeatMoveAnswered(Slot, tick + 1));
    }

    [Fact]
    public void ARestoreThatReplacesTheSpanUnderAPredictingSeatResetsItsPredictionAtBind() {
        using var fixture = Fixtures.FreshServer(Fixtures.PeerPopulationDocument(networkPlayers: 1));
        using var seat = Admit(fixture);

        seat.StepUntilPredicted(ticks: 600);
        // The checkpoint the authority restores keeps the traveller's body; the seat predicts on past it, so the trail
        // of tips holds ticks the restored timeline numbers again.
        Assert.True(condition: fixture.Server.TryCaptureCheckpoint(WorldAuthorityHostRowCheckpoint.Empty, out var checkpoint, out var reason), userMessage: reason);
        var restoredTick = fixture.Server.NextInputTick;

        for (var tick = 0; (tick < 24); tick++) {
            seat.Step();
        }
        Assert.True(condition: seat.Predicted, userMessage: seat.Prediction.Describe(slot: Slot));
        Assert.NotNull(@object: seat.Last.Error);

        var span = seat.Endpoint.Mirror.DeliverySpan;
        var entity = seat.Client.TrySeatInputOwner(owner: out var ownerBefore, route: out var routeBefore, slot: Slot) ? routeBefore!.Entity : default;
        var presented = seat.Prediction.PresentedCorrections;
        var snaps = seat.Prediction.PresentedSnaps;
        var sent = seat.Client.SeatSentInput(slot: Slot);

        Assert.True(condition: sent.Clock.IsAnchored, userMessage: "the seat's clock is anchored on the span it predicts in");
        Assert.NotEqual(expected: 0, actual: sent.Count);

        fixture.Server.RestoreCheckpoint(checkpoint: checkpoint!);
        Assert.NotSame(expected: span, actual: seat.Endpoint.Mirror.DeliverySpan);

        // The first prediction after the restore binds the seat afresh: the replaced span took the seat's input
        // publication with it, so nothing is predicted, and the seat's clock and sent batches, the replaced span's, are
        // forgotten.
        Assert.False(condition: seat.Prediction.TryPredict(body: out _, slot: Slot));
        Assert.False(condition: sent.Clock.IsAnchored, userMessage: "the seat's clock is still anchored on the replaced span's ticks");
        Assert.Equal(expected: 0, actual: sent.Count);

        // Prediction resumes against the new span, its first answer a fresh start: no correction is handed over and
        // none snaps to the replaced timeline's pose, and no miss is measured against that timeline's tips.
        var restoredSpan = seat.Endpoint.Mirror.DeliverySpan;

        seat.StepUntilPredicted(ticks: 600);
        // The restore kept custody: the same body at the same address, answered under the same owner; only the span
        // moved.
        Assert.True(condition: seat.Client.TrySeatInputOwner(owner: out var ownerAfter, route: out var routeAfter, slot: Slot), userMessage: "the restored authority admits the seat's input");
        Assert.Equal(expected: entity, actual: routeAfter!.Entity);
        Assert.Equal(expected: ownerBefore, actual: ownerAfter);
        Assert.Same(expected: restoredSpan, actual: seat.Endpoint.Mirror.DeliverySpan);
        Assert.Same(expected: seat.Endpoint, actual: seat.Last.Endpoint);
        Assert.Equal(expected: 0L, actual: seat.Last.Correction.Serial);
        Assert.Equal(expected: presented, actual: seat.Prediction.PresentedCorrections);
        Assert.Equal(expected: snaps, actual: seat.Prediction.PresentedSnaps);
        Assert.Null(@object: seat.Last.Error);
        Assert.InRange(actual: seat.Last.ContinuationTick, high: ulong.MaxValue, low: (restoredTick - 1UL));
        Assert.Contains(expectedSubstring: "no prediction answered yet", actualString: seat.Prediction.Describe(slot: Slot));
    }
}
