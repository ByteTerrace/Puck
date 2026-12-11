using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    // Writes every convex-polygon profile's vertices into a table in the heap seat of the span that owns its shape — two
    // packed (x, y) float-bit vertices per uvec4, an odd final vertex padded with a zero-filled second slot (never
    // read: sdfPolygonVertex/the fixed-point mirror index by the instruction's own patched vertex count) — and the
    // table's reference into its shape's Data0.x word.
    private void PackConvexPolygonProfiles(Span<uint> words, Seats seats, int[] owners) {
        for (var profileIndex = 0; (profileIndex < m_convexPolygonProfiles.Length); profileIndex++) {
            var (instructionIndex, vertices) = m_convexPolygonProfiles[profileIndex];
            var baseVectors = seats.Allocate(span: seats.SpanOfInstruction(instruction: instructionIndex, owners: owners), vectors: vertices.Length.CeilingDivide(divisor: 2));

            words[((seats.Layout.DataOffset + (InstructionDataVectors * seats.Row(instruction: instructionIndex))) * WordsPerVector)] =
                SdfPrismProfile.PackConvexReference(count: vertices.Length, tableVector: baseVectors);

            for (var vertexIndex = 0; (vertexIndex < vertices.Length); vertexIndex += 2) {
                var entryBase = ((baseVectors + (vertexIndex / 2)) * WordsPerVector);
                var first = vertices[vertexIndex];
                var second = (((vertexIndex + 1) < vertices.Length)
                    ? vertices[(vertexIndex + 1)]
                    : Vector2.Zero
                );

                WriteVector4(
                    baseIndex: entryBase,
                    w: second.Y,
                    words: words,
                    x: first.X,
                    y: first.Y,
                    z: second.X
                );
            }
        }
    }
    // Every program enters through SdfFieldGraph.Admit, which orders profiles by InstructionIndex ascending.
    internal static bool TryFindConvexPolygonVertices((int InstructionIndex, Vector2[] Vertices)[] convexPolygonProfiles, int instructionIndex, out Vector2[] vertices) {
        if (TryFindByInstruction(entries: convexPolygonProfiles.AsSpan(), found: out var match, indexOf: static entry => entry.InstructionIndex, instructionIndex: instructionIndex)) {
            vertices = match.Vertices;
            return true;
        }

        vertices = [];
        return false;
    }
}
