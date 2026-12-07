using System.Numerics;
using Puck.Maths;
using Puck.Physics;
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
    // How far a placement's material may stand inside the wall its aim met, in world units: the tolerance the
    // validator's overlap rule gives touching modules (WorldSocketMount.Overlaps).
    private const float ClearTolerance = 0.001f;
    // The most tries a landing takes to step clear of a wall. Each moves at least half the finest grid step, and a
    // landing still inside after them is moved clear off the lattice.
    private const int ClearAttempts = 16;

    // The last candidate whose material was gathered, and its boxes about an origin at zero: a seat's preview asks for
    // the same one every frame.
    [ThreadStatic]
    private static (WorldDefinition? Definition, string? Prototype, float YawDegrees, float Scale) MaterialKey;
    [ThreadStatic]
    private static List<FixedOrientedBox>? MaterialScratch;

    private static List<FixedOrientedBox> MaterialOf(WorldDefinition definition, string prototype, float yawDegrees, float scale) {
        var material = (MaterialScratch ??= []);

        if (!ReferenceEquals(objA: MaterialKey.Definition, objB: definition) ||
            !string.Equals(a: MaterialKey.Prototype, b: prototype, comparisonType: StringComparison.Ordinal) ||
            (MaterialKey.YawDegrees != yawDegrees) ||
            (MaterialKey.Scale != scale)) {
            material.Clear();
            WorldSocketMount.AddMaterial(
                boxes: material,
                definition: definition,
                row: new WorldPlacement(Id: string.Empty, Position: Vector3.Zero, PrototypeId: prototype, Scale: scale, YawDegrees: yawDegrees)
            );
            MaterialKey = (definition, prototype, yawDegrees, scale);
        }

        return material;
    }
    // How far the material reaches from its origin along a unit direction; zero when none reaches that way.
    private static float ReachOf(List<FixedOrientedBox> material, Vector3 toward) {
        var reach = 0f;

        foreach (var box in material) {
            var half = box.HalfExtents.ToVector3();

            reach = MathF.Max(
                x: reach,
                y: (((Vector3.Dot(vector1: box.Center.ToVector3(), vector2: toward) +
                    (MathF.Abs(x: Vector3.Dot(vector1: box.AxisX.ToVector3(), vector2: toward)) * half.X)) +
                    (MathF.Abs(x: Vector3.Dot(vector1: box.AxisY.ToVector3(), vector2: toward)) * half.Y)) +
                    (MathF.Abs(x: Vector3.Dot(vector1: box.AxisZ.ToVector3(), vector2: toward)) * half.Z))
            );
        }

        return reach;
    }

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
    /// dropped back onto the surface beneath it. When the aim met a surface the placement does not rest on (a wall, the
    /// side of another placement), the landing steps out along the surface's normal, by whole grid steps while
    /// snapping is on, until the creation's material (<see cref="WorldSocketMount.AddMaterial"/>) stands clear of it,
    /// and when snapping rests placements on surfaces it then drops onto the surface beneath its column.</summary>
    /// <param name="seats">The seats' editor state, whose surface probe answers the aim.</param>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="definition">The document.</param>
    /// <param name="aim">The seat's aim.</param>
    /// <param name="pitch">The seat's grid pitch, in world units.</param>
    /// <param name="snap">The seat's snapping.</param>
    /// <param name="reference">The seat's captured reference, or <see langword="null"/>.</param>
    /// <param name="halfExtents">The placed creation's half extents, in its own frame.</param>
    /// <param name="prototype">The placed creation's id.</param>
    /// <param name="yawDegrees">The yaw the placement stands at, in degrees.</param>
    /// <param name="scale">The placement's uniform scale.</param>
    /// <returns>The landing position.</returns>
    public static Vector3 Land(WorldEditorSeats seats, int slot, WorldDefinition definition, WorldEditorRay aim, Vector3 pitch, WorldEditorSnap snap, SnapReference? reference, Vector3 halfExtents, string prototype, float yawDegrees, float scale) {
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

        if (!rest && (hit is { } wall)) {
            var normal = Vector3.Normalize(value: wall.Normal);
            var reach = ReachOf(material: MaterialOf(definition: definition, prototype: prototype, scale: scale, yawDegrees: yawDegrees), toward: -normal);
            var finest = (snap.Enabled ? MathF.Min(x: MathF.Min(x: pitch.X, y: pitch.Y), y: pitch.Z) : 0f);
            var depth = (reach - Vector3.Dot(vector1: (snapped - wall.Point), vector2: normal));
            var stepped = 0f;

            for (var attempt = 0; ((attempt < ClearAttempts) && (depth > ClearTolerance)); attempt++) {
                stepped += MathF.Max(x: depth, y: (0.5f * finest));
                snapped = GridSnap.Apply(candidateLocalHalfExtents: halfExtents, config: in config, intent: (point + (normal * stepped)), previousSnapped: point);
                depth = (reach - Vector3.Dot(vector1: (snapped - wall.Point), vector2: normal));
            }

            if (depth > ClearTolerance) { snapped += (normal * depth); }
            if (!snap.Surface) { return snapped; }
        }
        else if (!rest || ((snapped.X == point.X) && (snapped.Z == point.Z))) {
            return snapped;
        }

        // The column the landing moved to rests on what stands beneath it; with nothing there, a landing off a wall
        // keeps its own height and one off a floor keeps the aimed surface's.
        var lift = (2f * VectorFunctions.MaxComponent(value: pitch));
        var below = seats.SurfaceProbe?.Invoke(
            arg1: slot,
            arg2: new WorldEditorRay(Direction: -Vector3.UnitY, Origin: new Vector3(x: snapped.X, y: (point.Y + lift), z: snapped.Z)),
            arg3: (2f * lift)
        );

        return (snapped with { Y = ((below is { Normal.Y: > RestingNormalY } ground) ? ground.Point.Y : (rest ? point.Y : snapped.Y)) });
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
        var turned = ((template?.YawDegrees ?? 0f) + (string.Equals(a: held, b: prototype, comparisonType: StringComparison.Ordinal) ? seats.HeldYawOf(slot: slot) : 0f));
        var yaw = ((snap.Enabled ? GridSnap.SnapYawDegrees(stepDegrees: snap.AngleStepDegrees, yawDegrees: turned) : turned) % 360f);

        landing = new WorldEditorLanding(
            // Adding zero turns a negative zero a snap rounded to into zero, so a saved row never reads "-0".
            Position: Vector3.Zero + Land(
                aim: aim,
                definition: definition,
                halfExtents: new Vector3(value: (0.5f * scale)),
                pitch: pitch,
                prototype: prototype,
                reference: ReferenceFor(definition: definition, excluding: null, pitch: pitch, seats: seats, slot: slot, world: world),
                scale: scale,
                seats: seats,
                slot: slot,
                snap: snap,
                yawDegrees: yaw
            ),
            PrototypeId: prototype,
            Scale: scale,
            Solid: (template?.Solid ?? new WorldSolid(Margin: 0f)),
            YawDegrees: yaw
        );
        reason = string.Empty;
        return true;
    }
}
