using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// What a March call proved. Miss and Hit are assertions about the ray; Exhausted is the absence of one — a radius
// cast lost its scaled clearance, a sample budget ran out, or the march reached a point the frame cannot express,
// with the field neither accepted nor cleared, so it proves NEITHER. Every consumer folds it into whichever of the two
// its own contract can survive being wrong about: Hit for an obstruction/contact question (Raycast/SphereCast/
// LineOfSight), Miss for TryGroundHeight, whose true half asserts a SURFACE.
internal enum MarchOutcome {
    Miss = 0,
    Hit = 1,
    Exhausted = 2,
}
// The field a march reads. A sample is either EXACT (the program's own value at the point) or a BOUND (any value at
// or below the exact one, never above it), and the sampler decides which it may answer from the radius the march is
// sweeping: a bound is admissible only where it cannot change the march's accept or stop decisions, which the
// sampler proves against its own band before answering one.
internal interface ISdfMarchSampler {
    bool TrySample(FixedPosition position, FixedQ4816 radius, out FixedQ4816 distance, out int material, out bool exact);
}
// An evaluator's march: Run over its own sampler, budgets and step scale. The query verbs (SdfFieldMarch.Raycast,
// SphereCast, GroundHeight and LineOfSight) are written once over it, so the exact and banded evaluators answer them
// with one body.
internal interface ISdfFieldMarcher {
    MarchOutcome March(FixedPosition origin, FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 radius, out RayHit hit);
}
// The one stepped sphere-trace march every query verb runs, shared by the exact evaluator and the banded one so the
// two never diverge in their accept and advance rules. Two asymmetric uses of the field value, and they are NOT
// interchangeable:
//   accept  — the RAW clearance (fieldDistance - radius) against HitEpsilon. The field is an OVERestimate of true
//             distance, so a raw clearance inside the epsilon proves the surface is too.
//   advance — the SCALED lower bound (fieldDistance * stepScale), floored at one fixed-point tick, minus the
//             radius. Scaling the clearance instead ((f - r) * s) is anti-conservative for r > 0: it shrinks the
//             radius by s as well, leaving f/L - r/L, which exceeds the true safe advance f/L - r whenever L > 1.
//             A radius cast whose scaled bound cannot clear its radius resolves conservatively instead of
//             advancing through an unproven gap; see the tick floor at the advance for why a point cast cannot
//             reach that branch.
// Exact and bound samples spend separate budgets: an exact sample counts against exactBudget, the budget the exact
// evaluator's own march has, so a march that never leaves the band answers bit-identically to that evaluator; a bound
// sample counts against boundBudget, which the caller sizes from the smallest advance a bound can produce.
internal static class SdfFieldMarch {
    internal const int BaseMarchIterations = 512;

    // An exact live sample, independent of whether its field is a program or a posed composition: of one field, or of the
    // union of two, the lesser distance with its material, the first field's on a tie (SdfFieldEvaluator.TryUnionDistance).
    // A program field is read through the march's own region cursor (SdfFieldEvaluator.RegionCursor), so consecutive
    // samples in one region look it up once; the answer is the same to the bit.
    internal struct ExactSampler(IFieldEvaluator evaluator, IFieldEvaluator? second = null) : ISdfMarchSampler {
        private SdfFieldEvaluator.RegionCursor m_first;
        private SdfFieldEvaluator.RegionCursor m_second;

        public bool TrySample(FixedPosition position, FixedQ4816 radius, out FixedQ4816 distance, out int material, out bool exact) {
            exact = true;

            var found = Read(cursor: ref m_first, field: evaluator, distance: out distance, material: out material, position: position);

            if ((second is not null) && Read(cursor: ref m_second, field: second, distance: out var other, material: out var otherMaterial, position: position) && (!found || (other < distance))) {
                distance = other;
                material = otherMaterial;
                found = true;
            }
            return found;
        }
        private static bool Read(IFieldEvaluator field, FixedPosition position, ref SdfFieldEvaluator.RegionCursor cursor, out FixedQ4816 distance, out int material) =>
            ((field is SdfFieldEvaluator program)
                ? program.TryDistance(cursor: ref cursor, distance: out distance, material: out material, position: position)
                : field.TryDistance(distance: out distance, material: out material, position: position));
    }

