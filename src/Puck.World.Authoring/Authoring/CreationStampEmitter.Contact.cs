using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;

namespace Puck.World.Authoring;

public static partial class CreationStampEmitter {
    /// <summary>Whether a creation's noise displaces its contact union.</summary>
    public static bool HasRelief(CreationDocument document) => (document.Noise is { Amplitude: not 0f });
    /// <summary>Returns whether a creation's solid collides as its composed field rather than as its primitives: it
    /// carries relief or point deformation, or a shape contact keeps joins the others by any blend but a hard union
    /// (<see cref="ContactBlend"/>, under which a Shapes creation's smooth union is a hard one), whose surface the
    /// independent primitives do not draw. Such a creation's contact is the fixed-point evaluator's reading of its whole
    /// contact lowering, so every shape of it must be one that evaluator reads.</summary>
    /// <param name="document">The creation.</param>
    /// <returns><see langword="true"/> when the creation is relieved, deformed, or a contact shape blends other than by union.</returns>
    public static bool CollidesAsField(CreationDocument document) {
        if (HasRelief(document: document) || HasFieldBackedJitter(document: document)) {
            return true;
        }

        foreach (var shape in (document.Shapes ?? [])) {
            if (EmitsContact(shape: shape) &&
                ((ContactBlend(document: document, shape: shape) != SdfBlendOp.Union) || ShapePointOps.DeformsContact(shape: shape))) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Whether any contact shape in <paramref name="document"/> relies on field-backed jitter collision.</summary>
    public static bool HasFieldBackedJitter(CreationDocument document) {
        foreach (var shape in (document.Shapes ?? [])) {
            if (EmitsContact(shape: shape) && ShapeDomainOps.HasFieldBackedJitter(domain: shape.Domain, subject: shape.Position)) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Whether any contact shape in <paramref name="document"/> emits standard (non field-backed jitter) geometry.</summary>
    public static bool EmitsNonFieldJitterContact(CreationDocument document) {
        foreach (var shape in (document.Shapes ?? [])) {
            if (EmitsContact(shape: shape) && !ShapeDomainOps.HasFieldBackedJitter(domain: shape.Domain, subject: shape.Position)) {
                return true;
            }
        }

        return false;
    }
    /// <summary>The blend a contact shape collides with: the blend the field composes it by
    /// (<see cref="ShapeDocument.ComposedBlend"/>, a zero radius at its hard operator, as the render field admits it),
    /// except that a smooth union collides as a hard one under <see cref="CreationContact.Shapes"/>. Every reader of a
    /// contact shape's blend (the contact field's emission and the collider set's choice between primitives and a field)
    /// asks here, so the two never disagree.</summary>
    /// <param name="document">The creation.</param>
    /// <param name="shape">One of its contact shapes.</param>
    /// <returns>The blend contact composes the shape with.</returns>
    public static SdfBlendOp ContactBlend(CreationDocument document, ShapeDocument shape) {
        var blend = shape.ComposedBlend;

        return (((SdfFieldBlends.SmoothFamilyOf(value: blend) == SdfBlendOp.SmoothUnion) && (document.Contact == CreationContact.Shapes)) ? SdfBlendOp.Union : blend);
    }
    /// <summary>Emits one creation's contact field, including authored blends, per-shape margin and optional relief.
    /// The same scoped union is used by whole-world queries, individual colliders and static surface placement.</summary>
    /// <param name="builder">The target field stream.</param>
    /// <param name="document">The authored creation.</param>
    /// <param name="transform">The canonical fixed-point occurrence frame.</param>
    /// <param name="material">The contact source identity.</param>
    /// <param name="margin">The contact dilation.</param>
    /// <param name="applyRelief">False only when deriving the undisplaced envelope.</param>
    /// <param name="omitFieldBackedJitter">True when field-backed jitter shapes are compiled separately into
    /// <see cref="SdfJitterContactField"/> instances.</param>
    public static void EmitContact(SdfProgramBuilder builder, CreationDocument document, FixedCreationStampTransform transform,
        int material, float margin, bool applyRelief = true, bool omitFieldBackedJitter = false) {
        var relieved = (applyRelief && HasRelief(document: document));
        var scoped = ((document.Shapes is { Count: > 0 }) &&
            (relieved || ((margin == 0f) && ComposesInternally(document: document))));

        if (scoped) { _ = builder.PushField(compose: SdfBlendOp.Union); }
        EmitFixed(builder, document, transform, _ => material, contactMargin: margin, omitFieldBackedJitter: omitFieldBackedJitter);
        if (scoped && relieved) { EmitNoise(builder: builder, noise: document.Noise!, transform: transform); }
        if (scoped) { _ = builder.PopField(); }
    }
    /// <summary>Returns the radius, about the creation's origin at unit scale, that holds both its drawn shape and its
    /// contact: the render reach, every contact primitive's dilated box and every field-backed jitter shape's box, so a
    /// bound built from it holds whichever of the two a reader meets.</summary>
    /// <param name="document">The creation.</param>
    /// <param name="margin">The contact dilation, in metres.</param>
    /// <returns>The radius, in metres; <see cref="FixedQ4816.MaxValue"/> when any part has no finite bound.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public static FixedQ4816 ContactReach(CreationDocument document, float margin) {
        ArgumentNullException.ThrowIfNull(argument: document);
        var render = RenderReach(document: document, fontFor: null, scale: 1f);

        if (!float.IsFinite(f: render) || (render >= SdfBoundAlgebra.Unbounded)) { return FixedQ4816.MaxValue; }
        var dilation = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.FromDouble(value: margin));
        var reach = (FixedQ4816.FromDouble(value: render) + dilation);
        var unbounded = false;
        var identity = new FixedCreationStampTransform(Origin: FixedVector3.Zero, ReflectionNormal: null, Rotation: FixedQuaternion.Identity, Scale: FixedQ4816.One);
        var hasJitter = HasFieldBackedJitter(document: document);

        VisitFixedPrimitiveCopies(document: document, omitFieldBackedJitter: hasJitter, transform: identity, visitor: copy => {
            if (copy.Shape.Type == SdfSolidPrimitive.Plane) {
                unbounded = true;
                return;
            }
            var half = (copy.HalfExtents + new FixedVector3(X: dilation, Y: dilation, Z: dilation));

            reach = FixedQ4816.Max(x: reach, y: (copy.Center.Length + half.Length));
        });
        if (hasJitter) {
            GetFieldBackedJitterBounds(document: document, margin: margin, transform: identity, unbounded: out var jitterUnbounded, worldBounds: out var box);
            unbounded |= jitterUnbounded;
            if (!box.IsEmpty) { reach = FixedQ4816.Max(x: reach, y: FixedVector3.Max(left: FixedVector3.Abs(value: box.Minimum), right: FixedVector3.Abs(value: box.Maximum)).Length); }
        }
        return (unbounded ? FixedQ4816.MaxValue : reach);
    }
    /// <summary>Computes the conservative world bounds of field-backed jitter shapes in <paramref name="document"/>
    /// under <paramref name="transform"/> without building inner programs.</summary>
    public static void GetFieldBackedJitterBounds(
        CreationDocument document,
        FixedCreationStampTransform transform,
        float margin,
        out bool unbounded,
        out FixedAabb worldBounds
    ) {
        unbounded = false;
        worldBounds = FixedAabb.Empty;

        var stampFrame = StampFrame.Of(transform: transform);
        var creationMargin = ((((double)stampFrame.Scale) > 0.0) ? ((float)(margin / ((double)stampFrame.Scale))) : margin);

        foreach (var shape in (document.Shapes ?? [])) {
            if (!EmitsContact(shape: shape) ||
                !ShapeDomainOps.TrySplitFieldBackedJitter(domain: shape.Domain, subject: shape.Position, outerDomain: out var outerDomain, jitterOp: out var jitter, innerDomain: out var innerDomain) ||
                (jitter is null)) {
                continue;
            }

            if (jitter.IsUnbounded) {
                unbounded = true;
                continue;
            }

            var innerShape = shape with { Blend = SdfBlendOp.Union, Domain = ((innerDomain.Count > 0) ? innerDomain : null) };

            ComputeInnerBounds(center: out _, creationMargin: creationMargin, radius: out var innerRadius, shape: innerShape);
            _ = ShapeDomainOps.TryExpand(domain: outerDomain, subject: shape.Position, frames: out var outerFrames, refusal: out _);

            var clampedSpacing = SdfDerivedLanes.RepeatSpacing(spacing: jitter.Spacing.Value);
            var amount = FixedQ4816.FromDouble(value: jitter.Amount);
            var jitterOrigin = FixedVector3.FromVector3(value: (jitter.Origin?.Value ?? Vector3.Zero));
            var finiteLimit = (((int)MathF.Truncate(x: jitter.Limit!.Value.X)), ((int)MathF.Truncate(x: jitter.Limit!.Value.Y)), ((int)MathF.Truncate(x: jitter.Limit!.Value.Z)));

            foreach (var outerFrame in outerFrames) {
                worldBounds = worldBounds.Enclose(other: ComputeJitterWorldBox(
                    amount: amount,
                    clampedSpacing: clampedSpacing,
                    innerRadius: innerRadius,
                    jitterOrigin: jitterOrigin,
                    limit: finiteLimit,
                    outerFrame: outerFrame,
                    stampFrame: in stampFrame
                ));
            }
        }
    }
    /// <summary>Builds <see cref="SdfJitterContactField"/> instances for all field-backed jitter contact shapes in
    /// <paramref name="document"/> under <paramref name="transform"/>.</summary>
    public static List<SdfJitterContactField> BuildFieldBackedJitterFields(
        CreationDocument document,
        FixedCreationStampTransform transform,
        float margin,
        int materialId,
        out bool unbounded,
        out FixedAabb worldBounds
    ) {
        var result = new List<SdfJitterContactField>();

        unbounded = false;
        worldBounds = FixedAabb.Empty;

        var stampFrame = StampFrame.Of(transform: transform);
        var creationMargin = ((((double)stampFrame.Scale) > 0.0) ? ((float)(margin / ((double)stampFrame.Scale))) : margin);

        foreach (var shape in (document.Shapes ?? [])) {
            if (!EmitsContact(shape: shape) ||
                !ShapeDomainOps.TrySplitFieldBackedJitter(domain: shape.Domain, subject: shape.Position, outerDomain: out var outerDomain, jitterOp: out var jitter, innerDomain: out var innerDomain) ||
                (jitter is null)) {
                continue;
            }

            var innerShape = shape with { Blend = SdfBlendOp.Union, Domain = ((innerDomain.Count > 0) ? innerDomain : null) };
            var innerDoc = new CreationDocument(Schema: null, Name: null, Palette: null, Shapes: [innerShape], Frames: null);
            var innerBuilder = new SdfProgramBuilder();
            var innerMat = innerBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            EmitFixed(
                builder: innerBuilder,
                document: innerDoc,
                transform: new FixedCreationStampTransform(Origin: FixedVector3.Zero, Rotation: FixedQuaternion.Identity, Scale: FixedQ4816.One, ReflectionNormal: null),
                materialFor: _ => innerMat,
                contactMargin: creationMargin
            );

            var innerProgram = innerBuilder.Build();
            var innerEvaluator = new SdfFieldEvaluator(program: innerProgram, reading: SdfFieldReading.Contact);

            ComputeInnerBounds(center: out var innerCenter, creationMargin: creationMargin, radius: out var innerRadius, shape: innerShape);

            _ = ShapeDomainOps.TryExpand(domain: outerDomain, subject: shape.Position, frames: out var outerFrames, refusal: out _);

            var clampedSpacing = SdfDerivedLanes.RepeatSpacing(spacing: jitter.Spacing.Value);
            var amount = FixedQ4816.FromDouble(value: jitter.Amount);
            var seed = (jitter.Seed ?? 0u);
            var tumble = FixedQ4816.FromDouble(value: (jitter.Tumble ?? 0f));
            var flavor = (jitter.Flavor ?? SdfNoiseFlavor.White);
            var jitterOrigin = FixedVector3.FromVector3(value: (jitter.Origin?.Value ?? Vector3.Zero));
            (int X, int Y, int Z)? limit = (jitter.IsUnbounded
                ? null
                : (((int)MathF.Truncate(x: jitter.Limit!.Value.X)), ((int)MathF.Truncate(x: jitter.Limit!.Value.Y)), ((int)MathF.Truncate(x: jitter.Limit!.Value.Z))));

            if (!limit.HasValue) {
                unbounded = true;
            }

            var canPruneBySphere = !ShapePointOps.DeformsContact(shape: shape);

            foreach (var outerFrame in outerFrames) {
                result.Add(item: new SdfJitterContactField(
                    innerEvaluator: innerEvaluator,
                    stampOrigin: stampFrame.Origin,
                    stampRotation: stampFrame.Rotation,
                    stampScale: stampFrame.Scale,
                    reflectionNormal: stampFrame.ReflectionNormal,
                    outerFrame: outerFrame,
                    jitterOrigin: jitterOrigin,
                    spacing: clampedSpacing,
                    amount: amount,
                    seed: seed,
                    tumble: tumble,
                    flavor: flavor,
                    limit: limit,
                    innerLocalCenter: innerCenter,
                    innerLocalRadius: innerRadius,
                    materialId: materialId,
                    canPruneBySphere: canPruneBySphere
                ));

                if (limit is { } finiteLimit) {
                    worldBounds = worldBounds.Enclose(other: ComputeJitterWorldBox(
                        amount: amount,
                        clampedSpacing: clampedSpacing,
                        innerRadius: innerRadius,
                        jitterOrigin: jitterOrigin,
                        limit: finiteLimit,
                        outerFrame: outerFrame,
                        stampFrame: in stampFrame
                    ));
                }
            }
        }

        return result;
    }

    private static FixedAabb ComputeJitterWorldBox(
        in StampFrame stampFrame,
        in SdfRigidFrame outerFrame,
        FixedVector3 jitterOrigin,
        Vector3 clampedSpacing,
        FixedQ4816 amount,
        FixedQ4816 innerRadius,
        (int X, int Y, int Z) limit
    ) {
        var spacingFixed = FixedVector3.FromVector3(value: clampedSpacing);
        var halfTwo = FixedQ4816.FromInteger(value: 2L);
        var pad = ((amount / halfTwo) + innerRadius);
        var jHalf = new FixedVector3(
            X: ((spacingFixed.X * FixedQ4816.FromInteger(value: limit.X)) + pad),
            Y: ((spacingFixed.Y * FixedQ4816.FromInteger(value: limit.Y)) + pad),
            Z: ((spacingFixed.Z * FixedQ4816.FromInteger(value: limit.Z)) + pad)
        );
        var creationCenter = (outerFrame.Position + outerFrame.Rotation.Rotate(vector: jitterOrigin));
        var creationHalf = AbsRotateExtent(rotation: outerFrame.Rotation, half: jHalf);

        if (stampFrame.ReflectionNormal is { } reflection) {
            creationCenter = Reflect(unitNormal: reflection, value: creationCenter);
            creationHalf = new FixedVector3(
                X: (((FixedQ4816.Abs(value: (FixedQ4816.One - ((halfTwo * reflection.X) * reflection.X))) * creationHalf.X) + (FixedQ4816.Abs(value: ((halfTwo * reflection.X) * reflection.Y)) * creationHalf.Y)) + (FixedQ4816.Abs(value: ((halfTwo * reflection.X) * reflection.Z)) * creationHalf.Z)),
                Y: (((FixedQ4816.Abs(value: ((halfTwo * reflection.Y) * reflection.X)) * creationHalf.X) + (FixedQ4816.Abs(value: (FixedQ4816.One - ((halfTwo * reflection.Y) * reflection.Y))) * creationHalf.Y)) + (FixedQ4816.Abs(value: ((halfTwo * reflection.Y) * reflection.Z)) * creationHalf.Z)),
                Z: (((FixedQ4816.Abs(value: ((halfTwo * reflection.Z) * reflection.X)) * creationHalf.X) + (FixedQ4816.Abs(value: ((halfTwo * reflection.Z) * reflection.Y)) * creationHalf.Y)) + (FixedQ4816.Abs(value: (FixedQ4816.One - ((halfTwo * reflection.Z) * reflection.Z))) * creationHalf.Z))
            );
        }

        var scaledCenter = (creationCenter * stampFrame.Scale);
        var scaledHalf = (creationHalf * stampFrame.Scale);
        var worldCenter = (stampFrame.Origin + stampFrame.Rotation.Rotate(vector: scaledCenter));
        var worldExtent = (AbsRotateExtent(rotation: stampFrame.Rotation, half: scaledHalf) + new FixedVector3(X: FixedQ4816.One, Y: FixedQ4816.One, Z: FixedQ4816.One));

        return FixedAabb.FromCenter(center: worldCenter, extent: worldExtent);

        static FixedVector3 AbsRotateExtent(FixedQuaternion rotation, FixedVector3 half) {
            var cx = rotation.Rotate(vector: FixedVector3.UnitX);
            var cy = rotation.Rotate(vector: FixedVector3.UnitY);
            var cz = rotation.Rotate(vector: FixedVector3.UnitZ);

            return new FixedVector3(
                X: (((FixedQ4816.Abs(value: cx.X) * half.X) + (FixedQ4816.Abs(value: cy.X) * half.Y)) + (FixedQ4816.Abs(value: cz.X) * half.Z)),
                Y: (((FixedQ4816.Abs(value: cx.Y) * half.X) + (FixedQ4816.Abs(value: cy.Y) * half.Y)) + (FixedQ4816.Abs(value: cz.Y) * half.Z)),
                Z: (((FixedQ4816.Abs(value: cx.Z) * half.X) + (FixedQ4816.Abs(value: cy.Z) * half.Y)) + (FixedQ4816.Abs(value: cz.Z) * half.Z))
            );
        }
    }
    private static void ComputeInnerBounds(ShapeDocument shape, float creationMargin, out FixedVector3 center, out FixedQ4816 radius) {
        var localDoc = new CreationDocument(Schema: null, Name: null, Palette: null, Shapes: [shape], Frames: null);
        var box = FixedAabb.Empty;
        var any = false;
        var marginVec = new FixedVector3(
            X: FixedQ4816.FromDouble(value: MathF.Max(x: creationMargin, y: 0f)),
            Y: FixedQ4816.FromDouble(value: MathF.Max(x: creationMargin, y: 0f)),
            Z: FixedQ4816.FromDouble(value: MathF.Max(x: creationMargin, y: 0f))
        );

        VisitFixedPrimitiveCopies(
            document: localDoc,
            transform: new FixedCreationStampTransform(Origin: FixedVector3.Zero, Rotation: FixedQuaternion.Identity, Scale: FixedQ4816.One, ReflectionNormal: null),
            visitor: copy => {
                var copyBox = FixedAabb.FromCenter(center: copy.Center, extent: (copy.HalfExtents + marginVec));

                box = (any ? box.Enclose(other: copyBox) : copyBox);
                any = true;
            }
        );

        if (!any || box.IsEmpty) {
            center = FixedVector3.Zero;
            radius = FixedQ4816.Zero;

            return;
        }

        center = box.Center;
        radius = (box.Extent.Length + FixedQ4816.FromDouble(value: 0.01));
    }
}
