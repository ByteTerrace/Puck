using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Assets.Documents;

namespace Puck.World;

/// <summary>Where a seat's lattice lines draw.</summary>
public enum WorldMarksLatticeMode : byte {
    /// <summary>On every surface the view sees, projected along the surface's normal: floors at any height, walls and
    /// slopes alike.</summary>
    Surface,
    /// <summary>On a horizontal plane at the height of the surface the lattice's aim meets, moving with it.</summary>
    Follow,
    /// <summary>On a horizontal plane at a fixed height (<see cref="WorldMarksLattice.PlaneY"/>).</summary>
    Plane,
}
/// <summary>
/// One row of <c>marks</c>: what a seat's view draws over the world for its own body while a condition holds, in that
/// seat's view alone: a lattice, a cursor ring and a mark ring on the surfaces, and a ghost of an aim's creation where
/// it would rest. Every member is read for the seat's own body (a binding keyed <c>$body</c>), and an aim named here is
/// solved every frame along the seat's live aim (<see cref="WorldAim"/>). A seat draws the first row whose condition
/// holds. Presentation only.
/// </summary>
/// <param name="Id">The row's id, unique within the section.</param>
/// <param name="When">The row draws while this reads positive for the seat's body.</param>
/// <param name="Lattice">The lattice, or <see langword="null"/> for none.</param>
/// <param name="Cursor">The cursor ring, drawn with a dot at its centre, or <see langword="null"/> for none.</param>
/// <param name="Mark">The mark ring, drawn under the cursor, or <see langword="null"/> for none.</param>
/// <param name="Ghost">The ghost of an aim's creation, or <see langword="null"/> for none.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldMarks(
    [property: DocumentText("a marks id")] string Id,
    BindableScalar When,
    WorldMarksLattice? Lattice = null,
    WorldMarksRing? Cursor = null,
    WorldMarksRing? Mark = null,
    WorldMarksGhost? Ghost = null
);
/// <summary>A seat's lattice: the lines an aim snaps to, and a reference placement's own lines about it.</summary>
/// <param name="Shown">The lattice draws while this reads positive.</param>
/// <param name="Mode">Where it draws: 0 on the surfaces, 1 on a plane following its aim's surface, 2 on a fixed plane
/// (<see cref="WorldMarksLatticeMode"/>).</param>
/// <param name="Pitch">The pitch on X, Y and Z, in metres; a component at or below zero draws no lines across that axis.</param>
/// <param name="PlaneY">The fixed plane's height, in metres.</param>
/// <param name="Aim">The aim whose surface a following plane rides.</param>
/// <param name="Reference">A placement (an id or a Text cell binding) whose own lattice of the same pitch draws about
/// it in the reference look.</param>
/// <param name="ReferenceReach">How far the reference's lattice reaches about it, in multiples of its largest half
/// extent, plus two pitches; positive.</param>
/// <param name="LineWidth">The line's width, in output pixels; positive.</param>
/// <param name="Look">How the lines look; none draws white lines at half cover, every line alike, to any distance.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldMarksLattice(
    BindableScalar Shown,
    BindableScalar Mode,
    IReadOnlyList<BindableScalar> Pitch,
    BindableScalar? PlaneY = null,
    [property: DocumentText("an aim id")] string? Aim = null,
    [property: DocumentText("a placement id or a Text cell binding")] string? Reference = null,
    float ReferenceReach = 1f,
    float LineWidth = 1.5f,
    WorldMarksLatticeLook? Look = null
);
/// <summary>How a lattice's lines look. Colours are display-linear RGB, each component from zero to one; an opacity is
/// how far a line covers the pixel under it, from zero to one.</summary>
/// <param name="Color">The lattice's line colour.</param>
/// <param name="Opacity">The lattice's line opacity.</param>
/// <param name="ReferenceColor">The reference lattice's line colour.</param>
/// <param name="ReferenceOpacity">The reference lattice's line opacity.</param>
/// <param name="MajorEvery">How many minor lines lie between major lines, which draw wider and at full strength while
/// minor lines draw at half; zero or one draws every line alike.</param>
/// <param name="Reach">The distance from the view the lattice fades out at, in metres; zero never fades.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldMarksLatticeLook(DocumentVector3 Color, float Opacity, DocumentVector3 ReferenceColor, float ReferenceOpacity, int MajorEvery, float Reach);
/// <summary>A ring a seat's view draws on the surfaces about a footprint: an aim's, or a placement's.</summary>
/// <param name="Color">The ring's display-linear colour.</param>
/// <param name="Opacity">How far the ring covers the pixel under it, from zero to one.</param>
/// <param name="Aim">An aim: the ring stands where its creation would rest, sized to it, else about the placement
/// its aim meets.</param>
/// <param name="Around">A placement (an id or a Text cell binding): the ring stands about its footprint at its base,
/// through the footprint's corners.</param>
/// <param name="Widen">How much wider than the footprint's corners the ring stands; positive.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldMarksRing(
    DocumentVector3 Color,
    float Opacity,
    [property: DocumentText("an aim id")] string? Aim = null,
    [property: DocumentText("a placement id or a Text cell binding")] string? Around = null,
    float Widen = 1f
);
/// <summary>The ghost of an aim's creation where it would rest, in the seat's view alone. Colours are display-linear
/// RGB.</summary>
/// <param name="Aim">The aim whose landing the ghost shows.</param>
/// <param name="Opacity">The ghost's screen coverage, in (0, 1]; below one it draws through a screen-door.</param>
/// <param name="Color">The colour the ghost is tinted toward; none keeps the creation's own.</param>
/// <param name="Tint">How far that colour replaces the creation's own, from zero to one.</param>
/// <param name="RefusedColor">The colour a refused ghost is tinted toward: one the seat may not place, or while
/// <paramref name="Refused"/> reads positive.</param>
/// <param name="RefusedTint">How far the refused colour replaces the creation's own, from zero to one.</param>
/// <param name="Refused">The ghost reads refused while this reads positive.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldMarksGhost(
    [property: DocumentText("an aim id")] string Aim,
    float Opacity = 1f,
    DocumentVector3? Color = null,
    float Tint = 0f,
    DocumentVector3? RefusedColor = null,
    float RefusedTint = 0f,
    BindableScalar? Refused = null
);
