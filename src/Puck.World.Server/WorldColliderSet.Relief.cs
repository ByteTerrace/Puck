using System.Numerics;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

namespace Puck.World.Server;

// A creation whose contact shapes do not meet as a plain union of primitives (a smooth or carving blend joins them, or a
// noise facet relieves them) collides as the surface its bake draws: one field collider per stamped copy, whose field
// is the creation's own fixed-point program (its contact shapes, their blends and any relief over their union, in one
// scope), read by the evaluator the field provider uses. A collider follows the drawn solid
// (docs/decisions/engine-design.md); its primitives' analytic colliders stand as the diagnostic's witnesses, and an
// unrelieved creation's exact union pieces answer for the field wherever its partition proves no carve reaches
// (FixedFieldPartition).
public sealed partial class WorldColliderSet {
    // The gradient taps' half-span: the field's default, or a sixteenth of the relief's finest wavelength when that is
    // shorter, and never under a 1024th of a metre.
    private const float ReliefGradientFloor = (1f / 1024f);

    /// <summary>Returns whether a creation carries relief: a noise facet of nonzero amplitude.</summary>
    /// <param name="document">The creation.</param>
    /// <returns><see langword="true"/> when the creation has a noise facet of nonzero amplitude.</returns>
    internal static bool Relieves(CreationDocument document) => CreationStampEmitter.HasRelief(document: document);
    /// <summary>Returns whether a creation's solid collides as its composed field rather than as its primitives: it
    /// carries relief or point deformation, or a shape contact keeps joins the others by any blend but a hard union
    /// (CreationStampEmitter.ContactBlend, under which a Shapes creation's smooth union is a hard one), whose surface the
    /// independent primitives do not draw.</summary>
    /// <param name="document">The creation.</param>
    /// <returns><see langword="true"/> when the creation is relieved, deformed, or a contact shape blends other than by union.</returns>
    internal static bool CollidesAsField(CreationDocument document) {
        if (Relieves(document: document) || CreationStampEmitter.HasFieldBackedJitter(document: document)) {
            return true;
        }

        foreach (var shape in (document.Shapes ?? [])) {
            if (CreationStampEmitter.EmitsContact(shape: shape) &&
                ((CreationStampEmitter.ContactBlend(document: document, shape: shape) != SdfBlendOp.Union) || ShapePointOps.DeformsContact(shape: shape))) {
                return true;
            }
        }

        return false;
    }

