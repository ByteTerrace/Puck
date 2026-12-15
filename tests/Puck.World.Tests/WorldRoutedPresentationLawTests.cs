using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Presentation;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

using Xunit;

namespace Puck.World.Tests;

/// <summary>
/// CONTRACT UNDER TEST: a seat routed to an authority the boot presentation does not mirror and cannot map it into (one
/// that no adjacency relates to the boot world, whatever document it runs) is presented in that authority's world, never
/// at foreign coordinates in the boot frame. Two seats are split across two worlds: seat 1 stays home and seat 2 is routed to a destination that runs its
/// own document. <see cref="WorldContinuum.PresentedElsewhere"/> names the destination for seat 2 alone. The boot frame
/// holds no pose for seat 2, while its presented pose is the destination's own. The seat's view, drawn by the
/// destination's <see cref="WorldRoutedScene"/>, emits exactly the program the destination's delivered definition
/// composes through the session emitter, not the boot world's, and frames it with the seat's own camera.
/// </summary>
[Collection(SceneProbeCollection.Name)]
public sealed partial class WorldRoutedPresentationLawTests {
    private const string Away = "north";
    private const string Home = "boot";

    private static readonly Vector3 HomePose = new(x: 1f, y: 0f, z: 1f);
    private static readonly Vector3 AwayPose = new(x: 5f, y: 0f, z: 7f);

    private sealed class Lease : IDisposable {
        public void Dispose() {
        }
    }

    // One active body at index 0, posed.
    private static WorldSnapshot Snapshot(string authority, Vector3 position) => new(
        Authority: authority,
        EngineTick: 1680UL,
        Entries: new[] { new EntitySnapshot(
            Active: true,
            BodyColor: Vector3.One,
            Continuity: EntityContinuity.Continuous,
            Generation: 1,
            Index: 0,
            Kit: 0,
            Look: 0,
            Orientation: Quaternion.Identity,
            Position: position
        ) },
        Revision: 0,
        StepTicks: 1680UL,
        Tick: 1UL
    );
    // The boot authority's endpoint is the one whose clock this process owns, so the boot client mirrors it
    // (WorldClient.Mirrors); every other authority's clock is its own.
    private static WorldAuthorityEndpoint Endpoint(string identity, WorldDefinition definition, Vector3 position) => new(
        adjacencies: static () => null,
        clockOwnedHere: (identity == Home),
        definition: () => definition,
        identity: identity,
        nextInputTick: static () => 2UL,
        observe: sink => {
            sink.DeliverDefinition(definition: definition, version: default, stream: default);
            sink.DeliverSnapshot(snapshot: Snapshot(
                authority: identity,
                position: position
            ), stream: default);

            return new Lease();
        },
        submissions: new SilentLink()
    );
    // The destination runs a document of its own, and stands a door the home world has not.
    private static WorldDefinition AwayDocument() => (Fixtures.BuildDocument() with {
        CreationsRaw = [PortalFixtures.BuildDoorCreation()],
        DocumentId = "away",
        PlacementRowsRaw = [new WorldPlacement(
            Id: "door",
            Position: new Vector3(x: 2f, y: 0f, z: -4f),
            PrototypeId: "door",
            Scale: 2f,
            YawDegrees: 0f
        )],
    });
    private static SdfFrame Capture(SdfCompositionFrameSource source) => source.CaptureOfflineFrame(
        deltaSeconds: 0f,
        height: 36U,
        interpolationAlpha: 0f,
        width: 64U
    )!;

