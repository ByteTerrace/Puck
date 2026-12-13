using System.Runtime.CompilerServices;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// THE RENDER READING's ops (SdfFieldReading.Render) that mapCore draws and no contact field reads, each in fixed point.
// The warps, the sine relief, the wallpaper fold, the log sphere, the cell jitter and the lane erosion are shared formulas
// (SdfFieldFormulas), which the walk runs through the generated per-op functions; what stays here is each fold's walk
// state (a material stride, a distance factor) and the primitives the formulas name: a jittered cell's hashed offset and
// turn (SdfCellJitterMath). The polar fold, a reflection fold every reading shares (SdfFieldFormulas.RepeatPolarPoint),
// keeps its sector reading and its operands here. Each hashed decision is integer-only on both sides, so a cell, a
// corner or a variant is chosen identically; the float arithmetic between them differs by the Q48.16 grid and the
// trigonometric tables' half-ULP envelopes.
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
                var cell = ExactRepeatLimitedCell(point: point, spacing: first, start: RepeatStart(instruction), stop: RepeatStop(instruction));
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
                key = ((instruction.Material != 0) ? (IntegerCell(RepeatPolarMaterial(instruction: in instruction, p: point)), 0L, 0L) : default);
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

    // Exact nearest-multiple quotient in Q48.16 without an intermediate Q48.16 reciprocal/quotient rounding, so
    // finite linear repeat cell selection agrees bit-for-bit with explicit copies even across cell walls at spacing > 1.
    private static FixedVector3 ExactRepeatLimitedCell(FixedVector3 point, FixedVector3 spacing, FixedVector3 start, FixedVector3 stop) => new(
        X: NearestCell(coordinate: point.X, spacing: spacing.X, start: start.X, stop: stop.X),
        Y: NearestCell(coordinate: point.Y, spacing: spacing.Y, start: start.Y, stop: stop.Y),
        Z: NearestCell(coordinate: point.Z, spacing: spacing.Z, start: start.Z, stop: stop.Z)
    );

    private static FixedQ4816 NearestCell(FixedQ4816 coordinate, FixedQ4816 spacing, FixedQ4816 start, FixedQ4816 stop) {
        var minCell = (start.Value >> FixedQ4816.FractionBitCount);
        var maxCell = (stop.Value >> FixedQ4816.FractionBitCount);

        if (minCell >= maxCell) {
            return start;
        }

        var denomRaw = spacing.Value;

        if (denomRaw <= 0L) {
            return FixedQ4816.Clamp(value: FixedQ4816.Zero, minimum: start, maximum: stop);
        }

        var numRaw = coordinate.Value;
        var negative = (numRaw < 0L);
        var absNum = (negative ? unchecked((ulong)(-numRaw)) : ((ulong)numRaw));
        var absDenom = ((ulong)denomRaw);
        var quotient = (absNum / absDenom);
        var remainder = (absNum % absDenom);
        var twiceRemainder = (((UInt128)remainder) << 1);
        var denomWide = ((UInt128)absDenom);

        if ((twiceRemainder > denomWide) || ((twiceRemainder == denomWide) && ((quotient & 1UL) != 0UL))) {
            quotient++;
        }

        var signedCell = (negative ? -((Int128)quotient) : ((Int128)quotient));

        if (signedCell <= minCell) {
            return start;
        }

        if (signedCell >= maxCell) {
            return stop;
        }

        return FixedQ4816.FromInteger(value: ((long)signedCell));
    }
    // SDF_LOGSPHERE_MIN_RADIUS and SDF_LANE_ERODE_RAGGED_AMOUNT, which the formulas read by name, and the logarithms the log
    // sphere's box rule reads (LogSphereBounds), each converted once.
    private static readonly FixedQ4816 LogSphereMinRadius = FixedQ4816.FromDouble(value: 1.0e-4);
    private static readonly FixedQ4816 LaneErodeRaggedAmount = FixedQ4816.FromDouble(value: SdfProgramBuilder.LaneErodeRaggedAmount);
    private static readonly FixedQ4816 Ln2 = FixedQ4816.FromDouble(value: 0.6931471805599453);
    private static readonly FixedQ4816 Log2E = FixedQ4816.FromDouble(value: 1.4426950408889634);

    // The render reading's folds: WallpaperFold, LogSphere and CellJitter. A fold with a material stride or variant count
    // also writes the delta a later shape's material takes (mapCore's parityMaterialDelta), and a log sphere the factor
    // its shapes' distances read through, each at the point before the fold, as the kernels read them.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FixedVector3 RenderWarpPoint(in CompiledInstruction instruction, FixedVector3 localPosition, ref FixedQ4816 distanceScale, ref int materialDelta) {
        switch (SdfFieldOps.RenderWarpOf(value: instruction.Op)) {
            case SdfRenderWarpAction.WallpaperFold: {
                    if (instruction.Material != 0) {
                        ApplyCellMaterial((int)IntegerCell(WallpaperFoldMaterial(instruction: in instruction, p: localPosition)), instruction.Material, ref materialDelta);
                    }
                    return WallpaperFoldPoint(instruction: in instruction, p: localPosition);
                }
            case SdfRenderWarpAction.LogSphere: {
                    distanceScale = LogSphereDistance(distanceScale: distanceScale, instruction: in instruction, p: localPosition);
                    return LogSpherePoint(instruction: in instruction, p: localPosition);
                }
            case SdfRenderWarpAction.CellJitter: {
                    if (instruction.Material != 0) {
                        var (cellX, cellY, cellZ) = IntegerCell(cell: SdfRepeatCell(localPosition, Vector1(instruction: instruction)));
                        var hash = SdfCellJitterMath.MaterialHash(cellX: cellX, cellY: cellY, cellZ: cellZ, seed: instruction.Shape);

                        ApplyCellMaterial((int)(hash % (uint)instruction.Material), 1, ref materialDelta);
                    }
                    return CellJitterPoint(instruction: in instruction, p: localPosition);
                }
            default:
                throw new InvalidOperationException(message: "Invalid RenderWarp action.");
        }
    }
    // The factor a render fold puts on the distances its shapes read, read at the point before the fold: a log sphere's
    // shell scale; every other render fold keeps the factor as it is.
    private static FixedQ4816 RenderWarpDistance(in CompiledInstruction instruction, FixedQ4816 distanceScale, FixedVector3 p) =>
        ((SdfFieldOps.RenderWarpOf(value: instruction.Op) == SdfRenderWarpAction.LogSphere)
            ? LogSphereDistance(distanceScale: distanceScale, instruction: in instruction, p: p)
            : distanceScale);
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
    // The axes of the plane a WallpaperFold's Blend lane names (PlaneAxes), which its formulas read as operands.
    private static uint WallpaperU(in CompiledInstruction instruction) => ((uint)PlaneAxes(plane: instruction.Blend).U);
    private static uint WallpaperV(in CompiledInstruction instruction) => ((uint)PlaneAxes(plane: instruction.Blend).V);
    private static long IntegerCell(FixedQ4816 index) => index.Value >> FixedQ4816.FractionBitCount;

    private static void ApplyCellMaterial(int key, int stride, ref int materialDelta) => materialDelta = key * stride;
    // SDF_OP_CELL_JITTER's per-cell transform, which its formula (SdfFieldFormulas.CellJitterPoint) reads as primitives of
    // each reader: here SdfCellJitterMath's, keyed on the integer cell, and in the kernels sdfCellJitterOffset and
    // sdfCellJitterTumble (field/sdf-cells.hlsli).
    private static FixedVector3 SdfCellJitterOffset(FixedVector3 cell, uint seed, uint flavor, FixedQ4816 amount) {
        var (cellX, cellY, cellZ) = IntegerCell(cell: cell);

        return SdfCellJitterMath.CenterOffset(amount: amount, cellX: cellX, cellY: cellY, cellZ: cellZ, flavor: ((SdfNoiseFlavor)flavor), seed: seed);
    }
    private static FixedQuaternion SdfCellJitterTumble(FixedVector3 cell, uint seed, FixedQ4816 tumble) {
        var (cellX, cellY, cellZ) = IntegerCell(cell: cell);

        return SdfCellJitterMath.Tumble(cellX: cellX, cellY: cellY, cellZ: cellZ, seed: seed, tumble: tumble);
    }
    // e^value through the base-two kernel: 2^(value·log2 e), zero far below and the carrier's ceiling far above.
    private static FixedQ4816 Exp(FixedQ4816 value) => FixedQ4816.Exp2(value: (value * Log2E));
}
