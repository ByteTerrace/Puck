using Puck.Maths;

namespace Puck.SignedDistance.Queries;

/// <summary>Deterministic Q48.16 <see cref="IFieldEvaluator"/> and certified <see cref="IFieldBounds"/> provider for
/// solid <see cref="SdfOp.CellJitter"/> shapes whose copy count exceeds rigid expansion (large limits or unbounded
/// lattices). Evaluates the hashed copies of the block of cells around each query point that every copy able to touch
/// the nearest cell falls in, so collision matches the rendered copies cell for cell, and clamps the answer by the
/// distance to any copy beyond the block, so a distance far from the copies stays a certified lower bound.</summary>
public sealed class SdfJitterContactField : IFieldEvaluator, IFieldBounds {
    private static readonly FixedQ4816 DefaultGradientEpsilon = FixedQ4816.FromDouble(value: 0.01);
    private static readonly FixedQ4816 Half = FixedQ4816.FromRawBits(value: (FixedQ4816.One.Value >> 1));
    private static readonly FixedQ4816 Two = FixedQ4816.FromInteger(value: 2L);
    private static readonly FixedQ4816 LinearSlack = FixedQ4816.FromRawBits(value: 8L);
    // sqrt(3) / 2 rounded up, so a reach built on it never falls short.
    private static readonly FixedQ4816 HalfRootThree = FixedQ4816.FromRawBits(value: 56756L);
    // The widest block a query evaluates, in cells either side of the nearest: a copy that reaches further than this is
    // answered over the block alone, and its distance is no longer certified beyond it.
    private const long MaxBlock = 4L;

    private readonly SdfFieldEvaluator m_inner;
    private readonly FixedVector3 m_stampOrigin;
    private readonly FixedQuaternion m_stampRotation;
    private readonly FixedQ4816 m_stampScale;
    private readonly FixedVector3? m_reflectionNormal;
    private readonly SdfRigidFrame m_outerFrame;
    private readonly FixedVector3 m_jitterOrigin;
    private readonly FixedVector3 m_spacing;
    private readonly FixedVector3 m_inverseSpacing;
    private readonly FixedQ4816 m_amount;
    private readonly uint m_seed;
    private readonly FixedQ4816 m_tumble;
    private readonly SdfNoiseFlavor m_flavor;
    private readonly bool m_hasLimit;
    private readonly int m_limitX;
    private readonly int m_limitY;
    private readonly int m_limitZ;
    private readonly FixedVector3 m_innerLocalCenter;
    private readonly FixedQ4816 m_innerLocalRadius;
    private readonly int m_materialId;
    private readonly bool m_canPruneBySphere;
    // How far, in jitter space, any copy's surface reaches from its cell's centre: its largest jitter offset plus the
    // shape's extent about the copy's centre. The block of cells a query evaluates reaches m_block cells either side of
    // the nearest, the fewest that keep every copy beyond it at a positive distance from the nearest cell.
    private readonly FixedQ4816 m_reach;
    private readonly (long X, long Y, long Z) m_block;

