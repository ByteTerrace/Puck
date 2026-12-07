using System.Numerics;
using Puck.Maths;
using Puck.Physics;
using Puck.SdfVm;
using Puck.World.Server;

namespace Puck.World.Client;

public sealed partial class WorldFramePresenter {
    /// <summary>Gets each seat's tool state: what its construction tool holds and the probes its aim is answered
    /// through.</summary>
    public WorldEditorSeats Editor { get; }

    // What a seat's view draws of its marks this frame: its lattice and rings, and the ghost of an aim's creation.
    private readonly record struct SeatEditing(GridOverlayState Grid, SdfPreview Preview) {
        public static SeatEditing None { get; } = new(Grid: GridOverlayState.Hidden, Preview: default);
    }

    // The previews the frame's seats want (WorldRigidAssets.SetPreviews), gathered as their views are composed.
    private readonly List<WorldPreviewCopy> m_previewCopies = [];
    // Each seat's construction target the last mount was derived for, with what it derived (MountOf).
    private readonly (WorldDefinition? Definition, string? Module, string? Parent, string? Socket, WorldSocketCell Cell, int Turn, CompiledPlacementFrame? Frame, string? Meets)[] m_mounts =
        new (WorldDefinition?, string?, string?, string?, WorldSocketCell, int, CompiledPlacementFrame?, string?)[PlayerRoster.MaxSlots];
    // Each seat's field its aims cast against, made once.
    private readonly SeatAimField?[] m_aimFields = new SeatAimField?[PlayerRoster.MaxSlots];
    // Each seat's two latest footprints asked for, by document and row.
    private readonly (WorldDefinition? Definition, WorldPlacement? Row, bool Has, Vector3 Min, Vector3 Max)[] m_footprints =
        new (WorldDefinition?, WorldPlacement?, bool, Vector3, Vector3)[(2 * PlayerRoster.MaxSlots)];
    private readonly List<FixedOrientedBox> m_footprintBoxes = [];

    // The field a seat's aims cast against: the surfaces of the world it edits as its view presents them.
    private sealed class SeatAimField(WorldEditorSeats seats, int slot) : IWorldAimField {
        public bool TryCast(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 reach, out WorldAimHit hit) {
            if (seats.SurfaceProbe?.Invoke(arg1: slot, arg2: new WorldEditorRay(Direction: direction.ToVector3(), Origin: origin.ToVector3()), arg3: (float)reach) is not { } surface) {
                hit = default;
                return false;
            }

            var normal = FixedVector3.FromVector3(value: surface.Normal);

            hit = new WorldAimHit(Normal: ((normal.LengthSquared > FixedQ4816.Zero) ? normal.Normalize() : normal), Placement: surface.Placement, Point: FixedVector3.FromVector3(value: surface.Point));
            return true;
        }
    }

