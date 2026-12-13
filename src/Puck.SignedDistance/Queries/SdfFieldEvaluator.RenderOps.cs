using System.Runtime.CompilerServices;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// THE RENDER READING's ops (SdfFieldReading.Render) whose readers are hand-written: the folds that stride materials and
// the lane erosion mapCore draws that no contact field reads, each in fixed point. The render warps and the sine relief
// are shared formulas (SdfFieldFormulas), which the walk runs through the generated dispatches. KEEP IN SYNC with the
// matching SDF_OP_* case in field/sdf-map.hlsli, with
// sdfWallpaperFoldCell (field/sdf-point.hlsli, whose float statement is SdfWallpaperFold.Fold) and
// with sdfValueNoise3/sdfPcg3d (field/sdf-noise.hlsli, field/sdf-hash.hlsli). Each hashed decision is integer-only on
// both sides, so a cell, a corner or a variant is chosen identically; the float arithmetic between them differs by the
// Q48.16 grid and the trigonometric tables' half-ULP envelopes.
public sealed partial class SdfFieldEvaluator {
    private static FixedVector3 RepeatStart(in CompiledInstruction instruction) => RepeatEndpoint(instruction, start: true);
    private static FixedVector3 RepeatStop(in CompiledInstruction instruction) => RepeatEndpoint(instruction, start: false);

    private static FixedVector3 RepeatEndpoint(in CompiledInstruction instruction, bool start) {
        var end = instruction.RepeatEndpoint(start);
        return new FixedVector3(Axis(end.X), Axis(end.Y), Axis(end.Z));

        FixedQ4816 Axis(float index) => index == (start ? -SdfRepeatRange.OpenEnd : SdfRepeatRange.OpenEnd)
            ? (start ? FixedQ4816.MinValue : FixedQ4816.MaxValue)
            : FixedQ4816.FromInteger((long)index);
    }

    private static FixedVector3 FoldPoint(in CompiledInstruction instruction, FixedVector3 point, out (long X, long Y, long Z) key) {
        var first = Vector(instruction);
        switch (instruction.Op) {
            case SdfOp.Repeat:
                return FoldRepeat(point, first, Vector1(instruction), out key);
            case SdfOp.RepeatLimited: {
                var cell = SdfRepeatLimitedCell(point, first, RepeatStart(instruction), RepeatStop(instruction));
                key = IntegerCell(cell);
                return SdfRepeatResidual(point, first, cell);
            }
            case SdfOp.SymmetryPlane: {
                var side = SdfSymmetryProjection(point, first, instruction.Data0W);
                key = (side <= FixedQ4816.Zero ? 1 : 0, 0, 0);
                return SdfSymmetryResidual(point, first, side);
            }
            case SdfOp.RepeatPolar: {
                // The sector only strides a material, so a fold without a stride reads none.
                key = ((instruction.Material != 0) ? (PolarSector(instruction: in instruction, point: point), 0L, 0L) : default);
                return RepeatPolarPoint(instruction: in instruction, p: point);
            }
            default:
                throw new InvalidOperationException("Invalid keyed fold.");
        }
    }

    private static FixedVector3 FoldRepeat(FixedVector3 point, FixedVector3 spacing, FixedVector3 inverseSpacing, out (long X, long Y, long Z) key) {
        var cell = SdfRepeatCell(point, inverseSpacing);
        key = IntegerCell(cell);
        return SdfRepeatResidual(point, spacing, cell);
    }

    private static (long X, long Y, long Z) IntegerCell(FixedVector3 cell) => (IntegerCell(cell.X), IntegerCell(cell.Y), IntegerCell(cell.Z));
    // SDF_LOGSPHERE_MIN_RADIUS, SDF_LANE_ERODE_RAGGED_AMOUNT, SDF_SQRT3 and the R3 lattice's increments (field/sdf-hash.hlsli),
    // each converted once.
    private static readonly FixedQ4816 LogSphereMinRadius = FixedQ4816.FromDouble(value: 1.0e-4);
    private static readonly FixedQ4816 LaneErodeRaggedAmount = FixedQ4816.FromDouble(value: SdfProgramBuilder.LaneErodeRaggedAmount);
    private static readonly FixedQ4816 HalfSqrt3 = FixedQ4816.FromDouble(value: (0.5 * Sqrt3));
    private static readonly FixedQ4816 Ln2 = FixedQ4816.FromDouble(value: 0.6931471805599453);
    private static readonly FixedQ4816 Log2E = FixedQ4816.FromDouble(value: 1.4426950408889634);
    private static readonly FixedQ4816 Three = FixedQ4816.FromInteger(value: 3L);
    private static readonly FixedQ4816 Four = FixedQ4816.FromInteger(value: 4L);