    /// <summary>Creates a field evaluator for one stamped occurrence of a jittered shape.</summary>
    public SdfJitterContactField(
        SdfFieldEvaluator innerEvaluator,
        FixedVector3 stampOrigin,
        FixedQuaternion stampRotation,
        FixedQ4816 stampScale,
        FixedVector3? reflectionNormal,
        SdfRigidFrame outerFrame,
        FixedVector3 jitterOrigin,
        System.Numerics.Vector3 spacing,
        FixedQ4816 amount,
        uint seed,
        FixedQ4816 tumble,
        SdfNoiseFlavor flavor,
        (int X, int Y, int Z)? limit,
        FixedVector3 innerLocalCenter,
        FixedQ4816 innerLocalRadius,
        int materialId,
        bool canPruneBySphere = false
    ) {
        ArgumentNullException.ThrowIfNull(argument: innerEvaluator);

        m_inner = innerEvaluator;
        m_stampOrigin = stampOrigin;
        m_stampRotation = stampRotation.Normalize();
        m_stampScale = stampScale;
        m_reflectionNormal = reflectionNormal?.Normalize();
        m_outerFrame = outerFrame;
        m_jitterOrigin = jitterOrigin;

        var clamped = SdfDerivedLanes.RepeatSpacing(spacing: spacing);

        m_spacing = FixedVector3.FromVector3(value: clamped);
        m_inverseSpacing = FixedVector3.FromVector3(value: SdfDerivedLanes.Reciprocal(extents: clamped));
        m_amount = FixedQ4816.Abs(value: amount);
        m_seed = seed;
        m_tumble = FixedQ4816.Clamp(value: tumble, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One);
        m_flavor = flavor;
        m_hasLimit = limit.HasValue;
        m_limitX = (limit?.X ?? 0);
        m_limitY = (limit?.Y ?? 0);
        m_limitZ = (limit?.Z ?? 0);
        m_innerLocalCenter = innerLocalCenter;
        m_innerLocalRadius = FixedQ4816.Max(x: innerLocalRadius, y: FixedQ4816.Zero);
        m_materialId = materialId;
        m_canPruneBySphere = (canPruneBySphere && (innerEvaluator.Capabilities.StepScale == FixedQ4816.One) && innerEvaluator.Capabilities.WarpFree);
        // An offset is (r - 1/2) * amount per axis with r in [0, 1), so its length is at most amount * sqrt(3) / 2.
        m_reach = ((m_amount * HalfRootThree) + (innerLocalCenter - jitterOrigin).Length + m_innerLocalRadius + LinearSlack);
        m_block = (Block(spacing: m_spacing.X), Block(spacing: m_spacing.Y), Block(spacing: m_spacing.Z));

        // The least k with (k + 1/2) * spacing beyond the reach: a copy k + 1 cells away then lies past the nearest cell.
        long Block(FixedQ4816 spacing) => Math.Clamp(value: ((FixedQ4816.Floor(value: ((m_reach / spacing) - Half)).Value >> FixedQ4816.FractionBitCount) + 1L), min: 1L, max: MaxBlock);
    }

    /// <inheritdoc/>
    public FieldEvaluatorCapabilities Capabilities => m_inner.Capabilities;
    /// <inheritdoc/>
    public FixedQ4816 StepScale => m_inner.Capabilities.StepScale;