    [Fact]
    public void ARoutePublishedDuringCaptureWaitsForTheNextFramesPresentationDecision() {
        var home = (Fixtures.BuildDocument() with { DocumentId = "home" });
        var routes = new WorldSeatAuthorityRouter();
        using var boot = Endpoint(definition: home, identity: Home, position: HomePose);
        using var north = Endpoint(definition: AwayDocument(), identity: Away, position: AwayPose);
        var homeEntity = boot.Mirror.Address(index: 0);
        var awayEntity = north.Mirror.Address(index: 0);
        var original = routes.Publish(endpoint: boot, entity: homeEntity, slot: 0);
        var client = ClientFixtures.Client(definition: home);

        // The boot client mirrors the boot authority once that authority's first snapshot names it.
        client.DeliverSnapshot(snapshot: Snapshot(authority: Home, position: HomePose), stream: default);
        var continuum = new WorldContinuum(adjacencies: new NoNeighbours(), client: client, routes: routes);

        continuum.BeginFrame();
        var revision = continuum.Revision;
        var presentation = continuum.PresentationRevision;

        _ = routes.Publish(endpoint: north, entity: awayEntity, slot: 0);
        Assert.Same(actual: continuum.Route(slot: 0), expected: original);
        Assert.Null(@object: continuum.PresentedElsewhere(slot: 0));
        Assert.Equal(actual: continuum.Revision, expected: revision);
        Assert.True(condition: continuum.IsFollowed(entity: in homeEntity));
        Assert.False(condition: continuum.IsFollowed(entity: in awayEntity));
        continuum.EndFrame();
        continuum.BeginFrame();
        Assert.Same(actual: continuum.PresentedElsewhere(slot: 0), expected: north);
        Assert.NotEqual(actual: continuum.PresentationRevision, expected: presentation);
        continuum.EndFrame();
    }
    private sealed class Neighbour(WorldDefinition definition) : IWorldAdjacencyNeighbour {
        public string Authority => Away;
        public WorldFaceFrame CounterpartFrame => default;
        public WorldDefinition Definition => definition;
        public int DefinitionRevision => 0;
        public int EntityCapacity => 1;
        public float Fraction(Puck.World.Client.WorldPresentationClock clock) => 1f;
        public int SnapshotRevision => 0;
        public ulong SnapshotTick => 1;

        public bool IsEntityActive(int index) => (index == 0);
        public WorldEntityAddress EntityAddress(int index) => new(Authority: Away, Generation: 1, Index: index);
        public int PoseEpoch(int index) => 0;
        public string? PlacementId(int index) => null;
        public Vector3 PreviousPosition(int index) => AwayPose;
        public Quaternion PreviousOrientation(int index) => Quaternion.Identity;
        public Vector3 CurrentPosition(int index) => AwayPose;
        public Quaternion CurrentOrientation(int index) => Quaternion.Identity;
        public Vector3 BodyColor(int index) => Vector3.One;
        public WorldLook Look(int index) => WorldLook.Implicit;
        public FixedWorldCollider? Collider(int index) => null;
        public WorldBodyContactMode BodyContact(int index) => WorldBodyContactMode.Solid;
    }

    [Fact]
    public void AProjectionOfAnotherDocumentDoesNotKeepTheSeatInTheBootFrame() {
        var home = (Fixtures.BuildDocument() with { DocumentId = "home" });
        var routes = new WorldSeatAuthorityRouter();
        using var north = Endpoint(definition: AwayDocument(), identity: Away, position: AwayPose);

        _ = routes.Publish(endpoint: north, entity: north.Mirror.Address(index: 0), slot: 0);
        var continuum = new WorldContinuum(
            adjacencies: new NoNeighbours {
                Projections = [new WorldAdjacencyProjection(
                    Direct: true,
                    Name: "neighbour",
                    Neighbour: new Neighbour(definition: home),
                    OverlapDepth: default,
                    Path: []
                )],
            },
            client: ClientFixtures.Client(definition: home),
            routes: routes
        );

        Assert.Same(actual: continuum.PresentedElsewhere(slot: 0), expected: north);
        Assert.False(condition: continuum.TryResolveSeatPose(interpolationAlpha: 1f, orientation: out _, position: out _, slot: 0));
        Assert.True(condition: continuum.TryResolvePresentedSeatPose(interpolationAlpha: 1f, orientation: out _, position: out var position, slot: 0));
        Assert.Equal(actual: position, expected: AwayPose);
    }
    [Fact]
    public void ChangingTheViewWithinOneResidencyPreservesItsPasses() {
        using var north = Endpoint(definition: AwayDocument(), identity: Away, position: AwayPose);
        var scene = new WorldRoutedScene(domains: new WorldValueDomainGuard(), endpoint: north, hostFrame: static () => null);
        using var residency = new SdfWorldResidency(
            film: static _ => false,
            frameSource: scene.FrameSource,
            height: 36U,
            kernels: SdfTestPipelines.Kernels(),
            name: Away,
            pipelines: SdfTestPipelines.Cache(),
            width: 64U
        );
        var index = 1;
        var passes = new SdfWorldPasses(resolve: _ => new SdfWorldView(Residency: residency, View: index));
        var counter = passes.CounterOf(instance: "world$2")!;
        var revision = counter.Revision;

        // Another view of the same residency is one the passes record as built: they follow it, so the counter stays
        // put. SdfPassResidencyLawTests also records both bindings and checks when the instance may stand.
        index = 0;
        passes.BeginFrame(context: default);
        Assert.Same(actual: passes.CounterOf(instance: "world$2"), expected: counter);
        Assert.Equal(actual: counter.Revision, expected: revision);
        passes.BeginFrame(context: default);
        _ = passes.CounterOf(instance: "world$2");
        Assert.Equal(actual: counter.Revision, expected: revision);
    }


