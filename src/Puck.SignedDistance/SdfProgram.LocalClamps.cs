namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    private readonly float[]? m_shapeStepScales;

    /// <summary>Gets how many shape candidates the program clamps before a hard composition.</summary>
    public int ShapeStepClampCount => (m_shapeStepScales?.Count(predicate: static scale => (scale > 0f)) ?? 0);

    /// <summary>Gets the positive Lipschitz multiplier applied to a shape before a hard composition, or one.</summary>
    /// <param name="instructionIndex">The shape's instruction index.</param>
    public float ShapeStepScaleAt(int instructionIndex) =>
        ((m_shapeStepScales?[instructionIndex] is float scale && scale > 0f) ? scale : 1f);

    // The step scales of the clamped shapes among the instructions no instance owns, each by its place among those
    // instructions, in program order; empty for a program that clamps none there. Found once, where the program is built
    // (WorldShapeStepScales), for a change set to compare (WorldShapeStepScalesMatch).
    private readonly (int Row, float Scale)[] m_worldShapeStepScales;

    // Whether the program clamps any shape before a hard composition: two programs neither of which does take the same
    // step scale, one, at every shape.
    internal bool ClampsShapes => (m_shapeStepScales is not null);

    // Whether the shapes of the instance at an ordinal take the same step scales here as in another program, as each
    // program computed them after its admission rewrote its instructions (ShapeStepScaleAt): false where either program
    // lacks the ordinal or the two instances hold different numbers of instructions. A change set reads this for the
    // segments both programs hold (SdfProgramChanges.Between), so what it names is what the programs compute, never an
    // estimate from the instructions as emitted.
    internal bool ShapeStepScalesMatch(SdfProgram other, int instance) {
        ArgumentNullException.ThrowIfNull(argument: other);
        if (((uint)instance >= (uint)m_instances.Length) || ((uint)instance >= (uint)other.m_instances.Length)) { return false; }

        var (mine, theirs) = (m_instances[instance], other.m_instances[instance]);
        var count = (mine.End - mine.First);

        if (count != (theirs.End - theirs.First)) { return false; }

        var (held, others) = (m_shapeStepScales, other.m_shapeStepScales);

        // A program that clamps no shape holds no array: every scale reads zero, the stored form of "none".
        if (held is null) { return ((others is null) || (others.AsSpan(start: theirs.First, length: count).IndexOfAnyExcept(value: 0f) < 0)); }
        if (others is null) { return (held.AsSpan(start: mine.First, length: count).IndexOfAnyExcept(value: 0f) < 0); }
        return held.AsSpan(start: mine.First, length: count).SequenceEqual(other: others.AsSpan(start: theirs.First, length: count));
    }
    // Whether the instructions no instance owns take the same step scales here as in another program, place by place.
    internal bool WorldShapeStepScalesMatch(SdfProgram other) {
        ArgumentNullException.ThrowIfNull(argument: other);
        return m_worldShapeStepScales.AsSpan().SequenceEqual(other: other.m_worldShapeStepScales);
    }
    // The clamped shapes among the instructions no instance owns (`owners`, -1 for those), numbered by their place among
    // them over the program's runs of one owner (`ranges`, inclusive ends, in order).
    private static (int Row, float Scale)[] WorldShapeStepScales(float[]? scales, int[] owners, List<(int Start, int End)> ranges) {
        if (scales is null) { return []; }

        List<(int Row, float Scale)>? found = null;
        var row = 0;

        foreach (var (start, end) in ranges) {
            if (owners[start] >= 0) { continue; }
            for (var index = start; (index <= end); index++, row++) {
                if (scales[index] > 0f) { (found ??= []).Add(item: (row, scales[index])); }
            }
        }
        return ((found is null) ? [] : [.. found]);
    }

    // A hard blend reads only signs for the zero set. Walk backwards to mark any candidate whose magnitude can
    // reach a later soft blend or field edit, including one that consumes the candidate's enclosing scope.
    private static bool[] FindMagnitudeReaders(Span<SdfInstruction> instructions) {
        var readers = new bool[instructions.Length];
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
                } else {
                    readers[index] = readsMagnitude[depth];
                }
            } else if ((SdfOpRoles.Of(op: instruction.Op) == SdfOpRole.Field) &&
                (SdfFieldOps.StreamOf(value: instruction.Op) != SdfReliefStreamRole.ReliefRow)) {
                readsMagnitude[depth] = true;
            }
        }

        return readers;
    }
}
