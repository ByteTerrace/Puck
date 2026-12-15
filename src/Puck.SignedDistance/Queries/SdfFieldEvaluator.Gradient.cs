using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// THE GRADIENT READER: the stream read once at a point in forward mode, every value carried with its three partial
// derivatives along the world axes (Puck.Maths' FixedGradient), so a contact normal costs one walk where central
// differences cost six. It is the shared formulas' fixed-point dual lowering (SdfFormula's dual reader, the same lowering
// the bake's gradient kernel runs over floats). A regional evaluator walks the point's region tape end to end, as the wide
// reader does; any other walks the whole stream, skipping an instance whose reach clears the running answer as the point
// walk does (InstanceClears), since such an instance moves neither the answer nor, away from the measure-zero boundary of
// its certificate, the answer's slope. Neither keeps a root frame or a material. At a hard minimum or a clamp the active branch's derivative is taken, deciding the branch by the values as the
// point walk does, so a crease answers the face the point reads rather than a blend of the two faces a stencil straddles.
// Every operation is integer arithmetic on raws: deterministic on every machine, like the point walk.
//
// Hand-written primitives (the target escapes) take their own duals (SdfFieldEvaluator.EscapeDuals.cs); a primitive
// with none would read its tetrahedral stencil, composed with the point's Jacobian.
// The render reading's folds and lane erosion are formulas, so the render reading's walk carries their slopes too. A walk
// that meets an op it cannot differentiate, such as the polar fold, leaves the caller to sample the whole field.
public sealed partial class SdfFieldEvaluator {
    // Set by the dispatch's fallback when the walk reached a formula without a fixed-point dual.
    [ThreadStatic]
    private static bool DualMissed;

    private static FixedGradient DualUncovered() {
        DualMissed = true;
        return default;
    }
    private static FixedGradient3 DualUncoveredPoint() {
        DualMissed = true;
        return default;
    }

    // A hand-written shape's value is its point reading's; its slope is its dual's (SdfFieldEvaluator.EscapeDuals.cs).
    // A shape with no dual rule there (none today) reads its own tetrahedral stencil in local coordinates, composed with
    // the point's Jacobian.
    private FixedGradient EvaluateShapeEscape(in CompiledInstruction instruction, FixedGradient3 p, FixedQ4816 spacing) {
        if (instruction.ShapePointAction is SdfShapePointAction.Formula or SdfShapePointAction.Unsupported) { return DualUncovered(); }

        var point = p.Value;
        var center = EvaluateShapeEscape(instruction: in instruction, p: point);

        if (TryEscapeSlope(instruction: in instruction, p: p, slope: out var dual)) {
            return new(Value: center, Gradient: dual);
        }

        var sum = FixedVector3.Zero;

        foreach (var offset in TetrahedralStencil.FixedOffsets) {
            var value = EvaluateShapeEscape(instruction: in instruction, p: (point + (offset * spacing)));
            sum += (offset * (value - center));
        }

        var slope = (sum / (spacing + spacing + spacing + spacing));
        return new(Value: center, Gradient: FixedGradients.Dot(a: p, b: slope).Gradient);
    }

    // The superellipsoid's |p| · min(r) / r (SuperellipsoidScaledRatio), whose slope is the constant min(r) / r; the
    // shader-only reciprocal radius is unused, as the plain reader leaves it.
    private static FixedGradient SuperellipsoidScaledRatioGradient(FixedGradient magnitude, FixedQ4816 minRadius, FixedQ4816 radius) =>
        new(Value: SuperellipsoidScaledRatio(magnitude: magnitude.Value, minRadius: minRadius, radius: radius),
            Gradient: (magnitude.Gradient * FusedArithmetic.MultiplyDivide(divisor: radius, multiplicand: FixedQ4816.One, multiplier: minRadius)));
    // x^y at a constant exponent through the exact power memo, its slope y · x^y / x where x is positive and zero elsewhere,
    // as the kernels' sdfdPower takes it.
    private static FixedGradient PowerGradient(ExactPowerMemo memo, FixedGradient x, FixedQ4816 exponent, ref PowerWork powerWork) {
        var value = memo.Pow(x: x.Value, y: exponent, work: ref powerWork);

        return (x.Value > FixedQ4816.Zero)
            ? new FixedGradient(Value: value, Gradient: (x.Gradient * FusedArithmetic.MultiplyDivide(divisor: x.Value, multiplicand: exponent, multiplier: value)))
            : value;
    }

