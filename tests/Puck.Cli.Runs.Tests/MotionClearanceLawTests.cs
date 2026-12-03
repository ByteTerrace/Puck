using System.Numerics;
using Puck.Cli.Motion;
using Puck.Confinement;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// CONTRACT UNDER TEST: the camera clearance check of <c>puck motion</c>, over a self-contained motion studio fixture.
/// The four <c>motion</c> cameras, resolved from their rigs against body 0's pose, stand in open air with a clear line
/// to the aim point on the open floor; a pose against a wall puts an eye in it and the check names the camera, the tick
/// and what blocked it; a pole between an eye and the body blocks the line and is named.
/// </summary>
public sealed class MotionClearanceLawTests : IDisposable {
    private const string StudioFixtureSource = """
        schema: "puck.world.definition.v1"
        documentId: "motion-clearance-fixture"

        bodies {
          capacity: 1
        }
        collision {
          contactSkin: 0.02
          defaultHold: false
          gradientProbe: 0
          gridCellSize: 0
          maxIterations: 4
          maxSlopeDegrees: 60
          requirements []
        }
        bodyMotionPrograms [
          {
            kind: Motion
            name: "walk"
            operations [ResolveHold]
            version: "puck.body.program.v1"
          }
        ]
        kits [
          {
            bodyContact: Overlap
            bodyMotionProgram: "walk"
            motion {
              holds [{ name: "held", bond: Free, hold: None }]
              shaping [{ along {} }]
              speed { value: 0.001 }
              turn { rate: 0.001 }
            }
            name: "fixture"
          }
        ]
        views {
          seatControl {
            boom { minimum: 1.5, maximum: 12, step: 0.6 }
            maxPitch: 1.4
            minPitch: -1.4
            yawReference: "World"
          }
          seatRig {
            name: "fixture-rig"
            version: "puck.camera.program.v1"
            operations [
              { $type: "anchor", subject { $type: "reference" } }
              { $type: "orbit", distance: 4, pitch: 0.3, yaw: 0 }
              { $type: "lookAt", subject { $type: "reference" }, targetOffset [0, 1, 0], worldAxes: true }
              { $type: "fieldOfView", fieldOfViewRadians: 0.7 }
            ]
          }
          layout "play" {
            seatCount: 0
            slots [{ x: 0, y: 0, width: 1, height: 1 }]
          }
        }

        let motionShots = [
          { name: "motion-profile", eye [-5.2, 1.1, 0], aim [0, 1.0, 0], fov: 0.62, worldAxes: false }
          { name: "motion-front", eye [0.9, 1.3, -5.2], aim [0, 1.0, 0], fov: 0.62, worldAxes: false }
          { name: "motion-feet", eye [-2.2, 0.35, -0.4], aim [0, 0.35, 0], fov: 0.7, worldAxes: false }
          { name: "motion-turn", eye [-3.8, 3.0, 3.8], aim [0, 1.0, 0], fov: 0.7, worldAxes: true }
          { name: "motion-rear", eye [0.9, 3.5, 5.0], aim [0, 0.9, 0], fov: 0.75, worldAxes: false }
        ]

        cameras: map(motionShots, shot => {
          name: shot.name
          anchor: entity(index: 0)
          rig {
            name: shot.name
            version: "puck.camera.program.v1"
            operations [
              { $type: "anchor", subject { $type: "reference" } }
              { $type: "offset", value: shot.eye, worldAxes: shot.worldAxes }
              { $type: "lookAt", subject { $type: "reference" }, targetOffset: shot.aim, worldAxes: true }
              { $type: "fieldOfView", fieldOfViewRadians: shot.fov }
            ]
          }
          renderWidth: 960
          renderHeight: 540
        })

        prototypes {
          prototype "studio-floor" {
            document {
              name: "studio-floor"
              schema: "puck.creation.v2"
              palette [{ color: "#A0A0A0" }]
              shape Box "slab" {
                material: 0
                position [0, -0.25, 0]
                scale [60, 0.25, 60]
              }
            }
          }
          prototype "avatar-studio" {
            document {
              name: "avatar-studio"
              schema: "puck.creation.v2"
              palette [{ color: "#B0B0B0" }]
              shape Box "back-wall" {
                material: 0
                position [0, 4, 0]
                scale [40, 4, 0.5]
              }
            }
          }
          prototype "studio-grid" {
            document {
              name: "studio-grid"
              schema: "puck.creation.v2"
              palette [{ color: "#C8A040" }]
              shape Cylinder "pole" {
                material: 0
                position [0, 2, 0]
                scale [0.15, 2, 0.15]
              }
            }
          }
        }

        placements {
          placement "studio-floor" {
            prototype: "studio-floor"
            position [40, 0, -45]
            solid
          }
          placement "avatar-studio" {
            prototype: "avatar-studio"
            position [40, 0, -24]
            solid
          }
          placement "studio-grid" {
            prototype: "studio-grid"
            position [38, 0, -38]
            solid
          }
        }
        """;

