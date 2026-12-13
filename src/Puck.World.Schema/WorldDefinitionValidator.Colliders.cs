using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    private static void ValidateCollider(WorldCollider? collider, IReadOnlyList<WorldPrototype> creations, string path, List<string> errors) {
        if (collider is null) {
            return;
        }

        var refusedBefore = errors.Count;

        switch (collider) {
            case WorldCollider.Sphere sphere:
                RequirePositive(
                    value: sphere.Radius,
                    name: new Subject(Member: ".radius", Path: path),
                    errors: errors
                );
                break;
            case WorldCollider.Capsule capsule:
                RequirePositive(
                    value: capsule.Radius,
                    name: new Subject(Member: ".radius", Path: path),
                    errors: errors
                );

                if (
                    !VectorFunctions.IsFinite(vector: capsule.Endpoint) ||
                    (capsule.Endpoint.LengthSquared() <= 0f)
                ) {
                    errors.Add(item: $"{path}.endpoint must be finite and nonzero; use a sphere for a zero-length capsule.");
                } else if (
                    float.IsFinite(f: capsule.Radius) &&
                    (capsule.Radius > 0f) &&
                    !FixedFieldContactSolver.CapsuleCoreFitsSweep(
                        core: FixedVector3.FromVector3(value: capsule.Endpoint),
                        pieces: out _,
                        radius: FixedQ4816.FromDouble(value: capsule.Radius)
                    )
                ) {
                    // A moving body's certified sweep covers a capsule's core with one sphere per piece, and caps the
                    // pieces at the bounds queries one core may spend; a longer core in radii would make every step of
                    // its body refused.
                    errors.Add(item: $"{path} is a capsule whose core, {capsule.Endpoint.Length()} long at radius {capsule.Radius}, needs more than the {FixedFieldContactSolver.MaximumCapsuleSweepPieces} sweep pieces a moving body's certified sweep covers; shorten the endpoint or widen the radius.");
                }
                break;
            case WorldCollider.Box box:
                if (
                    !VectorFunctions.IsFinite(vector: box.HalfExtents) ||
                    (box.HalfExtents.X <= 0f) ||
                    (box.HalfExtents.Y <= 0f) ||
                    (box.HalfExtents.Z <= 0f)
                ) {
                    errors.Add(item: $"{path}.halfExtents must contain finite positive coordinates.");
                }

                var rotationLength = box.Rotation.LengthSquared();
                if (
                    !float.IsFinite(f: rotationLength) ||
                    (rotationLength <= 0f)
                ) {
                    errors.Add(item: $"{path}.rotation must be finite and nonzero.");
                }
                break;
            case WorldCollider.FromCreation fromCreation:
                if (
                    string.IsNullOrWhiteSpace(value: fromCreation.PrototypeId) ||
                    (WorldDefinitionRows.FindCreation(
                    creations: creations,
                    id: fromCreation.PrototypeId
                ) is not { } creation)
                ) {
                    errors.Add(item: $"{path}.prototypeId '{fromCreation.PrototypeId}' names no creation row.");
                    break;
                }
                if (creation.AttachesTo is { } attachedTo) {
                    errors.Add(item: $"{path}.prototypeId '{fromCreation.PrototypeId}' names an attachment of '{attachedTo}', which is never worn on its own; a body collides as a creation of its own.");
                    break;
                }

                var shapes = (creation.Document.Shapes ?? []);
                if (shapes.Count < 1) {
                    errors.Add(item: $"{path} creation '{fromCreation.PrototypeId}' emits no body-collider volumes.");
                } else if (shapes.Count > WorldCollider.MaxVolumes) {
                    errors.Add(item: $"{path} creation '{fromCreation.PrototypeId}' emits {shapes.Count} volumes, exceeding the {WorldCollider.MaxVolumes}-volume body-collider ceiling.");
                }

                for (var index = 0; (index < shapes.Count); index++) {
                    if (shapes[index].Type == SdfSolidPrimitive.Plane) {
                        errors.Add(item: $"{path} creation '{fromCreation.PrototypeId}' shape {index} is an unbounded plane, not a finite body volume.");
                    }

                    // The body collider reads each copy's per-axis-scaled local box; a revolve reads scale.z as a
                    // radial offset, so that box would sit inside the solid a body must stop at (the same refusal a
                    // solid placement row carries).
                    if (shapes[index].Lift is SdfLift.Revolve) {
                        errors.Add(item: $"{path} creation '{fromCreation.PrototypeId}' shape {index} lifts by revolve; a revolve reads scale.z as a radial offset, which the body collider's per-axis local box does not describe. Use the extrude lift on a body-collider creation.");
                    }
                }
                break;
            default:
                errors.Add(item: $"{path} has an unknown collider kind.");
                break;
        }

        // A collider the kind checks admitted compiles; each volume's core spheres, half its least radius, must be at
        // least one raw, or the certified sweep moves a point and a capsule's core sweeps its lower end alone.
        if (errors.Count != refusedBefore) {
            return;
        }

        var volumes = ((FixedWorldCollider.Compile(collider: collider, creations: creations) is { } compiled)
            ? compiled.Volumes
            : []
        );

        for (var index = 0; (index < volumes.Length); index++) {
            if (!FixedFieldContactSolver.VolumeCoreSweeps(volume: in volumes[index])) {
                errors.Add(item: $"{path} volume {index} ({volumes[index].Kind}) has a radius or least half extent under the {FixedFieldContactSolver.MinimumColliderRadiusRaws} raws (2⁻¹⁵ units) a moving body's certified sweep needs for its core; widen it.");
            }
            if (
                (collider is WorldCollider.FromCreation) &&
                (volumes[index].Kind == FixedBodyColliderKind.Capsule) &&
                !FixedFieldContactSolver.CapsuleCoreFitsSweep(
                    core: (volumes[index].Endpoint - volumes[index].Center),
                    pieces: out _,
                    radius: volumes[index].Radius
                )
            ) {
                errors.Add(item: $"{path} volume {index} (Capsule) has a core too long for its radius, needing more than the {FixedFieldContactSolver.MaximumCapsuleSweepPieces} sweep pieces a moving body's certified sweep covers; shorten the capsule or widen its radius.");
            }
        }
    }
}
