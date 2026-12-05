namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    private readonly RootFrame[]? m_rootFrames;

    internal ReadOnlyMemory<RootFrame> RootFrames => m_rootFrames;

    /// <summary>Gets the point instructions the generic walk can skip in a full, unculled evaluation.</summary>
    public int SharedRootInstructionSavings {
        get {
            var key = 0;
            var saved = 0;

            foreach (var frame in RootFrames.Span) {
                if (frame.Length == 0) { continue; }
                if (frame.Key == key) { saved += frame.Length; }
                key = frame.Key;
            }

            return saved;
        }
    }

    internal readonly record struct RootFrame(int Key, int Length);

    // The admitted tape stays the source for bounds, projections and bake keys. A run of segments may share a prefix
    // only when each ResetPoint reproduces the exact same sequence of similarity transforms inside one owner.
    // A skipped segment never has to initialize the frame: the first segment actually read still has its prefix.
    private RootFrame[]? FindRootFrames(int[] instructionOwners, List<(int Start, int End)> ranges) {
        var instructions = InstructionRows;
        RootFrame[]? frames = null;

        for (var first = 0; (first + 1 < ranges.Count); first++) {
            var (start, last) = ranges[first];
            var owner = instructionOwners[start];
            var length = ((instructionOwners[ranges[first + 1].Start] == owner)
                ? SharedPrefix(instructions: instructions, last: last, nextEnd: ranges[first + 1].End, nextStart: ranges[first + 1].Start, start: start)
                : 0);

            if (length == 0) { continue; }

            frames ??= new RootFrame[instructions.Length];
            var frame = new RootFrame(Key: (start + 1), Length: length);

            frames[start] = frame;

            do {
                frames[ranges[++first].Start] = frame;
            } while ((first + 1 < ranges.Count) &&
                (instructionOwners[ranges[first + 1].Start] == owner) &&
                (SharedPrefix(instructions: instructions, last: (start + length + 1), nextEnd: ranges[first + 1].End, nextStart: ranges[first + 1].Start, start: start) == length));
        }

        return frames;
    }

    // Finds shared ResetPoint prefixes across a single-owner projected instruction stream.
    internal static RootFrame[]? FindRootFrames(ReadOnlySpan<SdfInstruction> instructions) {
        if (instructions.Length < 4) { return null; }

        RootFrame[]? frames = null;
        var start = 0;

        while (start < instructions.Length) {
            var last = SegmentEnd(instructions: instructions, start: start);
            var nextStart = (last + 1);

            if (nextStart >= instructions.Length) { break; }

            var nextEnd = SegmentEnd(instructions: instructions, start: nextStart);
            var length = SharedPrefix(instructions: instructions, last: last, nextEnd: nextEnd, nextStart: nextStart, start: start);

            if (length == 0) {
                start = nextStart;
                continue;
            }

            frames ??= new RootFrame[instructions.Length];
            var frame = new RootFrame(Key: (start + 1), Length: length);

            frames[start] = frame;
            frames[nextStart] = frame;

            var cursor = (nextEnd + 1);

            while (cursor < instructions.Length) {
                var cursorEnd = SegmentEnd(instructions: instructions, start: cursor);

                if (SharedPrefix(instructions: instructions, last: (start + length + 1), nextEnd: cursorEnd, nextStart: cursor, start: start) != length) {
                    break;
                }

                frames[cursor] = frame;
                cursor = (cursorEnd + 1);
            }

            start = cursor;
        }

        return frames;

        static int SegmentEnd(ReadOnlySpan<SdfInstruction> instructions, int start) {
            var end = start;

            while (((end + 1) < instructions.Length) && (instructions[(end + 1)].Op != SdfOp.ResetPoint)) { end++; }
            return end;
        }
    }

    private static int SharedPrefix(ReadOnlySpan<SdfInstruction> instructions, int start, int last, int nextStart, int nextEnd) {
        if ((instructions[start].Op != SdfOp.ResetPoint) ||
            (instructions[nextStart].Op != SdfOp.ResetPoint)) { return 0; }

        var limit = Math.Min(val1: (last - start - 1), val2: (nextEnd - nextStart - 1));
        var length = 0;

        while (length < limit) {
            var left = instructions[(start + length + 1)];
            var right = instructions[(nextStart + length + 1)];

            if ((left != right) || !IsRootFrameTransform(instruction: left)) { break; }
            length++;
        }

        return length;
    }

    private static bool IsRootFrameTransform(SdfInstruction instruction) => SdfFieldOps.RigidPlanOf(value: instruction.Op) switch {
        SdfRigidPlanAction.Translate or SdfRigidPlanAction.Rotate or SdfRigidPlanAction.TransformDynamic => true,
        SdfRigidPlanAction.Scale =>(MathF.Abs(x: instruction.Data0.X) == MathF.Abs(x: instruction.Data0.Y)) &&
            (MathF.Abs(x: instruction.Data0.X) == MathF.Abs(x: instruction.Data0.Z)),
        _ => false,
    };
}
