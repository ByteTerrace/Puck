using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>Turns one authored or derived <see cref="WorldScreen"/> row into the sampled slab geometry shared by
/// every continuum-composed scene.</summary>
public static class WorldScreenStamper {
    /// <summary>Emits one sampled screen slab at its authored world-space frame.</summary>
    public static void Emit(SdfProgramBuilder builder, WorldScreen screen, int surfaceSlot = -1) {
        ArgumentNullException.ThrowIfNull(argument: builder);
        ArgumentNullException.ThrowIfNull(argument: screen);

        var unitRight = Vector3.Normalize(value: screen.Right);
        var unitUp = Vector3.Normalize(value: screen.Up);
        var normal = WorldPortalVisibility.FacingOf(glass: screen);
        var center = (screen.Origin - (normal * screen.HalfDepth));
        // Local X/Y/Z = Right/Up/normal, the same basis Text() builds, so the slab's
        // emitted geometry is rotated to match the UV frame ScreenSlab's world-orientation overload stores for it.
        var orientation = VectorFunctions.FromBasis(forward: normal, right: unitRight, up: unitUp);

        var halfExtents = new Vector3(
            x: screen.HalfWidth,
            y: screen.HalfHeight,
            z: screen.HalfDepth
        );

        // The slab is a static instance of its own, so the mesh bake gives it a group sized to the slab and refined to
        // its thickness. Outside any instance it bakes in the world group, whose one lattice spans the far distance
        // about the origin: too coarse to hold a thin slab or keep a body behind it off its face.
        // The chain starts at the world point itself: it follows whatever the composition emitted before it, and an
        // instance before it may have left its pose on the point (a stamp-pool slot's TransformDynamic), which a segment
        // without its own ResetPoint would inherit. No reset closes the instance for the same reason: the instance can be
        // culled, so whatever follows it starts from the world point on its own (SdfProgram refuses a stream where it
        // would not), and a closing reset is a directory entry that composes nothing.
        var radius = halfExtents.Length() + MathF.Max(0f, screen.Round);
        var detail = MathF.Min(MathF.Min(screen.HalfWidth, screen.HalfHeight), screen.HalfDepth);
        if (surfaceSlot >= 0) {
            builder.BeginInstanceDynamic(surfaceSlot, center, radius, detail: detail, separateBake: true, boundInSlotFrame: true, restPoseSkin: true)
                .ResetPoint().TransformDynamic(surfaceSlot);
        } else {
            builder.BeginInstance(center, radius, detail: detail).ResetPoint();
        }
        _ = builder
            .Translate(offset: center)
            .Rotate(rotation: orientation)
            .ScreenSlab(
            halfExtents: halfExtents,
            round: screen.Round,
            worldOrigin: screen.Origin,
            worldOrientation: orientation,
            surfaceSlot: surfaceSlot,
            screenIndex: screen.Index
        )
            .EndInstance();
    }
}
