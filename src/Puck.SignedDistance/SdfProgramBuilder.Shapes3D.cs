using System.Numerics;

namespace Puck.SignedDistance;

public sealed partial class SdfProgramBuilder {
    public SdfProgramBuilder Box(Vector3 halfExtents, float round, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, bool detail = false) {
        // The decoder is `q = abs(p) - (halfExtents - round); length(max(q, 0)) + min(max(q), 0) - round`. A negative
        // half-extent turns the box inside out, and a negative round is a corner INSET the shape has no spelling for —
        // RoundedRectangle, the 2D sibling, already clamps its corner radius to [0, min(half-extents)], which is the
        // file's settled position that a corner radius is non-negative. A round LARGER than a half-extent stays legal:
        // TryGetLocalBound deliberately adds it as bound slack "against degenerate authoring".
        RequireNonNegative(
            value: halfExtents,
            paramName: nameof(halfExtents),
            subject: "A box half-extent"
        );
        RequireNonNegative(
            value: round,
            paramName: nameof(round),
            subject: "A box corner radius"
        );
        RequireFiniteBoxBound(
            halfExtents: halfExtents,
            round: round,
            shapeName: "box"
        );

        return Shape(
            blend: blend,
            detail: detail,
            dimensions: new Vector4(
                value: halfExtents,
                w: round
            ),
            material: material,
            shape: SdfShapeType.Box,
            smooth: smooth
        );
    }
    public SdfProgramBuilder Capsule(Vector3 endpoint, float radius, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, bool detail = false) {
        // The endpoint is a signed local-space offset (the segment's far end), so only finiteness is refused; the
        // radius closes the segment into a capsule exactly as Sphere's does — `length(...) - radius`.
        RequireFinite(
            value: endpoint,
            paramName: nameof(endpoint),
            subject: "A capsule endpoint"
        );
        RequireNonNegative(
            value: radius,
            paramName: nameof(radius),
            subject: "A capsule radius"
        );

        // The endpoint's raw components are each individually finite, but dot(endpoint, endpoint) need not be: a
        // component near float's ~1.84e19 sqrt-of-max threshold squares past float.MaxValue. Both readers project onto
        // the endpoint by that squared length, and SdfProgram.TryGetLocalBound's endpoint.Length() reads it for the cull
        // bound, so it is refused rather than clamped, which would silently shorten the capsule.
        var dotEndpoint = Vector3.Dot(
            vector1: endpoint,
            vector2: endpoint
        );

        if (!float.IsFinite(f: dotEndpoint)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(endpoint),
                message: $"A capsule endpoint {endpoint}'s derived dot(endpoint, endpoint) is not finite. Narrow the endpoint."
            );
        }

