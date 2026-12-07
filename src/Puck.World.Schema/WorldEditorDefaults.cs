using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.Commands;

namespace Puck.World;

/// <summary>Where a builder's world grid draws.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldEditorGridMode>))]
public enum WorldEditorGridMode {
    /// <summary>On every surface the view hits, projected along the surface normal: floors at any height, walls and
    /// slopes alike.</summary>
    Surface,
    /// <summary>On a horizontal working plane at the height of the surface under the seat's pointer, moving with it.</summary>
    Follow,
    /// <summary>On a horizontal working plane at a fixed height (<see cref="WorldEditorGrid.PlaneY"/>).</summary>
    Plane,
}
/// <summary>The editor grid a seat in build mode starts from.</summary>
/// <param name="Visible">Whether the grid draws.</param>
/// <param name="Mode">Where the world grid draws.</param>
/// <param name="Pitch">The world lattice's pitch on X, Y and Z, in world units; every component positive.</param>
/// <param name="PlaneY">The working plane's height, in world units, when the mode is <see cref="WorldEditorGridMode.Plane"/>.</param>
/// <param name="LineWidth">The drawn line's width, in output pixels; positive.</param>
/// <param name="Look">How the lines look; none draws white lines at half cover, every line alike, to any distance.</param>
public sealed record WorldEditorGrid(bool Visible, WorldEditorGridMode Mode, DocumentVector3 Pitch, float PlaneY, float LineWidth, WorldEditorGridLook? Look = null);
/// <summary>How the editor grid's lines look. Colours are display-linear RGB, each component from zero to one; an
/// opacity is how far a line covers the pixel under it, from zero to one.</summary>
/// <param name="Color">The world lattice's line colour.</param>
/// <param name="Opacity">The world lattice's line opacity.</param>
/// <param name="ReferenceColor">The line colour of a captured reference's lattice and of the construction tool's
/// mark.</param>
/// <param name="ReferenceOpacity">That lattice's line opacity.</param>
/// <param name="MajorEvery">How many minor lines lie between major lines, which draw wider and at full strength while
/// minor lines draw at half; zero or one draws every line alike.</param>
/// <param name="Reach">The distance from the view the world lattice fades out at, in world units; zero never fades.</param>
/// <param name="CursorColor">The colour of the cursor: the ring and dot where the seat's edit would land.</param>
/// <param name="CursorOpacity">The cursor's opacity; zero draws no cursor.</param>
public sealed record WorldEditorGridLook(DocumentVector3 Color, float Opacity, DocumentVector3 ReferenceColor, float ReferenceOpacity, int MajorEvery, float Reach,
    DocumentVector3 CursorColor, float CursorOpacity);
/// <summary>How a seat sees what it is about to place: the held creation drawn where it would land, in that seat's view
/// alone. Colours are display-linear RGB.</summary>
/// <param name="Opacity">The preview's screen coverage, in (0, 1]; below one it is drawn through a screen-door.</param>
/// <param name="Color">The colour a preview that would be admitted is tinted toward.</param>
/// <param name="Tint">How far that colour replaces the creation's own, from zero (the creation as lit) to one.</param>
/// <param name="RefusedColor">The colour a preview the seat may not place, or that would meet another module, is tinted
/// toward.</param>
/// <param name="RefusedTint">How far the refused colour replaces the creation's own, from zero to one.</param>
public sealed record WorldEditorPreview(float Opacity, DocumentVector3 Color, float Tint, DocumentVector3 RefusedColor, float RefusedTint);
/// <summary>How a seat in build mode snaps what it places, moves and turns.</summary>
/// <param name="Enabled">Whether positions snap to the grid.</param>
/// <param name="AngleStepDegrees">The angle a turn steps and a rotation snaps to, in degrees; in (0, 180].</param>
/// <param name="Surface">Whether a placement rests on the surface under the pointer.</param>
/// <param name="ObjectPatchRadius">How far a captured reference's own grid reaches around it, in multiples of its
/// largest half extent; positive.</param>
public sealed record WorldEditorSnap(bool Enabled, float AngleStepDegrees, bool Surface, float ObjectPatchRadius);
/// <summary>The editor camera's feel, which the editor camera reads.</summary>
/// <param name="OrbitRate">The orbit rate at full input, in radians per second; positive.</param>
/// <param name="PanRate">The pan rate at full input, in world units per second; positive.</param>
/// <param name="ZoomRate">The exponential dolly rate at full input, per second; positive.</param>
/// <param name="FlyRate">The fly rate at full input, in world units per second; positive.</param>
/// <param name="MinPitch">The lowest orbit pitch, in radians; above -π/2 and below <paramref name="MaxPitch"/>.</param>
/// <param name="MaxPitch">The highest orbit pitch, in radians; below π/2.</param>
/// <param name="MinDistance">The nearest orbit distance, in world units; positive and below
/// <paramref name="MaxDistance"/>.</param>
/// <param name="MaxDistance">The farthest orbit distance, in world units.</param>
public sealed record WorldEditorCamera(float OrbitRate, float PanRate, float ZoomRate, float FlyRate, float MinPitch, float MaxPitch,
    float MinDistance, float MaxDistance);
/// <summary>The <c>editor</c> section: the design a seat in build mode works with. A world that authors none has no
/// build controls, grid or snapping. A live <c>world.grid</c> or <c>world.snap</c> overrides a value for its seat, and <c>world.save</c> folds
/// the primary seat's overrides back into the section.</summary>
/// <param name="Grid">The grid a building seat starts from.</param>
/// <param name="Snap">The snapping a building seat starts from.</param>
/// <param name="Camera">The editor camera's feel.</param>
/// <param name="Toggle">The binding entry that flips a seat between playing and building, composed beneath the resting
/// page of every group the world's binding layers declare, so a seat reaches build mode from wherever it rests. The
/// world's own layers compose over it, so a page that binds the entry's id or one of its sources keeps its own
/// meaning.</param>
/// <param name="Bar">The binding bar a building seat shows when its own bar places no bank for a page this bar
/// shows.</param>
/// <param name="ReadOnlyLabel">The page label a building seat's bar shows in place of its page's own when the seat's
/// principal may not edit placements.</param>
/// <param name="Mode">The state that activates the editor, when authored.</param>
/// <param name="Preview">How a seat's preview of what it holds looks, for build mode and the construction tool alike;
/// none draws the held creation solid and untinted.</param>
public sealed record WorldEditorDefaults(
    WorldEditorGrid Grid,
    WorldEditorSnap Snap,
    WorldEditorCamera Camera,
    BindingPageEntryDefinition Toggle,
    WorldBindingBarAuthoring Bar,
    [property: DocumentText("literal text")] string ReadOnlyLabel,
    WorldEditorMode? Mode = null,
    WorldEditorPreview? Preview = null
);

/// <summary>Connects the editor to one state in a seat mode family.</summary>
/// <param name="Family">The declared seat mode family.</param>
/// <param name="ActiveState">The state that activates edit controls. A second toggle returns to the family's default.</param>
public sealed record WorldEditorMode(
    [property: DocumentText("a seat mode family name")] string Family,
    [property: DocumentText("a seat mode state token")] string ActiveState
);
