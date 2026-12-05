using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Judges whether a construction edit closes material onto a body: the boxes of material an attachment or a
/// stroke adds when it applies, or a cut adds back when it is taken back, against every live body's collider volumes,
/// all in fixed point. Only the edits whose authored target asks for it are judged: a socket's
/// <see cref="WorldSocket.Clear"/>, a dig's <see cref="WorldPrototypeDig.Clear"/>.</summary>
/// <remarks>A module's material is the box of each shape that adds to its field (a box exactly; any other primitive a
/// box twice its largest scale about its centre, which holds every primitive the creation vocabulary draws), so the
/// judgement errs toward refusing a module that only grazes a body. A stroke's material is its brush's box at each
/// placement of its creation that stands on one static frame. A body is judged by the bounding box of each of its
/// collider volumes (<see cref="FixedOrientedBox.FromVolume"/>).</remarks>
internal static class WorldConstructionClearance {
    /// <summary>Adds the material one edit puts into the world, limited to what its authored target asks to keep clear of
    /// bodies.</summary>
    /// <param name="definition">The document the edit's material is read from: the one it applies to when it applies,
    /// the one it is taken back from otherwise.</param>
    /// <param name="mutation">The edit.</param>
    /// <param name="applying">Whether the edit is applied (a fresh edit or a redo) rather than taken back (an undo).</param>
    /// <param name="material">Receives the material's boxes, created on the first.</param>
    public static void Collect(WorldDefinition definition, WorldMutation? mutation, bool applying, ref List<FixedOrientedBox>? material) {
        switch (mutation) {
            case WorldMutation.Attach attach when applying:
                CollectModule(definition: definition, id: attach.Placement.Id, material: ref material);
                break;
            case WorldMutation.Stroke stroke when (stroke.Edit.Fill == applying):
                CollectStroke(definition: definition, material: ref material, stroke: stroke);
                break;
        }
    }
    /// <summary>Refuses material that meets a live body, naming the body.</summary>
    /// <param name="population">The live bodies.</param>
    /// <param name="material">The material's boxes.</param>
    /// <param name="reason">The body the material meets; empty when it meets none.</param>
    /// <returns><see langword="true"/> when the material meets no body.</returns>
    public static bool TryClear(WorldPopulation population, IReadOnlyList<FixedOrientedBox> material, out string reason) {
        for (var index = 0; (index < population.Capacity); index++) {
            if (!population.IsActive(index: index) || (population.EntryBody(index: index) is not { } body)) { continue; }
            foreach (ref readonly var volume in body.ScaledColliderVolumes()) {
                var occupied = FixedOrientedBox.FromVolume(orientation: body.FixedOrientation, position: body.FixedPosition, volume: in volume);

                foreach (var box in material) {
                    if (FixedOrientedBox.Overlaps(left: in box, right: in occupied)) {
                        reason = $"it would close material onto body {index}";
                        return false;
                    }
                }
            }
        }
        reason = string.Empty;
        return true;
    }

    private static void CollectModule(WorldDefinition definition, string id, ref List<FixedOrientedBox>? material) {
        if (
            (WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) is not { Mount: { } mount, Parent: { } parentId } row) ||
            (WorldDefinitionRows.FindPlacement(id: parentId, placements: definition.Placements) is not { } parent) ||
            (WorldSocketMount.SocketOf(name: mount.Socket, prototype: WorldDefinitionRows.FindCreation(creations: definition.Creations, id: parent.PrototypeId)) is not { Clear: true }) ||
            (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: row.PrototypeId)?.Document.Shapes is not { } shapes)
        ) {
            return;
        }

        var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: row);

        foreach (var shape in shapes) {
            if ((shape.Detail == true) || !AddsMaterial(blend: shape.Blend)) { continue; }

            var scale = FixedVector3.FromVector3(value: shape.Scale.Value);
            var half = ((shape.Type is SdfSolidPrimitive.Box or SdfSolidPrimitive.Sphere or SdfSolidPrimitive.Ellipsoid)
                ? new FixedVector3(X: FixedQ4816.Abs(value: scale.X), Y: FixedQ4816.Abs(value: scale.Y), Z: FixedQ4816.Abs(value: scale.Z))
                : Cube(half: (FixedQ4816.Max(x: FixedQ4816.Max(x: FixedQ4816.Abs(value: scale.X), y: FixedQ4816.Abs(value: scale.Y)), y: FixedQ4816.Abs(value: scale.Z)) * FixedQ4816.FromInteger(value: 2))));

            Add(frame: frame, half: half, local: FixedVector3.FromVector3(value: shape.Position.Value), material: ref material, rotation: FixedQuaternion.FromQuaternion(value: shape.Rotation.Value));
        }
    }
    private static void CollectStroke(WorldDefinition definition, WorldMutation.Stroke stroke, ref List<FixedOrientedBox>? material) {
        if (
            (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: stroke.Creation) is not { Dig: { Clear: true } dig }) ||
            ((uint)stroke.Edit.Brush >= (uint)dig.Brushes.Count) ||
            !WorldSocketCell.TryOf(indices: stroke.Edit.Cell, cell: out var cell)
        ) {
            return;
        }

        var brush = dig.Brushes[stroke.Edit.Brush];
        var centre = FixedVector3.FromVector3(value: WorldDig.Centre(cell: cell, dig: dig));
        var half = FixedVector3.FromVector3(value: brush.HalfExtent);

        foreach (var row in definition.Placements) {
            if (!string.Equals(a: row?.ShownPrototypeId, b: stroke.Creation, comparisonType: StringComparison.Ordinal) || !row!.HasStaticFrame || (row.Distribution is not null)) { continue; }
            Add(frame: WorldDefinitionRows.ResolvedFrame(definition: definition, placement: row), half: half, local: centre, material: ref material, rotation: FixedQuaternion.Identity);
        }
    }
    private static void Add(CompiledPlacementFrame frame, FixedVector3 local, FixedQuaternion rotation, FixedVector3 half, ref List<FixedOrientedBox>? material) =>
        (material ??= []).Add(item: FixedOrientedBox.FromRotation(center: frame.ToWorld(point: local), halfExtents: (half * frame.FixedScale), rotation: (frame.FixedRotation * rotation)));
    private static FixedVector3 Cube(FixedQ4816 half) => new(X: half, Y: half, Z: half);
    // A shape adds material when it joins the field before it (no blend, or a union of any profile); a cut, an
    // intersection or a seam takes material away or keeps it within what is already there.
    private static bool AddsMaterial(SdfBlendOp? blend) => ((blend is not { } op) || op.ToString().EndsWith(value: "Union", comparisonType: StringComparison.Ordinal));
}