    private static readonly string[] MotionCameras = ["motion-profile", "motion-front", "motion-feet", "motion-turn"];
    private static readonly string[] CourseCameras = ["motion-profile", "motion-rear", "motion-feet", "motion-turn"];

    private readonly string m_directory = Directory.CreateTempSubdirectory(prefix: "puck-motion-clearance-").FullName;
    private readonly MotionClearance m_studio;

    public MotionClearanceLawTests() {
        var worldPath = Path.Combine(path1: m_directory, path2: "studio-fixture.puck");

        File.WriteAllText(contents: StudioFixtureSource, path: worldPath);
        Assert.True(condition: MotionClearance.TryCreate(clearance: out var clearance, error: out var error, worldPath: worldPath), userMessage: error);
        m_studio = clearance!;
    }

    public void Dispose() => ConfinedDirectory.RemoveTree(path: m_directory);

    private static string Where(float x, float y, float z, int yaw = 0) => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"[body.where: body:0 pos=({x:0.00}, {y:0.00}, {z:0.00}) yaw={yaw}° pitch=0° roll=0° facts=grounded]");
    private static MotionPlannedScenario Planned() {
        var scenario = new MotionScenario(Name: "probe", Note: string.Empty, Form: MotionForm.Suited, Pose: new MotionPose(Spawn: null, X: 0d, Y: 0d, YawDegrees: 0d, Z: 0d), Settle: 10, Tail: 0, Steps: [], Capture: [0]);

        return new MotionPlannedScenario(ArmTick: 0UL, Lines: [], ResetTick: 0UL, Scenario: scenario, Stills: [], ZeroTick: 10UL);
    }
    private static MotionStillResult Still(string where, int offset = 0) => new(Contacts: string.Empty, Hash: null, Offset: offset, Pose: null, Rig: null, Slots: new Dictionary<string, string>(), Tick: (10UL + ((ulong)offset)), Where: where);

    [InlineData(32f, -30f)]
    [InlineData(32f, -38f)]
    [InlineData(32f, -50f)]
    [InlineData(48f, -41f)]
    [Theory]
    public void TheMotionCamerasAreClearOnTheOpenFloor(float x, float z) {
        var problems = m_studio.Check(cameras: MotionCameras, scenario: Planned(), stills: [Still(where: Where(x: x, y: 0.01f, z: z))]);

        Assert.Empty(collection: problems);
    }
    [Fact]
    public void TheCourseCamerasAreClearAtEveryCourseScenarioStart() {
        foreach (var z in new[] { -30f, -37f, -44.5f, -55.4f, -63f }) {
            var problems = m_studio.Check(cameras: CourseCameras, scenario: Planned(), stills: [Still(where: Where(x: 60f, y: 0.01f, z: z))]);

            Assert.True(condition: (problems.Count == 0), userMessage: string.Join(separator: Environment.NewLine, values: problems));
        }
    }
    [Fact]
    public void AnEyeInAWallIsNamedByScenarioTickCameraAndWhatBlockedIt() {
        // The back wall stands at z -24: 2.5 m from the wall the world-axes eye, 3.8 m behind the body, is outside the room and sees her through it.
        var problems = m_studio.Check(cameras: MotionCameras, scenario: Planned(), stills: [Still(offset: 7, where: Where(x: 32f, y: 0.01f, z: -26.5f))]);
        var turn = Assert.Single(collection: problems, predicate: static problem => problem.Contains(comparisonType: StringComparison.Ordinal, value: "'motion-turn'"));

        Assert.StartsWith(actualString: turn, expectedStartString: "scenario 'probe' tick 17 (t+7): camera 'motion-turn' is blocked: ");
        Assert.Contains(actualString: turn, expectedSubstring: "avatar-studio");
    }
    [Fact]
    public void APoleBetweenAnEyeAndTheBodyBlocksTheLine() {
        // The profile eye stands 5.2 m to the body's left (x 35.3 to x 40.5): the pole at x 38, z -38 sits between them.
        Assert.True(condition: m_studio.TryResolve(camera: "motion-profile", eye: out var eye, position: new Vector3(x: 40.5f, y: 0.01f, z: -38f), target: out var target, yawDegrees: 0d));

        var why = m_studio.Blocked(eye: eye, target: target);

        Assert.NotNull(@object: why);
        Assert.Contains(actualString: why, expectedSubstring: "studio-grid");
    }
    [Fact]
    public void ACameraTheWorldDoesNotHaveAndAMissingPoseAreNamedNotSkipped() {
        var missing = m_studio.Check(cameras: ["no-such-camera"], scenario: Planned(), stills: [Still(where: Where(x: 32f, y: 0.01f, z: -38f))]);

        Assert.Contains(expectedSubstring: "no camera program", actualString: Assert.Single(collection: missing));

        var unread = m_studio.Check(cameras: MotionCameras, scenario: Planned(), stills: [Still(where: string.Empty)]);

        Assert.Contains(expectedSubstring: "pose was not read", actualString: Assert.Single(collection: unread));
        Assert.False(condition: m_studio.TryResolve(camera: "no-such-camera", eye: out _, position: default, target: out _, yawDegrees: 0d));
    }
}