    // A non-accepting point iteration advances at least max(floor(HitEpsilon * stepScale), one Q48.16 tick).
    // This budget preserves BaseMarchIterations * HitEpsilon of guaranteed reach, capped at 33,792 iterations
    // even at the smallest step scale. A radius cast has no such reach guarantee: its scaled clearance can
    // vanish before accepting a surface. That, budget exhaustion and an unrepresentable point obstruct conservatively.
    internal static int IterationsFor(FixedQ4816 stepScale) {
        var reach = (HitEpsilon * FixedQ4816.FromInteger(value: BaseMarchIterations));
        var floor = FixedQ4816.Max(x: ScaleDistanceDown(distance: HitEpsilon, scale: stepScale), y: FixedQ4816.Epsilon);

        return ((int)reach.Value.CeilingDivide(divisor: floor.Value));
    }
    // Occupancy compares the same lower-bound clearance as a radius cast. A missing reading is occupied
    // when geometry exists; a genuinely empty field is clear even outside its representable frame.
    internal static bool Overlap(IFieldEvaluator evaluator, FixedPosition center, FixedQ4816 radius, bool hasShape) {
        if (!evaluator.TryDistance(distance: out var distance, material: out _, position: center)) { return hasShape; }
        return (ScaleDistanceDown(distance: distance, scale: evaluator.Capabilities.StepScale) <= FixedQ4816.Max(x: radius, y: FixedQ4816.Zero));
    }

    // The march accept threshold: a sample within this of the surface counts as a hit rather than one more step.
    // Matches the scale of SdfFieldEvaluator.GradientEpsilon (both are "close enough" tolerances against the same
    // fixed-point field) — tighten per-consumer by wrapping a provider, not by editing the shared constant.
    internal static readonly FixedQ4816 HitEpsilon = FixedQ4816.FromDouble(value: 0.001);
    // The skin distance LineOfSight shrinks its probe by, so a target sitting exactly on a surface (the common "is
    // there a clear line to that wall" query) never reads as self-obstructing.
    internal static readonly FixedQ4816 LineOfSightSkin = FixedQ4816.FromDouble(value: 0.05);