    /// <inheritdoc/>
    public bool TryDistance(FixedPosition position, out FixedQ4816 distance, out int material) {
        distance = FixedQ4816.Zero;
        material = m_materialId;

        if (!m_inner.HasShape || (m_stampScale <= FixedQ4816.Zero) || !position.TryDelta(origin: FixedPosition.Zero, delta: out var worldPoint)) {
            return false;
        }

        if (!TryWorldPointToJitterSpace(jitterPoint: out var pJ, worldPoint: worldPoint)) {
            return false;
        }

        var cellNear = FixedVector3.Round(value: FixedVector3.Multiply(left: pJ, right: m_inverseSpacing));
        var cNearX = (cellNear.X.Value >> FixedQ4816.FractionBitCount);
        var cNearY = (cellNear.Y.Value >> FixedQ4816.FractionBitCount);
        var cNearZ = (cellNear.Z.Value >> FixedQ4816.FractionBitCount);

        if (m_hasLimit) {
            cNearX = Math.Clamp(max: m_limitX, min: -m_limitX, value: cNearX);
            cNearY = Math.Clamp(max: m_limitY, min: -m_limitY, value: cNearY);
            cNearZ = Math.Clamp(max: m_limitZ, min: -m_limitZ, value: cNearZ);
        }

        var (cxMin, cxMax) = Span(near: cNearX, block: m_block.X, limit: m_limitX);
        var (cyMin, cyMax) = Span(near: cNearY, block: m_block.Y, limit: m_limitY);
        var (czMin, czMax) = Span(near: cNearZ, block: m_block.Z, limit: m_limitZ);

        var bestDist = FixedQ4816.MaxValue;
        var found = false;
        var targetLocalOffset = (m_innerLocalCenter - m_jitterOrigin);

        for (var cx = cxMin; (cx <= cxMax); cx++) {
            var px = (m_spacing.X * FixedQ4816.FromInteger(value: cx));

            for (var cy = cyMin; (cy <= cyMax); cy++) {
                var py = (m_spacing.Y * FixedQ4816.FromInteger(value: cy));

                for (var cz = czMin; (cz <= czMax); cz++) {
                    SdfCellJitterMath.CellTransform(
                        amount: m_amount,
                        cellX: cx,
                        cellY: cy,
                        cellZ: cz,
                        centerOffset: out var centerOffset,
                        flavor: m_flavor,
                        materialDelta: out _,
                        materialVariants: 0,
                        rotation: out var rotation,
                        seed: m_seed,
                        tumble: m_tumble
                    );

                    var copyCenter = new FixedVector3(
                        X: (px + centerOffset.X),
                        Y: (py + centerOffset.Y),
                        Z: ((m_spacing.Z * FixedQ4816.FromInteger(value: cz)) + centerOffset.Z)
                    );
                    var delta = (pJ - copyCenter);
                    var q2 = ((m_tumble > FixedQ4816.Zero) ? rotation.RotateInverse(vector: delta) : delta);

                    if (m_canPruneBySphere && found && (q2 - targetLocalOffset).TryLength(length: out var centerDist)) {
                        if ((centerDist - m_innerLocalRadius) >= bestDist) {
                            continue;
                        }
                    }

                    if (!m_inner.TryDistance(position: FixedPosition.FromLocal(local: (q2 + m_jitterOrigin)), distance: out var cellDist, material: out _)) {
                        continue;
                    }

                    if (!found || (cellDist < bestDist)) {
                        bestDist = cellDist;
                        found = true;
                    }
                }
            }
        }

        if (!found) {
            return false;
        }

        // A copy beyond the block may be nearer than every copy in it once the point stands far from them all, so the
        // answer is the lesser of the two: exact near the copies, a certified lower bound past them.
        var beyond = Beyond(lower: pJ, upper: pJ, xMax: cxMax, xMin: cxMin, yMax: cyMax, yMin: cyMin, zMax: czMax, zMin: czMin);

        if ((beyond > FixedQ4816.Zero) && (beyond < bestDist)) {
            bestDist = beyond;
        }
        distance = (bestDist * m_stampScale);

        return true;
    }
    // The cells a query evaluates along one axis: the block either side of the nearest, clipped to the lattice's limit.
    private (long Min, long Max) Span(long near, long block, int limit) => (m_hasLimit
        ? (Math.Max(val1: -limit, val2: (near - block)), Math.Min(val1: limit, val2: (near + block)))
        : ((near - block), (near + block)));
    // The least distance, in jitter space, from a box to the surface of any copy in a cell outside the evaluated span
    // [min, max] on each axis: the nearest outside cell centre along an axis, less every copy's reach. MaxValue when the
    // lattice holds no cell outside the span.
    private FixedQ4816 Beyond(in FixedVector3 lower, in FixedVector3 upper, long xMin, long xMax, long yMin, long yMax, long zMin, long zMax) {
        var nearest = FixedQ4816.MaxValue;

        Axis(min: xMin, max: xMax, low: lower.X, high: upper.X, spacing: m_spacing.X, limit: m_limitX);
        Axis(min: yMin, max: yMax, low: lower.Y, high: upper.Y, spacing: m_spacing.Y, limit: m_limitY);
        Axis(min: zMin, max: zMax, low: lower.Z, high: upper.Z, spacing: m_spacing.Z, limit: m_limitZ);
        return ((nearest == FixedQ4816.MaxValue) ? nearest : (nearest - m_reach));

        void Axis(long min, long max, FixedQ4816 low, FixedQ4816 high, FixedQ4816 spacing, int limit) {
            if (!m_hasLimit || ((min - 1L) >= -limit)) { nearest = FixedQ4816.Min(x: nearest, y: (low - (spacing * FixedQ4816.FromInteger(value: (min - 1L))))); }
            if (!m_hasLimit || ((max + 1L) <= limit)) { nearest = FixedQ4816.Min(x: nearest, y: ((spacing * FixedQ4816.FromInteger(value: (max + 1L))) - high)); }
        }
    }
    /// <inheritdoc/>
    public bool TryFieldGradient(FixedPosition position, out FixedVector3 gradient) =>
        TryFieldGradient(epsilon: DefaultGradientEpsilon, gradient: out gradient, position: position);
    /// <inheritdoc/>
    public bool TryFieldGradient(FixedPosition position, FixedQ4816 epsilon, out FixedVector3 gradient) {
        gradient = FixedVector3.Zero;

        var step = ((epsilon > FixedQ4816.Zero) ? epsilon : DefaultGradientEpsilon);

        if (
            !position.TryTranslate(delta: new FixedVector3(X: step, Y: FixedQ4816.Zero, Z: FixedQ4816.Zero), result: out var pxP) ||
            !position.TryTranslate(delta: new FixedVector3(X: -step, Y: FixedQ4816.Zero, Z: FixedQ4816.Zero), result: out var pxM) ||
            !position.TryTranslate(delta: new FixedVector3(X: FixedQ4816.Zero, Y: step, Z: FixedQ4816.Zero), result: out var pyP) ||
            !position.TryTranslate(delta: new FixedVector3(X: FixedQ4816.Zero, Y: -step, Z: FixedQ4816.Zero), result: out var pyM) ||
            !position.TryTranslate(delta: new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.Zero, Z: step), result: out var pzP) ||
            !position.TryTranslate(delta: new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.Zero, Z: -step), result: out var pzM) ||
            !TryDistance(distance: out var dxP, material: out _, position: pxP) ||
            !TryDistance(distance: out var dxM, material: out _, position: pxM) ||
            !TryDistance(distance: out var dyP, material: out _, position: pyP) ||
            !TryDistance(distance: out var dyM, material: out _, position: pyM) ||
            !TryDistance(distance: out var dzP, material: out _, position: pzP) ||
            !TryDistance(distance: out var dzM, material: out _, position: pzM)
        ) {
            return false;
        }

        var raw = new FixedVector3(X: (dxP - dxM), Y: (dyP - dyM), Z: (dzP - dzM));

        if (!raw.TryLengthSquared(squaredLength: out var lenSq) || (lenSq <= FixedQ4816.Zero)) {
            return false;
        }

        gradient = raw.Normalize();

        return (gradient.LengthSquared > FixedQ4816.Zero);
    }
    /// <inheritdoc/>
    public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
        distance = FixedInterval.FromPoint(value: FixedQ4816.Zero);

        if (
            !m_inner.HasShape ||
            (m_stampScale <= FixedQ4816.Zero) ||
            !lower.TryDelta(origin: FixedPosition.Zero, delta: out var lowerWorld) ||
            !upper.TryDelta(origin: FixedPosition.Zero, delta: out var upperWorld)
        ) {
            return false;
        }

        if ((lowerWorld.X > upperWorld.X) || (lowerWorld.Y > upperWorld.Y) || (lowerWorld.Z > upperWorld.Z)) {
            throw new ArgumentException(message: $"The box's lower corner {lowerWorld} exceeds its upper corner {upperWorld}.", paramName: nameof(lower));
        }

        var worldCenter = ((lowerWorld + upperWorld) * Half);
        var worldHalf = (((upperWorld - lowerWorld) * Half) + new FixedVector3(X: LinearSlack, Y: LinearSlack, Z: LinearSlack));

        if (!TryWorldBoxToJitterBox(jitterCenter: out var boxCenter, jitterHalf: out var boxHalf, worldCenter: worldCenter, worldHalf: worldHalf)) {
            return false;
        }

        var pJMin = (boxCenter - boxHalf);
        var pJMax = (boxCenter + boxHalf);
        var cellMin = FixedVector3.Round(value: FixedVector3.Multiply(left: pJMin, right: m_inverseSpacing));
        var cellMax = FixedVector3.Round(value: FixedVector3.Multiply(left: pJMax, right: m_inverseSpacing));

        var cxMin = ((cellMin.X.Value >> FixedQ4816.FractionBitCount) - m_block.X);
        var cxMax = ((cellMax.X.Value >> FixedQ4816.FractionBitCount) + m_block.X);
        var cyMin = ((cellMin.Y.Value >> FixedQ4816.FractionBitCount) - m_block.Y);
        var cyMax = ((cellMax.Y.Value >> FixedQ4816.FractionBitCount) + m_block.Y);
        var czMin = ((cellMin.Z.Value >> FixedQ4816.FractionBitCount) - m_block.Z);
        var czMax = ((cellMax.Z.Value >> FixedQ4816.FractionBitCount) + m_block.Z);

        if (m_hasLimit) {
            cxMin = Math.Clamp(max: m_limitX, min: -m_limitX, value: cxMin);
            cxMax = Math.Clamp(max: m_limitX, min: -m_limitX, value: cxMax);
            cyMin = Math.Clamp(max: m_limitY, min: -m_limitY, value: cyMin);
            cyMax = Math.Clamp(max: m_limitY, min: -m_limitY, value: cyMax);
            czMin = Math.Clamp(max: m_limitZ, min: -m_limitZ, value: czMin);
            czMax = Math.Clamp(max: m_limitZ, min: -m_limitZ, value: czMax);
        }

        var spanX = ((cxMax - cxMin) + 1L);
        var spanY = ((cyMax - cyMin) + 1L);
        var spanZ = ((czMax - czMin) + 1L);
        var cellCount = ((((Int128)spanX) * spanY) * spanZ);

        if (cellCount <= ((((Int128)((2L * m_block.X) + 1L)) * ((2L * m_block.Y) + 1L)) * ((2L * m_block.Z) + 1L))) {
            var anyCell = false;
            var best = FixedInterval.FromPoint(value: FixedQ4816.MaxValue);

            for (var cx = cxMin; (cx <= cxMax); cx++) {
                var px = (m_spacing.X * FixedQ4816.FromInteger(value: cx));

                for (var cy = cyMin; (cy <= cyMax); cy++) {
                    var py = (m_spacing.Y * FixedQ4816.FromInteger(value: cy));

                    for (var cz = czMin; (cz <= czMax); cz++) {
                        SdfCellJitterMath.CellTransform(
                            amount: m_amount,
                            cellX: cx,
                            cellY: cy,
                            cellZ: cz,
                            centerOffset: out var centerOffset,
                            flavor: m_flavor,
                            materialDelta: out _,
                            materialVariants: 0,
                            rotation: out var rotation,
                            seed: m_seed,
                            tumble: m_tumble
                        );

                        var copyCenter = new FixedVector3(
                            X: (px + centerOffset.X),
                            Y: (py + centerOffset.Y),
                            Z: ((m_spacing.Z * FixedQ4816.FromInteger(value: cz)) + centerOffset.Z)
                        );
                        var relCenter = (boxCenter - copyCenter);
                        FixedVector3 localCenter;
                        FixedVector3 localHalf;

                        if (m_tumble > FixedQ4816.Zero) {
                            var rotInv = rotation.Conjugate();

                            localCenter = (rotInv.Rotate(vector: relCenter) + m_jitterOrigin);
                            localHalf = (AbsRotateHalf(half: boxHalf, rotation: rotInv) + new FixedVector3(X: LinearSlack, Y: LinearSlack, Z: LinearSlack));
                        } else {
                            localCenter = (relCenter + m_jitterOrigin);
                            localHalf = (boxHalf + new FixedVector3(X: LinearSlack, Y: LinearSlack, Z: LinearSlack));
                        }

                        var cellLower = FixedPosition.FromLocal(local: (localCenter - localHalf));
                        var cellUpper = FixedPosition.FromLocal(local: (localCenter + localHalf));

                        if (!m_inner.TryDistanceBounds(distance: out var cellInterval, lower: cellLower, upper: cellUpper)) {
                            return false;
                        }

                        best = (anyCell ? FixedInterval.Min(first: best, second: cellInterval) : cellInterval);
                        anyCell = true;
                    }
                }
            }

            if (!anyCell) {
                return false;
            }

            var beyond = Beyond(lower: pJMin, upper: pJMax, xMax: cxMax, xMin: cxMin, yMax: cyMax, yMin: cyMin, zMax: czMax, zMin: czMin);

            if (beyond < best.Lower) {
                best = new FixedInterval(lower: beyond, upper: best.Upper);
            }
            var scaled = (best * FixedInterval.FromPoint(value: m_stampScale));

            if (scaled.IsUnbounded) {
                return false;
            }

            distance = new FixedInterval(
                lower: (scaled.Lower - LinearSlack),
                upper: (scaled.Upper + LinearSlack)
            );

            return true;
        }

        // Wide box fallback: Lipschitz bound centered on the box midpoint.
        if (!TryDistance(position: FixedPosition.FromLocal(local: worldCenter), distance: out var centerDist, material: out _)) {
            return false;
        }

        if (!((upperWorld - lowerWorld) * Half).TryLength(length: out var halfDiag)) {
            return false;
        }

        var radius = (halfDiag + LinearSlack);
        var stepScale = StepScale;

        if (stepScale <= FixedQ4816.Zero) {
            return false;
        }

        var variation = ((FixedInterval.FromPoint(value: radius) / FixedInterval.FromPoint(value: stepScale)).Upper + LinearSlack);

        distance = new FixedInterval(
            lower: (centerDist - variation),
            upper: (centerDist + variation)
        );

        return true;
    }

    private bool TryWorldPointToJitterSpace(FixedVector3 worldPoint, out FixedVector3 jitterPoint) {
        jitterPoint = FixedVector3.Zero;

        var delta = (worldPoint - m_stampOrigin);
        var unrotated = m_stampRotation.RotateInverse(vector: delta);
        var pCreation = new FixedVector3(
            X: (unrotated.X / m_stampScale),
            Y: (unrotated.Y / m_stampScale),
            Z: (unrotated.Z / m_stampScale)
        );

        if (m_reflectionNormal is { } reflection) {
            var projection = FixedVector3.Dot(left: pCreation, right: reflection);

            pCreation -= (reflection * (projection + projection));
        }

        var pOuter = m_outerFrame.Rotation.RotateInverse(vector: (pCreation - m_outerFrame.Position));

        if (m_outerFrame.Mirrored) {
            pOuter = new FixedVector3(X: -pOuter.X, Y: pOuter.Y, Z: pOuter.Z);
        }

        jitterPoint = (pOuter - m_jitterOrigin);

        return true;
    }
    private bool TryWorldBoxToJitterBox(FixedVector3 worldCenter, FixedVector3 worldHalf, out FixedVector3 jitterCenter, out FixedVector3 jitterHalf) {
        jitterHalf = FixedVector3.Zero;

        if (!TryWorldPointToJitterSpace(jitterPoint: out jitterCenter, worldPoint: worldCenter)) {
            return false;
        }

        var stampInv = m_stampRotation.Conjugate();
        var halfUnrot = AbsRotateHalf(half: worldHalf, rotation: stampInv);
        var halfScaled = new FixedVector3(
            X: ((halfUnrot.X / m_stampScale) + LinearSlack),
            Y: ((halfUnrot.Y / m_stampScale) + LinearSlack),
            Z: ((halfUnrot.Z / m_stampScale) + LinearSlack)
        );

        if (m_reflectionNormal is { } reflection) {
            halfScaled = AbsReflectHalf(half: halfScaled, normal: reflection);
        }

        jitterHalf = (AbsRotateHalf(rotation: m_outerFrame.Rotation.Conjugate(), half: halfScaled) +
            new FixedVector3(X: LinearSlack, Y: LinearSlack, Z: LinearSlack));

        return true;
    }
    private static FixedVector3 AbsRotateHalf(FixedQuaternion rotation, FixedVector3 half) {
        var cx = rotation.Rotate(vector: FixedVector3.UnitX);
        var cy = rotation.Rotate(vector: FixedVector3.UnitY);
        var cz = rotation.Rotate(vector: FixedVector3.UnitZ);

        return new FixedVector3(
            X: (((FixedQ4816.Abs(value: cx.X) * half.X) + (FixedQ4816.Abs(value: cy.X) * half.Y)) + (FixedQ4816.Abs(value: cz.X) * half.Z)),
            Y: (((FixedQ4816.Abs(value: cx.Y) * half.X) + (FixedQ4816.Abs(value: cy.Y) * half.Y)) + (FixedQ4816.Abs(value: cz.Y) * half.Z)),
            Z: (((FixedQ4816.Abs(value: cx.Z) * half.X) + (FixedQ4816.Abs(value: cy.Z) * half.Y)) + (FixedQ4816.Abs(value: cz.Z) * half.Z))
        );
    }
    private static FixedVector3 AbsReflectHalf(FixedVector3 normal, FixedVector3 half) {
        var twoNx = (Two * normal.X);
        var twoNy = (Two * normal.Y);
        var twoNz = (Two * normal.Z);

        return new FixedVector3(
            X: (((FixedQ4816.Abs(value: (FixedQ4816.One - (twoNx * normal.X))) * half.X) + (FixedQ4816.Abs(value: (twoNx * normal.Y)) * half.Y)) + (FixedQ4816.Abs(value: (twoNx * normal.Z)) * half.Z)),
            Y: (((FixedQ4816.Abs(value: (twoNy * normal.X)) * half.X) + (FixedQ4816.Abs(value: (FixedQ4816.One - (twoNy * normal.Y))) * half.Y)) + (FixedQ4816.Abs(value: (twoNy * normal.Z)) * half.Z)),
            Z: (((FixedQ4816.Abs(value: (twoNz * normal.X)) * half.X) + (FixedQ4816.Abs(value: (twoNz * normal.Y)) * half.Y)) + (FixedQ4816.Abs(value: (FixedQ4816.One - (twoNz * normal.Z))) * half.Z))
        );
    }
}
