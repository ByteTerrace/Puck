using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>
/// The canonical geometry of the <see cref="SdfSolidPrimitive"/> vocabulary: the dimension table every consumer emits
/// through, so one primitive means one volume in every program, bound, and contact compile.
/// </summary>
/// <remarks>The unit-size law: an authored scale of <c>(1,1,1)</c> is the primitive's unit size and every other scale
/// reads as a direct multiple of it. Sphere r=1; Box half-extents (1,1,1); Capsule r=1 around the segment from the
/// origin to (0, 0.5, 0) — the straight section is <c>0.5·scale.y</c> long and runs up from the shape's position,
/// <c>scale.x</c>/<c>z</c> is the radius, so the capsule spans y from <c>-radius</c> to
/// <c>0.5·scale.y + radius</c>, a total height of 2·radius + 0.5·scale.y, and is not centred on its position
/// (<see cref="Support"/> reads each face where it stands). Scaled unlike in X and Z its section is the ellipse of
/// radii <c>scale.x</c> and <c>scale.z</c> and its ends are half-ellipsoids whose Y radius is their geometric mean
/// (<see cref="CapsuleRadii"/>), which is the round capsule when the two are equal; Cylinder r=1,
/// half-height 1; Cone base r=1, half-height 1 (apex radius 0); Ellipsoid radii
/// (1,1,1); RoundCone lower r=1, upper r=0.5, height 1; Torus major 1, minor 0.4; Prism bottom half-width,
/// half-height and extrusion half-depth 1, top half-width given by taper (default 0.5). Changing a value here changes the
/// meaning of every persisted document that names the vocabulary.</remarks>
public static class SdfSolidGeometry {
    // A Box is sharp unless its document rounds it: its `rounding` is an inset fillet (the faces stay at the authored
    // extents) that the contact compiler reads from the same field. A fillet built into every Box was sub-cell relief on
    // nearly every box the bake meets (4% of a wall's or tread's half thickness, under the 15 mm floor of any bake
    // cell): a union of touching boxes carried a groove along every seam and a crevice where a seam met a third face,
    // which the contour drew as flipped slivers and holes, and every edge was a rounding under the cell that the contour
    // had to shade around. A look is authored, never built into a primitive (AGENTS.md).

    private const float CapsuleRadius = 1f;
    private const float ConeHalfHeight = 1f;
    private const float ConeRadius = 1f;
    private const float CylinderHalfHeight = 1f;
    private const float CylinderRadius = 1f;
    /// <summary>The canonical unit circumradius of a <see cref="SdfSolidPrimitive.Polyhedron"/>.</summary>
    public const float PolyhedronRadius = 1f;
    private const float RoundConeHeight = 1f;
    private const float RoundConeLowerRadius = 1f;
    private const float RoundConeUpperRadius = 0.5f;
    private const float SphereRadius = 1f;
    private const float TorusMajor = 1f;
    private const float TorusMinor = 0.4f;

    /// <summary>The smallest magnitude any per-axis scale component emits at: a component nearer zero than this is
    /// raised to it, so a shape authored flat still has a field.</summary>
    public const float MinimumScale = 0.0001f;

