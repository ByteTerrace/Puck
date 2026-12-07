using System.Numerics;
using Puck.Maths;
using Puck.SdfVm;

namespace Puck.World.Client;

public sealed partial class WorldFramePresenter {
    /// <summary>Gets each seat's editor state: its grid and snapping over the document's <c>editor</c> section, which the
    /// views of building seats draw.</summary>
    public WorldEditorSeats Editor { get; }

    // What a seat's view draws of its editing this frame: its grid and cursor, and the preview of what it holds.
    private readonly record struct SeatEditing(GridOverlayState Grid, SdfPreview Preview) {
        public static SeatEditing None { get; } = new(Grid: GridOverlayState.Hidden, Preview: default);
    }

    // The previews the frame's seats want (WorldRigidAssets.SetPreviews), gathered as their views are composed.
    private readonly List<WorldPreviewCopy> m_previewCopies = [];
    // Each seat's construction target the last mount was derived for, with what it derived (MountOf).
    private readonly (WorldDefinition? Definition, string? Module, string? Parent, string? Socket, WorldSocketCell Cell, int Turn, CompiledPlacementFrame? Frame, string? Meets)[] m_mounts =
        new (WorldDefinition?, string?, string?, string?, WorldSocketCell, int, CompiledPlacementFrame?, string?)[PlayerRoster.MaxSlots];

    // How the grid's lines look in a world: its editor section's look, or the neutral one.
    private static GridOverlayLook LookOf(WorldEditorDefaults? editor) => ((editor?.Grid.Look is { } look)
        ? new GridOverlayLook(
            CursorColor: new Vector4(value: look.CursorColor.Value, w: look.CursorOpacity),
            MajorEvery: look.MajorEvery,
            ObjectColor: new Vector4(value: look.ReferenceColor.Value, w: look.ReferenceOpacity),
            Reach: look.Reach,
            WorldColor: new Vector4(value: look.Color.Value, w: look.Opacity))
        : GridOverlayLook.Neutral);
    // A seat's preview of a creation at a pose: the copy the scene draws from the next frame on, and the view's range
    // over the slot the scene last seated the seat's copy at, in the world's authored preview look. A refused preview
    // (one the seat may not place, or that would meet another module) takes the refused tint.
    private SdfPreview Preview(int slot, WorldEditorDefaults? editor, string prototype, Vector3 position, Quaternion orientation, float scale, bool refused) {
        m_previewCopies.Add(item: new WorldPreviewCopy(Orientation: orientation, Position: position, PrototypeId: prototype, Scale: scale, Seat: slot));

        var seated = m_emitter.PreviewSlot(seat: slot);

        if (seated < 0) {
            return default;
        }

        var look = editor?.Preview;

        return new SdfPreview(
            FirstSlot: seated,
            Opacity: (look?.Opacity ?? 1f),
            SlotCount: 1,
            Tint: ((refused ? look?.RefusedColor.Value : look?.Color.Value) ?? Vector3.One),
            TintShare: ((refused ? look?.RefusedTint : look?.Tint) ?? 0f));
    }
    // The grid, cursor and preview a seat's view draws this frame, for the world the seat edits: none unless the seat
    // builds or holds the construction tool. A building seat draws its grid over that world's editor section, on the
    // working plane its mode names (a fixed height, or the surface under its pointer when following, else the base of
    // the placement it last put down there), with the lattice of the reference it captured there; and, while it holds a
    // creation, the preview of it where world.place would put it (WorldEditorPlacing.TryLand) with the cursor under it.
    private SeatEditing SeatEdits(int slot) {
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

        // The frame the seat's view draws the edited world in: the same frame, or across an adjacency. A seat whose view
        // nothing relates to the world it edits draws nothing rather than a grid in the wrong frame.
        if ((definition.EditorRaw is not { } editor) || !m_continuum.TryEditingPath(path: out var path, slot: slot)) {
            return SeatEditing.None;
        }

        var grid = Editor.GridOf(document: editor, slot: slot);
        var state = GridOverlayState.Hidden;

        if (grid.Visible) {
            var snap = Editor.SnapOf(document: editor, slot: slot);
            var planeY = grid.PlaneY;

            // Heights here are the edited world's own: the pointer probe answers in that world's frame.
            if (grid.Mode == WorldEditorGridMode.Follow) {
                if (Editor.PointerProbe?.Invoke(arg: slot) is { } hit) {
                    Editor.Follow(height: hit.Point.Y, slot: slot, world: world);
                }

                planeY = (Editor.FollowedHeightOf(slot: slot, world: world) ?? (BaseOf(definition: definition, id: Editor.CurrentOf(slot: slot, world: world)) ?? planeY));
            }

            state = WorldEditorGeometry.Overlay(
                grid: grid,
                planeY: planeY,
                reference: (((Editor.ReferenceOf(slot: slot, world: world) is { } id) && (WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) is { } placement))
                    ? WorldEditorGeometry.ReferenceOf(definition: definition, pitch: grid.Pitch.Value, placement: placement)
                    : null),
                snap: snap
            );
        }