    // A candidate scaled by a scope's 2⁻³² fraction (ScaleScope), its gradient with it.
    private static FixedGradient ScaleScope(FixedGradient candidate, long scale) => new(
        Value: ScaleScope(candidate: candidate.Value, scale: scale),
        Gradient: new FixedVector3(
            X: ScaleScope(candidate: candidate.Gradient.X, scale: scale),
            Y: ScaleScope(candidate: candidate.Gradient.Y, scale: scale),
            Z: ScaleScope(candidate: candidate.Gradient.Z, scale: scale)
        )
    );

    // The point walk's MaskProduct over a dual point: the masks' weight with its slope, each region's distance the winning
    // region's dual and each band's weight the shared formula's dual, so a masked relief's gradient is exact.
    private FixedGradient MaskProduct(ReadOnlySpan<ReliefMaskFixed> masks, FixedGradient3 q, FixedQ4816 spacing, ref PowerWork powerWork) {
        var weight = (FixedGradient)FixedQ4816.One;

        foreach (var mask in masks) {
            var distance = (FixedGradient)FixedQ4816.MaxValue;

            foreach (var region in mask.Regions.In(m_maskRegions)) {
                // Past its band's end the region leaves the weight and its slope alike (ReliefRegionFixed.Far).
                if (region.Far(q: q.Value)) { continue; }

                var u = FixedGradients.Subtract(a: q, b: region.Origin);

                if (!region.Identity) {
                    u = FixedGradients.RotateInverse(p: u, q: region.Rotation);
                }

                distance = FixedGradients.Min(a: distance, b: EvaluateShape(instruction: region.Primitive, p: u, spacing: spacing, powerWork: ref powerWork));

                if (distance.Value <= mask.Start) { break; }
            }

            weight = FixedGradients.Multiply(a: weight, b: SdfReliefBandWeight(distance: distance, end: mask.End, inside: mask.Inside, outside: mask.Outside, start: mask.Start));

            if (weight.Value == FixedQ4816.Zero) { break; }
        }

        return weight;
    }

    // The trapezoid's slanted side is a segment in profile space. Close to that side,
    // rounding the projection parameter can leave the residual with zero X and an
    // oppositely signed Y. Differentiating its signed length then reverses the normal.
    // Along the open segment the derivative is the outward unit perpendicular. Use
    // that direction through the point Jacobian, retaining the point reader's value,
    // its cap and endpoint choices, and the extrusion's chamfer where present.
    private static FixedGradient TrapezoidRenderSlope(in CompiledInstruction instruction, FixedGradient3 p, FixedGradient shape) {
        var extruded = instruction.Data1Y > Half;
        var profile = extruded ? new FixedGradient2(p.X, p.Y) : DualRevolve2D(p, instruction.Data0W);
        var q = new FixedGradient2(FixedGradients.Abs(profile.X), profile.Y);
        var (bottom, top, height) = (instruction.Data0X, instruction.Data0Y, instruction.Data0Z);
        var side = new FixedVector2(top - bottom, height + height);
        var corner = new FixedVector2(top, height);
        var projection = FixedVector2.SegmentParameter(corner - q.Value, side);
        if (projection <= FixedQ4816.Zero || projection >= FixedQ4816.One) { return shape; }
        var cap = new FixedVector2(FixedQ4816.Max(q.X.Value - (q.Y.Value < FixedQ4816.Zero ? bottom : top), FixedQ4816.Zero),
            FixedQ4816.Abs(q.Y.Value) - height);
        var residual = q.Value - corner + side * projection;
        var distance = residual.Length;
        if (distance >= cap.Length) { return shape; }
        var outward = new FixedVector2(side.Y, -side.X) / side.Length;
        var slope = FixedGradients.Dot(q, outward).Gradient;
        if (extruded) {
            var signed = residual.X < FixedQ4816.Zero && cap.Y < FixedQ4816.Zero ? -distance : distance;
            slope = DualExtrudeChamfer2D(new FixedGradient(signed, slope), p.Z, instruction.Data0W, instruction.Data1Z).Gradient;
        }
        return new FixedGradient(shape.Value, slope);
    }

