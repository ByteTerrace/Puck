using System.Numerics;

namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    private readonly SdfCompiledPath[] m_paths;

    private void ValidatePaths() {
        HashSet<int> owners = [];

        foreach (var path in m_paths) {
            var index = path.InstructionIndex;

            if ((((uint)index) >= ((uint)InstructionRows.Length)) || !owners.Add(item: index) ||
                (InstructionRows[index].Op != SdfOp.ShapeBlend) || (InstructionRows[index].Shape != ((uint)SdfShapeType.Path))) {
                throw new ArgumentException(message: "Each path table must own exactly one Path instruction.");
            }
            var instruction = InstructionRows[index];

            if ((path.Edges.Count is < 1 or > SdfPathProfile.MaxEdges) || (instruction.Data0.Y != path.Edges.Count) ||
                !float.IsFinite(f: instruction.Data0.W) || (instruction.Data0.W <= 0f) ||
                ((instruction.Data1.Y != 0f) && (instruction.Data1.Y != 1f)) || (instruction.Data1.Z != 0f) || (instruction.Data1.W != 0f)) {
                throw new ArgumentException(message: "Invalid path count, depth, mode, or reserved lane.");
            }
            var reach = 0f;

            foreach (var edge in path.Edges) {
                if (!float.IsFinite(f: edge.A.X) || !float.IsFinite(f: edge.A.Y) || !float.IsFinite(f: edge.B.X) || !float.IsFinite(f: edge.B.Y) ||
                    !float.IsFinite(f: edge.RadiusA) || !float.IsFinite(f: edge.RadiusB) || (edge.RadiusA < 0f) || (edge.RadiusB < 0f) ||
                    (Vector2.DistanceSquared(value1: edge.A, value2: edge.B) < (SdfPathProfile.MinEdgeLength * SdfPathProfile.MinEdgeLength)) ||
                    ((instruction.Data1.Y == 0f) && ((edge.RadiusA != 0f) || (edge.RadiusB != 0f))) ||
                    ((instruction.Data1.Y == 1f) && ((edge.RadiusA <= 0f) || (edge.RadiusB <= 0f)))) {
                    throw new ArgumentException(message: "Invalid path edge.");
                }
                reach = MathF.Max(x: reach, y: MathF.Max(x: (edge.A.Length() + edge.RadiusA), y: (edge.B.Length() + edge.RadiusB)));
            }
            if (instruction.Data1.Y == 0f) { SdfPathCompiler.ValidateFill(edges: path.Edges); }
            // The reach is a derived lane (SdfLaneContract.Derived): the builder writes this very maximum.
            if (!float.IsFinite(f: reach) || (BitConverter.SingleToUInt32Bits(value: instruction.Data0.Z) != BitConverter.SingleToUInt32Bits(value: reach))) {
                throw new ArgumentException(message: $"Path instruction {index} carries reach {instruction.Data0.Z} in Data0.z, but its edges derive {reach}.");
            }
        }
        for (var i = 0; (i < InstructionRows.Length); i++) {
            if ((InstructionRows[i].Op == SdfOp.ShapeBlend) && (InstructionRows[i].Shape == ((uint)SdfShapeType.Path)) && !owners.Contains(item: i)) {
                throw new ArgumentException(message: $"Path instruction {i} has no edge table.");
            }
        }
    }
    // Writes each path's edge table into the heap seat of the span that owns its shape, two vectors an edge, and the
    // table's vector into its shape's Data0.x word.
    private void PackPaths(Span<uint> words, Seats seats, int[] owners) {
        foreach (var path in m_paths) {
            var offset = seats.Allocate(span: seats.SpanOfInstruction(instruction: path.InstructionIndex, owners: owners), vectors: (2 * path.Edges.Count));

            words[((seats.Layout.DataOffset + (InstructionDataVectors * seats.Row(instruction: path.InstructionIndex))) * WordsPerVector)] = ((uint)offset);
            foreach (var edge in path.Edges) {
                WriteVector4(words, (offset * WordsPerVector), edge.A.X, edge.A.Y, edge.B.X, edge.B.Y);
                WriteVector4(words, ((offset + 1) * WordsPerVector), edge.RadiusA, edge.RadiusB, 0f, 0f);
                offset += 2;
            }
        }
    }
    // Every program enters through SdfFieldGraph.Admit, which orders paths by InstructionIndex ascending.
    internal static bool TryFindPathEdges(SdfCompiledPath[] paths, int instructionIndex, out IReadOnlyList<SdfPathEdge> edges) {
        if (TryFindByInstruction(entries: paths.AsSpan(), found: out var match, indexOf: static entry => entry.InstructionIndex, instructionIndex: instructionIndex)) {
            edges = match.Edges;
            return true;
        }

        edges = [];
        return false;
    }
}
