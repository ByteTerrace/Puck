using Puck.Maths;

namespace Puck.Physics;

/// <summary>The deterministic convex volume kinds supported by fixed-body contact kernels.</summary>
public enum FixedBodyColliderKind : byte {
    /// <summary>A sphere defined by a local center and radius.</summary>
    Sphere,
    /// <summary>A capsule defined by two local endpoints and a radius.</summary>
    Capsule,
    /// <summary>An oriented box defined by a local center, half-extents, and rotation.</summary>
    Box,
    /// <summary>An ellipsoid defined by local radii and orientation.</summary>
    Ellipsoid,
    /// <summary>A canonical convex polyhedron defined by its solid ordinal, local center, circumradius, corner
    /// rounding, and orientation.</summary>
    Polyhedron,
}
/// <summary>One deterministic convex volume in a body's local frame.</summary>
/// <param name="Kind">The volume kind.</param>
/// <param name="Center">The sphere/box center or capsule lower endpoint.</param>
/// <param name="Endpoint">The capsule upper endpoint.</param>
/// <param name="HalfExtents">The box half-extents or ellipsoid radii.</param>
/// <param name="Rotation">The box or ellipsoid's local orientation.</param>
/// <param name="Radius">The sphere, capsule radius, or polyhedron corner-rounding radius, in metres; zero for
/// boxes and ellipsoids.</param>
/// <param name="Solid">The polyhedron solid ordinal (<c>0..11</c>) when <see cref="Kind"/> is
/// <see cref="FixedBodyColliderKind.Polyhedron"/>; zero otherwise.</param>
public readonly record struct FixedBodyColliderVolume(
    FixedBodyColliderKind Kind,
    FixedVector3 Center,
    FixedVector3 Endpoint,
    FixedVector3 HalfExtents,
    FixedQuaternion Rotation,
    FixedQ4816 Radius,
    byte Solid = 0
) {
    /// <summary>Returns the volume scaled uniformly about the body root: every length and offset multiplied, its
    /// orientation kept.</summary>
    /// <param name="scale">The scale multiplier.</param>
    /// <returns>The scaled volume.</returns>
    public FixedBodyColliderVolume Scaled(FixedQ4816 scale) => (this with {
        Center = (Center * scale),
        Endpoint = (Endpoint * scale),
        HalfExtents = (HalfExtents * scale),
        Radius = (Radius * scale),
    });
    /// <summary>Returns the volume inset by <paramref name="depth"/>: the volume whose shell <paramref name="depth"/> out
    /// is this one, exactly for a sphere and a capsule (the radius shrinks), with a box's edges and corners rounded by the
    /// depth and an ellipsoid's surface followed approximately (each half-extent shrinks). A solver that keeps a contact
    /// skin of that depth between a body and a surface rests the inset volume's shell, this volume, on the surface. Each
    /// length gives up at most half of itself, so a part thinner than twice the depth keeps half its thickness and the
    /// rest of the skin stands it off.</summary>
    /// <param name="depth">The inset, in metres, non-negative.</param>
    /// <returns>The inset volume, its centre, endpoint and orientation kept.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="depth"/> is negative.</exception>
    public FixedBodyColliderVolume Inset(FixedQ4816 depth) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: depth, other: FixedQ4816.Zero);

        return (Kind switch {
            FixedBodyColliderKind.Sphere or FixedBodyColliderKind.Capsule => (this with { Radius = Shrink(length: Radius, depth: depth) }),
            FixedBodyColliderKind.Polyhedron => InsetPolyhedron(volume: this, insetDepth: depth),
            _ => (this with {
                HalfExtents = new FixedVector3(
                    X: Shrink(length: HalfExtents.X, depth: depth),
                    Y: Shrink(length: HalfExtents.Y, depth: depth),
                    Z: Shrink(length: HalfExtents.Z, depth: depth)
                ),
            }),
        });

        static FixedBodyColliderVolume InsetPolyhedron(FixedBodyColliderVolume volume, FixedQ4816 insetDepth) {
            if (insetDepth == FixedQ4816.Zero) {
                return volume;
            }

            var radius = volume.HalfExtents.X;
            var inradius = FixedPolyhedra.InradiusFixed(solid: volume.Solid);
            var halfRadius = (radius / FixedQ4816.FromInteger(value: 2L));
            var maxDepth = (halfRadius * inradius);
            var radiusDrop = ((insetDepth >= maxDepth) ? halfRadius : (insetDepth / inradius));
            var insetRadius = (radius - radiusDrop);
            var floor = FixedRigidWitness.PolyhedronRoundingFloor(radius: insetRadius);
            var ceiling = (insetRadius * inradius);
            var insetRounding = FixedQ4816.Min(x: FixedQ4816.Max(x: (volume.Radius - insetDepth), y: floor), y: ceiling);

            return (volume with {
                HalfExtents = new FixedVector3(X: insetRadius, Y: insetRadius, Z: insetRadius),
                Radius = insetRounding,
            });
        }

        static FixedQ4816 Shrink(FixedQ4816 length, FixedQ4816 depth) =>
            (length - FixedQ4816.Min(x: depth, y: (length / FixedQ4816.FromInteger(value: 2L))));
    }
    /// <summary>Creates a sphere volume.</summary>
    /// <param name="center">The body-local center, in metres.</param>
    /// <param name="radius">The radius, in metres.</param>
    /// <returns>The volume.</returns>
    public static FixedBodyColliderVolume Sphere(FixedVector3 center, FixedQ4816 radius) => new(
        Kind: FixedBodyColliderKind.Sphere,
        Center: center,
        Endpoint: FixedVector3.Zero,
        HalfExtents: FixedVector3.Zero,
        Rotation: FixedQuaternion.Identity,
        Radius: radius
    );
    /// <summary>Creates a capsule volume.</summary>
    /// <param name="lower">The body-local lower endpoint of its core, in metres.</param>
    /// <param name="upper">The body-local upper endpoint of its core, in metres.</param>
    /// <param name="radius">The radius, in metres.</param>
    /// <returns>The volume.</returns>
    public static FixedBodyColliderVolume Capsule(FixedVector3 lower, FixedVector3 upper, FixedQ4816 radius) => new(
        Kind: FixedBodyColliderKind.Capsule,
        Center: lower,
        Endpoint: upper,
        HalfExtents: FixedVector3.Zero,
        Rotation: FixedQuaternion.Identity,
        Radius: radius
    );
    /// <summary>Creates an oriented box volume.</summary>
    /// <param name="center">The body-local center, in metres.</param>
    /// <param name="halfExtents">The half-extents, in metres.</param>
    /// <param name="rotation">The body-local orientation.</param>
    /// <returns>The volume.</returns>
    public static FixedBodyColliderVolume Box(FixedVector3 center, FixedVector3 halfExtents, FixedQuaternion rotation) => new(
        Kind: FixedBodyColliderKind.Box,
        Center: center,
        Endpoint: FixedVector3.Zero,
        HalfExtents: halfExtents,
        Rotation: rotation,
        Radius: FixedQ4816.Zero
    );
    /// <summary>Creates a convex polyhedron volume.</summary>
    /// <param name="solid">The polyhedron solid ordinal (<c>0..11</c>).</param>
    /// <param name="center">The body-local center, in metres.</param>
    /// <param name="radius">The circumradius, in metres.</param>
    /// <param name="rounding">The edge-rounding radius, in metres.</param>
    /// <param name="rotation">The body-local orientation.</param>
    /// <returns>The volume.</returns>
    public static FixedBodyColliderVolume Polyhedron(byte solid, FixedVector3 center, FixedQ4816 radius, FixedQ4816 rounding, FixedQuaternion rotation) => new(
        Kind: FixedBodyColliderKind.Polyhedron,
        Center: center,
        Endpoint: FixedVector3.Zero,
        HalfExtents: new FixedVector3(X: radius, Y: radius, Z: radius),
        Rotation: rotation,
        Radius: rounding,
        Solid: solid
    );
}