    // Walks a tape at one point in forward mode and answers the distance with its gradient, or refuses a tape that holds an
    // op or formula the reader has no dual of.
    private bool TryWalkGradient(ReadOnlySpan<int> tape, FixedVector3 world, ReadOnlySpan<FixedQ4816> reaches, FixedQ4816 spacing, out FixedGradient distance) {
        var instructions = m_instructions;
        var cullBounds = m_cullBounds;
        var cullIndex = (reaches.IsEmpty ? cullBounds.Length : 0);
        var test = new PointReachTest(point: world);
        var seeded = FixedGradient3.Seed(point: world);
        var result = (FixedGradient)FarDistance;
        var local = seeded;
        var distanceScale = FixedQ4816.One;
        // A LaneErode's effect on the next shape (WalkPoints' laneErodeSkip and laneErodeAmount), the erosion with its slope.
        var laneErodeSkip = false;
        var laneErodeAmount = (FixedGradient)FixedQ4816.Zero;
        var powerWork = new PowerWork();
        Span<FixedGradient> scopes = stackalloc FixedGradient[SdfProgramBuilder.MaxFieldScopeDepth];
        var scopeDepth = 0;
        var walked = 0L;

        distance = result;
        DualMissed = false;

        for (var range = 0; (range < tape.Length); range += 2) {
            for (var index = tape[range]; (index < tape[(range + 1)]); index++) {
                if ((cullIndex < cullBounds.Length) && (cullBounds[cullIndex].First == index)) {
                    var bound = cullIndex++;

                    if (InstanceClears(bound: in cullBounds[bound], cheapReach: reaches[bound], test: in test, threshold: result.Value)) {
                        index = (cullBounds[bound].End - 1);
                        continue;
                    }
                }

                walked++;
                ref readonly var instruction = ref instructions[index];

                switch (instruction.PointAction) {
                    case SdfPointAction.ResetPoint: {
                            local = seeded;
                            distanceScale = FixedQ4816.One;
                            laneErodeSkip = false;
                            laneErodeAmount = FixedQ4816.Zero;
                            break;
                        }
                    case SdfPointAction.Translate:
                    case SdfPointAction.Rotate:
                    case SdfPointAction.Fold:
                    case SdfPointAction.Map: {
                            local = MapPoint(instruction: in instruction, p: local);
                            break;
                        }
                    case SdfPointAction.Scale: {
                            local = MapPoint(instruction: in instruction, p: local);
                            distanceScale = ScaleDistance(distanceScale: distanceScale, instruction: in instruction);
                            break;
                        }
                    case SdfPointAction.MapScaled: {
                            // The distance factor reads no point: it scales the candidates' slopes as their values.
                            local = MapPoint(instruction: in instruction, p: local);
                            distanceScale = MapDistance(distanceScale: distanceScale, instruction: in instruction);
                            break;
                        }
                    case SdfPointAction.RenderWarp: {
                            // A render fold's formula, and a log sphere's shell factor read at the point before the fold,
                            // which is constant within the shell, so it scales the candidates' slopes as their values. A
                            // fold without a formula (the polar fold) answers DualUncoveredPoint.
                            distanceScale = RenderWarpDistance(distanceScale: distanceScale, instruction: in instruction, p: local.Value);
                            local = MapPoint(instruction: in instruction, p: local);
                            break;
                        }
                    case SdfPointAction.LaneErode: {
                            laneErodeSkip = LaneErodeSkip(instruction: in instruction);
                            laneErodeAmount = LaneErodeField(instruction: in instruction, p: local);
                            break;
                        }
                    case SdfPointAction.EditField: {
                            result = EditField(distance: result, instruction: in instruction, p: local);
                            break;
                        }
                    case SdfPointAction.WeightedRelief: {
                            result = NoiseDisplaceField(
                                distance: result,
                                instruction: in instruction,
                                p: local,
                                weight: ((instruction.ReliefMasks.In(m_masks) is { IsEmpty: false } masks) ? MaskProduct(masks: masks, powerWork: ref powerWork, q: local, spacing: spacing) : FixedQ4816.One)
                            );
                            break;
                        }
                    case SdfPointAction.Identity: {
                            break;
                        }
                    case SdfPointAction.PushField: {
                            scopes[scopeDepth++] = result;
                            result = FarDistance;
                            break;
                        }
                    case SdfPointAction.PopField: {
                            result = BlendShape(
                                blend: instruction.Blend,
                                candidate: ((instruction.ScopeScale > 0L) ? ScaleScope(candidate: result, scale: instruction.ScopeScale) : result),
                                current: scopes[--scopeDepth],
                                operand: PopOperand(instruction: in instruction),
                                smoothRadius: instruction.Data1X
                            );
                            break;
                        }
                    case SdfPointAction.ShapeBlend: {
                            // A pending LaneErode is consumed first, as the point walk consumes it: a skipped shape is absent,
                            // and an eroded one's candidate grows by the erosion, with its slope, after its distance scale.
                            var erosion = laneErodeAmount;
                            var skipped = laneErodeSkip;

                            laneErodeSkip = false;
                            laneErodeAmount = FixedQ4816.Zero;

                            if (instruction.Detail || skipped) {
                                break;
                            }

                            var shape = EvaluateShape(instruction: in instruction, p: local, spacing: spacing, powerWork: ref powerWork);
                            if (m_reading == SdfFieldReading.Render && instruction.Shape == (uint)SdfShapeType.Trapezoid) {
                                shape = TrapezoidRenderSlope(in instruction, local, shape);
                            }
                            var candidate = FixedGradients.Add(a: FixedGradients.Multiply(a: shape, b: distanceScale), b: erosion);

                            if (instruction.ScopeScale > 0L) { candidate = ScaleScope(candidate: candidate, scale: instruction.ScopeScale); }
                            // A union is the point walk's strict less-than: an equal candidate leaves the running answer.
                            result = ((instruction.Blend == ((uint)SdfBlendOp.Union))
                                ? ((candidate.Value < result.Value) ? candidate : result)
                                : BlendShape(blend: instruction.Blend, candidate: candidate, current: result, operand: FixedQ4816.Zero, smoothRadius: instruction.Data1X));
                            break;
                        }
                    default: {
                            SdfQueryWork.ProcessWork.Add(amount: walked, kind: SdfQueryWork.GradientInstructions);
                            return false;
                        }
                }
                if (DualMissed) {
                    SdfQueryWork.ProcessWork.Add(amount: walked, kind: SdfQueryWork.GradientInstructions);
                    return false;
                }
            }
        }

        SdfQueryWork.ProcessWork.Add(amount: walked, kind: SdfQueryWork.GradientInstructions);
        powerWork.Publish();
        distance = result;

        return true;
    }

