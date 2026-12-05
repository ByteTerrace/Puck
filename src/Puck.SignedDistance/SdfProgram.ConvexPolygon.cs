using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    // Writes every convex-polygon profile's vertices into the side table appended after the rigid-leaf plan — two
    // packed (x, y) float-bit vertices per uvec4, an odd final vertex padded with a zero-filled second slot (never
    // read: sdfPolygonVertex/the fixed-point mirror index by the instruction's own patched vertex count).
    private void PackConvexPolygonProfiles(Span<uint> words, int[] profileOffsets) {
        for (var profileIndex = 0; (profileIndex < m_convexPolygonProfiles.Length); profileIndex++) {
            var vertices = m_convexPolygonProfiles[profileIndex].Vertices;
            var baseVectors = profileOffsets[profileIndex];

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
    private static bool TryFindConvexPolygonVertices((int InstructionIndex, Vector2[] Vertices)[] convexPolygonProfiles, int instructionIndex, out Vector2[] vertices) {
        var at = PartitionPoint.Of(span: convexPolygonProfiles.AsSpan(), state: instructionIndex, isBefore: static (target, entry) => (entry.InstructionIndex < target));

        if ((at < convexPolygonProfiles.Length) && (convexPolygonProfiles[at].InstructionIndex == instructionIndex)) {
            vertices = convexPolygonProfiles[at].Vertices;
            return true;
        }

        vertices = [];

        return false;
    }
}
