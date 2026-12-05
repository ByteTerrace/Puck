using Puck.Maths;
using Puck.SdfVm;

namespace Puck.World.Client;

public sealed partial class WorldFramePresenter {
    /// <summary>Gets each seat's editor state: its grid and snapping over the document's <c>editor</c> section, which the
    /// views of building seats draw.</summary>
    public WorldEditorSeats Editor { get; }

    // The grid a seat's view draws this frame, for the world the seat edits: none unless the seat builds;
    // otherwise its grid over that world's editor section, on the working plane its mode names (a fixed height, or the
    // surface under its pointer when following, else the base of the placement it last put down there), with the
    // lattice of the reference it captured there.
    private GridOverlayState SeatGrid(int slot) {
        if (!m_seatBindings.IsBuilding(slot: slot)) {
            return ToolMark(slot: slot);
        }

        // The world the seat edits, whether it is drawn in that world's own scene or across an adjacency in this frame:
        // its editor section sets the pitch and snapping the seat's edits land on.
        var endpoint = m_continuum.Route(slot: slot).Endpoint;
        var world = endpoint.Identity;
        var definition = (WorldDefinitionLoader.IsBootInstance(name: world)
            ? m_client.Definition
            : endpoint.Definition);
        if (definition.EditorRaw is not { } editor) {
            return GridOverlayState.Hidden;
        }

        var grid = Editor.GridOf(document: editor, slot: slot);

        // The frame the seat's view draws the edited world in: the same frame, or across an adjacency. A seat whose view
        // nothing relates to the world it edits draws no grid rather than one in the wrong frame.
        if (!grid.Visible || !m_continuum.TryEditingPath(path: out var path, slot: slot)) {
            return GridOverlayState.Hidden;
        }

        var snap = Editor.SnapOf(document: editor, slot: slot);
        var planeY = grid.PlaneY;

        // Heights here are the edited world's own: the pointer probe answers in that world's frame.
        if (grid.Mode == WorldEditorGridMode.Follow) {
            if (Editor.PointerProbe?.Invoke(arg: slot) is { } hit) {
                Editor.Follow(height: hit.Point.Y, slot: slot, world: world);
            }

            planeY = (Editor.FollowedHeightOf(slot: slot, world: world) ?? (BaseOf(definition: definition, id: Editor.CurrentOf(slot: slot, world: world)) ?? planeY));
        }

        return WorldEditorGeometry.InViewFrame(
            grid: WorldEditorGeometry.Overlay(
                grid: grid,
                planeY: planeY,
                reference: (((Editor.ReferenceOf(slot: slot, world: world) is { } id) && (WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) is { } placement))
                    ? WorldEditorGeometry.ReferenceOf(definition: definition, pitch: grid.Pitch.Value, placement: placement)
                    : null),
                snap: snap
            ),
            path: path
        );
    }
    // The mark a seat holding the construction tool sees where its edit would land, in its own view alone: the lattice of
    // the socket its held module would mount on, about the mounting point, or the dig quantum's lattice about the cell its
    // stroke would centre on, drawn as the object grid. The seat holds the tool while its active binding page binds the
    // verb (build.place, or build.cut and build.fill), so the authored page that selects the tool is what shows the mark.
    private GridOverlayState ToolMark(int slot) {
        var buttons = m_seatBindings.PageView(slot: slot).Buttons;
        var places = false;
        var digs = false;

        for (var index = 0; (index < buttons.Count); index++) {
            places |= string.Equals(a: buttons[index].Action, b: WorldBuildVerbs.Place, comparisonType: StringComparison.Ordinal);
            digs |= (string.Equals(a: buttons[index].Action, b: WorldBuildVerbs.Cut, comparisonType: StringComparison.Ordinal) ||
                string.Equals(a: buttons[index].Action, b: WorldBuildVerbs.Fill, comparisonType: StringComparison.Ordinal));
        }
        if ((!places && !digs) || !m_continuum.TryEditingPath(path: out var path, slot: slot)) {
            return GridOverlayState.Hidden;
        }

        var endpoint = m_continuum.Route(slot: slot).Endpoint;
        var definition = (WorldDefinitionLoader.IsBootInstance(name: endpoint.Identity) ? m_client.Definition : endpoint.Definition);

        if (
            (Editor.AimProbe?.Invoke(arg: slot) is not { } aim) ||
            (Editor.SurfaceProbe?.Invoke(arg1: slot, arg2: aim, arg3: WorldRenderFarDistance.Resolve(defaults: definition.Render)) is not { } hit)
        ) {
            return GridOverlayState.Hidden;
        }

        var build = Editor.Build;
        // The mark wears the world's editor grid line where it authors one.
        var mark = (GridOverlayState.Hidden with {
            Flags = GridOverlayFlags.Object,
            LineWidth = (definition.EditorRaw?.Grid.LineWidth ?? GridOverlayState.DefaultLineWidth),
        });

        if (places && (build.ModuleOf(definition: definition, slot: slot) is { } module) &&
            WorldBuildSeats.TryTarget(definition: definition, module: module, point: hit.Point, target: out var target, turn: build.TurnOf(slot: slot))) {
            mark = (mark with { ObjectFrame = target.Frame, ObjectOrigin = target.Point, ObjectPatchRadius = VectorFunctions.MaxComponent(value: target.Pitch), ObjectPitch = target.Pitch });
        } else if (digs && WorldBuildSeats.TryStroke(brush: build.BrushOf(slot: slot), definition: definition, direction: aim.Direction, point: hit.Point, target: out var stroke)) {
            var dig = stroke.Creation.Dig!;
            var scale = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: stroke.Placement).Scale;

            mark = (mark with {
                ObjectFrame = stroke.Frame,
                ObjectOrigin = stroke.Point,
                ObjectPatchRadius = (VectorFunctions.MaxComponent(value: dig.Brushes[stroke.Brush].HalfExtent) * scale),
                ObjectPitch = new System.Numerics.Vector3(value: (dig.Quantum * scale)),
            });
        } else {
            return GridOverlayState.Hidden;
        }
        return WorldEditorGeometry.InViewFrame(grid: mark, path: path);
    }
    // The height of a placement's resolved position, or null when there is none of that id.
    private static float? BaseOf(WorldDefinition definition, string? id) => (((id is not null) && (WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) is { } placement))
        ? WorldDefinitionRows.ResolvedPosition(definition: definition, placement: placement).Y
        : null);
}