    // The render reading's folds: WallpaperFold, LogSphere and CellJitter. A fold with a material stride or variant count
    // also writes the delta a later shape's material takes (mapCore's parityMaterialDelta).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FixedVector3 RenderWarpPoint(in CompiledInstruction instruction, FixedVector3 localPosition, ref FixedQ4816 distanceScale, ref int materialDelta) {
        switch (SdfFieldOps.RenderWarpOf(value: instruction.Op)) {
            case SdfRenderWarpAction.WallpaperFold: {
                    var folded = WallpaperFold(instruction, localPosition, out var cell);
                    if (instruction.Material != 0) {
                        var key = (SdfWallpaperGroup)instruction.Shape >= SdfWallpaperGroup.P3
                            ? (cell.X - cell.Y).FloorModulo(3L)
                            : (cell.X ^ cell.Y) & 1L;
                        ApplyCellMaterial((int)key, instruction.Material, ref materialDelta);
                    }
                    return folded;
                }
            case SdfRenderWarpAction.LogSphere: {
                    return LogSphere(distanceScale: ref distanceScale, instruction: in instruction, localPosition: localPosition);
                }
            case SdfRenderWarpAction.Unsupported: {
                    return CellJitter(instruction: in instruction, localPosition: localPosition, materialDelta: ref materialDelta);
                }
            default:
                throw new InvalidOperationException(message: "Invalid RenderWarp action.");
        }
    }
    // SDF_OP_REPEAT_POLAR's sector, which strides the material: the dihedral fold's third lane holds its turn t and
    // determinant s as t + s/4 (SdfFieldFormulas.DihedralFold), and a point at angle β from u ends at s·β + t·π/count, so
    // its sector is −s·t/2, wrapped into [0, count). KEEP IN SYNC with sdfRepeatPolarMaterial in field/sdf-map.hlsli.
    private static long PolarSector(in CompiledInstruction instruction, FixedVector3 point) {
        var (u, v) = PolarAxes(axis: instruction.Shape);
        var turn = SdfPolarFold2D(count: instruction.Data0Z, p: new FixedVector2(X: point[v], Y: point[u])).Z;
        var steps = FixedQ4816.Round(value: turn);
        var sector = (((turn > steps) ? -IntegerCell(steps) : IntegerCell(steps)) / 2L);

        return sector.FloorModulo(IntegerCell(instruction.Data0Z));
    }
    // The fold plane (u, v) of a polar axis, as mapCore picks it: (y, z) about X, (x, y) about Z, (x, z) about Y. The
    // polar repeat's formula reads them as operands (PolarU, PolarV), with its mirror flag (PolarMirror).
    private static (int U, int V) PolarAxes(uint axis) => axis switch {
        ((uint)SdfAxis.X) => (1, 2),
        ((uint)SdfAxis.Z) => (0, 1),
        _ => (0, 2),
    };
    private static uint PolarU(in CompiledInstruction instruction) => ((uint)PolarAxes(axis: instruction.Shape).U);
    private static uint PolarV(in CompiledInstruction instruction) => ((uint)PolarAxes(axis: instruction.Shape).V);
    private static FixedQ4816 PolarMirror(in CompiledInstruction instruction) => FixedQ4816.FromInteger(value: instruction.Blend);
    private static uint PolarU(in WideOperands instruction) => PolarU(instruction: in instruction.Compiled);
    private static uint PolarV(in WideOperands instruction) => PolarV(instruction: in instruction.Compiled);
    private static Wide PolarMirror(in WideOperands instruction) => ((double)instruction.Blend);
    // A guarded wide formula's vector answer, lane by lane (SdfFormula's wide reader).
    private static Wide2 WideSelect(WideMask mask, Wide2 whenSet, Wide2 whenClear) =>
        new(X: Wide.Select(mask: mask, whenClear: whenClear.X, whenSet: whenSet.X), Y: Wide.Select(mask: mask, whenClear: whenClear.Y, whenSet: whenSet.Y));
    private static Wide3 WideSelect(WideMask mask, Wide3 whenSet, Wide3 whenClear) => new(
        X: Wide.Select(mask: mask, whenClear: whenClear.X, whenSet: whenSet.X),
        Y: Wide.Select(mask: mask, whenClear: whenClear.Y, whenSet: whenSet.Y),
        Z: Wide.Select(mask: mask, whenClear: whenClear.Z, whenSet: whenSet.Z)
    );
    // SDF_OP_WALLPAPER_FOLD: the in-plane point reduced to its lattice cell and folded by the group's in-cell isometry
    // (SdfWallpaperFold.Fold's statement, in fixed point); the cell key strides the material.
    private static FixedVector3 WallpaperFold(in CompiledInstruction instruction, FixedVector3 localPosition, out (long X, long Y) cellIndex) {
        var group = ((SdfWallpaperGroup)instruction.Shape);

        var (axisA, axisB) = (((instruction.Blend == ((uint)Puck.SignedDistance.SdfPlane.YZ)) ? 1 : 0), ((instruction.Blend == ((uint)Puck.SignedDistance.SdfPlane.XY)) ? 1 : 2));
        var point = new FixedVector2(X: localPosition[axisA], Y: localPosition[axisB]);
        var cell = new FixedVector2(X: instruction.Data0X, Y: instruction.Data0Y);
        var inverseCell = new FixedVector2(X: instruction.Data0Z, Y: instruction.Data0W);
        var limit = new FixedVector2(X: instruction.Data1X, Y: instruction.Data1Y);
        var folded = ((group >= SdfWallpaperGroup.P3)
            ? FoldHexCell(cellIndex: out cellIndex, group: group, inversePitch: inverseCell, pitch: cell.X, q: point)
            : FoldSquareCell(cell: cell, cellIndex: out cellIndex, group: group, inverseCell: inverseCell, limit: limit, q: point));

        return localPosition.With(axis: axisA, value: folded.X).With(axis: axisB, value: folded.Y);
    }
    private static FixedVector2 FoldSquareCell(FixedVector2 q, SdfWallpaperGroup group, FixedVector2 cell, FixedVector2 inverseCell, FixedVector2 limit, out (long X, long Y) cellIndex) {
        var index = new FixedVector2(
            X: FixedQ4816.Clamp(maximum: limit.X, minimum: -limit.X, value: FixedQ4816.Round(value: (q.X * inverseCell.X))),
            Y: FixedQ4816.Clamp(maximum: limit.Y, minimum: -limit.Y, value: FixedQ4816.Round(value: (q.Y * inverseCell.Y)))
        );

        cellIndex = (IntegerCell(index.X), IntegerCell(index.Y));
        var r = new FixedVector2(X: (q.X - (cell.X * index.X)), Y: (q.Y - (cell.Y * index.Y)));
        var parityX = (int)(cellIndex.X & 1L);
        var parityY = (int)(cellIndex.Y & 1L);

        switch (group) {
            case SdfWallpaperGroup.P4G: {
                    var halfCell = (cell.X * Half);

                    if (r.Y < FixedQ4816.Zero) {
                        r = ((r.X >= FixedQ4816.Zero) ? new FixedVector2(X: -r.Y, Y: r.X) : new FixedVector2(X: -r.X, Y: -r.Y));
                    } else if (r.X < FixedQ4816.Zero) {
                        r = new FixedVector2(X: r.Y, Y: -r.X);
                    }
                    if ((r.X + r.Y) > halfCell) {
                        r = new FixedVector2(X: (halfCell - r.Y), Y: (halfCell - r.X));
                    }

                    return r;
                }
            case SdfWallpaperGroup.P4:
            case SdfWallpaperGroup.P4M: {
                    var turns = (parityY - parityX - (2 * parityX * parityY)) & 3;

                    if ((turns & 2) != 0) {
                        r = -r;
                    }
                    if ((turns & 1) != 0) {
                        r = new FixedVector2(X: -r.Y, Y: r.X);
                    }
                    if ((group == SdfWallpaperGroup.P4M) && (r.Y > r.X)) {
                        r = new FixedVector2(X: r.Y, Y: r.X);
                    }

                    return r;
                }
            case SdfWallpaperGroup.Pm: {
                    return new FixedVector2(X: FixedQ4816.Abs(value: r.X), Y: r.Y);
                }
            case SdfWallpaperGroup.Pmm: {
                    return new FixedVector2(X: FixedQ4816.Abs(value: r.X), Y: FixedQ4816.Abs(value: r.Y));
                }
        }

        var parity = parityX ^ parityY;
        var (flipU, flipV) = group switch {
            SdfWallpaperGroup.P2 => (parity, parity),
            SdfWallpaperGroup.Pg => (parityY, 0),
            SdfWallpaperGroup.Cm => (parity, 0),
            SdfWallpaperGroup.Pmg => (parity, parityY),
            SdfWallpaperGroup.Pgg => (parityY, parityX),
            SdfWallpaperGroup.Cmm => (parityX, parityY),
            _ => (0, 0),
        };
        var folded = new FixedVector2(X: flipU == 0 ? r.X : -r.X, Y: flipV == 0 ? r.Y : -r.Y);

        return (((group == SdfWallpaperGroup.Cmm) && (folded.Y < FixedQ4816.Zero)) ? -folded : folded);
    }
    private static FixedVector2 FoldHexCell(FixedVector2 q, SdfWallpaperGroup group, FixedQ4816 pitch, FixedVector2 inversePitch, out (long X, long Y) cellIndex) {
        var halfSqrt3 = HalfSqrt3;
        var axialB = (q.Y * inversePitch.Y);
        var axialA = ((q.X * inversePitch.X) - (Half * axialB));
        var axialC = -(axialA + axialB);
        var roundedA = FixedQ4816.Round(value: axialA);
        var roundedB = FixedQ4816.Round(value: axialB);
        var roundedC = FixedQ4816.Round(value: axialC);
        var errorA = FixedQ4816.Abs(value: (roundedA - axialA));
        var errorB = FixedQ4816.Abs(value: (roundedB - axialB));
        var errorC = FixedQ4816.Abs(value: (roundedC - axialC));

        if ((errorA > errorB) && (errorA > errorC)) {
            roundedA = -(roundedB + roundedC);
        } else if (errorB > errorC) {
            roundedB = -(roundedA + roundedC);
        }
        cellIndex = (IntegerCell(roundedA), IntegerCell(roundedB));

        var r = new FixedVector2(X: (q.X - ((roundedA + (Half * roundedB)) * pitch)), Y: (q.Y - ((roundedB * halfSqrt3) * pitch)));

        if (group == SdfWallpaperGroup.P6) {
            var sector = FixedQ4816.Floor(value: (FixedQ4816.Atan2(x: r.X, y: r.Y) * (Three / FixedQ4816.Pi)));

            var (sin, cos) = FixedQ4816.SinCos(angle: -(sector * (FixedQ4816.Pi / Three)));

            return new FixedVector2(X: ((cos * r.X) - (sin * r.Y)), Y: ((sin * r.X) + (cos * r.Y)));
        }
        if (group == SdfWallpaperGroup.P3) {
            var turns = (cellIndex.X - cellIndex.Y).FloorModulo(3L);

            for (var turn = 0; turn < turns; turn++) {
                r = new FixedVector2(X: ((-(Half * r.X)) - (halfSqrt3 * r.Y)), Y: ((halfSqrt3 * r.X) - (Half * r.Y)));
            }

            return r;
        }

        var cornerMirrors = (group is SdfWallpaperGroup.P3M1 or SdfWallpaperGroup.P6M);
        var edgeMirrors = (group is SdfWallpaperGroup.P31M or SdfWallpaperGroup.P6M);

        if (edgeMirrors && (r.Y < FixedQ4816.Zero)) {
            r = new FixedVector2(X: r.X, Y: -r.Y);
        }
        if (cornerMirrors && (r.X < FixedQ4816.Zero)) {
            r = new FixedVector2(X: -r.X, Y: r.Y);
        }
        if (edgeMirrors && (((r.X * -halfSqrt3) + (r.Y * Half)) > FixedQ4816.Zero)) {
            r = new FixedVector2(X: ((-(Half * r.X)) + (halfSqrt3 * r.Y)), Y: ((halfSqrt3 * r.X) + (Half * r.Y)));
        }
        if (edgeMirrors && (r.Y < FixedQ4816.Zero)) {
            r = new FixedVector2(X: r.X, Y: -r.Y);
        }
        if (cornerMirrors && (((r.X * -Half) + (r.Y * halfSqrt3)) < FixedQ4816.Zero)) {
            r = new FixedVector2(X: ((Half * r.X) + (halfSqrt3 * r.Y)), Y: ((halfSqrt3 * r.X) - (Half * r.Y)));
        }
        if (cornerMirrors && (r.X < FixedQ4816.Zero)) {
            r = new FixedVector2(X: -r.X, Y: r.Y);
        }

        return r;
    }
    private static long IntegerCell(FixedQ4816 index) => index.Value >> FixedQ4816.FractionBitCount;

    private static void ApplyCellMaterial(int key, int stride, ref int materialDelta) => materialDelta = key * stride;
    // SDF_OP_LOG_SPHERE: the radius folded to its nearest shell along log(radius), the point scaled onto the prototype
    // shell, spun about Z by the shell's twist, and the candidate scaled back by the shell's scale.
    private static FixedVector3 LogSphere(in CompiledInstruction instruction, FixedVector3 localPosition, ref FixedQ4816 distanceScale) {
        var foldRadius = FixedQ4816.Max(x: localPosition.Length, y: LogSphereMinRadius);
        var logRadius = (FixedQ4816.Log2(value: foldRadius) * Ln2);
        var shell = FixedQ4816.Round(value: (logRadius * instruction.Data0Z));
        var shellScale = Exp(value: (shell * instruction.Data0X));
        var folded = (localPosition / shellScale);

        var (sin, cos) = FixedQ4816.SinCos(angle: (shell * instruction.Data0Y));

        distanceScale *= shellScale;

        return new FixedVector3(X: ((cos * folded.X) - (sin * folded.Y)), Y: ((sin * folded.X) + (cos * folded.Y)), Z: folded.Z);
    }
    // SDF_OP_CELL_JITTER: the Repeat fold, then a per-cell hashed displacement in the Blend lane's flavour, an optional
    // hashed tumble, and a hashed material variant; every hash is integer-only, as the kernel's is.
    private static FixedVector3 CellJitter(in CompiledInstruction instruction, FixedVector3 localPosition, ref int materialDelta) {
        var spacing = Vector(instruction: instruction);
        var inverseSpacing = Vector1(instruction: instruction);
        var folded = FoldRepeat(localPosition, spacing, inverseSpacing, out var cell);

        SdfCellJitterMath.CellTransform(
            cellX: cell.X,
            cellY: cell.Y,
            cellZ: cell.Z,
            amount: instruction.Data0W,
            seed: instruction.Shape,
            tumble: instruction.Data1W,
            flavor: ((SdfNoiseFlavor)instruction.Blend),
            centerOffset: out var centerOffset,
            rotation: out var rotation,
            materialHash: out var materialHash
        );

        folded -= centerOffset;

        if (instruction.Data1W > FixedQ4816.Zero) {
            folded = rotation.RotateInverse(vector: folded);
        }

        if (instruction.Material != 0) {
            ApplyCellMaterial((int)(materialHash % (uint)instruction.Material), 1, ref materialDelta);
        }

        return folded;
    }
    // e^value through the base-two kernel: 2^(value·log2 e), zero far below and the carrier's ceiling far above.
    private static FixedQ4816 Exp(FixedQ4816 value) => FixedQ4816.Exp2(value: (value * Log2E));
    // SDF_OP_LANE_ERODE under no dynamic slot: every lane reads zero. The erosion the next shape takes, in world units,
    // or null when the shape is skipped outright (t at or past one).
    private static FixedQ4816? LaneErodeAmount(in CompiledInstruction instruction, FixedVector3 localPosition) {
        var t = FixedQ4816.Clamp(maximum: FixedQ4816.One, minimum: FixedQ4816.Zero, value: ((FixedQ4816.Zero - instruction.Data0Y) / (instruction.Data0Z - instruction.Data0Y)));

        if (t >= FixedQ4816.One) {
            return null;
        }

        var noise = (Half + (Half * Pcg3dLatticeNoise.ValueNoise3(q: (localPosition * instruction.Data0W), seedX: Pcg3dLatticeNoise.HashStreamA, seedY: Pcg3dLatticeNoise.HashStreamB, seedZ: Pcg3dLatticeNoise.HashTumble)));
        var ragged = FixedQ4816.Clamp(maximum: FixedQ4816.One, minimum: FixedQ4816.Zero, value: (t + (((noise - Half) * LaneErodeRaggedAmount) * ((Four * t) * (FixedQ4816.One - t)))));

        return (ragged * instruction.Data1X);
    }
}
