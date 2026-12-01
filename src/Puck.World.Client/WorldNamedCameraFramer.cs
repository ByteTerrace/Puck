using System.Numerics;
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
    private WorldGroupAnchors? m_groups;
    private WorldNamedCameraPose? m_last;
    private float? m_seconds;

    /// <summary>Gets the revision of the compiled rig for temporal history.</summary>
    public long Revision => m_rig.Revision;

    /// <summary>Compiles the rig ahead of its first use, or reuses the current compiled rig.</summary>
    public void Prepare(WorldCamera camera, WorldDefinition definition, WorldStateMirror mirror, WorldValueDomainGuard domains, WorldAnchorResolver anchors) =>
        _ = m_rig.Resolve(anchors: anchors, definition: definition, domains: domains, mirror: mirror, program: camera.Rig);

    /// <summary>Reads the ranked anchor for this seat, evaluates the rig, and eases its boom in presentation time.</summary>
    public WorldNamedCameraPose Resolve(WorldCamera camera, WorldDefinition definition, WorldStateMirror mirror, WorldValueDomainGuard domains, WorldAnchorResolver anchors,
        IOverlayPredicateEvaluator? facts, WorldClient? client, int slot, in SdfCameraClock clock) {
        var selected = WorldSeatAnchors.SelectAnchor(camera: camera, candidateIndex: out _, evaluator: facts, slot: slot);
        var anchor = WorldReference;
        var resolved = true;
        var spread = 0f;
        var seconds = clock.PresentationSeconds;
        var deltaSeconds = MathF.Max(x: 0f, y: (seconds - (m_seconds ?? seconds)));

        m_seconds = seconds;

        if ((selected is WorldAnchor.Group group) && (client is not null)) {
            var (centroid, groupSpread) = (m_groups ??= new WorldGroupAnchors()).Resolve(group: group, client: client, maxPopulation: client.EntityCapacity, deltaSeconds: deltaSeconds);

            anchor = new SdfAnchor(Position: centroid, Orientation: Quaternion.Identity);
            spread = groupSpread;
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

        rig.Spread = spread;
        var (eye, target, fieldOfView) = rig.Resolve(anchor: in anchor, clock: in clock);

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