        var preview = default(SdfPreview);

        // The preview is drawn in the frame the scene presents; a seat that edits a world across an adjacency sees its
        // grid there and no preview.
        if ((Editor.HeldOf(slot: slot) is not null) && (path is null) &&
            WorldEditorPlacing.TryLand(
                current: ((Editor.CurrentOf(slot: slot, world: world) is { } current) ? WorldDefinitionRows.FindPlacement(id: current, placements: definition.Placements) : null),
                definition: definition, editor: editor, landing: out var landing, named: null, reason: out _, seats: Editor, slot: slot, world: world)) {
            preview = Preview(
                editor: editor,
                orientation: new CompiledPlacementFrame(Position: Vector3.Zero, YawDegrees: landing.YawDegrees).Rotation,
                position: landing.Position,
                prototype: landing.PrototypeId,
                refused: Editor.IsReadOnly(slot: slot),
                scale: landing.Scale,
                slot: slot);
            state = (state with { Cursor = new Vector4(value: landing.Position, w: (0.5f * landing.Scale)) });
        } else if ((path is null) && (Editor.HeldOf(slot: slot) is null) &&
            (WorldEditorPlacing.Aimed(definition: definition, max: out var max, min: out var min, seats: Editor, slot: slot) is not null)) {
            // A seat holding nothing marks the placement it aims at, which world.remove, world.select and world.hold
            // aimed act on: the cursor rings its footprint at its base, through the footprint's corners so the
            // placement does not hide it.
            state = (state with { Cursor = new Vector4(x: (0.5f * (min.X + max.X)), y: min.Y, z: (0.5f * (min.Z + max.Z)), w: (0.5f * MathF.Sqrt(x: (((max.X - min.X) * (max.X - min.X)) + ((max.Z - min.Z) * (max.Z - min.Z)))))) });
        }
        return new SeatEditing(Grid: WorldEditorGeometry.InViewFrame(grid: (state with { Look = LookOf(editor: editor) }), path: path), Preview: preview);
    }
    // What a seat holding the construction tool sees where its edit would land, in its own view alone: the module it
    // holds, drawn where the authority would mount it (WorldSocketMount.Pose), over the lattice of the socket it would
    // mount on; or the dig quantum's lattice about the cell its stroke would centre on, with the cursor at the brush's
    // reach. The seat holds the tool while its active binding page binds the verb (build.place, or build.cut and
    // build.fill), so the authored page that selects the tool is what shows the mark.
    private SeatEditing ToolMark(int slot) {
        var buttons = m_seatBindings.PageView(slot: slot).Buttons;
        var places = false;
        var digs = false;

        for (var index = 0; (index < buttons.Count); index++) {
            places |= string.Equals(a: buttons[index].Action, b: WorldBuildVerbs.Place, comparisonType: StringComparison.Ordinal);
            digs |= (string.Equals(a: buttons[index].Action, b: WorldBuildVerbs.Cut, comparisonType: StringComparison.Ordinal) ||
                string.Equals(a: buttons[index].Action, b: WorldBuildVerbs.Fill, comparisonType: StringComparison.Ordinal));
        }
        if ((!places && !digs) || !m_continuum.TryEditingPath(path: out var path, slot: slot)) {
            return SeatEditing.None;
        }

        var endpoint = m_continuum.Route(slot: slot).Endpoint;
        var definition = (WorldDefinitionLoader.IsBootInstance(name: endpoint.Identity) ? m_client.Definition : endpoint.Definition);

        if (
            (Editor.AimProbe?.Invoke(arg: slot) is not { } aim) ||
            (Editor.SurfaceProbe?.Invoke(arg1: slot, arg2: aim, arg3: WorldRenderFarDistance.Resolve(defaults: definition.Render)) is not { } hit)
        ) {
            return SeatEditing.None;
        }

        // The mark wears the world's editor grid line and look where it authors them.
        var editor = definition.EditorRaw;
        var mark = (GridOverlayState.Hidden with {
            Flags = GridOverlayFlags.Object,
            LineWidth = (editor?.Grid.LineWidth ?? GridOverlayState.DefaultLineWidth),
            Look = LookOf(editor: editor),
        });
        var preview = default(SdfPreview);

        if (places && (Editor.HeldModuleOf(definition: definition, slot: slot) is { } module) &&
            WorldBuildTargets.TryTarget(definition: definition, module: module, point: hit.Point, target: out var target, turn: Editor.HeldTurnOf(slot: slot))) {
            // The lattice reaches as many cells about the mounting point as the world's editor draws a reference's own
            // grid about it, or one cell where the world authors no editor section.
            mark = (mark with { ObjectFrame = target.Frame, ObjectOrigin = target.Point, ObjectPatchRadius = ((editor?.Snap.ObjectPatchRadius ?? 1f) * VectorFunctions.MaxComponent(value: target.Pitch)), ObjectPitch = target.Pitch });
            if ((path is null) && (MountOf(definition: definition, module: module.Id.Value, slot: slot, target: in target) is { Frame: { } frame } mount)) {
                preview = Preview(
                    editor: editor,
                    orientation: frame.Rotation,
                    position: frame.Position,
                    prototype: module.Id.Value,
                    refused: (Editor.IsReadOnly(slot: slot) || (mount.Meets is not null)),
                    scale: frame.Scale,
                    slot: slot);
            }
        } else if (digs && WorldBuildTargets.TryStroke(brush: Editor.BrushOf(slot: slot), definition: definition, direction: aim.Direction, point: hit.Point, target: out var stroke)) {
            var dig = stroke.Creation.Dig!;
            var scale = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: stroke.Placement).Scale;
            var reach = (VectorFunctions.MaxComponent(value: dig.Brushes[stroke.Brush].HalfExtent) * scale);

            mark = (mark with {
                Cursor = new Vector4(value: hit.Point, w: reach),
                ObjectFrame = stroke.Frame,
                ObjectOrigin = stroke.Point,
                ObjectPatchRadius = reach,
                ObjectPitch = new Vector3(value: (dig.Quantum * scale)),
            });
        } else {
            return SeatEditing.None;
        }
        return new SeatEditing(Grid: WorldEditorGeometry.InViewFrame(grid: mark, path: path), Preview: preview);
    }
    // Where a seat's held module would stand mounted at its target and the module it would meet there: the frame the
    // authority's own derivation gives the row build.place would submit (WorldSocketMount.TryMount, then the document's
    // frame composition), and WorldSocketMount.Meets. Taken once a target and document, since the verdict reads every
    // mounted module.
    private (CompiledPlacementFrame? Frame, string? Meets) MountOf(int slot, WorldDefinition definition, string module, in WorldBuildTarget target) {
        ref var held = ref m_mounts[slot];

        if (ReferenceEquals(objA: held.Definition, objB: definition) && (held.Module == module) && (held.Parent == target.Parent.Id) && (held.Socket == target.Socket.Name) && (held.Cell == target.Cell) && (held.Turn == target.Turn)) {
            return (held.Frame, held.Meets);
        }

        var row = WorldBuildTargets.RowOf(id: string.Empty, module: module, solid: null, target: in target);
        CompiledPlacementFrame? frame = (WorldSocketMount.TryMount(definition: definition, mounted: out var mounted, reason: out _, row: row)
            ? WorldDefinitionRows.ResolvedFrame(definition: definition, placement: mounted)
            : null);
        var meets = ((frame is null) ? null : WorldSocketMount.Meets(definition: definition, row: row));

        held = (definition, module, target.Parent.Id, target.Socket.Name, target.Cell, target.Turn, frame, meets);
        return (frame, meets);
    }
    // The height of a placement's resolved position, or null when there is none of that id.
    private static float? BaseOf(WorldDefinition definition, string? id) => (((id is not null) && (WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) is { } placement))
        ? WorldDefinitionRows.ResolvedPosition(definition: definition, placement: placement).Y
        : null);
}
