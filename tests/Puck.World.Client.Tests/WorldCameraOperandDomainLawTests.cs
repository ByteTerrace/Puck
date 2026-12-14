using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.SdfVm;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>
/// CONTRACT UNDER TEST: every finite number a camera program's operand admits presents a finite camera. A keyed
/// operand blends between its keys without leaving the interval they span, a path fraction wraps (closed) or clamps
/// (open) in fraction space, so no finite operand reaches the curve as an infinite arc length, and the pose a rig
/// resolves builds a <see cref="CameraSnapshot"/>.
/// </summary>
public sealed class WorldCameraOperandDomainLawTests {
    private const string CurveName = "loop";
    private const float LoopRadius = 10f;

    private static readonly SdfAnchor Origin = new(
        Orientation: Quaternion.Identity,
        Position: Vector3.Zero
    );

    // Three 120-degree arcs close a circle of LoopRadius.
    private static WorldCurveRow Loop(bool closed) {
        static WorldCurveKnot Knot(int index) {
            var angle = (index * ((2f * MathF.PI) / 3f));

            return new WorldCurveKnot(
                Position: new DocumentVector3(
                    x: (-LoopRadius + (LoopRadius * MathF.Cos(x: angle))),
                    y: 0f,
                    z: (LoopRadius * MathF.Sin(x: angle))
                ),
                TangentYaw: MathF.IEEERemainder(
                    x: (angle + (MathF.PI / 2f)),
                    y: (2f * MathF.PI)
                ),
                Curvature: (1f / LoopRadius)
            );
        }

        return new WorldCurveRow(
            Name: CurveName,
            Knots: [Knot(index: 0), Knot(index: 1), Knot(index: 2)],
            Closed: closed
        );
    }
    private static WorldDefinition PathDocument(BindableScalar fraction, bool closed) => Fixtures.BuildDocument() with {
        CamerasRaw = [
            new WorldCamera(
                Anchor: null,
                Name: "probe",
                RenderHeight: 240u,
                RenderWidth: 320u,
                Rig: new WorldCameraProgram(
                    Name: "probe-rig",
                    Operations: [
                        new WorldCameraProgramOp.Path(Curve: CurveName, Fraction: fraction),
                        new WorldCameraProgramOp.FieldOfView(FieldOfViewRadians: new BindableScalar(literal: 1f)),
                    ],
                    Version: WorldCameraProgram.CurrentVersion
                )
            ),
        ],
        CurvesRaw = [Loop(closed: closed)],
        TimelineRaw = new WorldTimelineSection(Clocks: [new WorldClock(Name: "day", PeriodSeconds: 100d)]),
    };
    // The fraction halfway between two keys on a clock of 100 seconds: the keys sit at 0 and 50, the presentation at 25.
    private static BindableScalar Keyed(float first, float second) => new(keys: new WorldKeyTrack<BindableScalar>(
        clock: "day",
        keys: [
            new WorldKey<BindableScalar>(At: 0d, Ease: WorldEase.Linear, Value: first),
            new WorldKey<BindableScalar>(At: 50d, Ease: WorldEase.Linear, Value: second),
        ]
    ));
    [Fact]
    public void APortalCameraCanFollowWithoutInstallingTheSceneMirror() {
        var document = PathDocument(new BindableScalar(literal: 0.25f), closed: true);
        var session = new WorldSessionMirror(placeholder: document);
        session.DeliverDefinition(definition: document, version: default, stream: default);
        var scoped = session.FollowCamera(document.Cameras[0]);
        var first = WorldSessionSceneEmitter.ResolveCamera(session, "probe", 320, 240, new WorldValueDomainGuard());
        Assert.NotSame(scoped, session.FollowState());
        var full = WorldSessionSceneEmitter.ResolveCamera(session, "probe", 320, 240, new WorldValueDomainGuard());
        Assert.Equal(full, first);
    }

