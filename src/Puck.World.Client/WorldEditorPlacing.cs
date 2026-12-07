using System.Numerics;
using Puck.Maths;
using Puck.World.Authoring;

namespace Puck.World.Client;

/// <summary>What a building seat would put down: the creation, where it lands and how it stands.</summary>
/// <param name="PrototypeId">The creation's id.</param>
/// <param name="Position">The landing position, in the edited world's space.</param>
/// <param name="YawDegrees">The yaw about the vertical axis, in degrees.</param>
/// <param name="Scale">The uniform scale.</param>
/// <param name="Solid">The solidity the placed row takes.</param>
public readonly record struct WorldEditorLanding(string PrototypeId, Vector3 Position, float YawDegrees, float Scale, WorldSolid Solid);
/// <summary>Where a building seat's placement lands: the one function <c>world.place</c> commits by and the seat's
/// preview draws by, so a placement lands where its preview stood. Pure functions of the seat's editor state, the
/// document and the seat's aim.</summary>
public static class WorldEditorPlacing {
    /// <summary>How far ahead of a seat's camera a placement lands when its aim meets no surface, in world units.</summary>
    public const float AheadDistance = 4f;

    // A surface steeper than this (the normal's vertical component below it) is a wall, which a placement does not rest on.
    private const float RestingNormalY = 0.5f;