    // One placement copy's analytic primitive colliders, the witnesses a relieved field projects, and the world box that
    // holds its relieved surface: the union of each copy's reach (CopyReach) under the margin plus `growth`, the most the
    // composed field reads below its shapes' union through its blends and relief.
    //
    // With `partitioned`, also the copy's FixedFieldPartition, whose invariant (FixedFieldPartition's remarks) rests on
    // what this walk establishes: every copy joins by hard union (a piece) or hard subtraction (a carve), any other blend
    // leaving the creation without a partition; each copy's reach under its margin (CopyReach) holds every point its own
    // margined field reads at or below zero; and a piece's exact collider is the copy's own contact surface
    // (ExactCollider). The caller asks for none over relief, which displaces the union everywhere.
    private static List<FixedStaticCollider> PrimitiveColliders(CreationDocument document, in FixedCreationStampTransform transform, FixedQ4816 margin,
        FixedQ4816 growth, bool partitioned, out bool unbounded, out FixedAabb bounds, out FixedFieldPartition? partition, bool omitFieldBackedJitter = false) {
        var colliders = new List<FixedStaticCollider>();
        var plane = false;
        var box = FixedAabb.Empty;
        var reach = (growth + margin);
        var pieces = (partitioned ? new List<FixedFieldPiece>() : null);
        var carves = new List<FixedFieldReach>();

        CreationStampEmitter.VisitFixedPrimitiveCopies(
            document: document,
            transform: transform,
            visitor: copy => {
                var witness = CopyCollider(copy: copy, margin: margin);

                colliders.Add(item: witness);

                if (pieces is not null) {
                    var copyReach = CopyReach(copy: in copy, dilation: margin);

                    switch (CreationStampEmitter.ContactBlend(document: document, shape: copy.Shape)) {
                        case SdfBlendOp.Union: {
                                pieces.Add(item: new FixedFieldPiece(Exact: ExactCollider(collider: in witness, copy: in copy, margin: margin), Reach: copyReach));
                                break;
                            }
                        case SdfBlendOp.Subtraction: {
                                carves.Add(item: copyReach);
                                break;
                            }
                        default: {
                                pieces = null;
                                break;
                            }
                    }
                }

                if (copy.Shape.Type == SdfSolidPrimitive.Plane) {
                    plane = true;
                    return;
                }

                box = box.Enclose(other: CopyReach(copy: in copy, dilation: reach).Box);
            },
            omitFieldBackedJitter: omitFieldBackedJitter
        );

        unbounded = plane;
        bounds = box;
        partition = ((pieces is null) ? null : new FixedFieldPartition(carves: carves, pieces: pieces));
        return colliders;
    }
    // Where a copy's own contact field, read `dilation` metres lower (its margin's Dilate, or that and the composed field's
    // sag), can read at or below zero: its oriented box (the copy's SdfSolidGeometry.LocalBox, which holds its zero set)
    // grown along each local axis by the dilation times its gain (SdfSolidGeometry.DilationGain), since a gauge or a
    // stretched field reads under the distance and dilates farther along its long axes; FixedFieldReach.Oriented pads
    // it past rounding. An erosion stays inside the box. A half-space has no reach to bound.
    private static FixedFieldReach CopyReach(in FixedCreationStampPrimitiveCopy copy, FixedQ4816 dilation) {
        if (copy.Shape.Type == SdfSolidPrimitive.Plane) {
            return FixedFieldReach.Unbounded();
        }

        var exponent = EllipsoidExponent(copy: in copy);
        var grow = FixedQ4816.Max(x: dilation, y: FixedQ4816.Zero);
        var gain = FixedVector3.FromVector3(value: SdfSolidGeometry.DilationGain(exponent: (exponent ?? SdfProgramBuilder.MinSuperellipsoidExponent), scale: copy.Shape.Scale, type: copy.Shape.Type));
        var dilationReach = (gain * grow);

        if (ShapePointOps.DeformsContact(shape: copy.Shape)) {
            // The visitor carries the rotation-invariant enclosing cube. Dilation in any local direction
            // can turn onto any world axis under the deformation, so grow by its diagonal on every axis.
            var radius = dilationReach.Length;

            dilationReach = new FixedVector3(X: radius, Y: radius, Z: radius);
        }
        var half = (FixedVector3.Abs(value: copy.LocalHalfExtents) + dilationReach);
        var reach = FixedFieldReach.Oriented(center: copy.Center, halfExtent: half, rotation: copy.Rotation);

        if (ShapePointOps.DeformsContact(shape: copy.Shape) || (exponent is not { } ellipsoid)) {
            return reach;
        }

        // A gauge-lowered shape's grown zero set is the Lp ball of the grown radii (exponent two for a sphere or an
        // ellipsoid). A spheroid's field is its true distance, so its grown zero set is the undilated ellipsoid swept by
        // a ball of the dilation, whose support along an axis is the ellipsoid's plus the dilation (the ellipsoid of the
        // grown radii falls short of it off the principal axes). Either support along each world axis is its exact
        // world box, far tighter than its turned box's.
        var spheroid = IsSpheroidCopy(copy: in copy);
        var ball = FixedStaticCollider.Superellipsoid(center: copy.Center, exponent: FixedQ4816.FromDouble(value: ellipsoid),
            radii: (spheroid ? FixedVector3.Abs(value: copy.LocalHalfExtents) : half), rotation: copy.Rotation);
        var swept = (spheroid ? grow : FixedQ4816.Zero);
        var padding = new FixedVector3(X: (FixedFieldReach.Padding + swept), Y: (FixedFieldReach.Padding + swept), Z: (FixedFieldReach.Padding + swept));
        var world = (new FixedVector3(
            X: (ball.SupportPoint(direction: FixedVector3.UnitX).X - ball.Center.X),
            Y: (ball.SupportPoint(direction: FixedVector3.UnitY).Y - ball.Center.Y),
            Z: (ball.SupportPoint(direction: FixedVector3.UnitZ).Z - ball.Center.Z)
        ) + padding);

        return (reach with { Box = FixedAabb.FromCenter(center: copy.Center, extent: FixedVector3.Min(left: reach.Box.Extent, right: world)) });
    }
    // A copy's analytic collider when its surface is the copy's own surface in the contact field: a sphere, a spheroid
    // (whose field is its true distance and whose collider measures it), a Box's rounded or chamfered box, a round capsule
    // and a half-space are the drawn primitive dilated by the margin, as the field's margined primitive is. So is a
    // cylinder, sharp or rounded; a chamfered one only undilated, since its drawn field is a bound past each bevel vertex,
    // where its dilation and the collider's sphere offset part; so is a capsule scaled unlike in X and Z (below). An
    // oriented-box stand-in and any other superellipsoid (whose field dilates by its gauge, not by distance) only bound
    // theirs. A negative margin erodes, which no collider here mirrors.
    private static FixedStaticCollider? ExactCollider(in FixedStaticCollider collider, in FixedCreationStampPrimitiveCopy copy, FixedQ4816 margin) {
        if ((margin < FixedQ4816.Zero) || ShapePointOps.DeformsContact(shape: copy.Shape)) {
            return null;
        }

        var exact = collider.Kind switch {
            FixedStaticColliderKind.Sphere or FixedStaticColliderKind.RoundedBox or FixedStaticColliderKind.ChamferedBox or FixedStaticColliderKind.HalfSpace => true,
            FixedStaticColliderKind.Cylinder => ((margin == FixedQ4816.Zero) || (collider.Chamfer == FixedQ4816.Zero)),
            // A capsule scaled unlike in X and Z draws its ellipsoid's gauge, which dilates past the collider's measured
            // offset along its long axes.
            FixedStaticColliderKind.Superellipsoid => (IsSpheroidCopy(copy: in copy) || ((copy.Shape.Type == SdfSolidPrimitive.Capsule) && (margin == FixedQ4816.Zero))),
            _ => false,
        };

        return (exact ? collider : null);
    }
    // How far below the least of its shapes' readings a composed program can read: each blend's growth past its operands
    // (SdfBoundAlgebra.Growth), summed down the stream, since each compose sags from the least of what it joins.
    private static FixedQ4816 BlendGrowth(SdfProgram program) {
        var growth = 0.0;

        foreach (var instruction in program.Instructions) {
            if (((instruction.Op == SdfOp.ShapeBlend) && !instruction.Detail) || (instruction.Op == SdfOp.PopField)) {
                growth += SdfBoundAlgebra.Growth(blend: ((SdfBlendOp)instruction.Blend), radius: instruction.Data1.X);
            }
        }

        return (FixedDirectedRounding.TryCeilingFromDouble(result: out var ceiling, value: growth) ? ceiling : FixedQ4816.MaxValue);
    }
    // The relieved program of one copy, its frame origin at offset from the copy's stamp origin, read as contact reads it;
    // its evaluator's own box bounds prove a body clear, an identical box reusing its answer (a body at rest asks the same
    // box every tick). The evaluator indexes regions, so a body's query walks the shapes near the body and not the whole
    // creation: a query's cost follows what stands beside the body, whatever the creation's size.
    // A placement's copies share one rotation and scale, so copies whose local frames agree (every copy without a
    // reflection, or every copy with the same one) read one program: they share its evaluator, which answers concurrent
    // queries and whose region tapes record lock-free, through `shared`. Each copy keeps its own bounds cache, whose lock
    // serializes only that copy's box queries.
    private static FixedColliderField ReliefField(CreationDocument document, in FixedCreationStampTransform transform, float margin, bool bounded,
        IReadOnlyList<FixedStaticCollider> bases, FixedFieldPartition? partition, Dictionary<FixedCreationStampTransform, SdfFieldEvaluator>? shared = null) {
        var relieved = Relieves(document: document);
        // The finest octave's wavelength in world units: the creation's units scaled by the stamp; none without relief.
        var finest = (relieved ? MathF.Abs(x: document.Noise!.Frequency) : 0f);

        for (var octave = 1; (relieved && (octave < Math.Clamp(value: (document.Noise!.Octaves ?? 4), min: 1, max: SdfProgramBuilder.MaxNoiseOctaves))); octave++) {
            finest *= (document.Noise!.Lacunarity ?? 2f);
        }

        var wavelength = ((finest > 0f) ? (((float)transform.Scale) / finest) : float.PositiveInfinity);
        var step = Math.Max(val1: ReliefGradientFloor, val2: Math.Min(val1: ((float)FixedColliderField.DefaultGradientStep), val2: (wavelength / 16f)));

        if ((shared is null) || !shared.TryGetValue(key: transform, value: out var evaluator)) {
            evaluator = new SdfFieldEvaluator(program: ReliefProgram(document: document, margin: margin, relieved: relieved, transform: transform), reading: SdfFieldReading.Contact, regional: true, recordsRegions: true);
            shared?.Add(key: transform, value: evaluator);
        }

        return new FixedColliderField(
            field: evaluator,
            gradientStep: FixedQ4816.FromDouble(value: step),
            bounded: bounded
        ) {
            Bases = bases,
            Bounds = new SdfBoundsCache(field: evaluator),
            Partition = partition,
        };
    }
    // A creation copy's contact shapes in one scope, with its relief over their union or without it.
    private static SdfProgram ReliefProgram(CreationDocument document, in FixedCreationStampTransform transform, float margin, bool relieved, bool omitFieldBackedJitter = false) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        CreationStampEmitter.EmitContact(builder, document, transform, material, margin, applyRelief: relieved, omitFieldBackedJitter: omitFieldBackedJitter);
        WorldBootWork.Count(kind: WorldBootWork.ShapeBuilds);
        return builder.Build();
    }

    // One static copy's field collider: its frame is the world box's centre, unturned, so the program carries the stamp's
    // own translation less that centre, and its rotation. Null for a copy contact keeps no shape of.
    // `shared` holds the evaluators of one placement's copies, keyed by local frame (ReliefField); one placement's
    // document and margin are the same for every key it holds.
    internal static FixedStaticCollider? CompileReliefCollider(CreationDocument document, float margin) =>
        ReliefCollider(
            document: document,
            margin: margin,
            partitioned: true,
            shared: null,
            transform: new FixedCreationStampTransform(
                Origin: FixedVector3.Zero,
                ReflectionNormal: null,
                Rotation: FixedQuaternion.Identity,
                Scale: FixedQ4816.One
            )
        );
    internal static FixedStaticCollider? ReliefCollider(CreationDocument document, FixedCreationStampTransform transform, float margin, bool partitioned = true,
        Dictionary<FixedCreationStampTransform, SdfFieldEvaluator>? shared = null) {
        if (!CreationStampEmitter.EmitsContact(document: document)) {
            return null;
        }

        var hasFieldJitter = CreationStampEmitter.HasFieldBackedJitter(document: document);
        var hasNonJitter = CreationStampEmitter.EmitsNonFieldJitterContact(document: document);
        var fixedMargin = FixedQ4816.FromDouble(value: margin);
        var relieved = Relieves(document: document);
        var growth = FixedQ4816.Zero;

        if (hasNonJitter) {
            // The unrelieved program, at the stamp's own origin: its blends bound how far the relief's union reaches.
            var envelope = ReliefProgram(document: document, margin: margin, omitFieldBackedJitter: hasFieldJitter, relieved: false, transform: transform);

            growth = ((relieved ? (FixedQ4816.FromDouble(value: MathF.Abs(x: document.Noise!.Amplitude)) * transform.Scale) : FixedQ4816.Zero) + BlendGrowth(program: envelope));
        }

        var primitives = PrimitiveColliders(bounds: out var box, document: document, growth: growth, margin: fixedMargin, omitFieldBackedJitter: hasFieldJitter,
            partition: out var partition, partitioned: (partitioned && !relieved && !hasFieldJitter), transform: transform, unbounded: out var unbounded);

        if (hasFieldJitter) {
            CreationStampEmitter.GetFieldBackedJitterBounds(document: document, margin: margin, transform: transform, unbounded: out var jitterUnbounded, worldBounds: out var jitterBox);

            unbounded |= jitterUnbounded;
            if (!jitterBox.IsEmpty) {
                box = (box.IsEmpty ? jitterBox : box.Enclose(other: jitterBox));
            }
        }

        var (center, half) = ((unbounded || box.IsEmpty) ? (transform.Origin, FixedVector3.Zero) : (box.Center, box.Extent));
        var local = (transform with { Origin = (transform.Origin - center) });

        if (!hasFieldJitter) {
            var field = ReliefField(bases: primitives, bounded: !unbounded, document: document, margin: margin, partition: partition, shared: shared, transform: local);

            return FixedStaticCollider.FieldSurface(center: center, rotation: FixedQuaternion.Identity, halfExtent: half, field: field);
        }

        IFieldEvaluator? composedField = null;
        IFieldBounds? composedBounds = null;

        if (hasNonJitter) {
            var baseField = ReliefField(bases: primitives, bounded: !unbounded, document: document, margin: margin, partition: null, shared: null, transform: local);

            composedField = baseField.Field!;
            composedBounds = baseField.Bounds!;
        }

        foreach (var jitterField in CreationStampEmitter.BuildFieldBackedJitterFields(document: document, margin: margin, materialId: 0, transform: local, unbounded: out _, worldBounds: out _)) {
            composedField = ((composedField is null) ? jitterField : new UnionField(a: composedField, b: jitterField));
            composedBounds = ((composedBounds is null) ? jitterField : new FieldBoundsUnion(a: composedBounds, b: jitterField));
        }

        var composedColliderField = new FixedColliderField(
            field: composedField!,
            gradientStep: FixedColliderField.DefaultGradientStep,
            bounded: !unbounded
        ) {
            Bases = primitives,
            Bounds = composedBounds!,
            Partition = null,
        };

        return FixedStaticCollider.FieldSurface(center: center, rotation: FixedQuaternion.Identity, halfExtent: half, field: composedColliderField);
    }
}
