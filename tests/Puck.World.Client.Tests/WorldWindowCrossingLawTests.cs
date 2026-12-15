using System.Numerics;
using Puck.Maths;
using Puck.SdfVm.Views;
using Puck.World.Server;
using Xunit;
using static Puck.World.Testing.WindowCameraFixtures;
using static Puck.World.Testing.WindowCrossingFixtures;

namespace Puck.World.Client.Tests;

/// <summary>What a portal's window shows is what its traveler sees after walking through. The window maps the seat's
/// camera through the door's isometry (<see cref="WorldWindowProjectionMath"/>); a crossing maps the body through the
/// same isometry (<see cref="WorldFrameIsometry.MapArrival"/>) and carries the seat's view with it
/// (<see cref="WorldSeatViewState.Cross"/>). Both must agree for any authored pair, including one that turns the
/// traveler.</summary>
public sealed class WorldWindowCrossingLawTests {
    [Fact]
    public void VelocityPointsAtASingleOpeningAndTurningAwayDropsThePrediction() {
        var screen = new WorldScreen(0, new Vector3(0f, 1f, 0f), Vector3.UnitX, Vector3.UnitY, 1f, 1.2f, 0.01f, 0f,
            new WorldScreenSource.View("painting"), default);
        var foot = new Vector3(0.25f, 0f, 4f);
        var velocity = new Vector3(0f, 0f, -4f);
        var eye = new Puck.Abstractions.Cameras.CameraSnapshot(foot + Vector3.UnitY * 1.5f, Vector3.UnitX,
            Vector3.UnitY, -Vector3.UnitZ, 0.4f, 1.6f);
        Assert.False(WorldPortalReach.TryForecast(eye, screen, foot, velocity, 720f, 0.8f, out _));
        Assert.True(WorldPortalReach.TryForecast(eye, screen, foot, velocity, 720f, 1.3f, out var arrival));
        Assert.Equal(1f, arrival.Seconds);
        Assert.Equal(4f, arrival.Metres);
        Assert.Equal(720f, arrival.PixelHeight);
        Assert.False(WorldPortalReach.TryForecast(eye, screen, foot, -velocity, 720f, 2f, out _));
        Assert.False(WorldPortalReach.TryForecast(eye, screen, foot, Vector3.Zero, 720f, 2f, out _));
        Assert.False(WorldPortalReach.TryForecast(eye, screen, foot, velocity + 2f * Vector3.UnitX, 720f, 2f, out _));

        var source = WorldWindowFrustumFit.Glass(screen);
        var destination = source with { Right = -Vector3.UnitX, Normal = -Vector3.UnitZ, Origin = new Vector3(3f, 1f, -20f) };
        var mapped = arrival.Map(source, destination);
        Assert.Equal(new Vector3(3.25f, 1.5f, -20f), mapped.Position);
        Assert.Equal(eye.Forward, mapped.Forward);
        Assert.Equal(eye.TanHalfFieldOfView, mapped.TanHalfFieldOfView);
        Assert.Equal(foot + Vector3.UnitY * 1.5f, eye.Position);
    }