    /// <summary>Returns the snap reference a seat captured in a world, as a lattice of the seat's pitch.</summary>
    /// <param name="seats">The seats' editor state.</param>
    /// <param name="definition">The document.</param>
    /// <param name="world">The world's instance name.</param>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="pitch">The seat's grid pitch, in world units.</param>
    /// <param name="excluding">A placement that is never its own reference, or <see langword="null"/>.</param>
    /// <returns>The reference, or <see langword="null"/> when the seat captured none the document holds.</returns>
    public static SnapReference? ReferenceFor(WorldEditorSeats seats, WorldDefinition definition, string world, int slot, Vector3 pitch, string? excluding) {
        ArgumentNullException.ThrowIfNull(argument: seats);
        ArgumentNullException.ThrowIfNull(argument: definition);

        return (((seats.ReferenceOf(slot: slot, world: world) is { } id) &&
            !string.Equals(a: id, b: excluding, comparisonType: StringComparison.Ordinal) &&
            (WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) is { } placement))
                ? WorldEditorGeometry.ReferenceOf(definition: definition, pitch: pitch, placement: placement)
                : null);
    }
    /// <summary>Returns where a placement put down along a seat's aim lands: the first solid surface the aim meets, else
    /// <see cref="AheadDistance"/> ahead, snapped through <see cref="GridSnap"/>. When snapping rests placements on
    /// surfaces and the aim met an upward-facing one, the vertical axis is left to the surface: the snapped column is
    /// dropped back onto the surface beneath it.</summary>
    /// <param name="seats">The seats' editor state, whose surface probe answers the aim.</param>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="definition">The document.</param>
    /// <param name="aim">The seat's aim.</param>
    /// <param name="pitch">The seat's grid pitch, in world units.</param>
    /// <param name="snap">The seat's snapping.</param>
    /// <param name="reference">The seat's captured reference, or <see langword="null"/>.</param>
    /// <param name="halfExtents">The placed creation's half extents, in its own frame.</param>
    /// <returns>The landing position.</returns>
    public static Vector3 Land(WorldEditorSeats seats, int slot, WorldDefinition definition, WorldEditorRay aim, Vector3 pitch, WorldEditorSnap snap, SnapReference? reference, Vector3 halfExtents) {
        ArgumentNullException.ThrowIfNull(argument: seats);
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: snap);

        var hit = seats.SurfaceProbe?.Invoke(arg1: slot, arg2: aim, arg3: WorldRenderFarDistance.Resolve(defaults: definition.Render));
        var point = (hit?.Point ?? (aim.Origin + (Vector3.Normalize(value: aim.Direction) * AheadDistance)));
        var rest = (snap.Surface && (hit is { Normal.Y: > RestingNormalY }));
        var config = new SnapConfig(
            AngleStepDegrees: snap.AngleStepDegrees,
            Enabled: snap.Enabled,
            Pitch: (rest ? (pitch with { Y = 0f }) : pitch),
            Reference: ((rest && (reference is { } captured)) ? (captured with { Pitch = (captured.Pitch with { Y = 0f }) }) : reference)
        );
        var snapped = GridSnap.Apply(candidateLocalHalfExtents: halfExtents, config: in config, intent: point, previousSnapped: point);

        if (!rest || ((snapped.X == point.X) && (snapped.Z == point.Z))) {
            return snapped;
        }

        var lift = (2f * VectorFunctions.MaxComponent(value: pitch));
        var below = seats.SurfaceProbe?.Invoke(
            arg1: slot,
            arg2: new WorldEditorRay(Direction: -Vector3.UnitY, Origin: new Vector3(x: snapped.X, y: (point.Y + lift), z: snapped.Z)),
            arg3: (2f * lift)
        );

        return (snapped with { Y = ((below is { Normal.Y: > RestingNormalY } ground) ? ground.Point.Y : point.Y) });
    }
    /// <summary>Returns what a seat would put down now: the creation it names, else the one it holds, else its current
    /// placement's; landed along its aim (<see cref="Land"/>); with the scale, yaw and solidity of the seat's current
    /// placement when that is the same creation, else of the creation's first placement, else unit scale, no yaw and a
    /// solid of margin 0. A held creation adds the yaw the seat holds it at, and with snapping on the yaw lands on a
    /// whole angle step.</summary>
    /// <param name="seats">The seats' editor state.</param>
    /// <param name="definition">The document.</param>
    /// <param name="editor">The document's editor section, or the world's when the document authors none.</param>
    /// <param name="world">The world's instance name.</param>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="named">The creation the seat names, or <see langword="null"/>.</param>
    /// <param name="current">The seat's current placement as the document holds it, or <see langword="null"/>.</param>
    /// <param name="landing">The landing.</param>
    /// <param name="reason">Why there is none; empty on success.</param>
    /// <returns><see langword="true"/> when the seat would put something down.</returns>
    public static bool TryLand(WorldEditorSeats seats, WorldDefinition definition, WorldEditorDefaults editor, string world, int slot, string? named, WorldPlacement? current, out WorldEditorLanding landing, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: seats);
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: editor);

        landing = default;

        var held = seats.HeldOf(slot: slot);

        if ((named ?? held ?? current?.PrototypeId) is not { } prototype) {
            reason = $"seat {PlayerRoster.DisplayNumber(slot: slot)} holds no creation and has no current placement to copy; name a creation";
            return false;
        }
        if (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: prototype) is null) {
            reason = $"no creation '{prototype}'";
            return false;
        }
        if (seats.AimProbe?.Invoke(arg: slot) is not { } aim) {
            reason = $"seat {PlayerRoster.DisplayNumber(slot: slot)} presents no view to aim from";
            return false;
        }

        var template = (((current is not null) && string.Equals(a: current.PrototypeId, b: prototype, comparisonType: StringComparison.Ordinal))
            ? current
            : definition.Placements.FirstOrDefault(predicate: placement => string.Equals(a: placement?.PrototypeId, b: prototype, comparisonType: StringComparison.Ordinal)));
        float scale = (template?.Scale ?? 1f);
        var pitch = seats.GridOf(document: editor, slot: slot).Pitch.Value;
        var snap = seats.SnapOf(document: editor, slot: slot);
        var yaw = ((template?.YawDegrees ?? 0f) + (string.Equals(a: held, b: prototype, comparisonType: StringComparison.Ordinal) ? seats.HeldYawOf(slot: slot) : 0f));

        landing = new WorldEditorLanding(
            Position: Land(
                aim: aim,
                definition: definition,
                halfExtents: new Vector3(value: (0.5f * scale)),
                pitch: pitch,
                reference: ReferenceFor(definition: definition, excluding: null, pitch: pitch, seats: seats, slot: slot, world: world),
                seats: seats,
                slot: slot,
                snap: snap
            ),
            PrototypeId: prototype,
            Scale: scale,
            Solid: (template?.Solid ?? new WorldSolid(Margin: 0f)),
            YawDegrees: ((snap.Enabled ? GridSnap.SnapYawDegrees(stepDegrees: snap.AngleStepDegrees, yawDegrees: yaw) : yaw) % 360f)
        );
        reason = string.Empty;
        return true;
    }
}