    [Fact]
    public void AnInstanceCannotStandOnAViewRenderedByAnotherInstance() {
        using var north = Endpoint(definition: (AwayDocument() with { PlacementRowsRaw = [], ScreensRaw = [] }), identity: Away, position: AwayPose);
        var scene = new WorldRoutedScene(domains: new WorldValueDomainGuard(), endpoint: north, hostFrame: static () => null);
        // No geometry or indirect lighting needs to settle before testing which instance owns the rendered view.
        var frame = (Capture(source: scene.FrameSource) with { EnableCadenceGate = true, IndirectTier = SdfIndirectTier.Off, Program = new SdfProgramBuilder().Build() });
        var gpu = new FakeGpuDevice();
        var context = SdfTestFrames.Context(device: gpu, height: 36U, width: 64U);
        var pipelines = SdfTestPipelines.Cache();
        using var residency = new SdfWorldResidency(
            frameSource: new FixedFrameSource(frame: frame),
            height: 36U,
            kernels: SdfTestPipelines.Kernels(),
            name: Away,
            pipelines: pipelines,
            width: 64U
        );

        using var renderer = new SdfTestView(residency: residency, pipelines: pipelines, device: gpu, extent: 64U, hostsOnDirectX: false);
        residency.Until(step: () => renderer.Produce(context: in context), reason: () => renderer.NotReadyReason);
        Assert.True(condition: renderer.Passes.HasRenderedResolvedView(instance: SdfTestView.Instance));
        var passes = new SdfWorldPasses(resolve: _ => new SdfWorldView(Residency: residency, View: 0));

        Assert.False(condition: passes.IsUnchanged(context: in context, instance: "world", reads: RenderGraphReadStands.None, unreadFrames: 0));
    }

    private sealed class SilentAudio : IWorldAudioCueSink {
        public void SubmitCue(string eventToken, Vector3? site) { }
    }

