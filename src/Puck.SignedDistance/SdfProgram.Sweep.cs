using System.Numerics;

namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    // A Bezier point is in its control polygon's convex hull. Enclose that hull, then add the largest positive
    // profile radius and the strand orbit: every sphere sdfSweep takes its least gap to lies inside, whichever
    // parameters its search probes.
    private static bool TryGetSweepBound(SdfInstruction instruction, int instructionIndex, SdfSweepCurve[] sweepCurves, out Vector3 center, out float radius) {
        center = Vector3.Zero;
        radius = 0f;

        if (!TryFindSweepCurve(
            curve: out var curve,
            instructionIndex: instructionIndex,
            sweepCurves: sweepCurves
        )) {
            return false;
        }

        var low = Vector3.Min(
            value1: curve.A,
            value2: Vector3.Min(
                value1: curve.B,
                value2: curve.C
            )
        );
        var high = Vector3.Max(
            value1: curve.A,
            value2: Vector3.Max(
                value1: curve.B,
                value2: curve.C
            )
        );

        center = ((low * 0.5f) + (high * 0.5f));
        var hullRadius = MathF.Max(
            x: Vector3.Distance(
                value1: center,
                value2: curve.A
            ),
            y: MathF.Max(
                x: Vector3.Distance(
                    value1: center,
                    value2: curve.B
                ),
                y: Vector3.Distance(
                    value1: center,
                    value2: curve.C
                )
            )
        );
        // A tight hull can sit far from the local origin. Cover interpolation/center rounding in those coordinates,
        // in addition to PackBounds' radius-relative padding; padding only the small hull misses that error scale.
        var coordinateSlack = (0.000001f * MathF.Max(
            x: curve.A.Length(),
            y: MathF.Max(
                x: curve.B.Length(),
                y: curve.C.Length()
            )
        ));

        radius = ((((hullRadius + MathF.Max(
            x: curve.RadiusStart,
            y: curve.RadiusEnd
        )) + MathF.Max(
            x: curve.Bulge,
            y: 0f
        )) + instruction.Data0.W) + coordinateSlack);

        return float.IsFinite(f: radius);
    }
    // A Sweep's chain reach is the control polygon's own max distance from the local origin plus the largest radius
    // the sweep's profile can reach plus the strand orbit radius — the same sum SdfSolidGeometry.SweepReach and
    // SdfProgramBuilder.Sweep's admitted-envelope bound use.
    private static float SweepShapeReachRadius(SdfInstruction instruction, int instructionIndex, SdfSweepCurve[] sweepCurves) =>
        (TryFindSweepCurve(
            curve: out var curve,
            instructionIndex: instructionIndex,
            sweepCurves: sweepCurves
        )
            ? SdfSolidGeometry.SweepReach(
                a: curve.A,
                b: curve.B,
                bulge: curve.Bulge,
                c: curve.C,
                radiusEnd: curve.RadiusEnd,
                radiusStart: curve.RadiusStart,
                strandOffset: instruction.Data0.W
            )
            : 0.0f
        );
    // Writes every Sweep curve's control points and per-strand radius endpoints into the heap seat of the span that owns
    // its shape — a fixed 3-uvec4 record (A.xyz+radiusStart, B.xyz+radiusEnd, C.xyz+bulge), so (unlike ConvexPolygon's
    // variable vertex count) no count needs packing beside the offset — and the record's vector into its shape's Data0.x.
    private void PackSweepCurves(Span<uint> words, Seats seats, int[] owners) {
        for (var curveIndex = 0; (curveIndex < m_sweepCurves.Length); curveIndex++) {
            var curve = m_sweepCurves[curveIndex];
            var offset = seats.Allocate(span: seats.SpanOfInstruction(instruction: curve.InstructionIndex, owners: owners), vectors: SweepCurveVectorsPerEntry);
            var entryBase = (offset * WordsPerVector);

            words[((seats.Layout.DataOffset + (InstructionDataVectors * seats.Row(instruction: curve.InstructionIndex))) * WordsPerVector)] = ((uint)offset);

            WriteVector4(
                words: words,
                baseIndex: entryBase,
                w: curve.RadiusStart,
                x: curve.A.X,
                y: curve.A.Y,
                z: curve.A.Z
            );
            WriteVector4(
                words: words,
                baseIndex: (entryBase + WordsPerVector),
                w: curve.RadiusEnd,
                x: curve.B.X,
                y: curve.B.Y,
                z: curve.B.Z
            );
            WriteVector4(
                words: words,
                baseIndex: (entryBase + (2 * WordsPerVector)),
                w: curve.Bulge,
                x: curve.C.X,
                y: curve.C.Y,
                z: curve.C.Z
            );
        }
    }
    // Every program enters through SdfFieldGraph.Admit, which orders sweep curves by InstructionIndex ascending.
    internal static bool TryFindSweepCurve(SdfSweepCurve[] sweepCurves, int instructionIndex, out SdfSweepCurve curve) =>
        TryFindByInstruction(entries: sweepCurves.AsSpan(), found: out curve, indexOf: static entry => entry.InstructionIndex, instructionIndex: instructionIndex);
}
