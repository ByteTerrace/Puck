using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

// What a retained segment can take of each lane it is seated in (SdfProgramSegments), read from the segment as emitted,
// and where a program's tables stand once its segments are seated (SdfProgramPlacement).
public sealed partial class SdfProgram {
    // The seats this program's stream is packed at, or null for a program packed at its own counts: one built outside a
    // composition, and one that holds instructions no instance owns (a seat names an instance range, so the world's
    // segments have none).
    private readonly SdfProgramPlacement? m_placement;

    /// <summary>Gets whether the packed stream stands at a composition's seats: its tables are declared at the rooms the
    /// composition provisioned and each segment's rows stand where its seats say, so the stream holds rows no reader
    /// reaches, and a later program of the same composition differs from this one only in the segments that changed.
    /// <see langword="false"/> for a stream packed at the program's own counts.</summary>
    public bool Seated => (m_placement is not null);

    // The most directory segments a stream of these instructions and instances takes, by SegmentRanges' rule: one starts at
    // the first instruction, at each ResetPoint and at each instance's first and end instruction. Admission removes
    // instructions and adds none, and AnalyzeBounds only joins segments, so the program a stream is linked into holds no
    // more for it.
    internal static int SegmentStartsOf(ReadOnlySpan<SdfInstruction> instructions, ReadOnlySpan<SdfInstanceRange> instances) {
        var boundaries = new bool[(instructions.Length + 1)];

        foreach (var instance in instances) {
            boundaries[instance.First] = true;
            boundaries[instance.End] = true;
        }
        var starts = 0;

        for (var index = 0; (index < instructions.Length); index++) {
            if ((index == 0) || (instructions[index].Op == SdfOp.ResetPoint) || boundaries[index]) { starts++; }
        }
        return starts;
    }
    // The most field heap vectors a stream of these instructions and side tables takes: three a rigid leaf slot, a part
    // leaf and a part binding a shape, and each side table. A shape's leaf takes its extension slot only when a fold or a
    // scale precedes it in its chain, and its axis-scale slot only when a scale does (RigidLeafPlan.IsExtended,
    // IsAxisScaled, which read what TryCompileRigidSegment composed from those instructions alone); the chain is taken to
    // run from the last ResetPoint, which holds every chain the plan compiles. Admission removes instructions and adds
    // none, so the program a stream is linked into takes no more for it.
    internal static int HeapVectorBoundOf(ReadOnlySpan<SdfInstruction> instructions, ReadOnlySpan<(int InstructionIndex, Vector2[] Vertices)> polygons, ReadOnlySpan<SdfSweepCurve> curves, ReadOnlySpan<SdfCompiledPath> paths) {
        var vectors = 0L;
        var slots = 1;

        foreach (var instruction in instructions) {
            switch (SdfFieldOps.RigidPlanOf(value: instruction.Op)) {
                case SdfRigidPlanAction.ResetPoint: slots = 1; break;
                case SdfRigidPlanAction.Fold: slots = Math.Max(val1: slots, val2: 2); break;
                case SdfRigidPlanAction.Scale: if (instruction.Data0 != Vector4.One) { slots = 3; } break;
                case SdfRigidPlanAction.ShapeBlend: vectors += ((3 * slots) + 2); break;
                default: break;
            }
        }
        foreach (var (_, vertices) in polygons) { vectors += vertices.Length.CeilingDivide(divisor: 2); }
        vectors += (((long)SweepCurveVectorsPerEntry) * curves.Length);
        foreach (var path in paths) { vectors += (2L * path.Edges.Count); }
        return checked((int)vectors);
    }
}
