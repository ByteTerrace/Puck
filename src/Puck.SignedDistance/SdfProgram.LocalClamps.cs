namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    private readonly float[]? m_shapeStepScales;

    /// <summary>Gets how many shape candidates the program clamps before a hard composition.</summary>
    public int ShapeStepClampCount => (m_shapeStepScales?.Count(predicate: static scale => (scale > 0f)) ?? 0);

    /// <summary>Gets the positive Lipschitz multiplier applied to a shape before a hard composition, or one.</summary>
    /// <param name="instructionIndex">The shape's instruction index.</param>
    public float ShapeStepScaleAt(int instructionIndex) =>
        ((m_shapeStepScales?[instructionIndex] is float scale && scale > 0f) ? scale : 1f);

    // A hard blend reads only signs for the zero set. Walk backwards to mark any candidate whose magnitude can
    // reach a later soft blend or field edit, including one that consumes the candidate's enclosing scope.
    private static bool[] FindMagnitudeReaders(Span<SdfInstruction> instructions) {
        var readers = new bool[instructions.Length];

        _ = WalkMagnitudeReaders(instructions: instructions, readers: readers);
        return readers;
    }
    // Whether a balanced run of instructions reads the magnitude of what stands before it at its outermost depth: a soft
    // blend or a field edit there, or a soft pop of a scope. Where it does, every hard shape before the run in a program
    // reads magnitude too, so it takes no step scale (FindMagnitudeReaders): a segment that does decides the shape step
    // scales of every segment linked before it (SdfProgramChanges.Between).
    internal static bool ReadsOuterMagnitude(ReadOnlySpan<SdfInstruction> instructions) => WalkMagnitudeReaders(instructions: instructions, readers: []);
    // The one walk both read: marks each shape whose magnitude a later instruction reads into `readers` (none when it is
    // empty) and returns whether the outermost depth reads magnitude from the run's start.
    private static bool WalkMagnitudeReaders(ReadOnlySpan<SdfInstruction> instructions, Span<bool> readers) {
        Span<bool> readsMagnitude = stackalloc bool[SdfProgramBuilder.MaxFieldScopeDepth + 1];
        var depth = 0;
        readsMagnitude[0] = false;

        for (var index = (instructions.Length - 1); index >= 0; index--) {
            var instruction = instructions[index];
            var action = SdfFieldOps.CompositionLipschitzOf(value: instruction.Op);

            if (action == SdfCompositionLipschitzAction.PushField) {
                depth--;
                continue;
            }
            if (action is SdfCompositionLipschitzAction.ShapeBlend or SdfCompositionLipschitzAction.PopField) {
                readsMagnitude[depth] |= !SdfFieldBlends.HardOf(value: ((SdfBlendOp)instruction.Blend));
                if (action == SdfCompositionLipschitzAction.PopField) {
                    readsMagnitude[depth + 1] = readsMagnitude[depth];
                    depth++;
                } else if (!readers.IsEmpty) {
                    readers[index] = readsMagnitude[depth];
                }
            } else if ((SdfOpRoles.Of(op: instruction.Op) == SdfOpRole.Field) &&
                (SdfFieldOps.StreamOf(value: instruction.Op) != SdfReliefStreamRole.ReliefRow)) {
                readsMagnitude[depth] = true;
            }
        }

        return readsMagnitude[0];
    }
}