    /// <summary>Reads the field's unnormalized gradient in one forward-mode walk, in field units per world unit.
    /// At a hard minimum or clamp it carries the branch chosen by the distance. A hand-written primitive takes its own
    /// dual; one with none would read four taps of its own distance in local coordinates.</summary>
    /// <param name="position">The world-space point to evaluate.</param>
    /// <param name="gradient">The gradient on success; zero on failure.</param>
    /// <param name="localSpacing">The spacing of a primitive's local taps, or zero for the default of one millimetre.</param>
    /// <returns><see langword="false"/> when the point leaves the frame or the walk meets an operation it cannot differentiate.</returns>
    public bool TryGradient(FixedPosition position, out FixedVector3 gradient, FixedQ4816 localSpacing = default) {
        gradient = FixedVector3.Zero;

        if (!TryWorldPoint(position: position, worldPosition: out var world)) {
            return false;
        }

        FixedGradient distance;
        var spacing = (localSpacing > FixedQ4816.Zero) ? localSpacing : DefaultLocalSpacing;

        if ((m_regions is not null) && TryRegionTape(point: world, tape: out var tape)) {
            var answered = TryWalkGradient(distance: out distance, reaches: [], spacing: spacing, tape: tape.Tape.Span, world: world);
            GC.KeepAlive(tape);
            if (!answered) { return false; }
        } else {
            _ = FillPointReaches(margin: 0L, reaches: out var reaches, worldPosition: world);

            if (!TryWalkGradient(distance: out distance, reaches: reaches, spacing: spacing, tape: [0, m_instructions.Length], world: world)) { return false; }
        }
        SdfQueryWork.ProcessWork.Count(kind: SdfQueryWork.GradientWalks);
        gradient = distance.Gradient;
        return true;
    }

    private static readonly FixedQ4816 DefaultLocalSpacing = FixedQ4816.FromDouble(value: 0.001);
}