    [Fact]
    public void APortalCameraTracksBoundOperandsWithoutConsumingPendingRows() {
        var bound = PathDocument(new BindableScalar(binding: $"state.{WorldValueDomainLawTests.Row}"), closed: true);
        var initial = ValueDomainFixtures.WithRow(definition: bound, value: 0.15d);
        var updated = ValueDomainFixtures.WithRow(definition: bound, value: 0.65d);
        var session = new WorldSessionMirror(placeholder: initial);

        var activation = Guid.NewGuid();

        session.DeliverDefinition(definition: initial, version: new Puck.World.Protocol.WorldDocumentVersion(Activation: activation, Sequence: 1L), stream: default);

        var domains = new WorldValueDomainGuard();
        var atStart = WorldSessionSceneEmitter.ResolveCamera(session, "probe", 320, 240, domains);

        session.DeliverDefinition(definition: updated, version: new Puck.World.Protocol.WorldDocumentVersion(Activation: activation, Sequence: 2L), stream: default);

        var afterUpdate = WorldSessionSceneEmitter.ResolveCamera(session, "probe", 320, 240, domains);

        Assert.NotEqual(atStart.Position, afterUpdate.Position);
        Assert.Equal(afterUpdate, WorldSessionSceneEmitter.ResolveCamera(session, "probe", 320, 240, new WorldValueDomainGuard()));
    }

    private static (Vector3 Eye, Vector3 Target, float FovRadians) Present(WorldDefinition definition) {
        var mirror = ClientFixtures.StateMirror(
            definition: definition,
            engineTick: (25UL * FixedTickConversion.TicksPerSecond)
        );

        return WorldCameraRigCompiler.Compile(anchors: ClientFixtures.NoAnchors, domains: new WorldValueDomainGuard(),
            definition: definition,
            mirror: mirror,
            program: definition.Cameras[0].Rig
        ).Resolve(
            anchor: in Origin
        );
    }
    private static void AssertBuildsACamera((Vector3 Eye, Vector3 Target, float FovRadians) pose, string context) {
        Assert.True(condition: (float.IsFinite(f: pose.Eye.X) && float.IsFinite(f: pose.Eye.Y) && float.IsFinite(f: pose.Eye.Z)), userMessage: $"{context}: eye {pose.Eye}");
        Assert.True(condition: (float.IsFinite(f: pose.Target.X) && float.IsFinite(f: pose.Target.Y) && float.IsFinite(f: pose.Target.Z)), userMessage: $"{context}: target {pose.Target}");

        _ = CameraSnapshot.LookAt(
            fieldOfViewRadians: pose.FovRadians,
            position: pose.Eye,
            target: pose.Target,
            viewportHeight: 240u,
            viewportWidth: 320u
        );
    }

