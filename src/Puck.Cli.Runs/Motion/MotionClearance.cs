using System.Globalization;
using System.Numerics;

using Puck.Cli.Mesh;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance.Queries;
using Puck.World;
using Puck.World.Client;
using Puck.SignedDistance;

namespace Puck.Cli.Motion;

/// <summary>Judges whether the slot cameras of a layout see a body: the eyes stand clear of the world's geometry and the line from each
/// eye to the camera's aim point crosses none. A slot that shows a seat's own view is checked at the eye its still's camera read
/// names, and fails only an eye inside geometry.</summary>
public interface IMotionClearance {
    /// <summary>Checks one scenario's stills.</summary>
    /// <param name="scenario">The scenario as laid out on ticks.</param>
    /// <param name="stills">The scenario's stills, each with the <c>body.where 0</c> read of its tick.</param>
    /// <param name="cameras">The cameras of the layout the scenario ran in.</param>
    /// <returns>One line for each camera blocked at each still, naming the scenario, the tick, the camera and what blocked it; empty when
    /// every eye at every still is clear.</returns>
    IReadOnlyList<string> Check(MotionPlannedScenario scenario, IReadOnlyList<MotionStillResult> stills, IReadOnlyList<string> cameras);
}
/// <summary>
/// The camera clearance check of <c>puck motion</c>, made on the CPU from the world's own documents. Each slot camera's rig is
/// compiled as the World compiles it (<see cref="WorldCameraRigCompiler"/>) and resolved against body 0's pose at the still's tick,
/// giving the eye and the aim point a frame would use. The geometry is the one the seat camera's clearance keeps its eye out of
/// (<see cref="WorldCameraClearance"/>): the world's presentation query field (<see cref="WorldPresentationField"/>), its solid
/// placements and screens, which holds no body. An eye is blocked when a sphere of
/// the eye radius the seat framing's clearance op authors (<see cref="WorldCameraProgramOp.Clearance.EyeRadius"/>) about it overlaps geometry, and the sight line is blocked when a thin sphere swept from
/// the eye to the aim point hits geometry before the point. A camera whose program anchors on something other than its
/// reference (a placement it rides, an entity, a point) stands where that subject is, which body 0's pose does not say:
/// it is judged only at the eye the still's camera read names for it, failing an eye inside geometry, and is otherwise
/// not judged.
/// </summary>
public sealed class MotionClearance : IMotionClearance {
    /// <summary>The radius, in metres, of the sphere swept along a camera's sight line.</summary>
    public const float SightRadius = 0.05f;
    /// <summary>How far short of the aim point, in metres, a sight line is judged: the surface the body stands on is not an obstruction.</summary>
    public const float AimSkin = 0.2f;

    private static readonly FixedQ4816 FixedSightRadius = FixedQ4816.FromDouble(value: SightRadius);

    private readonly WorldDefinition m_definition;
    private readonly WorldQueryField m_field;
    private readonly Dictionary<string, IWorldCameraProgramRig> m_rigs = new(comparer: StringComparer.Ordinal);
    private readonly IReadOnlyList<WorldPlacement> m_placements;
    // The cameras whose program anchors on a subject other than its reference, which body 0's pose cannot place.
    private readonly HashSet<string> m_anchoredElsewhere = new(comparer: StringComparer.Ordinal);

    private MotionClearance(WorldDefinition definition, WorldQueryField field, IReadOnlyList<WorldPlacement> placements, WorldClient client) {
        m_definition = definition;
        m_field = field;
        m_placements = placements;

        var domains = new WorldValueDomainGuard();
        var anchors = WorldAnchorPoses.Over(source: client);

        foreach (var camera in definition.Cameras) {
            if (camera.Rig is { } rig) {
                m_rigs[camera.Name] = WorldCameraRigCompiler.Compile(anchors: anchors, definition: definition, domains: domains, mirror: client.StateMirror, program: rig);
                if (rig.Operations.OfType<WorldCameraProgramOp.Anchor>().Any(predicate: static op => (op.Subject is not (WorldCameraSubject.Reference or WorldCameraSubject.Seat)))) {
                    _ = m_anchoredElsewhere.Add(item: camera.Name);
                }
            }
        }
    }

