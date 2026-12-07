using System.Numerics;

namespace Puck.SdfVm;

/// <summary>The editor grid one view draws, which its pass block carries: a seat building with the grid on renders
/// its own, and a seat playing renders <see cref="Hidden"/>. Presentation state, never simulation.</summary>
/// <param name="Flags">Which grids draw.</param>
/// <param name="WorldPitch">The world lattice's pitch on its own X, Y and Z (<see cref="WorldFrame"/>), in world units; a
/// component at or below zero draws no lines across that axis.</param>
/// <param name="PlaneY">The working plane's height along the lattice's own up, in world units, which
/// <see cref="GridOverlayFlags.World"/> draws on.</param>
/// <param name="LineWidth">The drawn line's width, in output pixels, measured across the line at any distance and angle.</param>
/// <param name="ObjectOrigin">The object grid's reference origin, in world space.</param>
/// <param name="ObjectFrame">The object grid's reference orientation.</param>
/// <param name="ObjectPitch">The object lattice's pitch on the reference's own X, Y and Z, in reference-local units; a
/// component at or below zero draws no lines across that axis.</param>
/// <param name="ObjectPatchRadius">The object grid's patch radius around its origin, in reference-local units.</param>
/// <param name="WorldOrigin">The origin of the world the lattice belongs to, in the view's world space: zero for a seat
/// editing the world its view draws, and that world's origin carried through the adjacency it is drawn across
/// otherwise.</param>
/// <param name="WorldFrame">The orientation of the world the lattice belongs to in the view's world space: identity for a
/// seat editing the world its view draws. The world lattice, its pitch, <see cref="PlaneY"/> and its up are all in that
/// frame, so the lines drawn are the lines the seat's edits snap to.</param>
public readonly record struct GridOverlayState(
    GridOverlayFlags Flags,
    Vector3 WorldPitch,
    float PlaneY,
    float LineWidth,
    Vector3 ObjectOrigin,
    Quaternion ObjectFrame,
    Vector3 ObjectPitch,
    float ObjectPatchRadius,
    Vector3 WorldOrigin,
    Quaternion WorldFrame
) {
    /// <summary>The line width a grid draws at by default, in pixels.</summary>
    public const float DefaultLineWidth = 1.5f;

    /// <summary>Gets the state of a view that draws no grid.</summary>
    public static GridOverlayState Hidden { get; } = new(
        Flags: GridOverlayFlags.None,
        LineWidth: DefaultLineWidth,
        ObjectFrame: Quaternion.Identity,
        ObjectOrigin: Vector3.Zero,
        ObjectPatchRadius: 0f,
        ObjectPitch: Vector3.Zero,
        PlaneY: 0f,
        WorldFrame: Quaternion.Identity,
        WorldOrigin: Vector3.Zero,
        WorldPitch: Vector3.Zero
    );
    /// <summary>Gets whether the view draws any grid.</summary>
    public bool IsVisible => (Flags != GridOverlayFlags.None);
    /// <summary>Gets how the grid's lines look; <see cref="GridOverlayLook.Neutral"/> by default.</summary>
    public GridOverlayLook Look { get; init; } = GridOverlayLook.Neutral;
    /// <summary>Gets the grid's cursor, a ring on the surface the view sees under it: its centre in the view's world
    /// space, and in <c>W</c> the ring's radius in world units. A radius at or below zero, the default, draws none. A
    /// view draws its cursor whether or not it draws a lattice.</summary>
    public Vector4 Cursor { get; init; }
    /// <summary>Gets the grid's mark, a second ring that stays on what the view's seat selected, drawn under the cursor:
    /// its centre in the view's world space, and in <c>W</c> the ring's radius in world units. A radius at or below
    /// zero, the default, draws none. A view draws its mark whether or not it draws a lattice.</summary>
    public Vector4 Mark { get; init; }
}
/// <summary>How a view's editor grid draws its lines. Colors are display-referred linear RGB with, in <c>W</c>, how far a
/// line covers the pixel under it, from zero to one.</summary>
/// <param name="WorldColor">The world lattice's line color.</param>
/// <param name="ObjectColor">The object lattice's line color.</param>
/// <param name="MajorEvery">How many minor lines lie between major lines, which draw wider and at full strength while the
/// minor lines draw at half; at most one draws every line alike at full strength.</param>
/// <param name="Reach">The distance from the view the world lattice fades out at, in world units; zero never fades.</param>
/// <param name="CursorColor">The cursor's color.</param>
/// <param name="MarkColor">The mark's color; a cover of zero draws no mark.</param>
public readonly record struct GridOverlayLook(Vector4 WorldColor, Vector4 ObjectColor, float MajorEvery, float Reach, Vector4 CursorColor, Vector4 MarkColor) {
    /// <summary>Gets the look a grid draws with when nothing authors one: white lines at half cover, every line alike,
    /// to any distance, and no mark.</summary>
    public static GridOverlayLook Neutral { get; } = new(
        CursorColor: new Vector4(x: 1f, y: 1f, z: 1f, w: 0.5f),
        MajorEvery: 0f,
        MarkColor: Vector4.Zero,
        ObjectColor: new Vector4(x: 1f, y: 1f, z: 1f, w: 0.5f),
        Reach: 0f,
        WorldColor: new Vector4(x: 1f, y: 1f, z: 1f, w: 0.5f)
    );
}
