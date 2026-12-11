using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

// What a retained segment can take of each lane it is seated in (SdfProgramSegments), read from the segment as emitted,
// and where one packing of a program writes each record (Seats): at a composition's seats (SdfProgramPlacement), or at
// the program's own counts.
public sealed partial class SdfProgram {
    // The seats this program's stream is packed at, or null for a program packed at its own counts: one built outside a
    // composition, and one that holds instructions no instance owns (a seat names an instance range, so the world's
    // segments have none). A program that takes another appearance (WithAppearance) takes the placement it was linked
    // at, whose field seats are this one's.
    private SdfProgramPlacement? m_placement;

    /// <summary>Gets whether the packed stream stands at a composition's seats: its tables are declared at the rooms the
    /// composition provisioned and each segment's rows stand where its seats say, so the stream holds rows no reader
    /// reaches, and a later program of the same composition differs from this one only in the segments that changed.
    /// <see langword="false"/> for a stream packed at the program's own counts.</summary>
    public bool Seated => (m_placement is not null);

    /// <summary>Adds to <paramref name="runs"/> every word a reader that holds <paramref name="previous"/>'s words must write
    /// to hold this program's, named from the seats both programs' segments stand at rather than from a compare of the
    /// two streams: the words of each segment seated where <paramref name="previous"/> held no segment are owed whole, and
    /// the words of a seat <paramref name="previous"/> held exactly, and the tables every program holds (the header, the
    /// directories' headers, the instance directory and the part table), only where they differ. A row no segment holds
    /// is never read, so it is owed nothing, whatever it holds.</summary>
    /// <param name="previous">The program the reader holds, whose words it holds wherever a segment of
    /// <paramref name="previous"/> stood: each upload writes those, and these runs keep it so.</param>
    /// <param name="runs">The runs, in words of the whole stream (<see cref="FieldWords"/> then
    /// <see cref="ShadingWords"/>).</param>
    /// <returns><see langword="true"/> when both programs are seated (<see cref="Seated"/>) at the same rooms, so the runs
    /// were added; otherwise nothing is added and the caller compares the streams.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">A program owns native storage and its last claim was released.</exception>
    public bool TryAddRunsFrom(SdfProgram previous, Puck.Abstractions.Gpu.GpuUploadRuns runs) {
        ArgumentNullException.ThrowIfNull(argument: previous);
        ArgumentNullException.ThrowIfNull(argument: runs);
        if ((m_placement is not { } placement) || (previous.m_placement is not { } held) || (placement.Rows != held.Rows) ||
            (placement.DirectoryRows != held.DirectoryRows) || (placement.Instances != held.Instances) || (placement.HeapVectors != held.HeapVectors) ||
            (placement.Materials != held.Materials) || (placement.AppearanceVectors != held.AppearanceVectors)) {
            return false;
        }
        var field = FieldWords;
        var shading = ShadingWords;
        var heldField = previous.FieldWords;
        var heldShading = previous.ShadingWords;

        if ((field.Length != heldField.Length) || (shading.Length != heldShading.Length)) { return false; }
        var layout = Layout.At(instances: m_instances.Length, placement: placement);
        var heldLayout = Layout.At(instances: previous.m_instances.Length, placement: held);
        var appearanceHeap = (layout.MaterialOffset + (SdfAppearance.MaterialVectorsPerEntry * placement.Materials));
        var shares = SharesField(other: previous);
        Span<(int Start, int Length)> lanes = stackalloc (int Start, int Length)[SdfProgramPlacement.Span.Lanes];
        var heldRanges = new HashSet<(int Start, int Length)>();

        foreach (var span in held.Spans) {
            span.WordRangesOf(appearanceHeap: appearanceHeap, layout: heldLayout, ranges: lanes);
            foreach (var range in lanes) {
                if (range.Length > 0) { _ = heldRanges.Add(item: range); }
            }
        }
        var owed = new List<(int Start, int Length, bool Compare)>();

        if (!shares) {
            owed.Add(item: (0, (ProgramHeaderVectors * WordsPerVector), true));
            owed.Add(item: ((layout.SegmentOffset * WordsPerVector), (DirectoryHeaderVectors * WordsPerVector), true));
            owed.Add(item: ((layout.InstanceOffset * WordsPerVector), ((layout.RigidPlanOffset - layout.InstanceOffset) * WordsPerVector), true));
            owed.Add(item: ((layout.PartProgramOffset * WordsPerVector), ((layout.HeapOffset - layout.PartProgramOffset) * WordsPerVector), true));
        }
        foreach (var span in placement.Spans) {
            span.WordRangesOf(appearanceHeap: appearanceHeap, layout: layout, ranges: lanes);
            for (var lane = (shares ? SdfProgramPlacement.Span.FieldLanes : 0); (lane < SdfProgramPlacement.Span.Lanes); lane++) {
                if (lanes[lane].Length > 0) { owed.Add(item: (lanes[lane].Start, lanes[lane].Length, heldRanges.Contains(item: lanes[lane]))); }
            }
        }
        owed.Sort(comparison: static (left, right) => left.Start.CompareTo(value: right.Start));
        foreach (var (start, length, compare) in owed) {
            if (!compare) {
                runs.Add(length: length, start: start);
            } else if (start < field.Length) {
                _ = runs.AddDifferences(current: field.Slice(length: length, start: start), previous: heldField.Slice(length: length, start: start), startWord: start);
            } else {
                _ = runs.AddDifferences(current: shading.Slice(length: length, start: (start - field.Length)), previous: heldShading.Slice(length: length, start: (start - field.Length)), startWord: start);
            }
        }
        return true;
    }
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
        return checked((int)(vectors + SideTableVectorsOf(curves: curves, paths: paths, polygons: polygons)));
    }
    // The heap vectors side tables take: a convex polygon's vertices two to a vector, a sweep curve's fixed record and a
    // path's two vectors an edge.
    private static long SideTableVectorsOf(ReadOnlySpan<(int InstructionIndex, Vector2[] Vertices)> polygons, ReadOnlySpan<SdfSweepCurve> curves, ReadOnlySpan<SdfCompiledPath> paths) {
        var vectors = (((long)SweepCurveVectorsPerEntry) * curves.Length);

        foreach (var (_, vertices) in polygons) { vectors += vertices.Length.CeilingDivide(divisor: 2); }
        foreach (var path in paths) { vectors += (2L * path.Edges.Count); }
        return vectors;
    }

    // Where one packing writes each record: an instruction's row, a directory segment's row, and each heap record's
    // vector, taken from the cursor of the span that owns it. At a placement every span is a linked segment; at the
    // program's own counts one span holds everything, rows and directory rows are the indices themselves, and the heap
    // is laid in the order the records are allocated.
    //
    // Invariant: every row, directory row and heap vector a span hands out lies inside the span's seats, so two segments
    // never write one word and a segment's words move only when its seats do. Enforced here, with
    // InvalidOperationException: At refuses a placement whose spans do not cover the program's instances or whose rows or
    // directory rows a span overruns, and Allocate refuses a span past its heap seat; each names a bound SegmentStartsOf or
    // HeapVectorBoundOf failed to hold. Seats in different spans are disjoint by SdfProgramSegments (Seats.TakeAt).
    private sealed class Seats {
        // The row of each instruction, or null where rows are the indices.
        private readonly int[]? m_rows;
        // The span of each instance, or null where one span holds everything; -1 for a vacant instance.
        private readonly int[]? m_spanOfInstance;
        private readonly int[] m_heapCursor;
        private readonly int[] m_heapEnd;

        private Seats(Layout layout, int[]? rows, int[]? spanOfInstance, int[] directoryRows, int[] heapCursor, int[] heapEnd) {
            Layout = layout;
            m_rows = rows;
            m_spanOfInstance = spanOfInstance;
            DirectoryRows = directoryRows;
            m_heapCursor = heapCursor;
            m_heapEnd = heapEnd;
        }

        public Layout Layout { get; }
        // The row of each directory segment.
        public int[] DirectoryRows { get; }
        // The row of each instruction, or null where rows are the indices.
        public int[]? Rows => m_rows;
        public int Row(int instruction) => ((m_rows is null) ? instruction : m_rows[instruction]);
        // The row one past an instruction range's last, the range lying in one span.
        public int EndRow(int first, int end) => ((end > first) ? (Row(instruction: first) + (end - first)) : Row(instruction: first));
        public int SpanOfInstance(int instance) => ((m_spanOfInstance is null) ? 0 : m_spanOfInstance[instance]);
        // The span that owns an instruction of a program whose owners are known.
        public int SpanOfInstruction(int[] owners, int instruction) => ((owners[instruction] < 0) ? 0 : SpanOfInstance(instance: owners[instruction]));

        // The next vectors of a span's heap seat.
        public int Allocate(int span, int vectors) {
            var start = m_heapCursor[span];
            var end = checked((start + vectors));

            if (end > m_heapEnd[span]) {
                throw new InvalidOperationException(message: $"Segment {span} packs past the heap vectors its seat holds (vector {end} past {m_heapEnd[span]}): the bound HeapVectorBoundOf states for its instructions did not hold.");
            }
            m_heapCursor[span] = end;
            return start;
        }

        // The seats of a program packed at its own counts: one span, rows and directory rows the indices themselves, and
        // a heap of exactly the vectors its records take.
        public static Seats Own(int instructions, int instances, List<BoundRecord> segments, int worldSegments, int heapVectors) {
            var directory = new int[segments.Count];

            for (var index = 0; (index < directory.Length); index++) { directory[index] = index; }
            var layout = new Layout(
                DirectoryRows: segments.Count,
                HeapVectors: heapVectors,
                InstanceRoom: instances,
                Instances: instances,
                Rows: instructions,
                WorldSegments: worldSegments
            );

            return new Seats(directoryRows: directory, heapCursor: [layout.HeapOffset], heapEnd: [layout.MaterialOffset], layout: layout, rows: null, spanOfInstance: null);
        }
        // The seats a placement gives a program none of whose instructions is the world's.
        public static Seats At(SdfProgramPlacement placement, SdfInstanceRange[] instances, int instructions, List<BoundRecord> segments) {
            if ((instances.Length > placement.Instances) || (instructions > placement.Rows)) {
                throw new InvalidOperationException(message: $"A placement of {placement.Instances} instance row(s) and {placement.Rows} instruction row(s) cannot seat {instances.Length} instance(s) and {instructions} instruction(s).");
            }
            var spans = placement.Spans;
            var spanOfInstance = new int[instances.Length];
            var first = new int[spans.Length];

            Array.Fill(array: spanOfInstance, value: -1);
            Array.Fill(array: first, value: -1);
            for (var span = 0; (span < spans.Length); span++) {
                var seat = spans[span];

                // A segment of no instances holds no ordinal; its base is only where the top stood when it was emitted.
                if ((seat.InstanceCount > 0) && ((seat.InstanceBase + seat.InstanceCount) > instances.Length)) {
                    throw new InvalidOperationException(message: $"Segment {span}'s instances [{seat.InstanceBase}, {seat.InstanceBase + seat.InstanceCount}) lie past the program's {instances.Length}.");
                }
                for (var instance = seat.InstanceBase; (instance < (seat.InstanceBase + seat.InstanceCount)); instance++) {
                    spanOfInstance[instance] = span;
                    if ((instances[instance].End > instances[instance].First) && (first[span] < 0)) { first[span] = instances[instance].First; }
                }
            }
            var rows = new int[instructions];

            for (var instance = 0; (instance < instances.Length); instance++) {
                var range = instances[instance];

                if (range.End <= range.First) { continue; }
                var span = spanOfInstance[instance];

                if (span < 0) { throw new InvalidOperationException(message: $"Instance {instance} holds instructions but no segment seats it."); }
                var seat = spans[span];

                if ((range.End - first[span]) > seat.Rows) {
                    throw new InvalidOperationException(message: $"Segment {span} links more instructions than the {seat.Rows} rows its seat holds.");
                }
                for (var instruction = range.First; (instruction < range.End); instruction++) { rows[instruction] = (seat.RowBase + (instruction - first[span])); }
            }
            var directory = new int[segments.Count];
            var taken = new int[spans.Length];

            for (var index = 0; (index < segments.Count); index++) {
                var span = spanOfInstance[segments[index].InstanceIndex];
                var seat = spans[span];

                if (taken[span] >= seat.DirectoryRows) {
                    throw new InvalidOperationException(message: $"Segment {span} packs more directory segments than the {seat.DirectoryRows} its seat holds: the bound SegmentStartsOf states for its instructions did not hold.");
                }
                directory[index] = (seat.DirectoryBase + taken[span]++);
            }
            var layout = Layout.At(instances: instances.Length, placement: placement);
            var heapCursor = new int[spans.Length];
            var heapEnd = new int[spans.Length];

            for (var span = 0; (span < spans.Length); span++) {
                heapCursor[span] = (layout.HeapOffset + spans[span].HeapBase);
                heapEnd[span] = (heapCursor[span] + spans[span].HeapVectors);
            }
            return new Seats(directoryRows: directory, heapCursor: heapCursor, heapEnd: heapEnd, layout: layout, rows: rows, spanOfInstance: spanOfInstance);
        }
    }
}