    // A point cast: a hit or a march that cannot prove the ray clear (Exhausted) obstructs.
    internal static bool Raycast<TMarcher>(TMarcher marcher, FixedPosition origin, FixedVector3 direction, FixedQ4816 maxDistance, out RayHit hit)
        where TMarcher : ISdfFieldMarcher =>
        (marcher.March(
            direction: direction,
            hit: out hit,
            maxDistance: maxDistance,
            origin: origin,
            radius: FixedQ4816.Zero
        ) != MarchOutcome.Miss);
    // A radius cast, a negative radius read as zero; Exhausted obstructs, as in Raycast.
    internal static bool SphereCast<TMarcher>(TMarcher marcher, FixedPosition origin, FixedVector3 direction, FixedQ4816 radius, FixedQ4816 maxDistance, out RayHit hit)
        where TMarcher : ISdfFieldMarcher =>
        (marcher.March(
            direction: direction,
            hit: out hit,
            maxDistance: maxDistance,
            origin: origin,
            radius: FixedQ4816.Max(
                x: radius,
                y: FixedQ4816.Zero
            )
        ) != MarchOutcome.Miss);
    internal static bool LineOfSight<TMarcher>(TMarcher marcher, FixedPosition from, FixedPosition to)
        where TMarcher : ISdfFieldMarcher {
        var delta = (to - from);
        var distance = delta.Length;

        if (distance <= FixedQ4816.Zero) {
            return true;
        }

        var probeDistance = (distance - LineOfSightSkin);

        if (probeDistance <= FixedQ4816.Zero) {
            return true;
        }

        return !Raycast(
            direction: delta,
            hit: out _,
            marcher: marcher,
            maxDistance: probeDistance,
            origin: from
        );
    }
    // The ground below a point: a CONVERGED downward march from probeUp above it over probeUp + probeDown. Its true
    // half asserts a surface, so an Exhausted descent (an iteration budget spent, or a point the program's frame cannot
    // express) proves nothing below and answers false, as an empty column does. The Y is world Y, rebased against the
    // world origin exactly as a distance query rebases its point, never the hit's raw local offset, which is relative to
    // whichever cell the descending march re-anchored into.
    internal static bool GroundHeight<TMarcher>(TMarcher marcher, FixedPosition position, FixedQ4816 probeUp, FixedQ4816 probeDown, out FixedQ4816 groundY)
        where TMarcher : ISdfFieldMarcher {
        groundY = FixedQ4816.Zero;

        var probeRange = (probeUp + probeDown);

        if (probeRange <= FixedQ4816.Zero) {
            return false;
        }

        var top = (position + new FixedVector3(
            X: FixedQ4816.Zero,
            Y: probeUp,
            Z: FixedQ4816.Zero
        ));

        if (marcher.March(
            direction: new FixedVector3(
                X: FixedQ4816.Zero,
                Y: -FixedQ4816.One,
                Z: FixedQ4816.Zero
            ),
            hit: out var hit,
            maxDistance: probeRange,
            origin: top,
            radius: FixedQ4816.Zero
        ) != MarchOutcome.Hit) {
            return false;
        }

        if (!hit.Point.TryDelta(
            delta: out var world,
            origin: FixedPosition.Zero
        )) {
            return false;
        }

        groundY = world.Y;

        return true;
    }
    // Fills the non-convergence hit: the last point the march reached, carrying WorldQueryConfidence.Bounded because
    // the answer is a conservative stand-in for a surface never proven, not a measured one.
    internal static MarchOutcome Exhaust(FixedPosition position, FixedQ4816 traveled, int material, out RayHit hit) {
        hit = new RayHit(
            Confidence: WorldQueryConfidence.Bounded,
            Distance: traveled,
            Material: material,
            Normal: FixedVector3.Zero,
            Point: position
        );

        return MarchOutcome.Exhausted;
    }
    // Returns THREE outcomes, not a Boolean, because the third is not a miss: see MarchOutcome. On Exhausted the hit is
    // filled at the last marched point, so a caller that treats non-convergence as an obstruction has the position and
    // travel it needs without re-marching.
    internal static MarchOutcome Run<TSampler>(ref TSampler sampler, FixedPosition origin, FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 radius, FixedQ4816 stepScale, int exactBudget, int boundBudget, bool hasShape, out RayHit hit)
        where TSampler : struct, ISdfMarchSampler {
        var observedSamples = 0;
        var observedExact = 0;
        var observedBounds = 0;
        var failedSamples = 0;

        SdfQueryWork.ProcessWork.Count(kind: SdfQueryWork.Marches);

        try {
            hit = default;

            var unit = direction.Normalize();

            if (
                (unit == FixedVector3.Zero) ||
                (maxDistance <= FixedQ4816.Zero)
            ) {
                return MarchOutcome.Miss;
            }

            var position = origin;
            var traveled = FixedQ4816.Zero;
            var lastMaterial = 0;
            var exactSamples = 0;
            var boundSamples = 0;

            while (true) {
                observedSamples++;
                if (!sampler.TrySample(
                    distance: out var fieldDistance,
                    exact: out var exact,
                    material: out var material,
                    position: position,
                    radius: radius
                )) {
                    failedSamples++;
                    // A shape-free program genuinely has nothing on the ray; anything else is a point the program's frame
                    // cannot express, which proves neither hit nor miss.
                    return (hasShape
                        ? Exhaust(
                            hit: out hit,
                            material: lastMaterial,
                            position: position,
                            traveled: traveled
                        )
                        : MarchOutcome.Miss
                    );
                }

                if (exact) { observedExact++; } else { observedBounds++; }

                if (exact
                    ? (exactSamples >= exactBudget)
                    : (boundSamples >= boundBudget)) {
                    return Exhaust(
                        hit: out hit,
                        material: lastMaterial,
                        position: position,
                        traveled: traveled
                    );
                }

                if (exact) {
                    exactSamples++;
                } else {
                    boundSamples++;
                }

                lastMaterial = material;

                var clearance = (fieldDistance - radius);

                if (clearance <= HitEpsilon) {
                    // Normal is deliberately NOT computed here — see RayHit.Normal's remarks. Call TryFieldGradient at
                    // hit.Point if a future consumer needs it.
                    hit = new RayHit(
                        Confidence: WorldQueryConfidence.Exact,
                        Distance: traveled,
                        Material: material,
                        Normal: FixedVector3.Zero,
                        Point: position
                    );

                    return MarchOutcome.Hit;
                }

                if (traveled >= maxDistance) {
                    return MarchOutcome.Miss;
                }

                // The tick floor sits on the field, before the radius comes off, and it is what makes this stop condition
                // subordinate to the accept arm for a point cast. The two are otherwise in different units — accept tests
                // the raw field against HitEpsilon (raw 66), this tests the scaled field against zero — and they cross at
                // stepScale 978/65536 (~0.0149): below it a descent stops one raw tick short of a surface the accept arm's
                // own premise places within HitEpsilon + 1 tick, and TryGroundHeight folds that to "no ground" over every
                // column of such a program. Floored, a point advance is at least one tick at every representable step
                // scale, so the only non-accepting end to a point march is a sample budget.
                // Overstep bound: the floor bites only where the proof-backed advance is already under one tick, and one
                // tick (2^-16 world units) is both the smallest step the format expresses and 1/66 of the band the accept
                // arm already calls contact, so a point march passes the true surface by less than one tick and the next
                // iteration accepts on the negative field inside. Geometry thinner than one tick is under the format.
                // Radius casts are bit-identical: for radius >= one tick, max(floor(f*s), tick) - radius <= 0 exactly when
                // floor(f*s) - radius <= 0, so a sweep still stops before advancing into the contact envelope.
                var safeAdvance = (FixedQ4816.Max(
                    x: ScaleDistanceDown(
                        distance: fieldDistance,
                        scale: stepScale
                    ),
                    y: FixedQ4816.Epsilon
                ) - radius);

                if (safeAdvance <= FixedQ4816.Zero) {
                    return Exhaust(
                        hit: out hit,
                        material: material,
                        position: position,
                        traveled: traveled
                    );
                }

                var step = FixedQ4816.Min(
                    x: safeAdvance,
                    y: (maxDistance - traveled)
                );

                traveled += step;
                position += (unit * step);
            }
        } finally {
            SdfQueryWork.ProcessWork.Add(amount: observedSamples, kind: SdfQueryWork.Samples);
            SdfQueryWork.ProcessWork.Add(amount: observedExact, kind: SdfQueryWork.ExactSamples);
            SdfQueryWork.ProcessWork.Add(amount: observedBounds, kind: SdfQueryWork.BoundSamples);
            SdfQueryWork.ProcessWork.Add(amount: failedSamples, kind: SdfQueryWork.FailedSamples);
        }
    }
    // The surfaces a point ray crosses, nearest first: each solid interval the ray passes through, from the distance it
    // enters to the distance it leaves. The same field, accept band and Lipschitz advance as Run, lowered to an interval
    // walk: outside a solid the ray advances by the scaled field and enters where the raw field falls within HitEpsilon;
    // inside one it advances by the scaled magnitude of the (negative) field, which no surface lies nearer than, and leaves
    // where the raw field climbs past HitEpsilon. Both advances are floored at HitEpsilon, so a solid thinner than the band
    // the march already calls contact may be stepped over, and an exit is placed within HitEpsilon past the true one. A ray
    // that starts inside a solid enters it at zero. A solid the ray is still inside at maxDistance ends there and is marked
    // open. The walk stops early, keeping what it found, when the buffer fills, a sample fails, or the sample budget
    // (Run's per-march budget once per crossing the buffer holds, and once more for the open stretch after them) runs out.
    internal static int Crossings<TSampler>(ref TSampler sampler, FixedPosition origin, FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 stepScale, int budget, Span<SdfRayCrossing> crossings)
        where TSampler : struct, ISdfMarchSampler {
        var samples = 0;
        var failed = 0;
        var count = 0;

        SdfQueryWork.ProcessWork.Count(kind: SdfQueryWork.Marches);

        try {
            var unit = direction.Normalize();

            if ((unit == FixedVector3.Zero) || (maxDistance <= FixedQ4816.Zero) || crossings.IsEmpty) {
                return 0;
            }

            var traveled = FixedQ4816.Zero;
            var inside = false;
            var enter = FixedQ4816.Zero;
            var enterMaterial = 0;
            var total = (((long)budget) * (crossings.Length + 1L));

            while (samples < total) {
                samples++;
                if (!sampler.TrySample(distance: out var field, exact: out _, material: out var material, position: (origin + (unit * traveled)), radius: FixedQ4816.Zero)) {
                    failed++;
                    break;
                }
                if (!inside) {
                    if (field <= HitEpsilon) {
                        inside = true;
                        enter = traveled;
                        enterMaterial = material;
                    }
                } else if (field > HitEpsilon) {
                    crossings[count++] = new SdfRayCrossing(Enter: enter, Exit: traveled, Material: enterMaterial, Open: false);
                    inside = false;
                    if (count == crossings.Length) {
                        return count;
                    }
                }
                if (traveled >= maxDistance) {
                    break;
                }

                var advance = FixedQ4816.Max(x: ScaleDistanceDown(distance: FixedQ4816.Abs(value: field), scale: stepScale), y: HitEpsilon);

                traveled = FixedQ4816.Min(x: (traveled + advance), y: maxDistance);
            }
            if (inside) {
                crossings[count++] = new SdfRayCrossing(Enter: enter, Exit: traveled, Material: enterMaterial, Open: true);
            }
            return count;
        } finally {
            SdfQueryWork.ProcessWork.Add(amount: samples, kind: SdfQueryWork.Samples);
            SdfQueryWork.ProcessWork.Add(amount: (samples - failed), kind: SdfQueryWork.ExactSamples);
            SdfQueryWork.ProcessWork.Add(amount: failed, kind: SdfQueryWork.FailedSamples);
        }
    }
    // Both operands are non-negative on every call. FixedQ4816 multiplication rounds to nearest, which can round a
    // Lipschitz lower bound UP by half a tick and thereby authorize an unproved advance. This directed product floors
    // the widened raw value so the fixed result remains a lower bound. Scale is in [0,1], so the narrowed quotient
    // cannot overflow long.
    internal static FixedQ4816 ScaleDistanceDown(FixedQ4816 distance, FixedQ4816 scale) =>
        FixedQ4816.FromRawBits(value: ((long)((((Int128)distance.Value) * scale.Value) >> FixedQ4816.FractionBitCount)));
}