    [Fact]
    public void ADepartedSeatIsAbsentEvenWhileTheBootSnapshotStillContainsIt() {
        var home = (Fixtures.BuildDocument() with { DocumentId = "home" });
        var client = ClientFixtures.Client(definition: home);
        var routes = new WorldSeatAuthorityRouter();

        Assert.True(condition: client.Roster.OccupySeat(profile: null, slot: 0));
        client.DeliverSnapshot(snapshot: Snapshot(authority: Home, position: HomePose), stream: default);
        client.UpdateRenderPoses(alpha: 1f);
        using var north = Endpoint(definition: AwayDocument(), identity: Away, position: AwayPose);

        _ = routes.Publish(endpoint: north, entity: north.Mirror.Address(index: 0), slot: 0);
        var emitter = new WorldSceneEmitter(
            animator: new WorldCreationInstances(),
            client: client,
            continuum: new WorldContinuum(adjacencies: new NoNeighbours(), client: client, routes: routes),
            text: new WorldTextCatalog(source: new(Definition: home, SourcePath: "unused.world.json"))
        );
        var dresser = new WorldSessionSceneEmitter(domains: new WorldValueDomainGuard(), effectiveCameraName: null, mirror: new WorldSessionMirror(placeholder: home));
        var source = new SdfCompositionFrameSource(dresser: dresser, emitters: [emitter]);
        var withDepartedSeat = Capture(source: source).Program;

        client.DeliverSnapshot(snapshot: (Snapshot(authority: Home, position: HomePose) with { Entries = ReadOnlyMemory<EntitySnapshot>.Empty, Revision = 1 }), stream: default);
        client.UpdateRenderPoses(alpha: 1f);
        var withoutDepartedSeat = Capture(source: source).Program;

        Assert.True(condition: withDepartedSeat.CopyWords().AsSpan().SequenceEqual(other: withoutDepartedSeat.CopyWords()));
    }
    [Fact]
    public void AnotherAuthorityOfTheBootDocumentIsPresentedInItsOwnScene() {
        // The boot frame draws the boot authority's bodies, machines and state, so a seat routed to another authority
        // running the same document sees that authority's scene, at its pose there.
        var home = Fixtures.BuildDocument();
        var client = ClientFixtures.Client(definition: home);
        var routes = new WorldSeatAuthorityRouter();
        using var north = Endpoint(definition: home, identity: Away, position: AwayPose);

        _ = routes.Publish(endpoint: north, entity: north.Mirror.Address(index: 0), slot: 0);
        var continuum = new WorldContinuum(adjacencies: new NoNeighbours(), client: client, routes: routes);

        Assert.Same(actual: continuum.PresentedElsewhere(slot: 0), expected: north);
        Assert.True(condition: continuum.TryResolvePresentedSeatPose(interpolationAlpha: 1f, orientation: out _, position: out var position, slot: 0));
        Assert.Equal(actual: position, expected: AwayPose);
    }
    [Fact]
    public void SplitSeatsInTwoWorldsArePresentedEachInItsOwn() {
        var home = (Fixtures.BuildDocument() with { DocumentId = "home" });
        var away = AwayDocument();
        var client = ClientFixtures.Client(definition: home);
        var routes = new WorldSeatAuthorityRouter();

        client.DeliverSnapshot(snapshot: Snapshot(
            authority: Home,
            position: HomePose
        ), stream: default);
        client.UpdateRenderPoses(alpha: 1f);

        using var boot = Endpoint(
            definition: home,
            identity: Home,
            position: HomePose
        );
        using var north = Endpoint(
            definition: away,
            identity: Away,
            position: AwayPose
        );

        _ = routes.Publish(
            endpoint: boot,
            entity: client.EntityAddress(index: 0),
            slot: 0
        );
        _ = routes.Publish(
            endpoint: north,
            entity: new WorldEntityAddress(
                Authority: Away,
                Generation: 1,
                Index: 0
            ),
            slot: 1
        );

        var continuum = new WorldContinuum(
            client,
            routes,
            new NoNeighbours()
        );

        Assert.Null(@object: continuum.PresentedElsewhere(slot: 0));
        Assert.Same(
            actual: continuum.PresentedElsewhere(slot: 1),
            expected: north
        );

        // Seat 1 has its pose in the boot frame; seat 2 has none there, and its presented pose is the destination's own.
        Assert.True(condition: continuum.TryResolveSeatPose(
            interpolationAlpha: 1f,
            orientation: out _,
            position: out var homePosition,
            slot: 0
        ));
        Assert.Equal(
            actual: homePosition,
            expected: HomePose
        );
        Assert.False(condition: continuum.TryResolveSeatPose(
            interpolationAlpha: 1f,
            orientation: out _,
            position: out _,
            slot: 1
        ));
        Assert.True(condition: continuum.TryResolvePresentedSeatPose(
            interpolationAlpha: 1f,
            orientation: out _,
            position: out var awayPosition,
            slot: 1
        ));
        Assert.Equal(
            actual: awayPosition,
            expected: AwayPose
        );
    }
    [Fact]
    public void FirstPersonFadeUsesTheDestinationBodySlotsAndLeavesOtherSeatsAndWindowsAlone() {
        var definition = Fixtures.BuildDocument() with {
            DocumentId = "away",
            CreationsRaw = [CreationFixtures.Sphere(id: "worn", scale: 1f)],
            LookRowsRaw = [new WorldLook("worn", new WorldLookSource.Creation("worn"), 1f, WorldLookMotion.Default)],
        };
        using var away = Endpoint(identity: Away, definition: definition, position: AwayPose);
        ClientFixtures.PrepareForms(away.Mirror.Definition);
        using var scene = new WorldRoutedScene(domains: new WorldValueDomainGuard(), endpoint: away, hostFrame: static () => null);
        using var window = WindowOf(scene);
        var view = Capture(scene.FrameSource).Views[0];
        window.View = view;
        scene.BeginViews();
        _ = scene.AddView(view, seat: 1, fadeBody: 0, opacity: 0f);
        _ = scene.AddView(view, seat: 2, fadeBody: 0, opacity: 0.6f);
        _ = scene.AddView(view, seat: 3, fadeBody: 999, opacity: 0f);
        scene.EndViews();
        var frame = Capture(scene.FrameSource);
        Assert.True(scene.BodyStamps.TryBodyTransformSlot(0, out var first, out var count));
        Assert.True(count > 0);
        Assert.Equal(4, frame.Views.Count);
        Assert.Equal(new SdfStampFade(first, count, 0f), frame.Views[0].StampFade);
        Assert.Equal(new SdfStampFade(first, count, 0.6f), frame.Views[1].StampFade);
        Assert.Equal(default, frame.Views[2].StampFade);
        Assert.Equal(default, frame.Views[3].StampFade);
    }

