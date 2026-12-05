using System.Runtime.InteropServices;
using Puck.Maths;

namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    // Binary search over an InstructionIndex-ordered table (every admitted SdfProgram and SdfFieldProjection keeps its
    // side tables, relief masks and non-unit shape step scales sorted by instruction index ascending).
    internal static bool TryFindByInstruction<T>(ReadOnlySpan<T> entries, int instructionIndex, Func<T, int> indexOf, out T found) {
        var at = PartitionPoint.Of(span: entries, state: (instructionIndex, indexOf), isBefore: static (state, entry) => (state.indexOf(arg: entry) < state.instructionIndex));

        if ((at < entries.Length) && (indexOf(arg: entries[at]) == instructionIndex)) {
            found = entries[at];
            return true;
        }

        found = default!;
        return false;
    }
    /// <summary>Returns the values of the side-table entry an instruction names: a <see cref="SdfShapeType.ConvexPolygon"/>'s
    /// vertices (x, y each), a <see cref="SdfShapeType.Sweep"/>'s curve (A, B, C, then the start and end radius and the
    /// bulge) or a <see cref="SdfShapeType.Path"/>'s edges (A, B, then the radius at each). Such an instruction's
    /// <see cref="SdfInstruction.Data0"/> x lane holds where the program packed the entry, which differs between programs
    /// that carry the same shape; the entry's values do not.</summary>
    /// <param name="instructionIndex">The instruction's index in <see cref="Instructions"/>.</param>
    /// <returns>The entry's values, or empty for an instruction that names no side-table entry.</returns>
    public ReadOnlySpan<float> SideTableValues(int instructionIndex) =>
        SideTableValuesOf(instructionIndex: instructionIndex, source: this);

    internal static ReadOnlySpan<float> SideTableValuesOf<TSource>(TSource source, int instructionIndex) where TSource : ISdfFieldSource {
        if (source.TryConvexPolygonVertices(instructionIndex: instructionIndex, vertices: out var vertices)) {
            return MemoryMarshal.Cast<System.Numerics.Vector2, float>(span: vertices);
        }
        if (source.TrySweepCurve(instructionIndex: instructionIndex, curve: out var curve)) {
            return new float[] { curve.A.X, curve.A.Y, curve.A.Z, curve.B.X, curve.B.Y, curve.B.Z, curve.C.X, curve.C.Y, curve.C.Z, curve.RadiusStart, curve.RadiusEnd, curve.Bulge };
        }
        if (source.TryPathEdges(instructionIndex: instructionIndex, edges: out var edges)) {
            return MemoryMarshal.Cast<SdfPathEdge, float>(span: (edges is SdfPathEdge[] array ? array : [.. edges]));
        }

        return [];
    }
}