    [InlineData(true)]
    [InlineData(false)]
    [Theory]
    public void A_keyed_path_fraction_between_the_extreme_finite_keys_blends_to_their_midpoint(bool closed) {
        var extreme = PathDocument(closed: closed, fraction: Keyed(first: -3e38f, second: 3e38f));
        var origin = PathDocument(closed: closed, fraction: new BindableScalar(literal: 0f));

        // Both keys are finite, so the validator admits the document.
        Assert.True(condition: WorldDefinitionValidator.TryValidate(definition: extreme, neighbours: null, reason: out var reason), userMessage: reason);

        var presented = Present(definition: extreme);

        AssertBuildsACamera(context: "keys -3e38 and 3e38 sampled halfway", pose: presented);
        // The halfway point of the two keys is zero: the curve's start, which the control rig presents exactly.
        Assert.Equal(expected: Present(definition: origin).Eye, actual: presented.Eye);
    }
    [InlineData(3e38f, true)]
    [InlineData(-3e38f, true)]
    [InlineData(3e38f, false)]
    [InlineData(-3e38f, false)]
    [Theory]
    public void A_finite_literal_path_fraction_presents_a_finite_camera(float fraction, bool closed) {
        var definition = PathDocument(closed: closed, fraction: new BindableScalar(literal: fraction));

        Assert.True(condition: WorldDefinitionValidator.TryValidate(definition: definition, neighbours: null, reason: out var reason), userMessage: reason);
        AssertBuildsACamera(
            context: $"fraction {fraction}, {(closed ? "closed" : "open")}",
            pose: Present(definition: definition)
        );
    }
    [InlineData(-1d)]
    [InlineData(0d)]
    [InlineData(4d)]
    [Theory]
    public void A_bound_field_of_view_outside_the_cameras_range_presents_a_camera_that_builds(double written) {
        var bound = Fixtures.BuildDocument() with {
            CamerasRaw = [
                new WorldCamera(
                    Anchor: null,
                    Name: "probe",
                    RenderHeight: 240u,
                    RenderWidth: 320u,
                    Rig: new WorldCameraProgram(
                        Name: "probe-rig",
                        Operations: [new WorldCameraProgramOp.FieldOfView(FieldOfViewRadians: new BindableScalar(binding: $"state.{WorldValueDomainLawTests.Row}"))],
                        Version: WorldCameraProgram.CurrentVersion
                    )
                ),
            ],
        };
        var live = ValueDomainFixtures.WithRow(definition: bound, value: written);

        AssertBuildsACamera(
            context: $"field of view row written {written}",
            pose: Present(definition: live)
        );
    }
    [Fact]
    public void The_seat_chase_rig_reports_a_bound_blend_weight_a_live_write_moves_out_of_its_domain() {
        const float Low = 0.5f;
        const float High = 1.5f;

        static WorldCamera Framing(string name, float fieldOfView) => new(
            Anchor: null,
            Name: name,
            RenderHeight: 240u,
            RenderWidth: 320u,
            Rig: new WorldCameraProgram(
                Name: $"{name}-rig",
                Operations: [new WorldCameraProgramOp.FieldOfView(FieldOfViewRadians: new BindableScalar(literal: fieldOfView))],
                Version: WorldCameraProgram.CurrentVersion
            )
        );

        // views.seatRig blends two framings by a weight bound to a row that starts inside [0, 1].
        var seatRig = new WorldCameraProgram(
            Name: "seat-rig",
            Operations: [new WorldCameraProgramOp.Blend(A: "low-rig", B: "high-rig", Weight: new BindableScalar(binding: $"state.{WorldValueDomainLawTests.Row}"))],
            Version: WorldCameraProgram.CurrentVersion
        );
        var views = WorldViewDefaults.Absent with { SeatRigRaw = seatRig };
        var document = Fixtures.BuildDocument() with {
            CamerasRaw = [Framing(fieldOfView: Low, name: "low"), Framing(fieldOfView: High, name: "high")],
            ViewsRaw = views,
        };
        var world = new WorldValueDomainLawTests.LiveWorld(definition: ValueDomainFixtures.WithRow(definition: document, value: 0.5d));
        var domains = new WorldValueDomainGuard();
        var reports = new List<string>();
        var seat = new WorldSeatViewState();

        domains.Report = reports.Add;

        float Chase() => seat.ResolveChase(
            anchors: ClientFixtures.NoAnchors,
            bodyOrientation: Quaternion.Identity,
            definition: world.Current,
            domains: domains,
            mirror: world.Mirror,
            views: views
        ).Resolve(
            anchor: in Origin
        ).FovRadians;

        Assert.Equal(expected: 1f, actual: Chase(), tolerance: 1e-6f);
        Assert.Empty(collection: reports);

        // A live write moves the row to 2: the weight presents 1, the second framing, and the sink hears of it once.
        world.Set(definition: ValueDomainFixtures.WithRow(definition: document, value: 2d));

        Assert.Equal(expected: High, actual: Chase(), tolerance: 1e-6f);
        Assert.Equal(expected: High, actual: Chase(), tolerance: 1e-6f);
        Assert.Single(collection: reports);
        Assert.Contains(expectedSubstring: $"views.seatRig.operations[0].weight reads 2 from state.{WorldValueDomainLawTests.Row}", actualString: reports[0]);
    }
}