    [Fact]
    public void ARoutedSeatsViewEmitsItsDestinationsDefinition() {
        var home = (Fixtures.BuildDocument() with { DocumentId = "home" });

        using var north = Endpoint(
            definition: AwayDocument(),
            identity: Away,
            position: AwayPose
        );

        var scene = new WorldRoutedScene(domains: new WorldValueDomainGuard(),
            endpoint: north,
            hostFrame: static () => null
        );
        var view = new SdfViewSnapshot(
            Camera: CameraSnapshot.LookAt(
                fieldOfViewRadians: 1f,
                position: (AwayPose + new Vector3(x: 0f, y: 2f, z: 4f)),
                target: AwayPose,
                viewportHeight: 36U,
                viewportWidth: 64U
            ),
            Region: new NormalizedRect(
                Height: 1f,
                Width: 1f,
                X: 0f,
                Y: 0f
            )
        );

        Assert.Equal(
            actual: scene.AddView(view: in view),
            expected: 0
        );
        scene.EndViews();

        var frame = Capture(source: scene.FrameSource);
        Assert.Same(scene.SurfaceTexts, scene.FrameSource.SurfaceTexts);
        scene.SurfaceTexts.Refresh();
        Assert.Null(scene.TextFault);

        var destination = new WorldSessionSceneEmitter(domains: new WorldValueDomainGuard(),
            effectiveCameraName: null,
            mirror: north.Mirror
        );
        var boot = new WorldSessionSceneEmitter(domains: new WorldValueDomainGuard(),
            effectiveCameraName: null,
            mirror: new WorldSessionMirror(placeholder: home)
        );
        var destinationProgram = Capture(source: new SdfCompositionFrameSource(
            dresser: destination,
            emitters: [destination]
        )).Program;
        var bootProgram = Capture(source: new SdfCompositionFrameSource(
            dresser: boot,
            emitters: [boot]
        )).Program;

        Assert.Equal(
            actual: Assert.Single(collection: frame.Views),
            expected: view
        );
        Assert.True(condition: frame.Program.CopyWords().AsSpan().SequenceEqual(other: destinationProgram.CopyWords()));
        Assert.False(condition: frame.Program.CopyWords().AsSpan().SequenceEqual(other: bootProgram.CopyWords()));
    }
}
