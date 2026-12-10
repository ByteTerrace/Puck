using System.Diagnostics;
using System.Numerics;
using Puck.Abstractions;
using Puck.Abstractions.Cameras;
using Puck.SdfVm;
using Puck.SdfVm.Views;

namespace Puck.World.Client;

/// <summary>The resolved eye, aim, lens and effects of a named camera, independent of its viewport.</summary>
public readonly record struct WorldNamedCameraPose(Vector3 Eye, Vector3 Target, float FieldOfView, SdfCameraDynamics Dynamics, SdfCameraCut? Cut) {
    /// <summary>Projects this pose at the given viewport extent.</summary>
    public CameraSnapshot Project(float width, float height) => CameraSnapshot.LookAt(
        fieldOfViewRadians: FieldOfView,
        position: Eye,
        target: Target,
        viewportHeight: height,
        viewportWidth: width
    );
}

/// <summary>Frames one named camera for a presentation scope. An absent anchor holds the last completed pose.
/// Before the anchor has drawn, the program runs from its world reference.</summary>
public sealed class WorldNamedCameraFramer {
    private static readonly SdfAnchor WorldReference = new(Position: Vector3.Zero, Orientation: Quaternion.Identity);
    private readonly WorldCameraRigCompiler.Cache m_rig = new();
    private readonly SdfCameraBoomFollower m_boom = new();
    private readonly SdfCameraGroupFramer m_fit = new();
    private WorldGroupAnchors? m_groups;
    private WorldNamedCameraPose? m_last;
    // The rig's clock as the previous resolve read it, which a change of the rig's clock restarts.
    private WorldPresentationStep m_step;
    private WorldCameraClock m_clock;

    /// <summary>Gets the revision of the compiled rig for temporal history.</summary>
    public long Revision => m_rig.Revision;

    /// <summary>Compiles the rig ahead of its first use, or reuses the current compiled rig.</summary>
    public void Prepare(WorldCamera camera, WorldDefinition definition, WorldStateMirror mirror, WorldValueDomainGuard domains, WorldAnchorResolver anchors) =>
        _ = m_rig.Resolve(anchors: anchors, definition: definition, domains: domains, mirror: mirror, program: camera.Rig);

    // The seconds a camera program moves on: the world's presentation time, or the process's wall clock for a program
    // that authors WorldCameraClock.Wall. The one place a camera's clock is chosen.
    private static double SecondsOn(WorldCameraProgram program, double worldSeconds) =>
        ((program.Clock == WorldCameraClock.Wall) ? ProcessClock.SecondsAt(timestamp: Stopwatch.GetTimestamp()) : worldSeconds);

    /// <summary>Reads the ranked anchor for this seat, evaluates the rig, and eases its boom on the rig's clock
    /// (<see cref="WorldCameraProgram.Clock"/>), so a world-clock camera stops while its world is paused.</summary>
    /// <param name="camera">The named camera.</param>
    /// <param name="definition">The document the camera belongs to.</param>
    /// <param name="mirror">The state mirror the rig's bound operands read.</param>
    /// <param name="domains">The guard the rig maps its bound operands through.</param>
    /// <param name="anchors">The resolver the camera's anchor and subjects are read through.</param>
    /// <param name="facts">The facts a ranked anchor is selected by, or <see langword="null"/> for none.</param>
    /// <param name="client">The client whose bodies a group anchor reads, or <see langword="null"/> for none.</param>
    /// <param name="slot">The seat the camera is framed for.</param>
    /// <param name="aspect">The width over the height of the view the pose is projected at, which a
    /// <see cref="WorldCameraProgramOp.FitGroup"/> fits the group's width to.</param>
    /// <param name="worldSeconds">The presentation time of the world the camera frames, in seconds
    /// (<see cref="WorldSessionMirror.PresentationSecondsAt"/>).</param>
    /// <returns>The pose.</returns>
    public WorldNamedCameraPose Resolve(WorldCamera camera, WorldDefinition definition, WorldStateMirror mirror, WorldValueDomainGuard domains, WorldAnchorResolver anchors,
        IOverlayPredicateEvaluator? facts, WorldClient? client, int slot, float aspect, double worldSeconds) {
        var selected = WorldSeatAnchors.SelectAnchor(camera: camera, candidateIndex: out _, evaluator: facts, slot: slot);
        var anchor = WorldReference;
        var resolved = true;
        WorldAnchor.Group? framedGroup = null;
        var clock = (camera.Rig.Clock ?? WorldCameraClock.World);

        if (clock != m_clock) {
            m_step = default;
            m_clock = clock;
        }

        var deltaSeconds = m_step.Advance(seconds: SecondsOn(program: camera.Rig, worldSeconds: worldSeconds));

        if ((selected is WorldAnchor.Group group) && (client is not null)) {
            var centroid = (m_groups ??= new WorldGroupAnchors()).Resolve(group: group, client: client, maxPopulation: client.EntityCapacity, deltaSeconds: deltaSeconds);

            anchor = new SdfAnchor(Position: centroid, Orientation: Quaternion.Identity);
            framedGroup = group;
        } else if (selected is not null) {
            resolved = anchors(anchor: selected, pose: out anchor);
        }

        if (!resolved) {
            if (m_last is { } last) {
                return last;
            }

            anchor = WorldReference;
        }

        var rig = m_rig.Resolve(anchors: anchors, definition: definition, domains: domains, mirror: mirror, program: camera.Rig);

        var (eye, target, fieldOfView) = rig.Resolve(anchor: in anchor);

        // The group fit places the eye along the view axis the program chose, so the boom eases from the fitted eye.
        if ((rig.Fit is { } fit) && (framedGroup is not null) && (m_groups is { } groups)) {
            _ = m_fit.Apply(
                aspect: aspect,
                deltaSeconds: deltaSeconds,
                eye: ref eye,
                fieldOfView: ref fieldOfView,
                fit: in fit,
                shiftRate: framedGroup.SmoothRate,
                spheres: groups.Spheres,
                target: ref target
            );
        } else {
            m_fit.Reseed();
        }

        if (resolved) {
            m_boom.Apply(deltaSeconds: deltaSeconds, dynamics: rig.Dynamics, eye: ref eye, target: ref target);
        }

        var pose = new WorldNamedCameraPose(Eye: eye, Target: target, FieldOfView: fieldOfView, Dynamics: rig.Dynamics, Cut: rig.Cut);
        if (resolved) {
            m_last = pose;
        }

        return pose;
    }
}
