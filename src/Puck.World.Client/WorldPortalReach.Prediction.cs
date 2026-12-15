using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.World.Server;

namespace Puck.World.Client;

/// <summary>The seat eye projected to a crossing. No future body state is written.</summary>
/// <param name="Camera">The arriving camera in the departure world's coordinates.</param>
/// <param name="PixelHeight">The native height of this seat's viewport.</param>
/// <param name="Metres">The remaining straight travel in metres.</param>
/// <param name="Seconds">The estimated time to the face.</param>
public readonly record struct WorldPortalApproach(CameraSnapshot Camera, float PixelHeight, float Metres, float Seconds) {
    /// <summary>Maps the eye and basis by the very same isometry as the crossing.</summary>
    /// <param name="source">The local doorway.</param>
    /// <param name="destination">The destination doorway.</param>
    /// <returns>The demand camera after crossing, with the seat's ordinary field of view.</returns>
    public CameraSnapshot Map(WorldFaceGeometry source, WorldFaceGeometry destination) => new(
        WorldWindowProjectionMath.MapPoint(Camera.Position, source, destination),
        WorldWindowProjectionMath.MapVector(Camera.Right, source, destination),
        WorldWindowProjectionMath.MapVector(Camera.Up, source, destination),
        WorldWindowProjectionMath.MapVector(Camera.Forward, source, destination),
        Camera.TanHalfFieldOfView, Camera.AspectRatio) { Near = Camera.Near, FrustumOffset = Camera.FrustumOffset };
}

public sealed partial class WorldPortalReach {
    // The delivered velocity is in this body's own world. A zero vector
    // retracts the forecast on the next capture without aging any history.
    internal Vector3 MotionOf(int slot) {
        if (senses is null || !senses.TryBody(slot, out var body, out var route) ||
            route.Endpoint.Definition.Render.Residency is not { LookAheadSeconds: > 0f } policy) { return default; }
        var motion = body.Velocity * policy.LookAheadSeconds;
        return float.IsFinite(motion.LengthSquared()) ? motion : default;
    }

    // A sight query of a camera that is not a seat never guesses an arrival.
    internal bool TryApproach(string consumer, WorldDefinition world, WorldScreen glass, in CameraSnapshot camera,
        float wakeSeconds, out WorldPortalApproach approach) {
        approach = default;
        var horizon = world.Render.Residency?.LookAheadSeconds ?? WorldRenderResidency.DefaultLookAheadSeconds;
        if (horizon <= 0f || senses is null ||
            !TrySeatOf(consumer, world, out _, out var foot, out var velocity, out var height) ||
            !TryForecast(in camera, glass, foot, velocity, height, MathF.Min(10f, horizon + wakeSeconds), out approach)) {
            return false;
        }
        // Do not lead through another floor or an intervening wall where
        // navigation can answer. Round the search radius up for walk reuse.
        var range = MathF.Ceiling(approach.Metres / ReuseMetres) * ReuseMetres;
        var walk = Judge(in camera, glass, true, world, consumer, range);
        // Without a navigation domain, the body's segment above is the
        // straight-line test. A chase camera can trail that body by metres.
        return walk.Leads || walk.Why == "line";
    }

    /// <summary>Projects a delivered seat velocity to the facing rectangle of a window.</summary>
    /// <param name="camera">The seat camera.</param>
    /// <param name="glass">The glass in the seat's world.</param>
    /// <param name="foot">The delivered seat position.</param>
    /// <param name="velocity">The delivered velocity in metres per second.</param>
    /// <param name="height">The seat's display height.</param>
    /// <param name="seconds">How far ahead to look, including any wake allowance.</param>
    /// <param name="approach">The projected seat, only when the approach reaches the opening.</param>
    /// <returns>Whether the crossing lies in the travel interval.</returns>
    public static bool TryForecast(in CameraSnapshot camera, WorldScreen glass, Vector3 foot, Vector3 velocity,
        float height, float seconds, out WorldPortalApproach approach) {
        approach = default;
        var normal = WorldPortalVisibility.FacingOf(glass);
        var depth = Vector3.Dot(foot - (Vector3)glass.Origin, normal);
        var speed = -Vector3.Dot(velocity, normal);
        if (!(speed > 0f && depth > 0f && height > 0f && seconds > 0f)) { return false; }
        var at = depth / speed;
        if (!(at <= seconds)) { return false; }
        var travel = velocity * at;
        var hit = foot + travel - (Vector3)glass.Origin;
        var across = Vector3.Dot(hit, Vector3.Normalize(glass.Right));
        var up = Vector3.Dot(hit, Vector3.Normalize(glass.Up));
        if (!float.IsFinite(travel.LengthSquared()) || MathF.Abs(across) > glass.HalfWidth ||
            up > glass.HalfHeight || up < -glass.HalfHeight - FacingSlack) { return false; }
        var eye = new CameraSnapshot(camera.Position + travel, camera.Right, camera.Up, camera.Forward,
            camera.TanHalfFieldOfView, camera.AspectRatio) { Near = camera.Near, FrustumOffset = camera.FrustumOffset };
        approach = new(eye, height, travel.Length(), at);
        return true;
    }
}
