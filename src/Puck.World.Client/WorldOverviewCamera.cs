using System.Numerics;
using Puck.Abstractions.Cameras;

namespace Puck.World.Client;

/// <summary>Frames a world when no local seat, layout, or <c>views.defaultCamera</c> frames it: the neutral identity
/// camera at the world origin looking along <c>-Z</c> with a one-radian vertical field of view. Presentation only.</summary>
internal static class WorldOverviewCamera {
    /// <summary>Resolves the neutral fallback camera.</summary>
    /// <param name="width">The viewport width in pixels; at least one is used.</param>
    /// <param name="height">The viewport height in pixels; at least one is used.</param>
    /// <returns>The camera snapshot at the world origin looking along <c>-Z</c>.</returns>
    public static CameraSnapshot Resolve(uint width, uint height) => CameraSnapshot.LookAt(
        position: Vector3.Zero,
        target: -Vector3.UnitZ,
        fieldOfViewRadians: 1f,
        viewportWidth: Math.Max(
            val1: 1u,
            val2: width
        ),
        viewportHeight: Math.Max(
            val1: 1u,
            val2: height
        )
    );
}
