using System.Runtime.CompilerServices;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// THE INTERVAL INTERPRETER's rules for the render reading's ops (SdfFieldEvaluator.RenderOps.cs): each encloses its
// point rule over a box rather than mirroring it step by step, since a hashed cell, a sector seam or a shell round can
// fall anywhere inside the box. A rule reads the point rule's own bound on how far it moves the point or the field, over
// its parameters' enclosures (CompiledInstruction's THE PARAMETER ENCLOSURES).
public sealed partial class SdfFieldEvaluator {
    // The raws a transcendental endpoint is widened by: the tables' half-ULP envelope plus the products about it.
    private static readonly FixedQ4816 RenderBoundSlack = FixedQ4816.FromRawBits(value: 8L);

    // The render reading's other point ops over a box, enclosing what each answers at every point of it: the shear's, the
    // Gaussian push's and the domain warp's formulas, and the folds' RenderWarpPoint.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IntervalVector3 RenderWarpBounds(in CompiledInstruction instruction, IntervalVector3 local, ref FixedInterval distanceScale) {
        switch (SdfFieldOps.RenderWarpBoundsOf(value: instruction.Op)) {
            case SdfRenderWarpBoundsAction.Shear: {
                    // The target moves by the cubic of the driver, taken over the driver's interval.
                    var target = (int)instruction.Shape;
                    var t = local[((int)instruction.Blend)];
                    var offset = ((((instruction.Bounds0Z * t) + instruction.Bounds0Y) * t) + instruction.Bounds0X) * t;

                    return local.With(axis: target, value: (local[target] + offset));
                }
            case SdfRenderWarpBoundsAction.GaussianPush: {
                    // The weight lies in [0, 1], so each component moves by at most its push.
                    return Widen(box: local, reach: new FixedVector3(X: FixedInterval.Abs(value: instruction.Bounds0W).Upper, Y: FixedInterval.Abs(value: instruction.Bounds1W).Upper, Z: FixedInterval.Abs(value: instruction.BoundsAux).Upper));
                }
            case SdfRenderWarpBoundsAction.DomainWarp: {
                    // Each sine lies in [-1, 1], so each component moves by at most the amplitude.
                    var amplitude = FixedInterval.Abs(value: instruction.Bounds0W).Upper;

                    return Widen(box: local, reach: new FixedVector3(X: amplitude, Y: amplitude, Z: amplitude));
                }
            case SdfRenderWarpBoundsAction.RepeatPolar: {
                    // A turn and a reflection in the fold plane keep the radius: both folded coordinates lie within the
                    // largest radius the box's (u, v) rectangle reaches.
                    var (u, v) = PolarAxes(axis: instruction.Shape);
                    var turned = Spread(magnitude: FixedInterval.Magnitude(x: local[u], y: local[v]));

                    return local.With(axis: u, value: turned).With(axis: v, value: turned);
                }
            case SdfRenderWarpBoundsAction.WallpaperFold: {
                    return WallpaperBounds(instruction: in instruction, local: local);
                }
            case SdfRenderWarpBoundsAction.LogSphere: {
                    return LogSphereBounds(distanceScale: ref distanceScale, instruction: in instruction, local: local);
                }
            case SdfRenderWarpBoundsAction.Unbounded: {
                    // The Repeat fold, then a displacement of at most half the jitter per axis, then a rotation, which
                    // keeps the length: every folded coordinate lies within the largest length the jittered box reaches.
                    var spacing = instruction.BoundsVector;
                    var inverseSpacing = instruction.BoundsVector1;
                    var jitter = (FixedInterval.Abs(value: instruction.Bounds0W).Upper * Half);
                    var folded = Widen(box: new IntervalVector3(
                        X: (local.X - (spacing.X * FixedInterval.Round(value: (local.X * inverseSpacing.X)))),
                        Y: (local.Y - (spacing.Y * FixedInterval.Round(value: (local.Y * inverseSpacing.Y)))),
                        Z: (local.Z - (spacing.Z * FixedInterval.Round(value: (local.Z * inverseSpacing.Z))))
                    ), reach: new FixedVector3(X: jitter, Y: jitter, Z: jitter));

                    // The tumble's turn keeps the length, so its bound holds the untumbled point too.
                    if (!instruction.Bounds1W.IsUnbounded && (instruction.Bounds1W.Upper <= FixedQ4816.Zero)) {
                        return folded;
                    }

                    var tumbled = Spread(magnitude: folded.Length);

                    return new IntervalVector3(X: tumbled, Y: tumbled, Z: tumbled);
                }
            default:
                throw new InvalidOperationException(message: "Invalid RenderWarpBounds action.");
        }
    }
    // The in-plane point reduced to its cell, where the reduction leaves it within the cell's extents about the nearest
    // lattice point, and then folded by isometries of the plane, which keep its length: both folded coordinates lie
    // within that length. A square group's limit leaves a point past the clamped cells unreduced, so the reduction is
    // taken over the clamped index; P4G's offset mirror can add half a cell.
    private static IntervalVector3 WallpaperBounds(in CompiledInstruction instruction, IntervalVector3 local) {
        var group = (SdfWallpaperGroup)instruction.Shape;
        var (axisA, axisB) = (((instruction.Blend == ((uint)Puck.SignedDistance.SdfPlane.YZ)) ? 1 : 0), ((instruction.Blend == ((uint)Puck.SignedDistance.SdfPlane.XY)) ? 1 : 2));
        var qa = local[axisA];
        var qb = local[axisB];
        FixedInterval folded;

        if (group >= SdfWallpaperGroup.P3) {
            // The nearest hex lattice point lies within a pitch of the point on each axis.
            var pitch = FixedInterval.Abs(value: instruction.Bounds0X).Upper;

            folded = Spread(magnitude: FixedInterval.Magnitude(x: new FixedInterval(lower: -pitch, upper: pitch), y: new FixedInterval(lower: -pitch, upper: pitch)));
        } else {
            var (cellX, cellY) = (instruction.Bounds0X, instruction.Bounds0Y);
            var ra = (qa - (cellX * FixedInterval.Clamp(maximum: instruction.Bounds1X, minimum: -instruction.Bounds1X, value: FixedInterval.Round(value: (qa * instruction.Bounds0Z)))));
            var rb = (qb - (cellY * FixedInterval.Clamp(maximum: instruction.Bounds1Y, minimum: -instruction.Bounds1Y, value: FixedInterval.Round(value: (qb * instruction.Bounds0W)))));
            var shift = ((group == SdfWallpaperGroup.P4G) ? FixedInterval.Abs(value: cellX).Upper : FixedQ4816.Zero);

            folded = (Spread(magnitude: FixedInterval.Magnitude(x: ra, y: rb)) + new FixedInterval(lower: -shift, upper: shift));
        }

        return local.With(axis: axisA, value: folded).With(axis: axisB, value: folded);
    }
    // The radius folded to its shell: the shell index runs between the shells of the box's least and greatest radius,
    // the folded point lies within the prototype shell's outer radius, and the candidate scale runs over those shells.
    // Each is monotone in the radius and in each parameter (the shell density Data0.z and the shell ratio's logarithm
    // Data0.x), so over the parameters' enclosures it is taken at their corners.
    private static IntervalVector3 LogSphereBounds(in CompiledInstruction instruction, IntervalVector3 local, ref FixedInterval distanceScale) {
        var radius = local.Length;
        var (ratio, density) = (instruction.Bounds0X, instruction.Bounds0Z);

        if (radius.IsUnbounded || ratio.IsUnbounded || density.IsUnbounded) {
            distanceScale = FixedInterval.Entire;

            return new IntervalVector3(X: FixedInterval.Entire, Y: FixedInterval.Entire, Z: FixedInterval.Entire);
        }

        FixedQ4816 Shell(FixedQ4816 r, FixedQ4816 z) => FixedQ4816.Round(value: ((FixedQ4816.Log2(value: FixedQ4816.Max(x: r, y: LogSphereMinRadius)) * Ln2) * z));
        var lowShell = FixedQ4816.Min(x: Shell(r: radius.Lower, z: density.Lower), y: Shell(r: radius.Lower, z: density.Upper));
        var highShell = FixedQ4816.Max(x: Shell(r: radius.Upper, z: density.Lower), y: Shell(r: radius.Upper, z: density.Upper));
        FixedQ4816 Least(FixedQ4816 shell) => FixedQ4816.Min(x: Exp(value: (shell * ratio.Lower)), y: Exp(value: (shell * ratio.Upper)));
        FixedQ4816 Greatest(FixedQ4816 shell) => FixedQ4816.Max(x: Exp(value: (shell * ratio.Lower)), y: Exp(value: (shell * ratio.Upper)));
        // A shell either side, since the rounding of the folded logarithm can land a point on a neighbour.
        var scales = new FixedInterval(
            lower: FixedQ4816.Max(x: FixedQ4816.Zero, y: (Least(shell: (lowShell - FixedQ4816.One)) - RenderBoundSlack)),
            upper: (Greatest(shell: (highShell + FixedQ4816.One)) + RenderBoundSlack)
        );
        var outer = (Greatest(shell: Half) + RenderBoundSlack);
        var folded = new FixedInterval(lower: -outer, upper: outer);

        distanceScale *= scales;

        return new IntervalVector3(X: folded, Y: folded, Z: folded);
    }
    // The sine relief (SdfFieldFormulas.DisplaceField) over a box: a relief of at most its amplitude either way.
    private static FixedInterval RenderEditFieldBounds(in CompiledInstruction instruction, FixedInterval result) {
        var amplitude = (FixedInterval.Abs(value: instruction.Bounds0W).Upper + RenderBoundSlack);

        return (result + new FixedInterval(lower: -amplitude, upper: amplitude));
    }
    // EditField's fBm relief over a box: the point rule's own steps, its lattice point rounded as the point rule rounds
    // it and the sum of octaves enclosed over the box's lattice points (Pcg3dLatticeNoise.Fbm3Bounds), so the relief is
    // charged what it can reach inside this box rather than its whole amplitude.
    // A relief its masks weighted is charged its relief times the weight's interval, a subset of [0, 1], and charged nothing
    // where that interval is exactly zero, where the point rule evaluates no noise (WeightedRelief).
    private static FixedInterval NoiseDisplaceBounds(in CompiledInstruction instruction, IntervalVector3 local, FixedInterval result, FixedInterval? weight = null) {
        if ((weight is { } zero) && (zero == FixedInterval.FromPoint(value: FixedQ4816.Zero))) {
            return result;
        }

        // On the grid, the point rule's own roundings (its rounded amplitude and lattice point); off it, the
        // outward-rounded products over the enclosures, which hold those roundings and the floats' exact products.
        var exact = (instruction.ExactData0 && instruction.ExactData1X);
        var amplitude = (exact ? Point(value: (instruction.Data0Y * instruction.Data1X)) : (instruction.Bounds0Y * instruction.Bounds1X));
        var relief = (amplitude * Pcg3dLatticeNoise.Fbm3Bounds(gain: instruction.Bounds0Z, lacunarity: instruction.Bounds0W, octaves: ((int)instruction.Blend), seed: instruction.Shape,
            x: Axis(local.X, instruction.Bounds0X),
            y: Axis(local.Y, instruction.Bounds1Y),
            z: Axis(local.Z, instruction.Bounds1Z)));
        var unweighted = ((weight is not { } held) || (held == FixedInterval.FromPoint(value: FixedQ4816.One)));

        return (result + (unweighted ? relief : (relief * weight!.Value)));

        static FixedInterval Axis(FixedInterval position, FixedInterval frequency) =>
            frequency.Lower == frequency.Upper ? FixedInterval.RoundedProduct(factor: frequency.Lower, value: position) : position * frequency;
    }
    // A masked relief's weight over a box (MaskProduct): each region's distance through the shape bounds at its pose,
    // the least of a mask's regions, and the band read at both ends of that interval, since the weight is monotone in the
    // distance. An unbounded step answers the unbounded interval, so the frame search sees it (FindFrame) rather than
    // the hull of the weights hiding it. A mask whose distance is certainly at or below its start skips its remaining
    // regions, and an exactly zero product the remaining masks, as the point rule does.
    private static FixedInterval MaskProductBounds(ReliefMaskFixed[] masks, IntervalVector3 q) {
        var weight = Point(value: FixedQ4816.One);

        foreach (var mask in masks) {
            FixedInterval? distance = null;

            foreach (var region in mask.Regions) {
                // A box wholly past the region's band end reads its outside there (ReliefRegionFixed.Far).
                if (region.Far(box: q)) { continue; }

                var u = new IntervalVector3(X: (q.X - TableValue(inexact: region.Inexact, value: region.Origin.X)), Y: (q.Y - TableValue(inexact: region.Inexact, value: region.Origin.Y)), Z: (q.Z - TableValue(inexact: region.Inexact, value: region.Origin.Z)));

                if (!region.Identity || region.Inexact) {
                    u = RotateBoundsByInverseQuaternion(p: u, rotation: region.Bounds);
                }

                var shape = ShapeBounds(instruction: region.Primitive, p: u);

                distance = ((distance is { } held) ? FixedInterval.Min(first: held, second: shape) : shape);

                if (distance.Value.IsUnbounded) { return FixedInterval.Entire; }
                if (distance.Value.Upper <= mask.Start) { break; }
            }

            // Every region passed by: the box reads past the band's end, its outside.
            weight *= ((distance is { } least)
                ? FixedInterval.Hull(first: BandWeight(distance: least.Lower, mask: mask), second: BandWeight(distance: least.Upper, mask: mask))
                : Point(value: mask.Outside));

            if (weight == Point(value: FixedQ4816.Zero)) { break; }
        }

        return weight;
    }
    // A LaneErode's effect on the next shape over a box: skipped outright, eroded by any share of its reach, or, where the
    // lane's fraction t straddles the skip at one, either. The skip is a branch on a rounded quotient: the point walk
    // rounds the exact fraction to the nearest raw and the kernels to the nearest float, so a fraction within a raw of one
    // (from −4 to 2⁻¹⁶ gives 1 − 2⁻¹⁸) skips on one reader and erodes on the other. An eroded shape's field is not the
    // accumulator's (its distance plus the reach is finite wherever the shape is), so neither outcome is moot. The
    // fraction's enclosure, the outward quotient over the lanes' enclosures, holds the exact fraction and both rounded
    // ones, so the skip is certain only where it lies at or past one, and absent only where it lies below.
    private static (bool Skip, bool MaySkip, FixedInterval Amount) LaneErodeBounds(in CompiledInstruction instruction) {
        var spread = FixedInterval.Clamp(maximum: FixedQ4816.One, minimum: FixedQ4816.Zero, value: ((Point(value: FixedQ4816.Zero) - instruction.Bounds0Y) / (instruction.Bounds0Z - instruction.Bounds0Y)));
        var amount = new FixedInterval(lower: FixedQ4816.Zero, upper: (FixedInterval.Abs(value: instruction.Bounds1X).Upper + RenderBoundSlack));

        if (spread.IsUnbounded) {
            return (false, true, amount);
        }

        return ((spread.Lower >= FixedQ4816.One)
            ? (true, false, amount)
            : ((spread.Upper >= FixedQ4816.One) ? (false, true, amount) : (false, false, amount)));
    }
    // The interval a coordinate turned or reflected about the origin lies in: within the largest magnitude either way.
    private static FixedInterval Spread(FixedInterval magnitude) => (magnitude + Point(RenderBoundSlack)).SymmetricHull();
    private static IntervalVector3 Widen(IntervalVector3 box, FixedVector3 reach) => new(
        X: (box.X + new FixedInterval(lower: -reach.X, upper: reach.X)),
        Y: (box.Y + new FixedInterval(lower: -reach.Y, upper: reach.Y)),
        Z: (box.Z + new FixedInterval(lower: -reach.Z, upper: reach.Z))
    );
}