    // How a seat's lattice and rings look under a marks row: its lattice look and ring colours, or the neutral look.
    private static GridOverlayLook LookOf(WorldMarks? marks) {
        var look = marks?.Lattice?.Look;
        var neutral = GridOverlayLook.Neutral;

        return new GridOverlayLook(
            CursorColor: ((marks?.Cursor is { } cursor) ? new Vector4(value: cursor.Color.Value, w: cursor.Opacity) : neutral.CursorColor),
            MajorEvery: (look?.MajorEvery ?? neutral.MajorEvery),
            MarkColor: ((marks?.Mark is { } mark) ? new Vector4(value: mark.Color.Value, w: mark.Opacity) : neutral.MarkColor),
            ObjectColor: ((look is null) ? neutral.ObjectColor : new Vector4(value: look.ReferenceColor.Value, w: look.ReferenceOpacity)),
            Reach: (look?.Reach ?? neutral.Reach),
            WorldColor: ((look is null) ? neutral.WorldColor : new Vector4(value: look.Color.Value, w: look.Opacity)));
    }
    // A seat's ghost of a creation at a pose: the copy the scene draws from the next frame on, and the view's range over
    // the slot the scene last seated the seat's copy at, in the marks row's ghost look. A refused ghost (one the seat may
    // not place, or that would meet another module) takes the refused tint.
    private SdfPreview Preview(int slot, WorldMarksGhost? look, string prototype, Vector3 position, Quaternion orientation, float scale, bool refused) {
        m_previewCopies.Add(item: new WorldPreviewCopy(Orientation: orientation, Position: position, PrototypeId: prototype, Scale: scale, Seat: slot));

        var seated = m_emitter.PreviewSlot(seat: slot);

        if (seated < 0) {
            return default;
        }

        return new SdfPreview(
            FirstSlot: seated,
            Opacity: (look?.Opacity ?? 1f),
            SlotCount: 1,
            Tint: ((refused ? look?.RefusedColor?.Value : look?.Color?.Value) ?? Vector3.One),
            TintShare: ((refused ? look?.RefusedTint : look?.Tint) ?? 0f));
    }
    // The view of state a seat's marks and aims read for its own body: the mirror of the world it is routed to.
    private WorldAimEvaluation.Cells? CellsOf(int slot) {
        m_seatBindings.GetRoutedState(definition: out var definition, slot: slot, state: out var mirror);

        return ((mirror is null) ? null : new WorldAimEvaluation.Cells(Body: m_seatBindings.RoutedEntityIndex(slot: slot), Definition: definition, Reader: mirror));
    }
    // The first marks row that holds for a seat's body, or null.
    private static WorldMarks? MarksOf(in WorldAimEvaluation.Cells cells) {
        var rows = cells.Definition.Marks;

        for (var index = 0; (index < rows.Count); index++) {
            if ((rows[index] is { } marks) && (cells.Number(fallback: FixedQ4816.Zero, value: marks.When) > FixedQ4816.Zero)) { return marks; }
        }
        return null;
    }
    // The lattice, rings and ghost a seat's view draws this frame, from the first marks row that holds for its body in
    // the world it edits: none when no row holds, where the seat may still hold the construction tool. Every aim a row
    // names is solved once, along the seat's live aim, against the surfaces its view presents.
    private SeatEditing SeatEdits(int slot) {
        var found = CellsOf(slot: slot);
        var marks = ((found is { } read) ? MarksOf(cells: read) : null);

        Editor.SetMarked(marked: (marks is not null), slot: slot);
        Editor.SetMarkedPlacement(placement: (((marks?.Mark?.Around is { } around) && (found is { } named)) ? named.Name(value: around) : null), slot: slot);
        if ((marks is null) || (found is not { } cells)) {
            return ToolMark(slot: slot);
        }

        // The frame the seat's view draws the edited world in: the same frame, or across an adjacency. A seat whose view
        // nothing relates to the world it edits draws nothing rather than marks in the wrong frame.
        if (!m_continuum.TryEditingPath(path: out var path, slot: slot)) {
            return SeatEditing.None;
        }

        var definition = cells.Definition;
        var solved = default(WorldAimResult);
        var solvedAim = (string?)null;
        var state = GridOverlayState.Hidden;
        var preview = default(SdfPreview);

        if ((marks.Lattice is { } lattice) && (cells.Number(fallback: FixedQ4816.Zero, value: lattice.Shown) > FixedQ4816.Zero)) {
            var pitch = PitchOf(cells: in cells, pitch: lattice.Pitch);
            var mode = (WorldMarksLatticeMode)Math.Clamp(max: (int)WorldMarksLatticeMode.Plane, min: 0, value: (int)(float)cells.Number(fallback: FixedQ4816.Zero, value: lattice.Mode));
            var planeY = (float)cells.Number(fallback: FixedQ4816.Zero, value: lattice.PlaneY);

            if ((mode == WorldMarksLatticeMode.Follow) && (lattice.Aim is { } followed)) {
                var result = Solve(aim: followed, cells: in cells, slot: slot, solved: ref solved, solvedAim: ref solvedAim);

                planeY = Editor.Follow(fallback: planeY, height: ((result is { Hit: true } hit) ? (float)hit.Surface.Point.Y : null), slot: slot);
            }

            state = (GridOverlayState.Hidden with {
                Flags = ((mode == WorldMarksLatticeMode.Surface) ? (GridOverlayFlags.World | GridOverlayFlags.Surface) : GridOverlayFlags.World),
                LineWidth = lattice.LineWidth,
                PlaneY = planeY,
                WorldPitch = pitch,
            });
            if ((cells.Name(value: lattice.Reference) is { } referenced) && (WorldDefinitionRows.FindPlacement(id: referenced, placements: definition.Placements) is { } placement)) {
                var reference = WorldAimEvaluation.ReferenceOf(definition: definition, pitch: FixedVector3.FromVector3(value: pitch), placement: placement);
                var half = reference.LocalHalfExtents.ToVector3();

                state = (state with {
                    Flags = (state.Flags | GridOverlayFlags.Object),
                    ObjectFrame = reference.Frame.ToQuaternion(),
                    ObjectOrigin = reference.Origin.ToVector3(),
                    ObjectPatchRadius = ((VectorFunctions.MaxComponent(value: half) * lattice.ReferenceReach) + (2f * MathF.Max(x: pitch.X, y: pitch.Z))),
                    ObjectPitch = pitch,
                });
            }
        }

        // Rings and the ghost are drawn in the frame the scene presents; a seat that edits a world across an adjacency
        // sees its lattice there and no ring or ghost.
        if (path is null) {
            state = (state with {
                Cursor = RingOf(cells: in cells, ring: marks.Cursor, slot: slot, solved: ref solved, solvedAim: ref solvedAim),
                Mark = RingOf(cells: in cells, ring: marks.Mark, slot: slot, solved: ref solved, solvedAim: ref solvedAim),
            });
            if ((marks.Ghost is { } ghost) && (Solve(aim: ghost.Aim, cells: in cells, slot: slot, solved: ref solved, solvedAim: ref solvedAim) is { Landed: true, Creation: { } creation } landing)) {
                preview = Preview(
                    look: ghost,
                    orientation: new CompiledPlacementFrame(Position: Vector3.Zero, YawDegrees: (float)landing.YawDegrees).Rotation,
                    position: landing.Position.ToVector3(),
                    prototype: creation,
                    refused: (Editor.IsReadOnly(slot: slot) || (cells.Number(fallback: FixedQ4816.Zero, value: ghost.Refused) > FixedQ4816.Zero)),
                    scale: (float)landing.Scale,
                    slot: slot);
            }
        }

        return new SeatEditing(Grid: InViewFrame(grid: (state with { Look = LookOf(marks: marks) }), path: path), Preview: preview);
    }
    private static Vector3 PitchOf(in WorldAimEvaluation.Cells cells, IReadOnlyList<BindableScalar> pitch) => new(
        x: (float)cells.Number(fallback: FixedQ4816.Zero, value: ((pitch.Count > 0) ? pitch[0] : null)),
        y: (float)cells.Number(fallback: FixedQ4816.Zero, value: ((pitch.Count > 1) ? pitch[1] : null)),
        z: (float)cells.Number(fallback: FixedQ4816.Zero, value: ((pitch.Count > 2) ? pitch[2] : null)));
    // Solves an aim for a seat along its live aim, once a frame: a second ask of the same aim reads the first answer.
    private WorldAimResult? Solve(string aim, in WorldAimEvaluation.Cells cells, int slot, ref WorldAimResult solved, ref string? solvedAim) {
        if (string.Equals(a: solvedAim, b: aim, comparisonType: StringComparison.Ordinal)) {
            return solved;
        }

        WorldAim? row = null;
        var aims = cells.Definition.Aims;

        for (var index = 0; (index < aims.Count); index++) {
            if (string.Equals(a: aims[index]?.Id, b: aim, comparisonType: StringComparison.Ordinal)) { row = aims[index]; break; }
        }
        if ((row is null) || !WorldAimEvaluation.Holds(cells: in cells, probe: row) || (Editor.AimProbe?.Invoke(arg: slot) is not { } ray)) {
            return null;
        }

        solved = WorldAimEvaluation.Solve(
            cells: in cells,
            direction: FixedVector3.FromVector3(value: ray.Direction),
            field: (m_aimFields[slot] ??= new SeatAimField(seats: Editor, slot: slot)),
            origin: FixedVector3.FromVector3(value: ray.Origin),
            probe: row);
        solvedAim = aim;
        return solved;
    }
    // Where a ring stands: about a placement's footprint, or where an aim's creation would rest (sized to it), else about
    // the placement the aim meets; none when there is nothing to ring.
    private Vector4 RingOf(in WorldAimEvaluation.Cells cells, WorldMarksRing? ring, int slot, ref WorldAimResult solved, ref string? solvedAim) {
        if (ring is null) {
            return Vector4.Zero;
        }

        var definition = cells.Definition;
        string? around;

        if (ring.Aim is { } aim) {
            if (Solve(aim: aim, cells: in cells, slot: slot, solved: ref solved, solvedAim: ref solvedAim) is not { } result) {
                return Vector4.Zero;
            }
            if (result.Landed) {
                return new Vector4(value: result.Position.ToVector3(), w: ((0.5f * ring.Widen) * (float)result.Scale));
            }
            around = (result.Hit ? result.Surface.Placement : null);
        } else {
            around = cells.Name(value: ring.Around);
        }

        return (((around is not null) && (WorldDefinitionRows.FindPlacement(id: around, placements: definition.Placements) is { } placement) &&
            TryFootprint(definition: definition, max: out var max, min: out var min, placement: placement, slot: slot))
                ? FootprintRing(max: max, min: min, widen: ring.Widen)
                : Vector4.Zero);
    }
    // The box that bounds a placement's material (WorldSocketMount.AddMaterial), remembered per seat for the two rows its
    // rings ask for.
    private bool TryFootprint(WorldDefinition definition, WorldPlacement placement, int slot, out Vector3 min, out Vector3 max) {
        for (var index = (2 * slot); (index < ((2 * slot) + 2)); index++) {
            ref var held = ref m_footprints[index];

            if (ReferenceEquals(objA: held.Definition, objB: definition) && ReferenceEquals(objA: held.Row, objB: placement)) {
                (min, max) = (held.Min, held.Max);
                return held.Has;
            }
        }

        m_footprintBoxes.Clear();
        WorldSocketMount.AddMaterial(boxes: m_footprintBoxes, definition: definition, row: placement);
        min = new Vector3(value: float.PositiveInfinity);
        max = new Vector3(value: float.NegativeInfinity);
        foreach (var box in m_footprintBoxes) {
            var centre = box.Center.ToVector3();
            var extent = box.WorldExtent.ToVector3();

            min = Vector3.Min(value1: min, value2: (centre - extent));
            max = Vector3.Max(value1: max, value2: (centre + extent));
        }

        var has = (m_footprintBoxes.Count > 0);

        if (!has) { (min, max) = (default, default); }
        // The older of the seat's two remembered rows gives way.
        m_footprints[(2 * slot) + 1] = m_footprints[2 * slot];
        m_footprints[2 * slot] = (definition, placement, has, min, max);
        return has;
    }
    // The ring about a footprint: centred on its base, through the footprint's corners so the placement does not hide
    // it, widened by a factor.
    private static Vector4 FootprintRing(Vector3 min, Vector3 max, float widen) => new(
        w: ((0.5f * widen) * MathF.Sqrt(x: (((max.X - min.X) * (max.X - min.X)) + ((max.Z - min.Z) * (max.Z - min.Z))))),
        x: (0.5f * (min.X + max.X)),
        y: min.Y,
        z: (0.5f * (min.Z + max.Z)));
    // A seat's marks composed in the frame of the world it edits as its view draws it: unchanged when the two frames are
    // one; otherwise with the world lattice's frame set to that world's origin and orientation carried through the
    // adjacency the view draws it across, and the reference's origin and orientation carried likewise, so every line
    // lies where the seat's edits snap. The pitch and plane height stay in the edited world's own units.
    private static GridOverlayState InViewFrame(GridOverlayState grid, IReadOnlyList<WorldAdjacencyFramePair>? path) {
        if ((path is null) || !grid.IsVisible) {
            return grid;
        }

        var frame = WorldAdjacencyPath.MapOrientationIntoSource(path: path, value: FixedQuaternion.Identity).ToQuaternion();

        return (grid with {
            ObjectFrame = Quaternion.Normalize(value: (frame * grid.ObjectFrame)),
            ObjectOrigin = WorldAdjacencyPath.MapPointIntoSource(path: path, value: FixedVector3.FromVector3(value: grid.ObjectOrigin)).ToVector3(),
            WorldFrame = frame,
            WorldOrigin = WorldAdjacencyPath.MapPointIntoSource(path: path, value: FixedVector3.Zero).ToVector3(),
        });
    }
    // What a seat holding the construction tool sees where its edit would land, in its own view alone: the module it
    // holds, drawn where the authority would mount it (WorldSocketMount.Pose), over the lattice of the socket it would
    // mount on; or the dig quantum's lattice about the cell its stroke would centre on, with the cursor at the brush's
    // reach. The seat holds the tool while its active binding page binds the verb (build.place, or build.cut and
    // build.fill), so the authored page that selects the tool is what shows the mark. The mark wears the look of the
    // world's first marks row.
    private SeatEditing ToolMark(int slot) {
        var places = m_seatBindings.PageBinds(command: WorldBuildVerbs.Place, slot: slot);
        var digs = (m_seatBindings.PageBinds(command: WorldBuildVerbs.Cut, slot: slot) || m_seatBindings.PageBinds(command: WorldBuildVerbs.Fill, slot: slot));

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

        var marks = ((definition.Marks.Count > 0) ? definition.Marks[0] : null);
        var mark = (GridOverlayState.Hidden with {
            Flags = GridOverlayFlags.Object,
            LineWidth = (marks?.Lattice?.LineWidth ?? GridOverlayState.DefaultLineWidth),
            Look = LookOf(marks: marks),
        });
        var preview = default(SdfPreview);

        if (places && (Editor.HeldModuleOf(definition: definition, slot: slot) is { } module) &&
            WorldBuildTargets.TryTarget(definition: definition, module: module, point: hit.Point, target: out var target, turn: Editor.HeldTurnOf(slot: slot))) {
            // The lattice reaches as many cells about the mounting point as the marks row draws a reference's own lattice
            // about it, or one cell where the world authors none.
            mark = (mark with { ObjectFrame = target.Frame, ObjectOrigin = target.Point, ObjectPatchRadius = ((marks?.Lattice?.ReferenceReach ?? 1f) * VectorFunctions.MaxComponent(value: target.Pitch)), ObjectPitch = target.Pitch });
            if ((path is null) && (MountOf(definition: definition, module: module.Id.Value, slot: slot, target: in target) is { Frame: { } frame } mount)) {
                preview = Preview(
                    look: marks?.Ghost,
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
        return new SeatEditing(Grid: InViewFrame(grid: mark, path: path), Preview: preview);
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
}
