using Puck.Hosting;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Tests;

public sealed partial class WorldRoutedPresentationLawTests {
    // A window shows its destination under the destination's own sky, as the destination's authority renders it, never
    // the pinned default sky.
    [Fact]
    public void AWindowRendersItsDestinationUnderTheDestinationsOwnSky() {
        var destination = (AwayDocument() with {
            RenderRaw = (WorldRenderDefaults.Absent with {
                Sky = new WorldRenderSky(Layers: [new WorldRenderSkyLayer.Gradient(Stops: [
                    new WorldRenderSkyStop(Color: new BindableColor(Raw: "#401020"), Elevation: -1f),
                    new WorldRenderSkyStop(Color: new BindableColor(Raw: "#20C040"), Elevation: 1f),
                ])]),
            }),
        });
        using var north = Endpoint(definition: destination, identity: Away, position: AwayPose);
        var scene = new WorldRoutedScene(domains: new WorldValueDomainGuard(), endpoint: north, hostFrame: static () => null);
        var frame = Capture(source: scene.FrameSource);
        var sky = new WorldEnvironmentResolve(domains: new WorldValueDomainGuard()).Resolve(
            definition: destination,
            mirror: north.FollowState(),
            revision: north.Mirror.DefinitionRevision
        );

        Assert.Equal(actual: frame.Sky.Layers.ToArray(), expected: sky.Sky.Layers.ToArray());
        Assert.Equal(actual: frame.Sky.Block, expected: sky.Sky.Block);
        Assert.NotEqual(expected: new SdfSky().Layers.ToArray(), actual: frame.Sky.Layers.ToArray());

        var retained = frame.Sky.Layers.ToArray();

        north.Mirror.DeliverDefinition(definition: AwayDocument(), version: default, stream: default);
        _ = Capture(source: scene.FrameSource);
        var changed = Capture(source: scene.FrameSource);

        Assert.NotEqual(expected: retained, actual: changed.Sky.Layers.ToArray());
    }
    // A routed view guards the values its destination binds as the viewer's own world does: a cloud scale that goes to
    // zero, which its field does not admit, holds the last value the view presented and is reported.
    [Fact]
    public void ARoutedViewsBoundCloudScaleThatGoesToZeroHoldsItsLastValueAndIsReported() {
        static WorldDefinition Scaled(double value) => ValueDomainFixtures.WithRow(
            definition: (AwayDocument() with {
                RenderRaw = (WorldRenderDefaults.Absent with {
                    Sky = new WorldRenderSky(Layers: [new WorldRenderSkyLayer.Clouds(Scale: new BindableScalar(binding: $"state.{ValueDomainFixtures.Row}"))]),
                }),
            }),
            value: value
        );

        var domains = new WorldValueDomainGuard();
        var reports = new List<string>();

        domains.Report = reports.Add;

        using var north = Endpoint(definition: Scaled(value: 0.5d), identity: Away, position: AwayPose);
        var scene = new WorldRoutedScene(domains: domains, endpoint: north, hostFrame: static () => null);

        Assert.Equal(expected: 0.5f, actual: Capture(source: scene.FrameSource).Sky.First<SdfSkyClouds>().Scale);

        north.Mirror.DeliverDefinition(definition: Scaled(value: 0d), version: default, stream: default);
        _ = Capture(source: scene.FrameSource);

        Assert.Equal(expected: 0.5f, actual: Capture(source: scene.FrameSource).Sky.First<SdfSkyClouds>().Scale);
        Assert.Single(collection: reports);
        Assert.Contains(expectedSubstring: $"render.sky.layers[0].scale reads 0 from state.{ValueDomainFixtures.Row}", actualString: reports[0]);
    }
    // A destination replaced by another world, a different activation delivering a document, starts a routed view's
    // bindings fresh: the new world's cloud scale, out of range at its first look, does not wear the old world's last value.
    [Fact]
    public void AReplacedDestinationStartsItsRoutedViewsBindingsFresh() {
        static WorldDefinition Scaled(double value) => ValueDomainFixtures.WithRow(
            definition: (AwayDocument() with {
                RenderRaw = (WorldRenderDefaults.Absent with {
                    Sky = new WorldRenderSky(Layers: [new WorldRenderSkyLayer.Clouds(Scale: new BindableScalar(binding: $"state.{ValueDomainFixtures.Row}"))]),
                }),
            }),
            value: value
        );

        var domains = new WorldValueDomainGuard();
        var first = new WorldDocumentVersion(Activation: Guid.NewGuid(), Sequence: 0L);
        var second = new WorldDocumentVersion(Activation: Guid.NewGuid(), Sequence: 0L);

        domains.Report = static _ => { };

        using var north = Endpoint(definition: Scaled(value: 0.5d), identity: Away, position: AwayPose);
        var scene = new WorldRoutedScene(domains: domains, endpoint: north, hostFrame: static () => null);

        north.Mirror.DeliverDefinition(definition: Scaled(value: 0.5d), version: first, stream: default);

        Assert.Equal(expected: 0.5f, actual: Capture(source: scene.FrameSource).Sky.First<SdfSkyClouds>().Scale);

        // The same world, written out of range: the view keeps what it last presented.
        north.Mirror.DeliverDefinition(definition: Scaled(value: 0d), version: new WorldDocumentVersion(Activation: first.Activation, Sequence: 1L), stream: default);
        _ = Capture(source: scene.FrameSource);

        Assert.Equal(expected: 0.5f, actual: Capture(source: scene.FrameSource).Sky.First<SdfSkyClouds>().Scale);

        // Another world answers at the destination: it has presented nothing yet, so it shows the engine default.
        north.Mirror.DeliverDefinition(definition: Scaled(value: 0d), version: second, stream: default);
        _ = Capture(source: scene.FrameSource);

        Assert.Equal(expected: SdfSkyClouds.DefaultScale, actual: Capture(source: scene.FrameSource).Sky.First<SdfSkyClouds>().Scale);
    }
    // A world's lifetime and its document are one publication: a reader of the destination's delivered document sees, in
    // one snapshot, the document and the number of replacements that brought it, so it can never pair a new world's
    // lifetime with the old world's document. A writer replaces the world over and over while a reader samples.
    [Fact]
    public void AReplacementIsPublishedWithItsLifetimeInOneSnapshot() {
        var activations = Enumerable.Range(count: 2000, start: 0).Select(selector: static _ => Guid.NewGuid()).ToArray();
        var expected = new Dictionary<Guid, int>(capacity: activations.Length);

        for (var index = 0; (index < activations.Length); index++) {
            expected[activations[index]] = (index + 1);
        }

        var worlds = activations.Select(selector: static (_, index) => ValueDomainFixtures.WithRow(
            definition: AwayDocument(),
            value: index
        )).ToArray();

        using var north = Endpoint(definition: AwayDocument(), identity: Away, position: AwayPose);

        var finished = 0;
        var torn = 0;
        var samples = 0L;
        var writer = new Thread(start: () => {
            for (var index = 0; (index < activations.Length); index++) {
                north.Mirror.DeliverDefinition(definition: worlds[index], version: new WorldDocumentVersion(Activation: activations[index], Sequence: 0L), stream: default);
            }

            Volatile.Write(location: ref finished, value: 1);
        });

        writer.Start();

        do {
            var delivered = north.Mirror.Document;

            samples++;

            // Each activation's first document arrives with exactly the lifetime of its place in the sequence, and the
            // definition it carries is that world's own.
            if (
                expected.TryGetValue(key: delivered.Version.Activation, value: out var lifetime) &&
                ((delivered.Lifetime != lifetime) || !ReferenceEquals(objA: delivered.Definition, objB: worlds[(lifetime - 1)]))
            ) {
                torn++;
            }
        } while (Volatile.Read(location: ref finished) == 0);

        writer.Join();

        Assert.True(condition: (samples > 0L));
        Assert.Equal(actual: torn, expected: 0);
        Assert.Equal(expected: activations.Length, actual: north.Mirror.Document.Lifetime);
    }
    // The type system makes the guard a required argument of every consumer; a null reaching one through reflection, a
    // default path or a nullable-oblivious caller is refused at the door, naming the argument, never stored to fail on a
    // later frame.
    [Fact]
    public void EveryConsumerOfTheValueDomainGuardRefusesNullByName() {
        var document = AwayDocument();
        var mirror = ClientFixtures.StateMirror(definition: document);
        var program = new WorldCameraProgram(
            Name: "p",
            Operations: [new WorldCameraProgramOp.FieldOfView(FieldOfViewRadians: new BindableScalar(literal: 1f))],
            Version: WorldCameraProgram.CurrentVersion
        );
        using var north = Endpoint(definition: document, identity: Away, position: AwayPose);

        static void Names(Action refusing) {
            var thrown = Assert.Throws<ArgumentNullException>(testCode: refusing);

            Assert.Equal(expected: "domains", actual: thrown.ParamName);
        }

        Names(refusing: () => _ = new WorldEnvironmentResolve(domains: null!));
        Names(refusing: () => _ = new WorldThemeResolve(domains: null!));
        Names(refusing: () => _ = WorldMarkerAlphas.Resolve(domains: null!, index: 0, marker: new WorldMarkerRow(Id: "m", Source: new WorldMarkerSource.Speakers(), Icon: "i", Ring: null, Style: new WorldMarkerStyle(ChipAlpha: 1f, Size: 1f, RingAlpha: 1f, RingColor: new BindableColor(Raw: "#000000"))), mirror: mirror));
        Names(refusing: () => _ = WorldCameraRigCompiler.Compile(anchors: ClientFixtures.NoAnchors, definition: document, domains: null!, mirror: mirror, program: program));
        Names(refusing: () => _ = new WorldCameraRigCompiler.Cache().Resolve(anchors: ClientFixtures.NoAnchors, definition: document, domains: null!, mirror: mirror, program: program));
        Names(refusing: () => _ = new WorldSeatViewState().ResolveChase(anchors: ClientFixtures.NoAnchors, bodyOrientation: System.Numerics.Quaternion.Identity, definition: document, domains: null!, mirror: mirror, views: WorldViewDefaults.Absent));
        Names(refusing: () => _ = WorldSessionSceneEmitter.ResolveCamera(cameraName: null, domains: null!, height: 1u, mirror: north.Mirror, width: 1u));
        Names(refusing: () => _ = new WorldSessionSceneEmitter(domains: null!, effectiveCameraName: null, mirror: north.Mirror));
        Names(refusing: () => _ = new WorldRoutedScene(domains: null!, endpoint: north, hostFrame: static () => null));

        // The two roots that take a long list of services refuse the guard before anything else.
        foreach (var type in new[] { typeof(WorldFramePresenter), Assert.IsAssignableFrom<Type>(@object: Type.GetType(typeName: "Puck.World.WorldScreenBinder, Puck.World.Presentation")) }) {
            var constructor = Assert.Single(collection: type.GetConstructors());
            var arguments = constructor.GetParameters().Select(selector: static parameter => (parameter.ParameterType.IsValueType
                ? Activator.CreateInstance(type: parameter.ParameterType)
                : null)).ToArray();
            var thrown = Assert.IsType<ArgumentNullException>(@object: Assert.IsType<System.Reflection.TargetInvocationException>(@object: Record.Exception(testCode: () => constructor.Invoke(parameters: arguments))).InnerException);

            Assert.Equal(expected: "domains", actual: thrown.ParamName);
        }
    }
    // A routed view's sky clock and frame time are the destination's presentation clock, not the viewer's. That clock
    // interpolates by wall time between images, so the frame's time is bounded by readings taken either side of it.
    [Fact]
    public void ARoutedViewKeepsTheDestinationsPresentationTime() {
        using var north = Endpoint(definition: AwayDocument(), identity: Away, position: AwayPose);
        SdfFrame? viewer = null;
        var scene = new WorldRoutedScene(domains: new WorldValueDomainGuard(), endpoint: north, hostFrame: () => viewer);

        viewer = (Capture(source: scene.FrameSource) with {
            Clock = new PresentedTick(
                Fraction: 0d,
                Whole: 123456789UL
            ),
            Time = 3f,
        });

        var before = (float)north.Mirror.PresentationSeconds;
        var frame = Capture(source: scene.FrameSource);

        Assert.NotEqual(expected: viewer.Clock, actual: frame.Clock);
        Assert.Equal(actual: frame.Clock, expected: north.FollowState().Presented);
        Assert.InRange(actual: frame.Time, low: before, high: (float)north.Mirror.PresentationSeconds);
        Assert.NotEqual(expected: viewer.Time, actual: frame.Time);
        var time = frame.Time;

        north.Mirror.DeliverSnapshot(snapshot: Snapshot(authority: Away, position: AwayPose) with {
            EngineTick = 50400UL,
            Tick = 2UL,
        }, stream: default);
        var after = (float)north.Mirror.PresentationSeconds;
        var advanced = scene.FrameSource.CaptureOfflineFrame(deltaSeconds: 5f, height: 36U, interpolationAlpha: 1f, width: 64U)!;

        Assert.Equal(actual: advanced.Clock, expected: north.FollowState().Presented);
        Assert.Equal(actual: advanced.Clock.Whole, expected: 50400UL);
        Assert.InRange(actual: advanced.Time, low: after, high: (float)north.Mirror.PresentationSeconds);
        Assert.True(condition: (advanced.Time > time));
    }
}