    private static readonly Vector3 BoxHalfExtents = new(
        x: 1f,
        y: 1f,
        z: 1f
    );
    private static readonly Vector3 CapsuleEndpoint = new(
        x: 0f,
        y: 0.5f,
        z: 0f
    );
    // The turn that carries an extruded profile's depth axis (Z) onto a primitive's height (Y), its profile plane onto XZ.
    private static readonly Quaternion EllipticCylinderTurn = Quaternion.CreateFromAxisAngle(axis: Vector3.UnitX, angle: (MathF.PI / 2f));
    private static readonly Quaternion SpheroidTurnToX = Quaternion.CreateFromAxisAngle(axis: Vector3.UnitZ, angle: (-MathF.PI / 2f));
    private static readonly Vector3 EllipsoidRadii = new(
        x: 1f,
        y: 1f,
        z: 1f
    );
    private static SdfProgramBuilder AppendProfile(SdfProgramBuilder chain, Vector3 scale, SdfPrismProfile profile,
        int material, SdfBlendOp blend, float smooth, SdfLift lift = SdfLift.Extrude, float rounding = 0f, bool detail = false) {
        if (!profile.IsValid()) { throw new ArgumentOutOfRangeException(paramName: nameof(profile)); }

        var revolve = (lift == SdfLift.Revolve);
        var revolveOffset = MathF.Abs(x: scale.Z);

        return profile.Kind switch {
            SdfPrismProfileKind.Path when ((lift == SdfLift.Extrude) && (rounding == 0f)) => chain.Path(
                profile.Path!, new Vector2(x: scale.X, y: scale.Y), scale.Z, material, blend, smooth, detail),
            SdfPrismProfileKind.RoundedRectangle => chain.RoundedRectangle(
            scale.X,
            scale.Y,
            (profile.CornerRadius * MathF.Min(
                x: scale.X,
                y: scale.Y
            )),
            lift,
            (revolve
            ? revolveOffset
            : scale.Z),
            material,
            blend,
            smooth,
            rounding,
            detail: detail
        ),
            // A regular polygon, at any scale, is the convex polygon of its vertices scaled into place (vertex k at k·2π/n
            // from +Y toward +X, the shader's convention, which runs clockwise): its exact distance, rounded as the
            // regular polygon rounds, which the fixed-point evaluator answers too.
            SdfPrismProfileKind.Polygon => ConvexProfile(
            chain: chain,
            geometry: ScaledConvexProfile(profile: profile, scale: scale),
            cornerFraction: 0f,
            rounding: rounding,
            lift: lift,
            liftAmount: (revolve
            ? revolveOffset
            : scale.Z),
            material: material,
            blend: blend,
            smooth: smooth,
            detail: detail
        ),
            // The ellipse's own semi-axes are the scale, so either lift answers its exact distance.
            SdfPrismProfileKind.Ellipse => chain.Ellipse(
            scale.X,
            scale.Y,
            lift,
            (revolve
            ? revolveOffset
            : scale.Z),
            material,
            blend,
            smooth,
            rounding,
            detail: detail
        ),
            SdfPrismProfileKind.ChamferedRectangle => chain.ChamferedRectangle(
            scale.X,
            scale.Y,
            (profile.CornerRadius * MathF.Min(
                x: scale.X,
                y: scale.Y
            )),
            lift,
            (revolve
            ? revolveOffset
            : scale.Z),
            material,
            blend,
            smooth,
            rounding,
            detail: detail
        ),
            // The vertices are authored in the unit square and scaled into place here: an affine image of a convex polygon is
            // the convex polygon of its scaled vertices, whose field is its exact distance. CornerRadius reads as a fraction
            // of the scaled polygon's inradius; separate rounding adds a fillet within the remaining inset/lift room.
            // MaxRounding and the builder's ClampRounding bound the same total.
            SdfPrismProfileKind.Convex => ConvexProfile(
            chain: chain,
            geometry: ScaledConvexProfile(profile: profile, scale: scale),
            cornerFraction: profile.CornerRadius,
            rounding: rounding,
            lift: lift,
            liftAmount: (revolve
            ? revolveOffset
            : scale.Z),
            material: material,
            blend: blend,
            smooth: smooth,
            detail: detail
        ),
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(profile)),
        };
    }
    private static Vector2[] RegularVertices(int sides, Vector2 scale) => [.. Enumerable.Range(count: sides, start: 0)
        .Select(selector: vertex => {
            var (sin, cos) = MathF.SinCos(x: ((vertex * MathF.Tau) / sides));

            return new Vector2(x: (sin * scale.X), y: (cos * scale.Y));
        })];

    /// <summary>The scaled vertices and their conservative inradius, shared by emission, rounding admission and bake detail.</summary>
    public static (Vector2[] Vertices, float Inradius) ScaledConvexProfile(SdfPrismProfile profile, Vector3 scale) {
        var magnitude = EffectiveScale(scale: scale);
        var xy = new Vector2(x: magnitude.X, y: magnitude.Y);
        var vertices = profile.Kind switch {
            SdfPrismProfileKind.Convex => profile.Vertices!.Select(selector: vertex => (vertex * xy)).ToArray(),
            SdfPrismProfileKind.Polygon => RegularVertices(profile.Sides, xy),
            _ => throw new ArgumentException(message: "A convex or regular polygon profile is required.", paramName: nameof(profile)),
        };

        return (vertices, SdfProgramBuilder.ConvexPolygonInradius(vertices: vertices));
    }

    private static SdfProgramBuilder ConvexProfile(SdfProgramBuilder chain, (Vector2[] Vertices, float Inradius) geometry, float cornerFraction, float rounding,
        SdfLift lift, float liftAmount, int material, SdfBlendOp blend, float smooth, bool detail) =>
        chain.ConvexPolygon(
            geometry.Vertices,
            ((cornerFraction * geometry.Inradius) + rounding),
            lift,
            liftAmount,
            material,
            blend,
            smooth,
            detail: detail
        );

    /// <summary>The positive, nonzero magnitudes used by primitive emission and its canonical descriptors.</summary>
    public static Vector3 EffectiveScale(Vector3 scale) =>
        Vector3.Max(
            value1: Vector3.Abs(value: scale),
            value2: new Vector3(value: MinimumScale)
        );

    private static bool IsUniform(Vector3 scale) =>
        ((scale.X == scale.Y) && (scale.Y == scale.Z));
    private static void RequireTaper(float taper) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            taper,
            0f
        );
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            taper,
            1f
        );

        if (!float.IsFinite(f: taper)) { throw new ArgumentOutOfRangeException(paramName: nameof(taper)); }
    }
    private static bool RoundingAdmits(SdfSolidPrimitive type, Vector3 scale, SdfLift lift, SdfPrismProfile? profile, float rounding, float taper, SdfPolyhedron polyhedron, out float ceiling) {
        ceiling = MaxRounding(
            lift: lift,
            polyhedron: polyhedron,
            profile: profile,
            scale: scale,
            taper: taper,
            type: type
        );

        return (rounding <= ceiling);
    }
    private static float WidestHalfExtent(SdfSolidPrimitive type, Vector3 scale, SdfLift lift) => MathF.Max(
        x: HalfExtent(
            type: type,
            scale: scale,
            lift: lift,
            axis: Vector3.UnitX
        ),
        y: MathF.Max(
            x: HalfExtent(
                type: type,
                scale: scale,
                lift: lift,
                axis: Vector3.UnitY
            ),
            y: HalfExtent(
                type: type,
                scale: scale,
                lift: lift,
                axis: Vector3.UnitZ
            )
        )
    );

    /// <summary>Emits ONE primitive's shape instruction onto an already-transformed builder chain, using the canonical
    /// dimensions. The blend op and smooth radius ride the shape instruction itself (zero extra words).</summary>
    /// <param name="chain">The builder with the point transform (translate/rotate/scale or dynamic) already applied.</param>
    /// <param name="type">The primitive to emit.</param>
    /// <param name="material">The material id for the shape.</param>
    /// <param name="blend">How the shape combines with the field before it (default plain union).</param>
    /// <param name="smooth">The blend radius for the smooth variants (0 for the hard ops).</param>
    /// <param name="taper">Prism top width divided by bottom width, finite in [0, 1]; ignored by other primitives.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <param name="profile">Optional Prism cross-section; null is the trapezoid.</param>
    /// <param name="lift">Prism only: how the profile becomes a solid — extruded along Z, or revolved about Y at the
    /// unit radial offset. Ignored by every other primitive.</param>
    /// <param name="rounding">The edge-rounding radius, in the primitive's own unit space; admitted on Box, Prism and
    /// Cylinder (a Cone's sharp apex has no room, so its ceiling is zero) and ignored elsewhere. Clamped by
    /// <see cref="SdfProgramBuilder.ClampRounding"/>, and on a Box by its smallest half-extent.</param>
    /// <param name="chamfer">The 45-degree edge-chamfer radius, in the primitive's own unit space; admitted on Box,
    /// Cylinder, and Prism (an extrude only — a revolve has no cap seam to bevel) and ignored elsewhere. A Box or
    /// Cylinder with a positive chamfer emits <see cref="SdfProgramBuilder.ChamferedRectangle"/> in place of its
    /// native shape; a Prism's chamfer bevels its profile's cap rims instead (see
    /// <see cref="SdfProgramBuilder.Trapezoid"/>/<see cref="SdfProgramBuilder.RoundedRectangle"/>'s
    /// <c>capChamfer</c>). Clamped by <see cref="MaxChamfer"/>.</param>
    /// <param name="detail">Whether the emitted shape instruction is a detail shape (<see cref="SdfInstruction.Detail"/>):
    /// baked like any other shape and excluded from contact.</param>
    /// <param name="exponent">Superellipsoid only: the generalizing exponent; ignored by every other
    /// primitive.</param>
    /// <param name="polyhedron">Polyhedron only: the solid variant (<see cref="SdfPolyhedron"/>); ignored by every other
    /// primitive.</param>
    public static SdfProgramBuilder AppendPrimitive(SdfProgramBuilder chain, SdfSolidPrimitive type, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, float taper = 0.5f, SdfPrismProfile? profile = null, SdfLift lift = SdfLift.Extrude, float rounding = 0f, float chamfer = 0f, bool detail = false, float exponent = SdfProgramBuilder.MinSuperellipsoidExponent, SdfPolyhedron polyhedron = SdfPolyhedron.Tetrahedron) {
        ArgumentNullException.ThrowIfNull(chain);
        if (
            (profile is not null) &&
            ((type != SdfSolidPrimitive.Prism) || !profile.IsValid())
        ) { throw new ArgumentOutOfRangeException(paramName: nameof(profile)); }

        if (
            (type == SdfSolidPrimitive.Prism) &&
            (profile is { Kind: not SdfPrismProfileKind.Trapezoid })
        ) {
            return AppendProfile(
                chain,
                Vector3.One,
                profile,
                material,
                blend,
                smooth,
                lift,
                rounding,
                detail
            );
        }
        if (type == SdfSolidPrimitive.Prism) {
            ArgumentOutOfRangeException.ThrowIfLessThan(
                taper,
                0f
            );
            ArgumentOutOfRangeException.ThrowIfGreaterThan(
                taper,
                1f
            );
            if (!float.IsFinite(f: taper)) { throw new ArgumentOutOfRangeException(paramName: nameof(taper)); }
            return chain.Trapezoid(
                1f,
                taper,
                1f,
                lift,
                1f,
                material,
                blend,
                smooth,
                rounding,
                capChamfer: chamfer,
                detail: detail
            );
        }
        if (
            (type == SdfSolidPrimitive.Box) &&
            (chamfer > 0f)
        ) {
            // The plain Box arm's zero set is BoxHalfExtents; the chamfered Box keeps that outer extent (the authoring
            // doors refuse a chamfer beside a rounding, so the family's rounding lane carries nothing here) so a chamfer
            // going to zero lands on the plain Box. Analytic contact uses the same lifted-profile zero set.
            return chain.ChamferedRectangle(
                blend: blend,
                chamfer: chamfer,
                detail: detail,
                halfHeight: BoxHalfExtents.Y,
                halfWidth: BoxHalfExtents.X,
                lift: SdfLift.Extrude,
                liftAmount: BoxHalfExtents.Z,
                material: material,
                rounding: rounding,
                smooth: smooth
            );
        }
        if (
            (type == SdfSolidPrimitive.Cylinder) &&
            (chamfer > 0f)
        ) {
            return chain.ChamferedRectangle(
                blend: blend,
                chamfer: chamfer,
                detail: detail,
                halfHeight: CylinderHalfHeight,
                halfWidth: CylinderRadius,
                lift: SdfLift.Revolve,
                liftAmount: 0f,
                material: material,
                smooth: smooth
            );
        }
        return type switch {
            SdfSolidPrimitive.Box => chain.Box(
            blend: blend,
            detail: detail,
            halfExtents: BoxHalfExtents,
            material: material,
            round: MathF.Min(x: rounding, y: VectorFunctions.MinComponent(value: BoxHalfExtents)),
            smooth: smooth
        ),
            SdfSolidPrimitive.Torus => chain.Torus(
            blend: blend,
            detail: detail,
            majorRadius: TorusMajor,
            material: material,
            minorRadius: TorusMinor,
            smooth: smooth
        ),
            SdfSolidPrimitive.Cylinder => chain.Cylinder(
            blend: blend,
            detail: detail,
            halfHeight: CylinderHalfHeight,
            material: material,
            radius: CylinderRadius,
            rounding: rounding,
            smooth: smooth
        ),
            SdfSolidPrimitive.Capsule => chain.Capsule(
            blend: blend,
            detail: detail,
            endpoint: CapsuleEndpoint,
            material: material,
            radius: CapsuleRadius,
            smooth: smooth
        ),
            SdfSolidPrimitive.Ellipsoid => chain.Superellipsoid(
            blend: blend,
            detail: detail,
            exponent: SdfProgramBuilder.MinSuperellipsoidExponent,
            material: material,
            radii: EllipsoidRadii,
            smooth: smooth
        ),
            SdfSolidPrimitive.Superellipsoid => chain.Superellipsoid(
            blend: blend,
            detail: detail,
            exponent: exponent,
            material: material,
            radii: EllipsoidRadii,
            smooth: smooth
        ),
            SdfSolidPrimitive.RoundCone => chain.RoundCone(
            blend: blend,
            detail: detail,
            height: RoundConeHeight,
            lowerRadius: RoundConeLowerRadius,
            material: material,
            smooth: smooth,
            upperRadius: RoundConeUpperRadius
        ),
            SdfSolidPrimitive.Plane => chain.Plane(
            normal: Vector3.UnitY,
            offset: 0f,
            material: material,
            blend: blend,
            detail: detail,
            smooth: smooth
        ),
            SdfSolidPrimitive.Cone => chain.Trapezoid(
            blend: blend,
            bottomHalfWidth: ConeRadius,
            detail: detail,
            halfHeight: ConeHalfHeight,
            lift: SdfLift.Revolve,
            liftAmount: 0f,
            material: material,
            rounding: rounding,
            smooth: smooth,
            topHalfWidth: 0f
        ),
            SdfSolidPrimitive.Sphere => chain.Sphere(
            blend: blend,
            detail: detail,
            material: material,
            radius: SphereRadius,
            smooth: smooth
        ),
            SdfSolidPrimitive.Polyhedron => chain.Polyhedron(
            blend: blend,
            detail: detail,
            material: material,
            radius: PolyhedronRadius,
            rounding: rounding,
            smooth: smooth,
            solid: polyhedron
        ),
            _ => throw new ArgumentOutOfRangeException(
            paramName: nameof(type),
            actualValue: type,
            message: "The creation primitive is not defined."
        ),
        };
    }
    /// <summary>Emits a primitive at an authored per-axis scale, preferring a native distance spelling over the
    /// renderer-only non-uniform scale transform. Boxes bake their extents, spheres and ellipsoids bake their radii,
    /// cylinders bake their (circular or elliptic) section and height, a capsule bakes its segment and radius when X and
    /// Z agree and otherwise its elliptic section (<see cref="CapsuleRadii"/>: the segment elongating the exponent-2
    /// superellipsoid, whose field is that ellipsoid's 1-Lipschitz gauge, a bound off the surface and exact on it), and
    /// axially symmetric tori and cones bake their radial and vertical dimensions. A plane's zero set is
    /// scale-invariant. A torus or cone scaled unlike in X and Z and a round cone scaled unevenly retain the generic
    /// transform for rendering, but physical field evaluators deliberately refuse that conservative march bound until
    /// the VM gains a native spelling.</summary>
    /// <param name="chain">The builder chain after translation and rotation.</param>
    /// <param name="type">The primitive to emit.</param>
    /// <param name="scale">The authored per-axis scale. Components use the builder's magnitude/nonzero convention.</param>
    /// <param name="material">The material id for the shape.</param>
    /// <param name="blend">How the shape combines with the field before it.</param>
    /// <param name="smooth">The blend radius for smooth composition.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <param name="taper">Prism top width divided by bottom width, finite in [0, 1]; ignored by other primitives.</param>
    /// <param name="profile">Optional Prism cross-section; null uses the trapezoid.</param>
    /// <param name="lift">Prism only: extrude the profile along Z to <c>scale.z</c>, or revolve it about Y with
    /// <c>scale.z</c> as the radial offset (zero gives a solid of revolution). Ignored by every other
    /// primitive.</param>
    /// <param name="rounding">The edge-rounding radius in world units; admitted on Box, Prism and Cylinder (a Cone's
    /// ceiling is zero) and ignored elsewhere. An emission riding a <c>Scale</c> transform divides it by the largest scale component, so
    /// the local radius is the conservative one. Clamped by <see cref="SdfProgramBuilder.ClampRounding"/>.</param>
    /// <param name="chamfer">The 45-degree edge-chamfer radius in world units; admitted on Box, Cylinder, and Prism
    /// (an extrude only) and ignored elsewhere. Clamped by <see cref="MaxChamfer"/>; scales the same way
    /// <paramref name="rounding"/> does.</param>
    /// <param name="detail">Whether the emitted shape instruction is a detail shape (<see cref="SdfInstruction.Detail"/>):
    /// baked like any other shape and excluded from contact.</param>
    /// <param name="exponent">Superellipsoid only: the generalizing exponent; ignored by every other
    /// primitive.</param>
    /// <param name="curve">Required for, and only meaningful for, <see cref="SdfSolidPrimitive.Sweep"/>: the curve's
    /// control points and radius/strand parameters. The curve's own points and radii already carry creation-unit
    /// dimensions — <paramref name="scale"/> must be uniform for a Sweep (refused otherwise, by name) and is baked
    /// as one multiplier onto every one of the curve's lengths, exactly as a uniform scale bakes onto every other
    /// primitive's own unit dimensions via the <see cref="SdfProgramBuilder.Scale"/> transform.</param>
    /// <param name="polyhedron">Polyhedron only: the solid variant (<see cref="SdfPolyhedron"/>); ignored by every other
    /// primitive.</param>
    public static SdfProgramBuilder AppendScaledPrimitive(SdfProgramBuilder chain, SdfSolidPrimitive type, Vector3 scale,
        int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, float taper = 0.5f, SdfPrismProfile? profile = null,
        SdfLift lift = SdfLift.Extrude, float rounding = 0f, float chamfer = 0f, bool detail = false, float exponent = SdfProgramBuilder.MinSuperellipsoidExponent,
        SdfSweepParameters? curve = null, SdfPolyhedron polyhedron = SdfPolyhedron.Tetrahedron) {
        ArgumentNullException.ThrowIfNull(chain);
        // A native lowering spells the scale into its shape's dimensions, so a non-finite scale is refused here by name
        // rather than as whichever dimension it reaches first.
        if (!Puck.Maths.VectorFunctions.IsFinite(vector: scale)) {
            throw new ArgumentOutOfRangeException(message: "A scale must be finite on every component.", paramName: nameof(scale));
        }
        if (
            (profile is not null) &&
            ((type != SdfSolidPrimitive.Prism) || !profile.IsValid())
        ) { throw new ArgumentOutOfRangeException(paramName: nameof(profile)); }

        var effectiveScale = EffectiveScale(scale: scale);

        if (type == SdfSolidPrimitive.Sweep) {
            if (curve is not { } sweep) {
                throw new ArgumentException(
                    message: "A Sweep primitive requires a curve.",
                    paramName: nameof(curve)
                );
            }

            if (!IsUniform(scale: effectiveScale)) {
                throw new ArgumentOutOfRangeException(
                    paramName: nameof(scale),
                    message: $"A Sweep must be scaled uniformly (its control points already carry creation-unit dimensions directly); got ({effectiveScale.X}, {effectiveScale.Y}, {effectiveScale.Z})."
                );
            }

            var uniformScale = effectiveScale.X;

            return chain.Sweep(
                a: (sweep.A * uniformScale),
                b: (sweep.B * uniformScale),
                blend: blend,
                bulge: (sweep.Bulge * uniformScale),
                c: (sweep.C * uniformScale),
                detail: detail,
                material: material,
                radiusEnd: (sweep.RadiusEnd * uniformScale),
                radiusStart: (sweep.RadiusStart * uniformScale),
                smooth: smooth,
                strandOffset: (sweep.StrandOffset * uniformScale),
                strands: sweep.Strands,
                twist: sweep.Twist
            );
        }

        if (
            (type == SdfSolidPrimitive.Prism) &&
            (profile is { Kind: not SdfPrismProfileKind.Trapezoid })
        ) {
            return AppendProfile(
                blend: blend,
                chain: chain,
                detail: detail,
                lift: lift,
                material: material,
                profile: profile,
                rounding: rounding,
                scale: effectiveScale,
                smooth: smooth
            );
        }

        // A revolved prism reads scale.z as a radial offset rather than an extent, so it can never ride the uniform
        // Scale transform below (which would multiply that offset a second time); it emits its dimensions natively.
        // A revolve has no cap seam, so chamfer (a cap-only bevel here) never reaches it — MaxChamfer's ceiling is
        // zero for this combination and admission is refused upstream of emission.
        if (
            (type == SdfSolidPrimitive.Prism) &&
            (lift == SdfLift.Revolve)
        ) {
            RequireTaper(taper: taper);

            return chain.Trapezoid(
                effectiveScale.X,
                (effectiveScale.X * taper),
                effectiveScale.Y,
                SdfLift.Revolve,
                MathF.Abs(x: scale.Z),
                material,
                blend,
                smooth,
                rounding,
                detail: detail
            );
        }

        if (AppendSpheroid(chain, type, effectiveScale, exponent, material, blend, smooth, detail)) {
            return chain;
        }

        if (IsUniform(scale: effectiveScale)) {
            return AppendPrimitive(
                chain: chain.Scale(scale: effectiveScale),
                type: type,
                material: material,
                blend: blend,
                smooth: smooth,
                taper: taper,
                profile: profile,
                lift: lift,
                rounding: (rounding / effectiveScale.X),
                chamfer: (chamfer / effectiveScale.X),
                detail: detail,
                exponent: exponent,
                polyhedron: polyhedron
            );
        }

        if (type == SdfSolidPrimitive.Prism) {
            RequireTaper(taper: taper);

            return chain.Trapezoid(
                effectiveScale.X,
                (effectiveScale.X * taper),
                effectiveScale.Y,
                SdfLift.Extrude,
                effectiveScale.Z,
                material,
                blend,
                smooth,
                rounding,
                capChamfer: chamfer,
                detail: detail
            );
        }
        var largestScale = VectorFunctions.MaxComponent(value: effectiveScale);

        return AppendNativePrimitive(blend: blend, chain: chain, chamfer: chamfer, detail: detail, effectiveScale: effectiveScale, exponent: exponent, material: material, rounding: rounding, smooth: smooth, type: type)
            ?? AppendPrimitive(
                blend: blend,
                chain: chain.Scale(scale: effectiveScale),
                chamfer: (chamfer / largestScale),
                detail: detail,
                material: material,
                polyhedron: polyhedron,
                rounding: (rounding / largestScale),
                smooth: smooth,
                type: type
            );
    }
    // The revolution axis carries the odd radius. The ellipse answers it in every reader through one projection
    // (FixedEllipsoidProjection and sdfEllipse2D), the contact compile included.
    private static bool AppendSpheroid(SdfProgramBuilder chain, SdfSolidPrimitive type, Vector3 scale, float exponent, int material, SdfBlendOp blend, float smooth, bool detail) {
        if (!IsSpheroid(effectiveScale: scale, exponent: exponent, radii: out var radii, type: type)) {
            return false;
        }

        float radial;
        float axial;
        if (radii.X == radii.Z) {
            (radial, axial) = (radii.X, radii.Y);
        } else if (radii.Y == radii.Z) {
            (radial, axial) = (radii.Y, radii.X);
            chain = chain.Rotate(rotation: SpheroidTurnToX);
        } else if (radii.X == radii.Y) {
            (radial, axial) = (radii.X, radii.Z);
            chain = chain.Rotate(rotation: EllipticCylinderTurn);
        } else {
            return false;
        }

        _ = chain.Ellipse(semiX: radial, semiY: axial, lift: SdfLift.Revolve, liftAmount: 0f, material: material, blend: blend, smooth: smooth, detail: detail);
        return true;
    }
    /// <summary>Returns a Capsule's radii at a scale: its section's X and Z radii, <c>scale.x</c> and <c>scale.z</c>, and
    /// the Y radius of its half-ellipsoid ends, the geometric mean of the two, so a capsule scaled alike in X and Z has
    /// round ends of its radius. The Y radius lies between the other two, which keeps the section the thinnest place
    /// the solid turns.</summary>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <returns>The radii, in the shape's units.</returns>
    public static Vector3 CapsuleRadii(Vector3 scale) {
        var effectiveScale = EffectiveScale(scale: scale);
        var x = (CapsuleRadius * effectiveScale.X);
        var z = (CapsuleRadius * effectiveScale.Z);

        return new Vector3(x: x, y: ((x == z) ? x : MathF.Sqrt(x: (x * z))), z: z);
    }
    /// <summary>Returns half the length of a Capsule's straight segment at a scale: the segment runs from the shape's
    /// position up its own Y by <c>0.5·scale.y</c>, so its midpoint, and half its length, stand a quarter of the Y scale
    /// above the position.</summary>
    /// <param name="scaleY">The authored Y scale.</param>
    /// <returns>The half-length, in the shape's units.</returns>
    public static float CapsuleHalfSegment(float scaleY) => (CapsuleEndpoint.Y * 0.5f * EffectiveScale(scale: new Vector3(value: scaleY)).Y);
    /// <summary>Returns whether <see cref="AppendScaledPrimitive"/> emits a primitive as a spheroid's revolved ellipse, a
    /// true distance: a Sphere, Ellipsoid or exponent-2 Superellipsoid whose radii are unequal with two of them tied.
    /// Every other ellipsoid-family shape off a uniform radius emits the scaled gauge, which reads under its
    /// distance.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <param name="exponent">The superellipsoid exponent the primitive emits with; only a Superellipsoid reads it.</param>
    /// <returns><see langword="true"/> when the primitive emits the revolved ellipse.</returns>
    public static bool IsSpheroid(SdfSolidPrimitive type, Vector3 scale, float exponent) =>
        IsSpheroid(effectiveScale: EffectiveScale(scale: scale), exponent: exponent, radii: out _, type: type);
    private static bool IsSpheroid(SdfSolidPrimitive type, Vector3 effectiveScale, float exponent, out Vector3 radii) {
        radii = (((type == SdfSolidPrimitive.Sphere) ? new Vector3(value: SphereRadius) : EllipsoidRadii) * effectiveScale);

        return ((type is SdfSolidPrimitive.Sphere or SdfSolidPrimitive.Ellipsoid ||
                ((type == SdfSolidPrimitive.Superellipsoid) && (exponent == SdfProgramBuilder.MinSuperellipsoidExponent))) &&
            !IsUniform(scale: radii) &&
            ((radii.X == radii.Z) || (radii.Y == radii.Z) || (radii.X == radii.Y)));
    }

    /// <summary>Appends a primitive with its scale spelled into its own dimensions, never riding a
    /// <see cref="SdfProgramBuilder.Scale"/> transform: the arms <see cref="AppendScaledPrimitive"/> takes at a non-uniform
    /// scale, callable at any scale. A box packs its scaled half-extents (or a chamfered rectangle when it is chamfered),
    /// a sphere, an ellipsoid or a superellipsoid its radii, a capsule scaled alike in X and Z its endpoint and radius
    /// (one instruction), a capsule scaled unlike in X and Z its segment as a translation and an elongation of the
    /// exponent-2 superellipsoid of its <see cref="CapsuleRadii"/> (three instructions), a plane its unit normal, a
    /// cylinder its circular or elliptic section, and a torus or a cone scaled alike in X and Z its revolved section.</summary>
    /// <param name="chain">The builder to emit into.</param>
    /// <param name="type">The primitive.</param>
    /// <param name="effectiveScale">The scale, already through <see cref="EffectiveScale"/>.</param>
    /// <param name="material">The material index.</param>
    /// <param name="blend">The blend that composes the shape.</param>
    /// <param name="smooth">The blend's smooth radius.</param>
    /// <param name="rounding">The edge-rounding radius, in world units.</param>
    /// <param name="chamfer">The edge-chamfer radius, in world units.</param>
    /// <param name="detail">Whether the shape is a detail shape.</param>
    /// <param name="exponent">The superellipsoid's exponent; ignored by every other primitive.</param>
    /// <returns>The builder, or <see langword="null"/> when the primitive has no native arm at this scale (a prism, a sweep,
    /// a round cone, or a torus or cone scaled unlike in X and Z), having emitted nothing.</returns>
    public static SdfProgramBuilder? AppendNativePrimitive(SdfProgramBuilder chain, SdfSolidPrimitive type, Vector3 effectiveScale, int material, SdfBlendOp blend, float smooth, float rounding, float chamfer, bool detail, float exponent) {
        ArgumentNullException.ThrowIfNull(chain);

        // The plain Box arm's faces sit at the scaled half-extents, as the transformed unit box's do, under the authored
        // world-space rounding inset from them (sdfBox erodes by it and offsets back out), so the field stays a true
        // rounded-box distance at any aspect; the chamfered arm keeps the same zero set (the authoring doors refuse a
        // chamfer beside a rounding), so the two share outer bounds and a chamfer going to zero lands on the plain Box.
        var boxExtents = (BoxHalfExtents * effectiveScale);
        var boxRound = MathF.Min(x: rounding, y: VectorFunctions.MinComponent(value: boxExtents));

        if (
            (type == SdfSolidPrimitive.Box) &&
            (chamfer > 0f)
        ) {
            return chain.ChamferedRectangle(
                blend: blend,
                chamfer: chamfer,
                detail: detail,
                halfHeight: boxExtents.Y,
                halfWidth: boxExtents.X,
                lift: SdfLift.Extrude,
                liftAmount: boxExtents.Z,
                material: material,
                rounding: boxRound,
                smooth: smooth
            );
        }
        return type switch {
            SdfSolidPrimitive.Box => chain.Box(
            blend: blend,
            detail: detail,
            halfExtents: boxExtents,
            material: material,
            round: boxRound,
            smooth: smooth
        ),
            // The exponent-2 gauge for a triaxial ellipsoid is 1-Lipschitz at any eccentricity.
            SdfSolidPrimitive.Sphere => chain.Superellipsoid(
            blend: blend,
            detail: detail,
            exponent: SdfProgramBuilder.MinSuperellipsoidExponent,
            material: material,
            radii: (new Vector3(value: SphereRadius) * effectiveScale),
            smooth: smooth
        ),
            SdfSolidPrimitive.Ellipsoid => chain.Superellipsoid(
            blend: blend,
            detail: detail,
            exponent: SdfProgramBuilder.MinSuperellipsoidExponent,
            material: material,
            radii: (EllipsoidRadii * effectiveScale),
            smooth: smooth
        ),
            // Bakes anisotropy natively (like Ellipsoid immediately above), never riding the generic Scale-wrapped
            // fallback below: the exponent's 1-Lipschitz proof (SdfProgramBuilder.Superellipsoid) is stated against
            // the native per-axis-radii formula, not a uniformly scaled unit shape.
            SdfSolidPrimitive.Superellipsoid => chain.Superellipsoid(
            blend: blend,
            detail: detail,
            exponent: exponent,
            material: material,
            radii: (EllipsoidRadii * effectiveScale),
            smooth: smooth
        ),
            // A torus scaled alike in X and Z is its minor section stretched into an ellipse, revolved at the stretched major
            // radius: the exact distance of the scaled torus, since the section never reaches the axis.
            SdfSolidPrimitive.Torus when (effectiveScale.X == effectiveScale.Z) => chain.Ellipse(
            blend: blend,
            detail: detail,
            lift: SdfLift.Revolve,
            liftAmount: (TorusMajor * effectiveScale.X),
            material: material,
            semiX: (TorusMinor * effectiveScale.X),
            semiY: (TorusMinor * effectiveScale.Y),
            smooth: smooth
        ),
            SdfSolidPrimitive.Capsule when (effectiveScale.X == effectiveScale.Z) => chain.Capsule(
            blend: blend,
            detail: detail,
            endpoint: new Vector3(
                x: 0f,
                y: (CapsuleEndpoint.Y * effectiveScale.Y),
                z: 0f
            ),
            material: material,
            radius: (CapsuleRadius * effectiveScale.X),
            smooth: smooth
        ),
            // Scaled unlike in X and Z: the segment swept by the ellipsoid of the capsule's radii. The elongation reads
            // the ellipsoid's field at the point less its nearest segment point, and the ellipsoid is symmetric about its
            // equator, so the zero set is exactly the swept solid; the gauge keeps its 1-Lipschitz bound, its
            // min r / max r gain and the rᵢ / min r dilation of DilationGain.
            SdfSolidPrimitive.Capsule => chain
                .Translate(offset: new Vector3(x: 0f, y: CapsuleHalfSegment(scaleY: effectiveScale.Y), z: 0f))
                .Elongate(extents: new Vector3(x: 0f, y: CapsuleHalfSegment(scaleY: effectiveScale.Y), z: 0f))
                .Superellipsoid(
                blend: blend,
                detail: detail,
                exponent: SdfProgramBuilder.MinSuperellipsoidExponent,
                material: material,
                radii: CapsuleRadii(scale: effectiveScale),
                smooth: smooth
            ),
            SdfSolidPrimitive.Cylinder when ((effectiveScale.X == effectiveScale.Z) && (chamfer > 0f)) => chain.ChamferedRectangle(
            blend: blend,
            chamfer: chamfer,
            detail: detail,
            halfHeight: (CylinderHalfHeight * effectiveScale.Y),
            halfWidth: (CylinderRadius * effectiveScale.X),
            lift: SdfLift.Revolve,
            liftAmount: 0f,
            material: material,
            smooth: smooth
        ),
            SdfSolidPrimitive.Cylinder when (effectiveScale.X == effectiveScale.Z) => chain.Cylinder(
            blend: blend,
            detail: detail,
            halfHeight: (CylinderHalfHeight * effectiveScale.Y),
            material: material,
            radius: (CylinderRadius * effectiveScale.X),
            rounding: rounding,
            smooth: smooth
        ),
            // A cylinder scaled differently in X and Z is the extrusion of the ellipse its section stretches into, along its
            // height: the ellipse's extrusion axis turned onto Y, its exact distance with its rims rounded or bevelled.
            SdfSolidPrimitive.Cylinder => chain.Rotate(rotation: EllipticCylinderTurn).Ellipse(
            blend: blend,
            capChamfer: chamfer,
            detail: detail,
            lift: SdfLift.Extrude,
            liftAmount: (CylinderHalfHeight * effectiveScale.Y),
            material: material,
            rounding: rounding,
            semiX: (CylinderRadius * effectiveScale.X),
            semiY: (CylinderRadius * effectiveScale.Z),
            smooth: smooth
        ),
            SdfSolidPrimitive.Cone when (effectiveScale.X == effectiveScale.Z) => chain.Trapezoid(
            blend: blend,
            bottomHalfWidth: (ConeRadius * effectiveScale.X),
            detail: detail,
            halfHeight: (ConeHalfHeight * effectiveScale.Y),
            lift: SdfLift.Revolve,
            liftAmount: 0f,
            material: material,
            rounding: rounding,
            smooth: smooth,
            topHalfWidth: 0f
        ),
            SdfSolidPrimitive.Plane => chain.Plane(
            normal: Vector3.UnitY,
            offset: 0f,
            material: material,
            blend: blend,
            detail: detail,
            smooth: smooth
        ),
            _ => null,
        };
    }
    /// <summary>Whether a primitive's zero set extends without bound, whatever its dimensions: true only for
    /// <see cref="SdfSolidPrimitive.Plane"/>. A <see cref="SdfSolidPrimitive.Sweep"/> is bounded, though its extent
    /// lives in its curve rather than the canonical table, so ask this rather than <see cref="GetLocalBounds"/> when
    /// only boundedness matters.</summary>
    /// <param name="type">The primitive.</param>
    /// <returns>True when the primitive is unbounded.</returns>
    public static bool IsUnbounded(SdfSolidPrimitive type) => (type is SdfSolidPrimitive.Plane);
    /// <summary>Reads a primitive's local extent from the canonical dimension table.</summary>
    /// <param name="type">The primitive.</param>
    /// <returns>The finite local bounds, or the unbounded marker for <see cref="SdfSolidPrimitive.Plane"/>.</returns>
    public static SdfSolidBounds GetLocalBounds(SdfSolidPrimitive type) {
        return type switch {
            SdfSolidPrimitive.Prism => new(
            Center: Vector3.Zero,
            HalfExtents: Vector3.One
        ),
            // The box's faces sit at its half-extents and an authored rounding is inset from them, so the bound is the
            // box itself: the analytic contact provider collides a box as exactly this extent times its scale.
            SdfSolidPrimitive.Box => new(
            Center: Vector3.Zero,
            HalfExtents: BoxHalfExtents
        ),
            SdfSolidPrimitive.Torus => new(
            Center: Vector3.Zero,
            HalfExtents: new Vector3(
                x: (TorusMajor + TorusMinor),
                y: TorusMinor,
                z: (TorusMajor + TorusMinor)
            )
        ),
            SdfSolidPrimitive.Cylinder => new(
            Center: Vector3.Zero,
            HalfExtents: new Vector3(
                x: CylinderRadius,
                y: CylinderHalfHeight,
                z: CylinderRadius
            )
        ),
            SdfSolidPrimitive.Capsule => new(
            Center: Vector3.Zero,
            HalfExtents: new Vector3(
                x: CapsuleRadius,
                y: (CapsuleEndpoint.Y + CapsuleRadius),
                z: CapsuleRadius
            )
        ),
            SdfSolidPrimitive.Ellipsoid => new(
            Center: Vector3.Zero,
            HalfExtents: EllipsoidRadii
        ),
            // |p_i| <= r_i on every axis for any exponent (the superellipsoid never leaves its own axis-aligned
            // box — see SdfProgramBuilder.Superellipsoid's remarks), so the unit box is exact here, tight at e = 2
            // (the ellipsoid limit) and at the corners as e grows.
            SdfSolidPrimitive.Superellipsoid => new(
            Center: Vector3.Zero,
            HalfExtents: EllipsoidRadii
        ),
            SdfSolidPrimitive.RoundCone => new(
            Center: new Vector3(
                x: 0f,
                y: (((RoundConeHeight + RoundConeUpperRadius) - RoundConeLowerRadius) * 0.5f),
                z: 0f
            ),
            HalfExtents: new Vector3(
                x: MathF.Max(
                    x: RoundConeLowerRadius,
                    y: RoundConeUpperRadius
                ),
                y: (((RoundConeHeight + RoundConeUpperRadius) + RoundConeLowerRadius) * 0.5f),
                z: MathF.Max(
                    x: RoundConeLowerRadius,
                    y: RoundConeUpperRadius
                )
            )
        ),
            SdfSolidPrimitive.Cone => new(
            Center: Vector3.Zero,
            HalfExtents: new Vector3(
                x: ConeRadius,
                y: ConeHalfHeight,
                z: ConeRadius
            )
        ),
            SdfSolidPrimitive.Sphere => new(
            Center: Vector3.Zero,
            HalfExtents: new Vector3(value: SphereRadius)
        ),
            SdfSolidPrimitive.Polyhedron => new(
            Center: Vector3.Zero,
            HalfExtents: new Vector3(value: PolyhedronRadius)
        ),
            SdfSolidPrimitive.Plane => SdfSolidBounds.Unbounded,
            _ => throw new ArgumentOutOfRangeException(
            paramName: nameof(type),
            actualValue: type,
            message: "The creation primitive is not defined."
        ),
        };
    }
    /// <summary>A primitive's local half-extent along a unit local axis: half its emitted zero set's full extent along
    /// that line, <c>(Support(axis) + Support(−axis)) / 2</c>. For a primitive centred on its origin this is its
    /// support in either direction; a Capsule or RoundCone, which stands up from its origin, reads half its full
    /// height along Y. Twice it is the full depth a panel copy can carve or stand (see <c>ShapePanelDocument</c>).</summary>
    /// <param name="type">The primitive. A <see cref="SdfSolidPrimitive.Plane"/> has no meaningful face; callers
    /// refuse it before reaching here.</param>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <param name="lift">Prism only: extrude or revolve.</param>
    /// <param name="axis">The local direction (normalized on entry).</param>
    /// <returns>The half-extent, at least zero.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="axis"/> is non-finite or zero-length: a face
    /// that names no direction is refused rather than silently read as some default axis.</exception>
    public static float HalfExtent(SdfSolidPrimitive type, Vector3 scale, SdfLift lift, Vector3 axis) => (0.5f * (
        Support(axis: axis, lift: lift, scale: scale, type: type) +
        Support(axis: -axis, lift: lift, scale: scale, type: type)
    ));
    /// <summary>A primitive's local support along a unit local axis: how far its emitted zero set reaches from the
    /// primitive's own origin in that direction, the panel trait's face position (see <c>ShapePanelDocument</c>).
    /// Reads the same zero set <see cref="AppendScaledPrimitive"/> emits: a Box's face sits at its half-extents lane
    /// in both its spellings (the corner fillet is an inset), <c>scaleᵢ</c> per axis; a Capsule's segment runs from
    /// the origin up to <c>0.5·scale.y</c> and a RoundCone's base sphere sits at the origin with its tip sphere above,
    /// so each reaches farther up +Y than down −Y. Exact along a principal axis for every primitive; off-axis, a
    /// Sphere, Ellipsoid, Capsule or RoundCone reads its true support, and every other primitive reads the support of
    /// its canonical unit-scale half-extent box (<see cref="GetLocalBounds"/>'s dimension table,
    /// <c>Σ|axisᵢ|·extentᵢ</c>). Support (the farthest reach) rather than the ray-exit distance is what keeps a raised
    /// panel's bound widening sound: eroding every axis by <c>i</c> moves the support by at most <c>i</c>.</summary>
    /// <param name="type">The primitive. A <see cref="SdfSolidPrimitive.Plane"/> has no meaningful face; callers
    /// refuse it before reaching here.</param>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <param name="lift">Prism only: extrude or revolve.</param>
    /// <param name="axis">The local direction (normalized on entry).</param>
    /// <returns>The signed support; at least zero for every primitive, whose origin lies inside it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="axis"/> is non-finite or zero-length: a face
    /// that names no direction is refused rather than silently read as some default axis.</exception>
    public static float Support(SdfSolidPrimitive type, Vector3 scale, SdfLift lift, Vector3 axis) {
        var effectiveScale = EffectiveScale(scale: scale);

        if (
            !float.IsFinite(f: axis.X) ||
            !float.IsFinite(f: axis.Y) ||
            !float.IsFinite(f: axis.Z) ||
            (axis == Vector3.Zero)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(axis),
                actualValue: axis,
                message: "A half-extent axis must be a finite, non-zero direction."
            );
        }

        var direction = Vector3.Normalize(value: axis);

        // KEEP IN SYNC with AppendNativePrimitive's Capsule arms: the segment from the origin to 0.5·scale.y swept by
        // the ellipsoid of CapsuleRadii (a sphere when X and Z agree), whose support is the segment's plus the
        // ellipsoid's, |radii ⊙ d|.
        if (type == SdfSolidPrimitive.Capsule) {
            var radii = CapsuleRadii(scale: scale);

            return (MathF.Max(x: 0f, y: ((CapsuleEndpoint.Y * effectiveScale.Y) * direction.Y)) + ((radii.X == radii.Z) ? radii.X : (radii * direction).Length()));
        }

        // A RoundCone rides the generic Scale arm: the hull of its base sphere at the origin and its tip sphere at the
        // height, whose support is the larger of the two spheres' along scale ⊙ d.
        if (type == SdfSolidPrimitive.RoundCone) {
            var stretched = (effectiveScale * direction);
            var length = stretched.Length();

            return MathF.Max(
                x: (RoundConeLowerRadius * length),
                y: ((RoundConeHeight * stretched.Y) + (RoundConeUpperRadius * length))
            );
        }

        if (
            (type == SdfSolidPrimitive.Prism) &&
            (lift == SdfLift.Revolve)
        ) {
            // The revolve offset leaves the profile plane, so only the axial extent is well-defined as a face; the
            // radial reading matches Reach's own revolve formula (offset + the profile's radial half-extent).
            var radial = (MathF.Abs(x: scale.Z) + effectiveScale.X);

            return MathF.Abs(x: Vector3.Dot(
                vector1: Vector3.Abs(value: direction),
                vector2: new Vector3(
                    x: radial,
                    y: effectiveScale.Y,
                    z: radial
                )
            ));
        }

        // The canonical (unit-scale) half-extent per local axis, from the same dimension table GetLocalBounds reads
        // — a Prism's extrude spelling carries its own here (X/Y/Z all canonically 1: bottom half-width, half-height,
        // extrusion half-depth).
        // A Sphere/Ellipsoid's support along a unit direction is the L2 length of its radii weighted by that
        // direction — the L1 projection below would read a unit sphere's diagonal support as √2.
        if (type is SdfSolidPrimitive.Sphere or SdfSolidPrimitive.Ellipsoid or SdfSolidPrimitive.Polyhedron) {
            var radii = (((type == SdfSolidPrimitive.Sphere)
                ? new Vector3(value: SphereRadius)
                : ((type == SdfSolidPrimitive.Polyhedron)
                    ? new Vector3(value: PolyhedronRadius)
                    : EllipsoidRadii)) * effectiveScale);

            return (radii * direction).Length();
        }

        // KEEP IN SYNC with AppendScaledPrimitive's Box arms: an authored rounding is an inset in both spellings (sdfBox
        // erodes its half-extents by the corner radius before offsetting back out; ChamferedRectangle insets by its
        // rounding), so the zero set is the half-extents lane itself, the scale per axis.
        if (type == SdfSolidPrimitive.Box) {
            var face = (BoxHalfExtents * effectiveScale);

            return MathF.Abs(x: Vector3.Dot(
                vector1: Vector3.Abs(value: direction),
                vector2: face
            ));
        }

        var canonical = type switch {
            SdfSolidPrimitive.Cylinder => new Vector3(
            x: CylinderRadius,
            y: CylinderHalfHeight,
            z: CylinderRadius
        ),
            SdfSolidPrimitive.Cone => new Vector3(
            x: ConeRadius,
            y: ConeHalfHeight,
            z: ConeRadius
        ),
            SdfSolidPrimitive.Torus => new Vector3(
            x: (TorusMajor + TorusMinor),
            y: TorusMinor,
            z: (TorusMajor + TorusMinor)
        ),
            SdfSolidPrimitive.Prism => Vector3.One,
            _ => Vector3.One,
        };

        return MathF.Abs(x: Vector3.Dot(
            vector1: Vector3.Abs(value: direction),
            vector2: (canonical * effectiveScale)
        ));
    }
    /// <summary>A primitive's local box at its scale: the centre and half-extent its <see cref="Support"/> spans along each
    /// principal axis, about the primitive's own origin, in its scaled local units. Support is symmetric in X and Z for
    /// every primitive (only a Capsule's and a RoundCone's reach differ up and down Y), so the box is too, and a mirror
    /// across local X keeps it. This is the one rule for a shape's extent that a collider stand-in, a contact reach and a
    /// stamp's cull box read, where the canonical table (<see cref="GetLocalBounds"/>) knows neither a revolve's radial
    /// offset nor a baked capsule's segment.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <param name="lift">Prism only: extrude or revolve.</param>
    /// <returns>The box, or <see cref="SdfSolidBounds.Unbounded"/> for a <see cref="SdfSolidPrimitive.Plane"/>.</returns>
    public static SdfSolidBounds LocalBox(SdfSolidPrimitive type, Vector3 scale, SdfLift lift) {
        if (type == SdfSolidPrimitive.Plane) {
            return SdfSolidBounds.Unbounded;
        }

        var up = Support(axis: Vector3.UnitY, lift: lift, scale: scale, type: type);
        var down = Support(axis: -Vector3.UnitY, lift: lift, scale: scale, type: type);
        return new SdfSolidBounds(
            Center: new Vector3(x: 0f, y: (0.5f * (up - down)), z: 0f),
            HalfExtents: new Vector3(
                x: Support(axis: Vector3.UnitX, lift: lift, scale: scale, type: type),
                y: (0.5f * (up + down)),
                z: Support(axis: Vector3.UnitZ, lift: lift, scale: scale, type: type)
            )
        );
    }
    /// <summary>A primitive's dilation gain per local axis: how far, per unit of <c>d</c>, the zero set of its emitted field
    /// less <c>d</c> (a contact margin's <c>Dilate</c>, a blend's or relief's sag) reaches past its
    /// <see cref="Support"/> along each principal axis. One where the field <see cref="AppendScaledPrimitive"/> emits is a
    /// true distance outside the solid, a spheroid's revolved ellipse included; past one where it reads under the
    /// distance: the exponent-2 or authored superellipsoid gauge (a Sphere, Ellipsoid or Superellipsoid that is not a
    /// spheroid; <c>(gauge − 1)·min r</c>, and a Capsule scaled unlike in X and Z, whose elongation adds nothing to the
    /// gauge of its <see cref="CapsuleRadii"/>) reaches <c>rᵢ / min r</c>, and the generic Scale arm
    /// (<c>f(S⁻¹p)·min s</c>, a Torus or Cone scaled unlike in X and Z, a non-uniform RoundCone) reaches
    /// <c>sᵢ / min s</c>.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <param name="exponent">The superellipsoid exponent the primitive emits with; only a Superellipsoid reads it.</param>
    /// <returns>The gain along local X, Y and Z, each at least one.</returns>
    /// <remarks>KEEP IN SYNC with <see cref="AppendScaledPrimitive"/>'s arms. A primitive whose own unit field reads
    /// under its distance (the cone family) is charged nothing more here.</remarks>
    public static Vector3 DilationGain(SdfSolidPrimitive type, Vector3 scale, float exponent) {
        var effectiveScale = EffectiveScale(scale: scale);

        if (type is SdfSolidPrimitive.Sphere or SdfSolidPrimitive.Ellipsoid or SdfSolidPrimitive.Superellipsoid) {
            return (IsSpheroid(effectiveScale: effectiveScale, exponent: exponent, radii: out var radii, type: type) ? Vector3.One : Gain(extents: radii));
        }
        if (type == SdfSolidPrimitive.Capsule) {
            return Gain(extents: CapsuleRadii(scale: scale));
        }

        var stretched = (!IsUniform(scale: effectiveScale) && (type switch {
            SdfSolidPrimitive.Torus or SdfSolidPrimitive.Cone => (effectiveScale.X != effectiveScale.Z),
            SdfSolidPrimitive.RoundCone or SdfSolidPrimitive.Polyhedron => true,
            _ => false,
        }));

        return (stretched ? Gain(extents: effectiveScale) : Vector3.One);

        static Vector3 Gain(Vector3 extents) {
            var least = MathF.Max(x: MinimumScale, y: VectorFunctions.MinComponent(value: extents));

            return Vector3.Max(value1: Vector3.One, value2: (extents / least));
        }
    }
    /// <summary>Returns the largest 45-degree edge-chamfer radius a primitive can carry at a scale, in world units.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <param name="lift">Prism only: extrude or revolve. A revolve has no cap seam for a shape-independent chamfer
    /// to bevel, so its ceiling is zero.</param>
    /// <param name="profile">Optional Prism cross-section; null uses the trapezoid.</param>
    /// <param name="taper">The prism taper (the top half-width as a fraction of the bottom); a trapezoid profile's
    /// narrower end binds its ceiling.</param>
    /// <returns>The ceiling, zero when the primitive carries no chamfer at all.</returns>
    /// <remarks>Box: the smallest half-extent across all three axes (the profile's own inradius and the extrude
    /// half-depth are the same quantity there). Cylinder: <c>min(radius, halfHeight)</c> — a revolve has no
    /// half-depth term. Prism: the profile's true inradius and, for an extrude, the lift half-depth — a cap chamfer
    /// never erodes the profile, so its ceiling is where the cap face itself disappears, not
    /// <see cref="MaxRounding"/>'s narrower erosion-representability ceiling: a rounded rectangle or ellipse profile
    /// admits <c>min(halfWidth, halfHeight)</c>, and the trapezoid profile
    /// <see cref="SdfProgramBuilder.TrapezoidInradius"/> (so a triangle prism admits its inradius, where it admits no
    /// rounding at all). A <see cref="SdfPrismProfileKind.Polygon"/> profile has no free lane to carry a cap chamfer
    /// independent of its own baked constant and a <see cref="SdfPrismProfileKind.ChamferedRectangle"/> profile
    /// already carries its own chamfer, so both read zero here. Every other primitive reads zero: the field admits no
    /// chamfer.</remarks>
    public static float MaxChamfer(SdfSolidPrimitive type, Vector3 scale, SdfLift lift = SdfLift.Extrude, SdfPrismProfile? profile = null, float taper = 0.5f) {
        var effectiveScale = EffectiveScale(scale: scale);
        var radial = effectiveScale.X;
        var axial = effectiveScale.Y;

        switch (type) {
            case SdfSolidPrimitive.Box: {
                    return MathF.Max(
                        x: 0f,
                        y: MathF.Min(
                            x: radial,
                            y: MathF.Min(
                                x: axial,
                                y: effectiveScale.Z
                            )
                        )
                    );
                }
            case SdfSolidPrimitive.Cylinder: {
                    return MathF.Max(
                        x: 0f,
                        y: MathF.Min(
                            x: radial,
                            y: axial
                        )
                    );
                }
            case SdfSolidPrimitive.Prism: {
                    // A revolve has no cap seam for this cap-only bevel to reach (the profile's own chamfer, where one
                    // exists, is authored through SdfPrismProfileKind.ChamferedRectangle instead).
                    if (lift != SdfLift.Extrude) {
                        return 0f;
                    }

                    var inradius = (profile?.Kind switch {
                        SdfPrismProfileKind.RoundedRectangle => MathF.Min(
                        x: radial,
                        y: axial
                    ),
                        SdfPrismProfileKind.Ellipse => MathF.Max(
                        x: 0f,
                        y: (MathF.Min(
                            x: radial,
                            y: axial
                        ) - 1e-4f)
                    ),
                        // The true inradius, not the rounding ceiling: a cap chamfer erodes nothing. KEEP IN SYNC with
                        // the Trapezoid builder's capChamfer clamp.
                        null => SdfProgramBuilder.TrapezoidInradius(
                        bottomHalfWidth: radial,
                        topHalfWidth: (radial * Math.Clamp(
                            max: 1f,
                            min: 0f,
                            value: taper
                        )),
                        halfHeight: axial
                    ),
                        // Polygon's Data1.z already carries its baked ecs.y (no free lane for an independent cap
                        // chamfer); ChamferedRectangle folds its own cap chamfer from its profile chamfer already.
                        _ => 0f,
                    });

                    return MathF.Max(
                        x: 0f,
                        y: MathF.Min(
                            x: inradius,
                            y: effectiveScale.Z
                        )
                    );
                }
            default: {
                    return 0f;
                }
        }
    }
    // RoundedRectangle and Ellipse take their radial/axial half-extents natively, so they emit exactly at any scale
    // and either lift. A regular polygon carries one circumradius, so it rides a Scale transform: the extrude spelling
    // scales all three axes, the revolve spelling forces X == Z (an anisotropic XZ would revolve into an elliptical
    // ring rather than a solid of revolution) and divides the offset back into the scaled frame.
    /// <summary>Returns the largest edge-rounding radius a primitive can carry at a scale, in world units.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <param name="lift">Prism only: extrude or revolve.</param>
    /// <param name="profile">Optional Prism cross-section; null uses the trapezoid.</param>
    /// <param name="taper">The prism taper (the top half-width as a fraction of the bottom); a trapezoid profile's
    /// narrower end binds its ceiling.</param>
    /// <param name="polyhedron">Polyhedron only: the solid variant whose eroded inradius caps rounding.</param>
    /// <returns>The ceiling, zero when the primitive carries no rounding at all.</returns>
    /// <remarks>The ceiling is the profile inradius, and — for an extrude, whose kernel offset moves the caps — the
    /// lift half-depth as well. Past it the inset profile is empty and the offset back out would grow the solid past
    /// its authored extent. The authoring doors compare the authored value against this and refuse by name; the
    /// builders clamp to the same quantity so a value that slips past a door still cannot grow a cull bound.</remarks>
    public static float MaxRounding(SdfSolidPrimitive type, Vector3 scale, SdfLift lift = SdfLift.Extrude, SdfPrismProfile? profile = null, float taper = 0.5f, SdfPolyhedron polyhedron = SdfPolyhedron.Tetrahedron) {
        var effectiveScale = EffectiveScale(scale: scale);
        var radial = effectiveScale.X;
        var axial = effectiveScale.Y;
        float inradius;

        switch (type) {
            case SdfSolidPrimitive.Prism: {
                    inradius = (profile?.Kind switch {
                        SdfPrismProfileKind.RoundedRectangle => MathF.Min(
                        x: radial,
                        y: axial
                    ),
                        // The circumradius rides a Scale transform, so its inradius is the smaller scaled apothem.
                        SdfPrismProfileKind.Polygon => (MathF.Min(
                        x: radial,
                        y: axial
                    ) * MathF.Cos(x: (MathF.PI / Math.Clamp(
                        value: (profile?.Sides ?? 3),
                        min: 3,
                        max: 32
                    )))),
                        SdfPrismProfileKind.Ellipse => MathF.Max(
                        x: 0f,
                        y: (MathF.Min(
                            x: radial,
                            y: axial
                        ) - 1e-4f)
                    ),
                        // The chamfer amount is CornerRadius's own fraction of the profile, exactly as AppendProfile
                        // maps it — the rounding fillet then narrows the ALREADY-chamfered profile's inradius.
                        SdfPrismProfileKind.ChamferedRectangle => SdfProgramBuilder.ChamferedRectangleInradius(
                        halfWidth: radial,
                        halfHeight: axial,
                        chamfer: SdfProgramBuilder.ClampChamfer(
                            chamfer: (profile!.CornerRadius * MathF.Min(
                                x: radial,
                                y: axial
                            )),
                            halfWidth: radial,
                            halfHeight: axial,
                            lift: lift,
                            liftAmount: effectiveScale.Z
                        )
                    ),
                        // The same inset and lift ceiling ConvexProfile/ConvexPolygon emit, less the
                        // profile's own corner fillet. Separate rounding consumes the remaining room.
                        SdfPrismProfileKind.Convex => ConvexRoundingCeiling(lift: lift, profile: profile!, scale: effectiveScale),
                        SdfPrismProfileKind.Path => 0f,
                        // The trapezoid's ceiling is the builder's own: the narrower end's inset width reaching zero
                        // binds before the half-height does whenever the profile is thinner than it is tall.
                        _ => SdfProgramBuilder.TrapezoidRoundingCeiling(
                        bottomHalfWidth: radial,
                        topHalfWidth: (radial * Math.Clamp(
                            max: 1f,
                            min: 0f,
                            value: taper
                        )),
                        halfHeight: axial
                    ),
                    });

                    break;
                }
            case SdfSolidPrimitive.Cone: {
                    // The cone revolves a sharp-apex trapezoid profile (top half-width 0), whose builder ceiling is
                    // zero: the door refuses any positive rounding rather than admitting one the builder discards.
                    inradius = SdfProgramBuilder.TrapezoidRoundingCeiling(
                        bottomHalfWidth: (ConeRadius * radial),
                        halfHeight: (ConeHalfHeight * axial),
                        topHalfWidth: 0f
                    );

                    break;
                }
            case SdfSolidPrimitive.Cylinder: {
                    inradius = MathF.Min(
                        x: radial,
                        y: axial
                    );

                    break;
                }
            case SdfSolidPrimitive.Box: {
                    // The rounding is inset from every face, so the smallest half-extent binds it.
                    inradius = MathF.Min(
                        x: MathF.Min(
                            x: radial,
                            y: axial
                        ),
                        y: effectiveScale.Z
                    );

                    break;
                }
            case SdfSolidPrimitive.Polyhedron: {
                    if (!Enum.IsDefined(value: polyhedron)) {
                        return 0f;
                    }

                    inradius = ((SdfProgramBuilder.MaxPolyhedronRoundingShare * SdfPolyhedra.Inradius(solid: polyhedron)) * MathF.Min(
                        x: MathF.Min(
                            x: radial,
                            y: axial
                        ),
                        y: effectiveScale.Z
                    ));

                    break;
                }
            default: {
                    return 0f;
                }
        }

        // The Cone always revolves and the Cylinder has no lift lane; only an extruded prism spends its half-depth.
        if (
            (type == SdfSolidPrimitive.Prism) &&
            (lift == SdfLift.Extrude)
        ) {
            inradius = MathF.Min(
                x: inradius,
                y: effectiveScale.Z
            );
        }

        return MathF.Max(
            x: 0f,
            y: inradius
        );
    }

    private static float ConvexRoundingCeiling(SdfPrismProfile profile, Vector3 scale, SdfLift lift) {
        var inradius = ScaledConvexProfile(profile: profile, scale: scale).Inradius;
        var corner = SdfProgramBuilder.ClampRounding(lift: lift, liftAmount: scale.Z,
            profileInradius: inradius, rounding: (profile.CornerRadius * inradius));

        return MathF.Max(x: 0f, y: (((lift == SdfLift.Extrude) ? MathF.Min(x: inradius, y: scale.Z) : inradius) - corner));
    }

    /// <summary>A primitive's worst-case reach from its local origin at a given scale — the largest scale component's
    /// magnitude times the primitive's farthest surface point, or for a Capsule its segment's length plus its larger
    /// section radius.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The shape's per-axis scale.</param>
    /// <param name="lift">Prism only: extrude or revolve. A revolve reads <c>scale.z</c> as a radial offset rather
    /// than an extent, so it reaches farther than the same scale extruded.</param>
    /// <returns>The reach in local units.</returns>
    /// <remarks>Reads the same effective scale <see cref="AppendScaledPrimitive"/> emits at — each component's
    /// magnitude, raised to <see cref="MinimumScale"/>. A reach taken from the authored value instead disagrees with
    /// the emitted program wherever a component is signed or vanishing: every consumer folds reach into a running
    /// <c>Max</c> seeded at zero, so the cull bound collapses to its margin around geometry that is still there.</remarks>
    public static float Reach(SdfSolidPrimitive type, Vector3 scale, SdfLift lift = SdfLift.Extrude) {
        var magnitude = EffectiveScale(scale: scale);

        // A revolved prism has no unit reach to scale: scale.z is the radial offset the profile sits at, so the
        // farthest surface point is (offset + radial extent) out and (axial extent) up.
        if (
            (type == SdfSolidPrimitive.Prism) &&
            (lift == SdfLift.Revolve)
        ) {
            return new Vector2(
                x: (MathF.Abs(x: scale.Z) + magnitude.X),
                y: magnitude.Y
            ).Length();
        }

        // A superellipsoid's farthest point is genuinely axis-dependent past e = 2 (a rounded-corner "squircle"
        // reaches past max(radii) toward its corners — see SdfProgramBuilder.Superellipsoid's remarks), so the
        // plain reach*maxScale form below (sound only for a canonical reach that is itself axis-aligned) cannot
        // express it. |p_i| <= r_i on every axis for every admitted exponent, so the axis-aligned box's own
        // circumsphere radius is always sound, and tight in the e -> infinity (box) limit.
        if (type == SdfSolidPrimitive.Superellipsoid) {
            return magnitude.Length();
        }

        // A capsule's segment top plus its largest radius bounds every point of the swept ellipsoid (CapsuleRadii's Y
        // radius never exceeds the larger of X and Z), and is its farthest point when X and Z agree.
        if (type == SdfSolidPrimitive.Capsule) {
            var radii = CapsuleRadii(scale: scale);

            return ((CapsuleEndpoint.Y * magnitude.Y) + MathF.Max(x: radii.X, y: radii.Z));
        }

        var maxScale = MathF.Max(
            x: magnitude.X,
            y: MathF.Max(
                x: magnitude.Y,
                y: magnitude.Z
            )
        );
        var reach = type switch {
            SdfSolidPrimitive.Prism => MathF.Sqrt(x: 3f),
            SdfSolidPrimitive.Box => BoxHalfExtents.Length(),
            SdfSolidPrimitive.Torus => (TorusMajor + TorusMinor),
            SdfSolidPrimitive.Cylinder => MathF.Sqrt(x: ((CylinderRadius * CylinderRadius) + (CylinderHalfHeight * CylinderHalfHeight))),
            SdfSolidPrimitive.Ellipsoid => MathF.Max(
            x: EllipsoidRadii.X,
            y: MathF.Max(
                x: EllipsoidRadii.Y,
                y: EllipsoidRadii.Z
            )
        ),
            // Base at the local origin, tip up +Y: the farthest surface point is the rounded tip (height + tip radius).
            SdfSolidPrimitive.RoundCone => (RoundConeHeight + RoundConeUpperRadius),
            // SdfProgram classifies the containing instance as unmaskable and replaces this placeholder bound with its
            // always-tested sentinel after reading the emitted Plane instruction.
            SdfSolidPrimitive.Plane => 0f,
            SdfSolidPrimitive.Cone => MathF.Sqrt(x: ((ConeRadius * ConeRadius) + (ConeHalfHeight * ConeHalfHeight))),
            SdfSolidPrimitive.Sphere => SphereRadius,
            SdfSolidPrimitive.Polyhedron => PolyhedronRadius,
            _ => throw new ArgumentOutOfRangeException(
            paramName: nameof(type),
            actualValue: type,
            message: "The creation primitive is not defined."
        ),
        };

        return (reach * maxScale);
    }
    /// <summary>A primitive's worst-case reach, widened by an outward panel raise — the panel trait's raised
    /// (<c>Depth &lt; 0</c>) case, whose face stands <c>|Depth|</c> proud of the plate's own, so the plate's own cull
    /// bound must grow by that much too. A recess needs no widening: subtraction only removes.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The shape's per-axis scale.</param>
    /// <param name="lift">Prism only: extrude or revolve.</param>
    /// <param name="panelRaise">The additional outward reach a raised panel adds; a non-positive value leaves the
    /// plain reach unchanged.</param>
    /// <returns>The widened reach in local units.</returns>
    public static float Reach(SdfSolidPrimitive type, Vector3 scale, SdfLift lift, float panelRaise) =>
        (Reach(
            lift: lift,
            scale: scale,
            type: type
        ) + MathF.Max(
            x: 0f,
            y: panelRaise
        ));
    /// <summary>A <see cref="SdfSolidPrimitive.Sweep"/>'s worst-case reach from its local origin: the control
    /// polygon's own farthest point from the origin, plus the largest radius the sweep's tapered/bulged profile can
    /// reach, plus the strand orbit radius. KEEP IN SYNC with <see cref="SdfProgram.ShapeReachRadius"/>'s Sweep case
    /// and <c>WorldCreationInstances</c>'s probe.</summary>
    /// <param name="a">The curve's first control point.</param>
    /// <param name="b">The curve's middle control point.</param>
    /// <param name="c">The curve's last control point.</param>
    /// <param name="radiusStart">The sweep radius at <c>t = 0</c>.</param>
    /// <param name="radiusEnd">The sweep radius at <c>t = 1</c>.</param>
    /// <param name="bulge">The mid-span radius bulge amplitude.</param>
    /// <param name="strandOffset">The strand orbit radius.</param>
    /// <returns>The reach in local units.</returns>
    public static float SweepReach(Vector3 a, Vector3 b, Vector3 c, float radiusStart, float radiusEnd, float bulge, float strandOffset) {
        var controlReach = MathF.Max(
            x: a.Length(),
            y: MathF.Max(
                x: b.Length(),
                y: c.Length()
            )
        );

        return ((controlReach + MathF.Max(
            x: radiusStart,
            y: radiusEnd
        )) + (MathF.Abs(x: bulge) + strandOffset));
    }
    /// <summary>Returns whether <see cref="AppendScaledPrimitive"/> can emit <paramref name="type"/> at
    /// <paramref name="scale"/>, and names what it cannot when it cannot.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The authored per-axis scale.</param>
    /// <param name="refusal">Empty when the scale emits; otherwise a noun phrase naming what the scale asks for.</param>
    /// <returns><see langword="true"/> when the scale emits.</returns>
    /// <remarks>The document-side door: an authoring path validates here so an authored scale is refused where it is
    /// read rather than throwing out of an emission the caller cannot recover from. KEEP IN SYNC with
    /// <see cref="AppendScaledPrimitive"/>'s branch structure — every arm that bakes an authored dimension into a
    /// shape rather than riding a <c>Scale</c> transform needs its shape's own admission rule answered here.</remarks>
    /// <param name="taper">Prism top-to-bottom width ratio; ignored by other primitives.</param>
    /// <param name="profile">Optional Prism cross-section; null uses the trapezoid.</param>
    /// <param name="lift">Prism only: extrude or revolve. Ignored by other primitives.</param>
    /// <param name="rounding">The authored edge-rounding radius in world units, or zero for none.</param>
    /// <param name="chamfer">The authored 45-degree edge-chamfer radius in world units, or zero for none.</param>
    /// <param name="exponent">The Superellipsoid exponent; ignored by other primitives. Refused outside
    /// [<see cref="SdfProgramBuilder.MinSuperellipsoidExponent"/>, <see cref="SdfProgramBuilder.MaxSuperellipsoidExponent"/>].</param>
    /// <param name="polyhedron">The Polyhedron variant; ignored by other primitives. Refused when undefined.</param>
    public static bool TryValidateScaledPrimitive(SdfSolidPrimitive type, Vector3 scale, out string refusal, float taper = 0.5f, SdfPrismProfile? profile = null, SdfLift lift = SdfLift.Extrude, float rounding = 0f, float chamfer = 0f, float exponent = SdfProgramBuilder.MinSuperellipsoidExponent, SdfPolyhedron polyhedron = SdfPolyhedron.Tetrahedron) {
        refusal = string.Empty;

        var effectiveScale = EffectiveScale(scale: scale);

        if (
            (profile is not null) &&
            ((type != SdfSolidPrimitive.Prism) || !profile.IsValid())
        ) {
            refusal = "an invalid prism profile";
            return false;
        }

        if (!Enum.IsDefined(value: lift)) {
            refusal = "an undefined prism lift";
            return false;
        }

        if (
            (type != SdfSolidPrimitive.Prism) &&
            (lift != SdfLift.Extrude)
        ) {
            refusal = "a lift on a primitive that has no profile to lift";
            return false;
        }

        if (
            (type == SdfSolidPrimitive.Prism) &&
            (!float.IsFinite(f: taper) || (taper < 0f) || (taper > 1f))
        ) {
            refusal = "a prism taper outside the finite [0, 1] interval";
            return false;
        }

        // A Sweep's control points and radii already carry creation-unit dimensions directly (see
        // AppendScaledPrimitive's Sweep branch), so only a uniform scale bakes onto them cleanly — KEEP IN SYNC with
        // that branch's own refusal (the curve itself is validated separately, where SdfProgramBuilder.Sweep reads
        // it, since this door carries no curve data).
        if (
            (type == SdfSolidPrimitive.Sweep) &&
            !IsUniform(scale: effectiveScale)
        ) {
            refusal = "a non-uniform scale on a Sweep, whose control points already carry creation-unit dimensions directly";
            return false;
        }

        if (
            (type == SdfSolidPrimitive.Superellipsoid) &&
            (!float.IsFinite(f: exponent) || (exponent < SdfProgramBuilder.MinSuperellipsoidExponent) || (exponent > SdfProgramBuilder.MaxSuperellipsoidExponent))
        ) {
            refusal = $"a superellipsoid exponent outside the finite [{SdfProgramBuilder.MinSuperellipsoidExponent}, {SdfProgramBuilder.MaxSuperellipsoidExponent}] interval";
            return false;
        }

        if (
            (type == SdfSolidPrimitive.Polyhedron) &&
            !Enum.IsDefined(value: polyhedron)
        ) {
            refusal = "an undefined polyhedron solid";
            return false;
        }

        if (rounding != 0f) {
            if (
                !float.IsFinite(f: rounding) ||
                (rounding < 0f)
            ) {
                refusal = "a non-finite or negative edge-rounding radius";

                return false;
            }

            if (!RoundingAdmits(
                ceiling: out var roundingCeiling,
                lift: lift,
                polyhedron: polyhedron,
                profile: profile,
                rounding: rounding,
                scale: effectiveScale,
                taper: taper,
                type: type
            )) {
                refusal = ((roundingCeiling > 0f)
                    ? $"an edge-rounding radius {rounding} past the {roundingCeiling} this shape can carry (the profile inradius, and for an extrude its half-depth)"
                    : $"an edge-rounding radius {rounding} on a shape with no room to round"
                );

                return false;
            }
        }

        if (chamfer != 0f) {
            if (
                !float.IsFinite(f: chamfer) ||
                (chamfer < 0f)
            ) {
                refusal = "a non-finite or negative edge-chamfer radius";

                return false;
            }

            var chamferCeiling = MaxChamfer(
                lift: lift,
                profile: profile,
                scale: effectiveScale,
                taper: taper,
                type: type
            );

            if (chamfer > chamferCeiling) {
                refusal = ((chamferCeiling > 0f)
                    ? $"an edge-chamfer radius {chamfer} past the {chamferCeiling} this shape can carry (the profile inradius, and for an extrude its half-depth)"
                    : $"an edge-chamfer radius {chamfer} on a shape with no room to chamfer"
                );

                return false;
            }
        }

        if (
            (profile is { Kind: SdfPrismProfileKind.ChamferedRectangle }) &&
            (lift == SdfLift.Extrude)
        ) {
            // The profile's chamfer also bevels the cap rims, so an extrude thinner than the chamfer would have the
            // builder clamp the authored corner cut to its half-depth silently; refuse where the value is read.
            var profileChamfer = (profile.CornerRadius * MathF.Min(
                x: effectiveScale.X,
                y: effectiveScale.Y
            ));

            if (profileChamfer > effectiveScale.Z) {
                refusal = $"a chamfered-rectangle profile whose {profileChamfer} chamfer exceeds the {effectiveScale.Z} extrude half-depth that also carries it on the cap rims";

                return false;
            }
        }

        if (profile is { Kind: not SdfPrismProfileKind.Trapezoid }) { return true; }

        // A revolved trapezoid profile keeps the same slant admission the extruded one has: scale.z leaves the
        // profile plane entirely, so the degeneracy check below reads the same two components either way.

        // A uniform scale rides one Scale transform over the unit primitive, so no authored dimension reaches a
        // shape's own admission rule; only the baked arms below can author a degenerate shape.
        if (IsUniform(scale: effectiveScale)) {
            return true;
        }

        if (
            (type != SdfSolidPrimitive.Prism) &&
            ((type != SdfSolidPrimitive.Cone) || (effectiveScale.X != effectiveScale.Z))
        ) {
            return true;
        }

        var slant = new Vector2(
            x: (((type == SdfSolidPrimitive.Prism)
            ? (1f - taper)
            : ConeRadius) * effectiveScale.X),
            y: ((2f * ConeHalfHeight) * effectiveScale.Y)
        );

        if (slant.LengthSquared() < (SdfProgramBuilder.MinTrapezoidProfileSlant * SdfProgramBuilder.MinTrapezoidProfileSlant)) {
            refusal = ((type == SdfSolidPrimitive.Cone)
                ? $"a cone whose radial scale {effectiveScale.X} and axial scale {effectiveScale.Y} give it a {slant.Length()}-unit profile slant, under the {SdfProgramBuilder.MinTrapezoidProfileSlant} the deterministic fixed-point field evaluator can distinguish from a point"
                : $"a prism whose width scale {effectiveScale.X} and height scale {effectiveScale.Y} give it a {slant.Length()}-unit profile slant, under the {SdfProgramBuilder.MinTrapezoidProfileSlant} the deterministic fixed-point field evaluator can distinguish from a point"
            );

            return false;
        }

        return true;
    }
}