    [Fact]
    public void SharedSeatsRenderTheUnionOfSnappedSliversAndAnUnseenSeatAddsNothing() {
        var screen = new WorldScreen(0, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, 5f, 2f, 0.01f, 0f,
            new WorldScreenSource.View("glass"), default);
        var source = WorldWindowFrustumFit.Glass(screen);
        static Puck.Abstractions.Cameras.CameraSnapshot Eye(float x) =>
            new(new Vector3(x, 0f, 1f), Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ, 0.25f, 1f);
        var first = Eye(-3f);
        var second = Eye(1f);
        var seats = new WorldSeatViewports();
        seats.Publish(0, default, first, 800, 600);
        seats.Publish(1, default, second, 800, 600);
        seats.Publish(2, default, Eye(20f), 800, 600);
        seats.Publish(3, default, Eye(4f), 800, 600, routedAuthority: "other");
        var viewers = new WorldWindowViewers(seats);
        var left = WorldPortalVisibility.Window(first, screen);
        var right = WorldPortalVisibility.Window(second, screen);
        Assert.True(WorldWindowFrustumFit.TryFitWindow(in first, screen, source, source, out var fit, viewers));
        Assert.Equal(new Vector4(left.X, left.Y, right.Z, right.W), fit.Window);
        Assert.InRange(fit.Window.Z - fit.Window.X, 0.44f, 0.5f);
        Assert.Equal(MathF.Floor(left.X / WorldPortalVisibility.WindowStep), left.X / WorldPortalVisibility.WindowStep);
        Assert.Equal(MathF.Ceiling(right.Z / WorldPortalVisibility.WindowStep), right.Z / WorldPortalVisibility.WindowStep);
        var part = WorldWindowFrustumFit.Part(source, fit.Window);
        Assert.Equal(part.HalfWidth / part.HalfHeight, fit.Camera.AspectRatio, 4);
        Assert.Equal(1f, fit.Camera.Near, 4);
        Assert.True(WorldWindowFrustumFit.TryFitWindow(in first, screen, source, source, out var mirror, viewers, reflects: true));
        Assert.Equal(new Vector4(right.Z, left.Y, left.X, right.W), mirror.Window);

        var other = Eye(4f);
        var routed = new WorldWindowViewers(seats, "other");
        Assert.Equal(WorldPortalVisibility.Window(other, screen), WorldPortalVisibility.Window(other, screen, routed));
        seats.BeginFrame();
        var region = new Puck.Abstractions.Presentation.NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f);
        seats.Publish(0, region, other, 800, 600, routedAuthority: "other");
        Assert.Null(seats.Viewer);
        Assert.Equal(0f, seats.ViewerPixelsPerMetre);
        Assert.Equal(1200f, seats.PixelsPerMetreOf("other"));
        seats.Publish(1, region, first, 800, 400);
        Assert.Equal(first, seats.Viewer);
        Assert.Equal(800f, seats.ViewerPixelsPerMetre);
    }

    [Fact]
    public void NestedQualityChangesOnlyAtAnExtentStepAndHoldsThroughTheShrinkBand() {
        WorldNestedViewQuality[] table = [new(0.3f, IndirectLevels: 1), new(0.5f, IndirectLevels: 2)];
        static double Step(double share) => Puck.Hosting.RenderGraphExtent.Quantize(share);
        var step = Step(table[0].Share);
        Assert.Equal(0, WorldRenderSettings.NestedRowIndex(table, 0.299, -1));
        Assert.Equal(0, WorldRenderSettings.NestedRowIndex(table, step, 0));
        Assert.Equal(1, WorldRenderSettings.NestedRowIndex(table, double.BitIncrement(step), 0));
        Assert.Equal(1, WorldRenderSettings.NestedRowIndex(table, 0.299, 1));
        Assert.Equal(0, WorldRenderSettings.NestedRowIndex(table, 0.25, 1));
        Assert.Equal(2, WorldRenderSettings.NestedRowIndex(table, 1d, 1));
    }

    [Fact]
    public void AWindowDemandsOnlyTheHeightItsViewerCanRead() {
        var camera = new Puck.Abstractions.Cameras.CameraSnapshot(AspectRatio: 1f, Forward: -Vector3.UnitZ,
            Position: Vector3.Zero, Right: Vector3.UnitX, TanHalfFieldOfView: 0.25f, Up: Vector3.UnitY);
        var fit = new WorldWindowFit(camera, new Vector4(0f, 0f, 1f, 1f));
        Assert.Equal(0f, WorldWindowFrustumFit.DisplayDemand(null, 800f, 720f));
        Assert.Equal(0f, WorldWindowFrustumFit.DisplayDemand(fit, 0f, 720f));
        Assert.Equal(0f, WorldWindowFrustumFit.DisplayDemand(fit, 800f, 0f));
        Assert.Equal(400f, WorldWindowFrustumFit.DisplayDemand(fit, 800f, null));
        Assert.Equal(35f, WorldWindowFrustumFit.DisplayDemand(fit, 800f, 35f));
    }

    // THE LAW: a seat that walks through a door looks along what the door's window showed it. The window maps the
    // seat camera's eye and view direction through the pair's isometry; the crossing maps the body through it, and
    // the seat's view follows. A pair 180 degrees apart (the identity) agrees without any turn; a pair authored at one
    // yaw turns the traveler by a half turn, and 37/250 by an arbitrary angle whose sign a mirrored turn would get
    // wrong. The red leg is a crossing that does not carry the view: a world-referenced look keeps its old heading.
    [InlineData(180f, 0f, WorldSeatYawReference.World)]
    [InlineData(180f, 180f, WorldSeatYawReference.World)]
    [InlineData(37f, 250f, WorldSeatYawReference.World)]
    [InlineData(180f, 180f, WorldSeatYawReference.Body)]
    [InlineData(37f, 250f, WorldSeatYawReference.Body)]
    [Theory]
    public void ASeatLooksAfterACrossingAlongWhatTheDoorsWindowShowed(float sourceYaw, float destinationYaw, WorldSeatYawReference yawReference) {
        var source = Face(
            origin: new Vector3(x: 0f, y: 1.5f, z: -6f),
            yawDegrees: sourceYaw
        );
        var destination = Face(
            origin: new Vector3(x: 3f, y: 1.5f, z: -10f),
            yawDegrees: destinationYaw
        );
        var sourceFrame = Frame(face: source);
        var destinationFrame = Frame(face: destination);
        var document = Fixtures.BuildDocument();
        var definition = (document with {
            ViewsRaw = document.Views with {
                SeatControlRaw = document.Views.SeatControl with { YawReference = yawReference },
            },
        });
        var mirror = new WorldStateMirror(view: new WorldDocumentStateView(definition: () => definition));
        var position = new Vector3(x: 0.4f, y: 0f, z: -5.8f);
        var yaw = FixedQ4816.FromDouble(value: 2.9);
        var view = new WorldSeatViewState();

        view.RecenterLook(
            targetYaw: 0.9f,
            views: definition.Views
        );

        var (eye, target) = Camera(
            definition: definition,
            mirror: mirror,
            orientation: Heading(yaw: yaw),
            position: position,
            view: view
        );
        var dynamics = new SdfCameraDynamics(
            Damping: 1f,
            Frequency: 2f,
            Response: 0f
        );
        var seeded = eye;

        view.Follow(
            deltaSeconds: (1f / 60f),
            dynamics: in dynamics,
            enabled: true,
            eye: ref seeded,
            target: ref target
        );

        // What the window shows: the seat camera mapped through the door.
        var windowEye = WorldWindowProjectionMath.MapPoint(
            destination: destination,
            point: eye,
            source: source
        );
        var windowDirection = WorldWindowProjectionMath.MapVector(
            destination: destination,
            source: source,
            vector: Vector3.Normalize(value: (target - eye))
        );

        // The crossing: the body mapped through the door, and the seat's view carried with it.
        var arrival = WorldFrameIsometry.MapArrival(
            destination: in destinationFrame,
            source: in sourceFrame,
            travelerPlanarVelocity: FixedVector3.Zero,
            travelerPosition: FixedVector3.FromVector3(value: position),
            travelerVerticalVelocity: FixedQ4816.Zero,
            travelerYawRadians: yaw
        );

        view.Cross(
            turn: WorldSeatViewState.ArrivalTurn(yawDelta: (arrival.YawRadians - yaw)),
            yawReference: yawReference
        );

        // The body faces along the window's mapping of its own facing.
        Near(
            actual: Vector3.Transform(
                rotation: Heading(yaw: arrival.YawRadians),
                value: Vector3.UnitZ
            ),
            expected: WorldWindowProjectionMath.MapVector(
                destination: destination,
                source: source,
                vector: Vector3.Transform(
                    rotation: Heading(yaw: yaw),
                    value: Vector3.UnitZ
                )
            ),
            what: "body facing"
        );

        var (arrivedEye, arrivedTarget) = Camera(
            definition: definition,
            mirror: mirror,
            orientation: Heading(yaw: arrival.YawRadians),
            position: arrival.Position.ToVector3(),
            view: view
        );

        Near(
            actual: Vector3.Normalize(value: (arrivedTarget - arrivedEye)),
            expected: windowDirection,
            what: "camera direction"
        );
        Near(
            actual: arrivedEye,
            expected: windowEye,
            what: "camera eye"
        );

        // The eased boom turned with the view, so the first eased frame after the crossing holds the framing rather
        // than swinging round from the heading the seat left with.
        var eased = arrivedEye;

        view.Follow(
            deltaSeconds: (1f / 60f),
            dynamics: in dynamics,
            enabled: true,
            eye: ref eased,
            target: ref arrivedTarget
        );
        Near(
            actual: eased,
            expected: arrivedEye,
            what: "eased eye"
        );
    }
}