    /// <summary>Reads a world and builds the geometry its cameras are checked against.</summary>
    /// <param name="worldPath">The world: a package folder or a document.</param>
    /// <param name="clearance">The check, or <see langword="null"/> when the method returns <see langword="false"/>.</param>
    /// <param name="error">Why the world could not be read, or empty.</param>
    /// <returns><see langword="true"/> when the check was built.</returns>
    public static bool TryCreate(string worldPath, out MotionClearance? clearance, out string error) {
        clearance = null;

        if (!CliWorldDocuments.TryLoad(definition: out var definition, fullPath: out var fullPath, path: worldPath, reason: out var reason)) {
            error = $"'{fullPath}': {reason}";

            return false;
        }

        var usable = WorldPlacementStamper.Queryable(definition: definition, placements: definition.Placements);

        if (WorldPresentationField.Of(definition: definition, wait: Puck.Abstractions.Waiting.WaitDeadline.In(budget: TimeSpan.FromMinutes(minutes: 10))) is not { } field) {
            error = $"'{fullPath}': the world built no presentation query field";

            return false;
        }

        var inert = new RestScene.Inert();
        var client = new WorldClient(
            composition: new WorldCompositionState(),
            definition: definition,
            roster: new PlayerRoster(definition: definition, link: inert, seatBindings: new WorldSeatBindings(definition: definition)),
            seatRouter: new WorldSeatAuthorityRouter()
        );

        clearance = new MotionClearance(client: client, definition: definition, field: field, placements: usable);
        error = string.Empty;

        return true;
    }
    /// <summary>Resolves the eye and the aim point of a camera for a body.</summary>
    /// <param name="camera">The camera's name.</param>
    /// <param name="position">Body 0's world position.</param>
    /// <param name="yawDegrees">Body 0's heading, in degrees; 0 faces -Z and positive turns left.</param>
    /// <param name="eye">The eye, in metres.</param>
    /// <param name="target">The aim point, in metres.</param>
    /// <returns><see langword="false"/> when the world has no such camera program.</returns>
    public bool TryResolve(string camera, Vector3 position, double yawDegrees, out Vector3 eye, out Vector3 target) {
        eye = default;
        target = default;

        if (!m_rigs.TryGetValue(key: camera, value: out var rig)) {
            return false;
        }

        var anchor = new SdfAnchor(Orientation: Quaternion.CreateFromAxisAngle(angle: ((float)double.DegreesToRadians(degrees: yawDegrees)), axis: Vector3.UnitY), Position: position);

        (eye, target, _) = rig.Resolve(anchor: in anchor);

        return true;
    }
    /// <summary>Says what blocks a camera, if anything.</summary>
    /// <param name="eye">The eye, in metres.</param>
    /// <param name="target">The aim point, in metres.</param>
    /// <returns>A description of the obstruction, or <see langword="null"/> when the eye is clear and sees the point.</returns>
    public string? Blocked(Vector3 eye, Vector3 target) {
        var fixedEye = FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: eye));

        // The radius the world's chase eye keeps clear: its seat framing's clearance op, or none.
        var eyeRadius = (WorldCameraPrograms.SeatFraming(views: m_definition.Views)?.ClearanceOp?.EyeRadius.Literal ?? 0f);

        if (m_field.Overlap(center: fixedEye, radius: FixedQ4816.FromDouble(value: eyeRadius))) {
            return $"the eye {new VectorText(decimals: 2, padded: true, value: eye)} is inside geometry or within {eyeRadius.ToString(provider: CultureInfo.InvariantCulture)} m of it, {NearestPlacement(point: eye)}";
        }

        var offset = (target - eye);
        var length = offset.Length();

        if (!(length > AimSkin)) {
            return null;
        }

        var direction = FixedVector3.FromVector3(value: (offset / length)).Normalize();

        if (!m_field.SphereCast(dir: direction, hit: out var hit, maxDist: FixedQ4816.FromDouble(value: (length - AimSkin)), origin: fixedEye, radius: FixedSightRadius)) {
            return null;
        }

        var point = (eye + ((offset / length) * ((float)((double)hit.Distance))));

        return $"the line from the eye {new VectorText(decimals: 2, padded: true, value: eye)} to the aim point {new VectorText(decimals: 2, padded: true, value: target)} meets geometry {((double)hit.Distance).ToString(format: "0.00", provider: CultureInfo.InvariantCulture)} m out at {new VectorText(decimals: 2, padded: true, value: point)}, {NearestPlacement(point: point)}";
    }
    /// <summary>Returns the signed distance from a point to the world's static geometry.</summary>
    /// <param name="point">The point, in metres.</param>
    /// <returns>The distance in metres, negative inside geometry, or <see langword="null"/> where the field reads nothing.</returns>
    public float? Distance(Vector3 point) => (m_field.TryDistance(distance: out var distance, position: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point)))
        ? ((float)((double)distance))
        : null);
    /// <inheritdoc/>
    public IReadOnlyList<string> Check(MotionPlannedScenario scenario, IReadOnlyList<MotionStillResult> stills, IReadOnlyList<string> cameras) {
        var problems = new List<string>();

        foreach (var still in stills) {
            var where = $"scenario '{scenario.Scenario.Name}' tick {still.Tick.ToString(provider: CultureInfo.InvariantCulture)} (t+{still.Offset.ToString(provider: CultureInfo.InvariantCulture)})";

            if (!MotionRig.TryPoseOf(answer: still.Where, position: out var position, yawDegrees: out var yaw)) {
                problems.Add(item: $"scenario '{scenario.Scenario.Name}' tick {still.Tick.ToString(provider: CultureInfo.InvariantCulture)}: the body's pose was not read, so no camera could be checked");

                continue;
            }

            foreach (var camera in cameras) {
                if (m_anchoredElsewhere.Contains(item: camera)) {
                    // The read is of one view; it places this camera only when it names it.
                    if (still.Camera.Contains(comparisonType: StringComparison.Ordinal, value: $"camera={camera} ") && MotionCameraRead.TryParse(answer: still.Camera, read: out var ridden) &&
                        (Distance(point: ridden.Eye) is < 0f)) {
                        problems.Add(item: $"{where}: camera '{camera}' is blocked: the eye {new VectorText(decimals: 2, padded: true, value: ridden.Eye)} is inside geometry, {NearestPlacement(point: ridden.Eye)}");
                    }

                    continue;
                }
                if (TryResolve(camera: camera, eye: out var eye, position: position, target: out var target, yawDegrees: yaw)) {
                    if (Blocked(eye: eye, target: target) is { } why) {
                        problems.Add(item: $"{where}: camera '{camera}' is blocked: {why}");
                    }

                    continue;
                }

                // A slot with no camera program shows a seat's own view, whose eye only the World knows: it is checked
                // where the still's camera read put it, failing only an eye inside geometry, since a seat view frames
                // whatever its world points it at.
                if (!MotionCameraRead.TryParse(answer: still.Camera, read: out var read)) {
                    problems.Add(item: $"{where}: camera '{camera}' has no camera program in the world and its view's camera was not read, so it could not be checked");
                } else if (Distance(point: read.Eye) is < 0f) {
                    problems.Add(item: $"{where}: camera '{camera}' is blocked: the eye {new VectorText(decimals: 2, padded: true, value: read.Eye)} is inside geometry, {NearestPlacement(point: read.Eye)}");
                }
            }
        }

        return problems;
    }
    /// <summary>Names the placement whose geometry lies nearest a point, with its distance: one field read a placement,
    /// so a report reaches for it only where something is wrong.</summary>
    /// <param name="point">The point, in metres.</param>
    /// <returns>A phrase naming the nearest placement and its prototype, or saying none was named.</returns>
    public string NearestPlacement(Vector3 point) {
        var best = default(WorldPlacement);
        var bestDistance = double.PositiveInfinity;
        var at = FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point));

        foreach (var placement in m_placements) {
            try {
                var builder = new SdfProgramBuilder();

                WorldPlacementStamper.EmitStatic(builder: builder, creations: m_definition.Creations, definition: m_definition, placements: [placement]);

                if (new SdfFieldEvaluator(program: builder.Build()).TryDistance(distance: out var distance, material: out _, position: at) && (((double)distance) < bestDistance)) {
                    best = placement;
                    bestDistance = ((double)distance);
                }
            } catch (ArgumentException) {
                continue;
            }
        }

        return ((best is null)
            ? "no placement named"
            : $"nearest placement '{best.Id}' (prototype '{best.PrototypeId}', {bestDistance.ToString(format: "0.00", provider: CultureInfo.InvariantCulture)} m)"
        );
    }
}