        return Shape(
            blend: blend,
            detail: detail,
            dimensions: new Vector4(
                value: endpoint,
                w: radius
            ),
            material: material,
            shape: SdfShapeType.Capsule,
            smooth: smooth
        );
    }
    public SdfProgramBuilder Cylinder(float radius, float halfHeight, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, float rounding = 0f, bool detail = false) {
        // The decoder subtracts both from magnitudes — `float2(length(p.xz), abs(p.y)) - float2(radius, halfHeight)` —
        // so a negative one leaves that axis with no surface, and the cull bound reads them as a right triangle's legs.
        RequireNonNegative(
            value: radius,
            paramName: nameof(radius),
            subject: "A cylinder radius"
        );
        RequireNonNegative(
            value: halfHeight,
            paramName: nameof(halfHeight),
            subject: "A cylinder half-height"
        );

        // Both legs are individually finite, but SdfProgram.TryGetLocalBound's Cylinder cull bound is
        // sqrt(radius² + halfHeight²) — the same dot-product-shaped overflow Capsule's endpoint has: either leg
        // squared can overflow past float.MaxValue well before the leg itself does.
        if (!float.IsFinite(f: MathF.Sqrt(x: ((radius * radius) + (halfHeight * halfHeight))))) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(halfHeight),
                message: $"A cylinder's derived bound radius (from radius {radius} and halfHeight {halfHeight}) is not finite. Narrow one or both dimensions."
            );
        }

        RequireFinite(
            value: rounding,
            paramName: nameof(rounding),
            subject: "An edge-rounding radius"
        );

        // The rounded cylinder is the inset cylinder offset back out by r (the kernel subtracts Data1.w), so both
        // rims fillet and the authored radius and half-height stay the solid's outer extent.
        var round = SdfProgramBuilder.ClampRounding(
            rounding: rounding,
            profileInradius: MathF.Min(
                x: radius,
                y: halfHeight
            ),
            lift: SdfLift.Extrude,
            liftAmount: halfHeight
        );

        return Shape(
            blend: blend,
            derived3: round,
            detail: detail,
            dimensions: new Vector4(
                w: 0f,
                x: (radius - round),
                y: (halfHeight - round),
                z: 0f
            ),
            material: material,
            shape: SdfShapeType.Cylinder,
            smooth: smooth
        );
    }
    /// <summary>Adds a superellipsoid — <c>q = pow(abs(p)/r, e); d = (pow(q.x+q.y+q.z, 1/e) - 1) * min(r)</c> — the
    /// scaled gauge of per-axis radii <paramref name="radii"/> under an exponent <paramref name="exponent"/> in
    /// [<see cref="MinSuperellipsoidExponent"/>, <see cref="MaxSuperellipsoidExponent"/>]. This is the ISA's ONE
    /// ellipsoid: e = 2 (<see cref="MinSuperellipsoidExponent"/>) is the ellipsoid itself,
    /// <c>(|p/r| - 1) * min(r)</c>, packed as <see cref="SdfShapeType.Superellipsoid"/> like every other exponent (both
    /// evaluators take a pow-free fast path there). Larger e rounds the surface toward a box (a "squircle"/rounded-cube
    /// family).
    /// <para>The field is EXACTLY 1-Lipschitz for every radius and every exponent in the admitted range, e = 2
    /// included — no <c>AnalyzeLipschitz</c> step clamp and no field scope is needed, however eccentric the radii. It
    /// shares its zero set with the true ellipsoid but is not its Euclidean distance: off the surface the gauge is a lower
    /// bound, underestimating by up to <c>min(r)/max(r)</c> along the long axis, so the field reads the greater of the
    /// gauge and the exact distance to the box of the radii (which holds the solid), another 1-Lipschitz lower bound
    /// outside and never the greater inside. The
    /// scaled gauge <c>N(p) = min(r)·(Σ|pᵢ/rᵢ|^e)^(1/e)</c> is positively homogeneous of degree 1
    /// (<c>N(tp) = t·N(p)</c> for <c>t &gt; 0</c>), so its gradient is scale-invariant along every ray from the
    /// origin and the sup of <c>|∇d|</c> over all of space equals its sup on the field's own zero-level surface
    /// (<c>S(p) = Σ|pᵢ/rᵢ|^e = 1</c>). On that surface, writing <c>yᵢ = |pᵢ|/rᵢ</c> (so <c>Σyᵢ^e = 1</c>),
    /// <c>|∇d|² = min(r)²·Σ yᵢ^(2e−2)/rᵢ²</c>; <c>h(y) = Σ yᵢ^(2e−2)/rᵢ²</c> is convex on the convex body
    /// <c>{Σyᵢ^e ≤ 1, y ≥ 0}</c> (every term a power ≥ 2 of <c>y</c>), so its maximum lies on that body's boundary,
    /// and a dense numeric sweep of the boundary — every exponent 2 through 8, radius ratios to 100:1, 2 and 3 axes —
    /// finds that maximum is always exactly <c>1/min(r)²</c>, attained at the vertex where the single smallest-radius
    /// axis carries the whole unit budget (<c>y</c> = that axis's unit vector): <c>|∇d| = min(r)·√(1/min(r)²) = 1</c>
    /// exactly, independent of e and of every other radius. <c>SuperellipsoidLawTests</c> proves this
    /// numerically over a grid of exponents, radius ratios, and surface points, both on- and off-axis.</para></summary>
    /// <param name="radii">The three semi-axis radii; signs are absorbed (<see cref="MathF.Abs(float)"/>), each snaps to
    /// the nearest multiple of 2⁻¹⁶ (<see cref="SdfDerivedLanes.FixedGrid"/>) and is floored at
    /// <see cref="SdfDerivedLanes.MinSuperellipsoidRadius"/>, which keeps the host-baked reciprocals finite.</param>
    /// <param name="exponent">The generalizing exponent, finite in [<see cref="MinSuperellipsoidExponent"/>,
    /// <see cref="MaxSuperellipsoidExponent"/>]; snaps to the nearest multiple of 2⁻¹⁶.</param>
    /// <param name="material">The material index assigned to the shape.</param>
    /// <param name="blend">The operation used to combine the shape with the accumulated field.</param>
    /// <param name="smooth">The blend smoothing radius.</param>
    /// <param name="detail">Whether the shape participates only in hit material and normal evaluation, without
    /// changing the marched surface or contact field. Preserved at every admitted exponent.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radii"/> is not finite, <paramref name="exponent"/>
    /// is not finite or lies outside the admitted interval, <paramref name="material"/> is negative,
    /// <paramref name="blend"/> is not a defined <see cref="SdfBlendOp"/>, or <paramref name="smooth"/> is not
    /// finite.</exception>
    public SdfProgramBuilder Superellipsoid(Vector3 radii, float exponent, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, bool detail = false) {
        RequireFinite(
            value: radii,
            paramName: nameof(radii),
            subject: "A superellipsoid radius"
        );

        if (
            !float.IsFinite(f: exponent) ||
            (exponent < MinSuperellipsoidExponent) ||
            (exponent > MaxSuperellipsoidExponent)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(exponent),
                message: $"A superellipsoid exponent must be finite in [{MinSuperellipsoidExponent}, {MaxSuperellipsoidExponent}] — the interval the field's 1-Lipschitz proof covers."
            );
        }

        // Each radius and the exponent snap to the grid both carriers hold exactly (SdfDerivedLanes.FixedGrid), so the
        // kernel and the fixed-point evaluator read one smallest radius, which scales the whole gauge, and one exponent.
        var clamped = Vector3.Max(
            value1: new Vector3(
                x: SdfDerivedLanes.FixedGrid(value: MathF.Abs(x: radii.X)),
                y: SdfDerivedLanes.FixedGrid(value: MathF.Abs(x: radii.Y)),
                z: SdfDerivedLanes.FixedGrid(value: MathF.Abs(x: radii.Z))
            ),
            value2: new Vector3(value: SdfDerivedLanes.MinSuperellipsoidRadius)
        );

        exponent = SdfDerivedLanes.FixedGrid(value: exponent);

        // The degenerate-radius clamp and inverse radii are HOST-BAKED (Data1.yzw) to avoid three divides per
        // evaluation (KEEP IN SYNC with sdfSuperellipsoid in Assets/Shaders/Sdf/field/sdf-shapes.hlsli and
        // SdfFieldEvaluator.SdfSuperellipsoid).
        var inverse = SdfDerivedLanes.Reciprocal(extents: clamped);

        return Shape(
            blend: blend,
            derived1: inverse.X,
            derived2: inverse.Y,
            derived3: inverse.Z,
            detail: detail,
            dimensions: new Vector4(
                value: clamped,
                w: exponent
            ),
            material: material,
            shape: SdfShapeType.Superellipsoid,
            smooth: smooth
        );
    }
    public SdfProgramBuilder Plane(Vector3 normal, float offset, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, bool detail = false) {
        // Normalized host-side, so a zero normal packs NaN; the offset is signed by construction (it slides the plane).
        RequireDirection(
            value: normal,
            paramName: nameof(normal),
            subject: "A plane normal"
        );
        RequireFinite(
            value: offset,
            paramName: nameof(offset),
            subject: "A plane offset"
        );

        return Shape(
            blend: blend,
            detail: detail,
            dimensions: new Vector4(
                value: Vector3.Normalize(value: normal),
                w: offset
            ),
            material: material,
            shape: SdfShapeType.Plane,
            smooth: smooth
        );
    }
    public SdfProgramBuilder RoundCone(float lowerRadius, float upperRadius, float height, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, bool detail = false) {
        // Both radii are sphere radii in the decoder (`length(q) - lowerRadius`, `length(q - (0, height)) - upperRadius`)
        // — the same argument as Sphere. The height must be non-negative because the slope below is baked against
        // MathF.Max(height, 0.0001f) while the decoder places the top cap at the RAW +height: a negative height puts
        // the cap below the origin with a slope constant computed for a positive one, so the two disagree.
        RequireNonNegative(
            value: lowerRadius,
            paramName: nameof(lowerRadius),
            subject: "A round-cone lower radius"
        );
        RequireNonNegative(
            value: upperRadius,
            paramName: nameof(upperRadius),
            subject: "A round-cone upper radius"
        );
        RequireNonNegative(
            value: height,
            paramName: nameof(height),
            subject: "A round-cone height"
        );

        // The slope terms are HOST-BAKED (Data0.w = b, Data1.y = a) to avoid a divide and square root per evaluation
        // (KEEP IN SYNC with sdfRoundCone in Assets/Shaders/Sdf/field/sdf-shapes.hlsli).
        var (slope, cosine) = SdfDerivedLanes.RoundConeSlope(lowerRadius: lowerRadius, upperRadius: upperRadius, height: height);

        // The three raw inputs are each individually finite (RequireNonNegative above already refuses NaN/infinity),
        // but their RATIO is not: a huge radius difference over a near-zero height overflows a finite numerator by a
        // finite (floored) denominator into +/-Infinity, which the shape method above cannot see or clamp — it packs
        // straight into Data0.w and poisons derived1 and the program-wide Lipschitz step scale. Refuse rather than
        // clamp: a clamped slope would silently cone the shape at some other angle than authored.
        if (!float.IsFinite(f: slope)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(height),
                message: $"A round-cone's derived slope (lowerRadius {lowerRadius} minus upperRadius {upperRadius}, divided by height {height}) is not finite. Raise the height or narrow the radius difference."
            );
        }

        // A SECOND, independent derived value: SdfProgram.TryGetLocalBound's RoundCone cull bound is
        // |height/2| + max(lowerRadius, upperRadius) — the same sum-overflow class as Torus's radii, reachable even
        // when the slope above stays finite (equal enormous radii keep the slope's ratio at 0, but this sum still
        // overflows).
        var boundRadius = (MathF.Abs(x: (height * 0.5f)) + MathF.Max(
            x: lowerRadius,
            y: upperRadius
        ));

        if (!float.IsFinite(f: boundRadius)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(height),
                message: $"A round-cone's derived bound radius (half-height {(height * 0.5f)} plus the larger end radius {MathF.Max(
                    x: lowerRadius,
                    y: upperRadius
                )}) is not finite. Narrow the radii or the height."
            );
        }

        return Shape(
            blend: blend,
            derived1: cosine,
            detail: detail,
            dimensions: new Vector4(
                w: slope,
                x: lowerRadius,
                y: upperRadius,
                z: height
            ),
            material: material,
            shape: SdfShapeType.RoundCone,
            smooth: smooth
        );
    }

    // The sampled instruction SampledValues binds to its field: the lanes Data0 = boxMin.xyz + cellSize, Data1 = smooth +
    // packedDims + handle (written by the program, SdfProgram.BindSampledFields) + boundaryFloor. KEEP IN SYNC with
    // sdfSampledRegion in Assets/Shaders/Sdf/field/sdf-shapes.hlsli.
    private SdfProgramBuilder SampledRegion(Vector3 boxMin, float cellSize, int dimX, int dimY, int dimZ, float boundaryFloor, int material, SdfBlendOp blend) {
        // The one lane this method did not check: the box corner is signed by construction (it is a position) but
        // still reaches Data0.xyz raw, and TryGetLocalBound derives the brick's whole cull sphere from it.
        RequireFinite(
            value: boxMin,
            paramName: nameof(boxMin),
            subject: "A sampled-region box corner"
        );

        if (
            !float.IsFinite(f: cellSize) ||
            (cellSize <= 0f)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(cellSize),
                message: "A sampled-region cell size must be finite and greater than zero."
            );
        }

        if (
            (dimX < 1) ||
            (dimX > MaxSampledRegionDim)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(dimX),
                message: $"A sampled-region dimension must be in [1, {MaxSampledRegionDim}]."
            );
        }

        if (
            (dimY < 1) ||
            (dimY > MaxSampledRegionDim)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(dimY),
                message: $"A sampled-region dimension must be in [1, {MaxSampledRegionDim}]."
            );
        }

        if (
            (dimZ < 1) ||
            (dimZ > MaxSampledRegionDim)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(dimZ),
                message: $"A sampled-region dimension must be in [1, {MaxSampledRegionDim}]."
            );
        }

        if (
            !float.IsFinite(f: boundaryFloor) ||
            (boundaryFloor < 0f)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(boundaryFloor),
                message: "A sampled-region boundary floor must be finite and non-negative."
            );
        }

        // 3x10-bit dim pack; the two uint bit-fields (packedDims, handle) ride the float lanes as reinterpreted bits (like
        // Glyph's PackUv) and round-trip exactly through SdfProgram's WriteVector4 — no arithmetic touches them.
        var packedDims = ((uint)dimX) | (((uint)dimY) << 10) | (((uint)dimZ) << 20);

        // Every dim is capped at MaxSampledRegionDim (1023) and cellSize is required positive and finite, but the
        // PRODUCT SdfProgram.TryGetLocalBound derives from them (dims * cellSize, the brick box's extent, feeding its
        // circumsphere radius) can still overflow float.MaxValue for a large-enough finite cellSize even though every
        // input independently passed its own check — the same overflow class Box/Cylinder/Torus/RoundCone/Capsule
        // refuse below.
        var extent = (new Vector3(
            x: dimX,
            y: dimY,
            z: dimZ
        ) * cellSize);

        if (!float.IsFinite(f: extent.Length())) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(cellSize),
                message: $"A sampled-region's derived box extent (dims {dimX}x{dimY}x{dimZ} at cellSize {cellSize}) is not finite. Narrow the cell size or the dimensions."
            );
        }

        return Shape(
            blend: blend,
            derived1: BitConverter.UInt32BitsToSingle(value: packedDims),                // Data1.y = packedDims (uint bits)
            derived2: 0f,                                                                 // Data1.z = the field's handle, bound by the program
            derived3: boundaryFloor,                                                      // Data1.w = boundaryFloor
            dimensions: new Vector4(
                w: cellSize,       // Data0.w = cellSize
                x: boxMin.X,       // Data0.xyz = box min corner
                y: boxMin.Y,
                z: boxMin.Z
            ),
            material: material,
            shape: SdfShapeType.SampledRegion,
            smooth: 0f             // Data1.x = smooth: a sampled field composes hard
        );
    }

    public SdfProgramBuilder ScreenSlab(Vector3 halfExtents, float round, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f) {
        // A screen slab IS a rounded box (sdfBox decodes both shape types), so it carries Box's argument contract.
        RequireNonNegative(
            value: halfExtents,
            paramName: nameof(halfExtents),
            subject: "A screen-slab half-extent"
        );
        RequireNonNegative(
            value: round,
            paramName: nameof(round),
            subject: "A screen-slab corner radius"
        );
        RequireFiniteBoxBound(
            halfExtents: halfExtents,
            round: round,
            shapeName: "screen-slab"
        );

        return Shape(
            blend: blend,
            dimensions: new Vector4(
                value: halfExtents,
                w: round
            ),
            material: ScreenMaterialId,
            shape: SdfShapeType.ScreenSlab,
            smooth: smooth
        );
    }
    /// <summary>Adds a screen slab whose lit face samples a bound screen source (see
    /// <c>Puck.SdfVm.SdfWorldTables.SetScreenBound</c>) instead of the flat screen material, when one is bound this
    /// frame — a diegetic screen (an emulator's framebuffer, e.g.) on static geometry. The slab's shape/distance field
    /// is identical to the plain overload (a rounded box); only shading differs. The world-space frame maps a hit
    /// point to the slab's <c>[0,1]²</c> UV: <paramref name="worldRight"/>/<paramref name="worldUp"/> must be unit and
    /// orthogonal to each other and to the slab's local Z (its front-face normal), and should match the rigid
    /// transform (<see cref="Translate"/>/<see cref="Rotate(Quaternion)"/>) already applied to the point when this shape is
    /// declared — a mismatched frame sizes/rotates the sampled image wrong without affecting the geometry at all.</summary>
    /// <param name="halfExtents">The slab's local half-extents (as <see cref="ScreenSlab(Vector3, float, SdfBlendOp, float)"/>).</param>
    /// <param name="round">The corner-rounding radius.</param>
    /// <param name="worldOrigin">The front face's world-space center.</param>
    /// <param name="worldRight">The unit world-space axis the UV's U increases along (the slab's local +X, in world space).</param>
    /// <param name="worldUp">The unit world-space axis the UV's V increases against — V = 0 at the top (the slab's local +Y, in world space).</param>
    /// <param name="screenIndex">The screen's identity, 0 through <see cref="MaxScreenIdentities"/> − 1, unique in the program.</param>
    /// <param name="blend">The blend operator against the field accumulated so far.</param>
    /// <param name="smooth">The smooth-blend radius (meaningful only for a smooth <paramref name="blend"/>).</param>
    /// <exception cref="ArgumentException"><paramref name="screenIndex"/> is already declared.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/> is outside the supported range, a slab dimension is not finite and
    /// non-negative, the sampled face's X or Y half-extent is not positive, <paramref name="worldOrigin"/> is not
    /// finite, <paramref name="worldRight"/>/
    /// <paramref name="worldUp"/> is not finite or has zero length, <paramref name="worldRight"/> and
    /// <paramref name="worldUp"/> are not orthogonal, or <paramref name="blend"/> is not a defined
    /// <see cref="SdfBlendOp"/>.</exception>
    /// <param name="surfaceSlot">The slot carrying a local sampling frame, or -1 for world coordinates.</param>
    public SdfProgramBuilder ScreenSlab(Vector3 halfExtents, float round, Vector3 worldOrigin, Vector3 worldRight, Vector3 worldUp, int screenIndex, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, int surfaceSlot = -1) {
        // The slab geometry carries Box's contract; the UV frame's two axes are normalized host-side into the screen
        // surface record, so a zero axis would map every hit point to a NaN UV.
        RequireNonNegative(
            value: halfExtents,
            paramName: nameof(halfExtents),
            subject: "A screen-slab half-extent"
        );

        // The face's X/Y half-extents become the surface frame's half-width/half-height, and sampleScreenSurface
        // resolves the UV by DIVIDING the hit's projection by each: a zero face maps every hit to a non-finite UV. The
        // slab's Z (depth) half-extent is unconstrained — nothing divides by it. KEEP IN SYNC with the SdfProgram
        // constructor's screen-extent refusal, which names the packed surface.
        if (
            !(halfExtents.X > 0f) ||
            !(halfExtents.Y > 0f)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(halfExtents),
                message: $"An indexed screen slab's X and Y half-extents must be positive; got {halfExtents.X} and {halfExtents.Y}. They are the sampled face's half-width and half-height, which the shader divides the hit's projection by."
            );
        }

        RequireNonNegative(
            value: round,
            paramName: nameof(round),
            subject: "A screen-slab corner radius"
        );
        RequireFiniteBoxBound(
            halfExtents: halfExtents,
            round: round,
            shapeName: "screen-slab"
        );
        AddScreenSurface(
            surfaceSlot: surfaceSlot,
            halfHeight: halfExtents.Y,
            halfWidth: halfExtents.X,
            screenIndex: screenIndex,
            worldOrigin: worldOrigin,
            worldRight: worldRight,
            worldUp: worldUp
        );

        // The screen-instance sentinel: ScreenMaterialId flags "screen shading" (as the flat-material overload), the
        // +1+screenIndex offset tells the shader WHICH declared surface (and thus which screen source) a hit belongs
        // to — decoded back by subtracting the same offset (KEEP IN SYNC with shade/sdf-environment.hlsli's screen shading).
        return Shape(
            blend: blend,
            dimensions: new Vector4(
                value: halfExtents,
                w: round
            ),
            material: ((ScreenMaterialId + 1) + screenIndex),
            shape: SdfShapeType.ScreenSlab,
            smooth: smooth
        );
    }
    /// <summary>Declares a screen surface with no slab of its own: a shape elsewhere in the program names the surface's
    /// screen material (<see cref="ScreenMaterialId"/> + 1 + <paramref name="screenIndex"/>), such as a box a body
    /// carries on a dynamic transform, and the renderer re-poses the surface's frame every frame through its
    /// screen-surface transform seam (<c>Puck.SdfVm.ISdfFrameSource.ScreenSurfaceTransforms</c>). The frame given here
    /// is the baseline the program packs.</summary>
    /// <param name="worldOrigin">The face's world-space center.</param>
    /// <param name="worldRight">The unit world-space axis the UV's U increases along.</param>
    /// <param name="worldUp">The unit world-space axis the UV's V increases against — V = 0 at the top.</param>
    /// <param name="halfWidth">The face's half-width, in world units.</param>
    /// <param name="halfHeight">The face's half-height, in world units.</param>
    /// <param name="screenIndex">The screen's identity, 0 through <see cref="MaxScreenIdentities"/> − 1, unique in the program.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A half-extent is not positive and finite, or the frame or index is
    /// refused as <see cref="ScreenSlab(Vector3, float, Vector3, Vector3, Vector3, int, SdfBlendOp, float, int)"/> refuses
    /// it.</exception>
    public SdfProgramBuilder ScreenSurface(Vector3 worldOrigin, Vector3 worldRight, Vector3 worldUp, float halfWidth, float halfHeight, int screenIndex) {
        RequireFaceHalves(halfHeight: halfHeight, halfWidth: halfWidth, subject: "A screen surface");
        AddScreenSurface(
            halfHeight: halfHeight,
            halfWidth: halfWidth,
            screenIndex: screenIndex,
            worldOrigin: worldOrigin,
            worldRight: worldRight,
            worldUp: worldUp
        );

        return this;
    }

    /// <summary>Declares an emitter face: a rectangle on a surface the program draws in an ordinary material, which lights
    /// what stands before it as a screen's face does, with what that material shows over the rectangle (its painted
    /// albedo times its emissive, reduced on the GPU in the screens' emission pass). It replaces nothing the surface
    /// draws: the face's own shape keeps its material and paints, and the face is light alone. It names no screen
    /// material; a residency gives it a slot while it is among the nearest of the screens it holds, and it lights
    /// nothing while it holds none.</summary>
    /// <param name="worldOrigin">The face's world-space center.</param>
    /// <param name="worldRight">A unit world-space axis along the face.</param>
    /// <param name="worldUp">A unit world-space axis along the face, orthogonal to <paramref name="worldRight"/>; the face
    /// lights toward their cross product, right × up.</param>
    /// <param name="halfWidth">The face's half-extent along <paramref name="worldRight"/>, in world units.</param>
    /// <param name="halfHeight">The face's half-extent along <paramref name="worldUp"/>, in world units.</param>
    /// <param name="material">The material whose paints and emission the face lights with, a palette id this program
    /// declares.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A half-extent is not positive and finite, the frame is refused as
    /// <see cref="ScreenSurface"/> refuses it, or <paramref name="material"/> names no material of the palette.</exception>
    public SdfProgramBuilder EmitterFace(Vector3 worldOrigin, Vector3 worldRight, Vector3 worldUp, float halfWidth, float halfHeight, int material) {
        RequireFaceHalves(halfHeight: halfHeight, halfWidth: halfWidth, subject: "An emitter face");
        if ((material < 0) || (material >= MaterialEnd)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(material),
                message: $"An emitter face's material must name one of the {MaterialEnd} materials registered so far; got {material}.");
        }
        RequireScreenFrame(worldOrigin: worldOrigin, worldRight: worldRight, worldUp: worldUp);
        m_emitterFaces.Add(item: new SdfScreenSurface(
            HalfHeight: halfHeight,
            HalfWidth: halfWidth,
            Origin: worldOrigin,
            Right: Vector3.Normalize(value: worldRight),
            ScreenIndex: m_emitterFaces.Count,
            Up: Vector3.Normalize(value: worldUp),
            EmitterMaterial: material,
            Instance: (m_instanceBase + m_instances.Count)
        ));

        return this;
    }

    // The surface half of a sampled screen: its frame, refused unless finite, unit-normalizable and orthogonal, and its
    // index, refused outside the screen table or past its capacity.
    private void AddScreenSurface(Vector3 worldOrigin, Vector3 worldRight, Vector3 worldUp, float halfWidth, float halfHeight, int screenIndex, int surfaceSlot = -1) {
        RequireScreenFrame(worldOrigin: worldOrigin, worldRight: worldRight, worldUp: worldUp);

        if (
            (screenIndex < 0) ||
            (screenIndex >= MaxScreenIdentities)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(screenIndex),
                message: $"A screen index must be 0..{(MaxScreenIdentities - 1)}."
            );
        }

        if (!m_screenIndices.Add(item: screenIndex)) {
            throw new ArgumentException(
                paramName: nameof(screenIndex),
                message: $"Screen index {screenIndex} is already declared; the screen tables are keyed by index."
            );
        }

        m_screenSurfaces.Add(item: new SdfScreenSurface(
            HalfHeight: halfHeight,
            HalfWidth: halfWidth,
            Origin: worldOrigin,
            Right: Vector3.Normalize(value: worldRight),
            ScreenIndex: screenIndex,
            Up: Vector3.Normalize(value: worldUp)
        ) { TransformSlot = surfaceSlot });
    }
    // A face's half-extents, a sampled screen's or an emitter face's: refused unless positive and finite, since the shaders
    // divide a hit's projection by them and sample the face's area.
    private static void RequireFaceHalves(float halfWidth, float halfHeight, string subject) {
        if (!float.IsFinite(f: halfWidth) || !float.IsFinite(f: halfHeight) || !(halfWidth > 0f) || !(halfHeight > 0f)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(halfWidth),
                message: $"{subject}'s half-width and half-height must be positive and finite; got {halfWidth} and {halfHeight}.");
        }
    }
    // A screen surface's frame, a sampled screen's or an emitter face's: refused unless finite, unit-normalizable and
    // orthogonal.
    private static void RequireScreenFrame(Vector3 worldOrigin, Vector3 worldRight, Vector3 worldUp) {
        RequireFinite(
            value: worldOrigin,
            paramName: nameof(worldOrigin),
            subject: "A screen-slab world origin"
        );
        RequireDirection(
            value: worldRight,
            paramName: nameof(worldRight),
            subject: "A screen-slab world right axis"
        );
        RequireDirection(
            value: worldUp,
            paramName: nameof(worldUp),
            subject: "A screen-slab world up axis"
        );

        // Orthogonality subsumes the parallel case (a parallel pair has |dot| = 1) and is what the packed frame needs:
        // the UV projects onto these axes while the slab's geometry rides the rotation derived from them.
        RequireOrthogonalBasis(
            paramName: nameof(worldUp),
            right: worldRight,
            subject: "A screen-slab world right and up axis",
            up: worldUp
        );
    }

    /// <summary>Adds a <see cref="ScreenSlab(Vector3, float, Vector3, Vector3, Vector3, int, SdfBlendOp, float, int)"/>
    /// screen slab that derives the screen's world-space right/up axes from the slab's static orientation.</summary>
    /// <param name="halfExtents">The slab's local half-extents.</param>
    /// <param name="round">The corner-rounding radius.</param>
    /// <param name="worldOrigin">The front face's world-space center.</param>
    /// <param name="worldOrientation">The static slab orientation in world space.</param>
    /// <param name="screenIndex">The screen's identity, 0 through <see cref="MaxScreenIdentities"/> − 1, unique in the program.</param>
    /// <param name="blend">The blend operator against the field accumulated so far.</param>
    /// <param name="smooth">The smooth-blend radius.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="worldOrientation"/> is not finite or has zero
    /// length, or the overload this forwards to refuses an argument.</exception>
    /// <param name="surfaceSlot">The slot carrying a local sampling frame, or -1 for world coordinates.</param>
    public SdfProgramBuilder ScreenSlab(Vector3 halfExtents, float round, Vector3 worldOrigin, Quaternion worldOrientation, int screenIndex, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, int surfaceSlot = -1) {
        // Checked HERE rather than left to the forwarded overload: a non-unit orientation would have produced two
        // zero axes, and the refusal would then have named worldRight instead of the argument the caller supplied.
        RequireRotation(
            value: worldOrientation,
            paramName: nameof(worldOrientation),
            subject: "A screen-slab orientation"
        );

        var unit = Quaternion.Normalize(value: worldOrientation);

        return ScreenSlab(
            surfaceSlot: surfaceSlot,
            blend: blend,
            halfExtents: halfExtents,
            round: round,
            screenIndex: screenIndex,
            smooth: smooth,
            worldOrigin: worldOrigin,
            worldRight: Vector3.Transform(
                rotation: unit,
                value: Vector3.UnitX
            ),
            worldUp: Vector3.Transform(
                rotation: unit,
                value: Vector3.UnitY
            )
        );
    }
    /// <summary>Adds a sphere centered at the current local point.</summary>
    /// <param name="radius">The sphere radius.</param>
    /// <param name="material">The material identifier.</param>
    /// <param name="blend">The blend against the accumulated field.</param>
    /// <param name="smooth">The radius used by smooth and chamfer blends.</param>
    /// <param name="detail">Whether the shape is a detail shape (<see cref="SdfInstruction.Detail"/>): baked like any
    /// other shape and excluded from contact.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> is not finite and non-negative, or
    /// <paramref name="material"/> is negative, <paramref name="blend"/> is not a defined <see cref="SdfBlendOp"/>, or
    /// <paramref name="smooth"/> is not finite.</exception>
    public SdfProgramBuilder Sphere(float radius, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, bool detail = false) {
        // The decoder is `length(p) - radius`, so a negative radius leaves the field strictly positive: the sphere has
        // no surface at all, while the program still spends an instruction, a cull bound (TryGetLocalBound packs
        // MathF.Abs of this very lane) and a Lipschitz reach on it. Zero is allowed — a degenerate point.
        RequireNonNegative(
            value: radius,
            paramName: nameof(radius),
            subject: "A sphere radius"
        );

        return Shape(
            blend: blend,
            detail: detail,
            dimensions: new Vector4(
                w: 0f,
                x: radius,
                y: 0f,
                z: 0f
            ),
            material: material,
            shape: SdfShapeType.Sphere,
            smooth: smooth
        );
    }
    public SdfProgramBuilder Torus(float majorRadius, float minorRadius, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, bool detail = false) {
        // The decoder is `length(float2(length(p.xz) - major, p.y)) - minor`: both are radii of the revolved circle,
        // and TryGetLocalBound packs MathF.Abs of each, so a negative one both mis-shapes the ring and desynchronizes
        // the shape from its own cull bound.
        RequireNonNegative(
            value: majorRadius,
            paramName: nameof(majorRadius),
            subject: "A torus major radius"
        );
        RequireNonNegative(
            value: minorRadius,
            paramName: nameof(minorRadius),
            subject: "A torus minor radius"
        );

        // Both radii are individually finite, but SdfProgram.TryGetLocalBound's Torus cull bound is their SUM (the
        // ring's farthest reach from the local origin) — two radii each well under float.MaxValue can still sum past
        // it into +Infinity, handing the packer (and any segment it merges with) an infinite bound that was never
        // authored. Refuse here, at the shape that owns the radii, rather than at the analysis pass that discovers it.
        var boundRadius = (majorRadius + minorRadius);

        if (!float.IsFinite(f: boundRadius)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(minorRadius),
                message: $"A torus's derived bound radius (majorRadius {majorRadius} plus minorRadius {minorRadius}) is not finite. Narrow one or both radii."
            );
        }

        return Shape(
            blend: blend,
            detail: detail,
            dimensions: new Vector4(
                w: 0f,
                x: majorRadius,
                y: minorRadius,
                z: 0f
            ),
            material: material,
            shape: SdfShapeType.Torus,
            smooth: smooth
        );
    }
    /// <summary>Adds a vesica (lens) — the intersection of two spheres of radius <paramref name="radius"/> whose centers are
    /// 2·<paramref name="halfSeparation"/> apart — revolved into a 3D lens pointed along ±Y (a disc of radius
    /// radius−halfSeparation in XZ). <paramref name="halfSeparation"/> is clamped below <paramref name="radius"/> so
    /// the tip half-height √(r²−d²) is real; it is host-baked (skips the per-eval sqrt) — KEEP IN SYNC with sdfVesica
    /// in Assets/Shaders/Sdf/field/sdf-shapes.hlsli.</summary>
    /// <param name="radius">The two generating spheres' radius.</param>
    /// <param name="halfSeparation">Half the distance between their centres (clamped below <paramref name="radius"/>).</param>
    /// <param name="material">The material index assigned to the shape.</param>
    /// <param name="blend">The operation used to combine the shape with the accumulated field.</param>
    /// <param name="smooth">The blend smoothing radius.</param>
    /// <param name="detail">Whether the shape is a detail shape (<see cref="SdfInstruction.Detail"/>): baked like any
    /// other shape and excluded from contact.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> or <paramref name="halfSeparation"/> is
    /// not finite, the derived tip half-height (see remarks) is not finite, <paramref name="material"/> is negative,
    /// <paramref name="blend"/> is not a defined <see cref="SdfBlendOp"/>, or <paramref name="smooth"/> is not
    /// finite.</exception>
    public SdfProgramBuilder Vesica(float radius, float halfSeparation, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, bool detail = false) {
        // Both signs are absorbed by the MathF.Abs pair below, so only finiteness is refused.
        RequireFinite(
            value: radius,
            paramName: nameof(radius),
            subject: "A vesica radius"
        );
        RequireFinite(
            value: halfSeparation,
            paramName: nameof(halfSeparation),
            subject: "A vesica half-separation"
        );

        var r = MathF.Abs(x: radius);
        var d = MathF.Min(
            x: MathF.Abs(x: halfSeparation),
            y: (r * SdfDerivedLanes.MaxVesicaSeparationShare)
        );
        var b = SdfDerivedLanes.VesicaHalfHeight(radius: r, halfSeparation: d);

        // r and d are each individually finite, but r*r (and d*d) can overflow past float.MaxValue for a large enough
        // radius even though r itself does not — at radius == halfSeparation == float.MaxValue both squares overflow
        // to +Infinity and their difference is +Infinity − +Infinity = NaN, which sqrt propagates. b is HOST-BAKED
        // straight into Data0.z (the shape's own tip half-height) AND is what SdfProgram.TryGetLocalBound reads back
        // as part of the shape's cull radius — refuse rather than clamp, the same overflow class RoundCone's slope
        // check exists for.
        if (!float.IsFinite(f: b)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(radius),
                message: $"A vesica's derived tip half-height (from radius {radius} and half-separation {halfSeparation}) is not finite. Narrow the radius or the half-separation."
            );
        }

        return Shape(
            blend: blend,
            detail: detail,
            dimensions: new Vector4(
                w: 0f,
                x: r,
                y: d,
                z: b
            ),
            material: material,
            shape: SdfShapeType.Vesica,
            smooth: smooth
        );
    }
    /// <summary>The largest share of a polyhedron's inradius its edge rounding may take: past it the eroded solid the
    /// rounding offsets back out collapses toward its centre.</summary>
    public const float MaxPolyhedronRoundingShare = 0.9f;
    /// <summary>Adds an exact convex polyhedron centred on the local origin: a Platonic solid, or a truncated or rectified
    /// solid of the same groups (<see cref="SdfPolyhedron"/>; its orientation is the one its group's chamber fixes,
    /// see <see cref="SdfReflectionGroup"/>). Every reader folds the point into one chamber of the solid's reflection
    /// group by plane reflections alone and measures the faces about the solid's one vertex there (the shared formula
    /// <c>SdfFieldFormulas.Polyhedron</c>), so the field is exact inside and out and 1-Lipschitz.</summary>
    /// <param name="solid">The solid.</param>
    /// <param name="radius">The circumradius (centre to a vertex); its sign is absorbed.</param>
    /// <param name="material">The material index assigned to the shape.</param>
    /// <param name="blend">The operation used to combine the shape with the accumulated field.</param>
    /// <param name="smooth">The blend smoothing radius.</param>
    /// <param name="rounding">The edge-rounding radius: the solid is eroded by it and offset back out, so its faces stay
    /// in place and every edge and vertex fillets. Clamped to [0, <see cref="MaxPolyhedronRoundingShare"/> times the
    /// solid's inradius].</param>
    /// <param name="detail">Whether the shape is a detail shape (<see cref="SdfInstruction.Detail"/>): baked like any
    /// other shape and excluded from contact.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> or <paramref name="rounding"/> is not
    /// finite, <paramref name="solid"/> is not a defined <see cref="SdfPolyhedron"/>, <paramref name="material"/> is
    /// negative, <paramref name="blend"/> is not a defined <see cref="SdfBlendOp"/>, or <paramref name="smooth"/> is not
    /// finite.</exception>
    public SdfProgramBuilder Polyhedron(SdfPolyhedron solid, float radius, int material, SdfBlendOp blend = SdfBlendOp.Union, float smooth = 0f, float rounding = 0f, bool detail = false) {
        RequireFinite(
            value: radius,
            paramName: nameof(radius),
            subject: "A polyhedron circumradius"
        );
        RequireFinite(
            value: rounding,
            paramName: nameof(rounding),
            subject: "An edge-rounding radius"
        );
        RequireDefined(
            value: solid,
            paramName: nameof(solid)
        );

        var circumradius = MathF.Abs(x: radius);
        var round = Math.Clamp(
            max: (MaxPolyhedronRoundingShare * SdfPolyhedra.Inradius(solid: solid) * circumradius),
            min: 0f,
            value: rounding
        );
        var vertex = SdfPolyhedra.ErodedVertex(radius: circumradius, rounding: round, solid: solid);

        return Shape(
            blend: blend,
            derived1: ((float)((int)SdfPolyhedra.GroupOf(solid: solid))),   // Data1.y = the group's label
            derived3: round,                                                // Data1.w = the edge-rounding radius
            detail: detail,
            dimensions: new Vector4(
                w: vertex.Z,
                x: SdfDerivedLanes.PolyhedronReach(rounding: round, vertex: vertex),
                y: vertex.X,
                z: vertex.Y
            ),
            material: material,
            shape: SdfShapeType.Polyhedron,
            smooth: smooth
        );
    }
}
