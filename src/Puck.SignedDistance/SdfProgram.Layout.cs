namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    /// <summary>Returns the vector the per-shape bound table starts at: right after the instruction data. The one C#
    /// statement of the bound table's place; the kernels read the same sum as <c>SDF_PROGRAM_BOUNDS_OFFSET</c>, which
    /// <c>SdfIsaHlsl</c> generates beside the lanes and counts it adds.</summary>
    /// <param name="dataOffset">The data table's vector (the header's data offset lane).</param>
    /// <param name="instructions">The instruction rows the header declares (its instruction count lane).</param>
    /// <returns>The bound table's first vector.</returns>
    public static int BoundsVectorOf(int dataOffset, int instructions) => (dataOffset + (InstructionDataVectors * instructions));
    // The packed stream's field sections in vectors: the one statement of the field's layout. The tables the kernels find
    // from the header's counts (the instruction rows, their data and bounds, the segment directory, the instance directory
    // and the world-segment list after it) stand where those counts put them; every table after them is found by an
    // absolute vector the stream carries (the rigid plan's directory in the segment header, the part table in the
    // instance header, every heap record in the row or entry that names it), so its place is the layout's to choose.
    //
    // Rows and DirectoryRows are the rows the header and the segment header declare, Instances the instance count the
    // instance header declares, InstanceRoom the instance rows reserved after the directory (the world-segment list's
    // header lies inside that reserve when the count is below it, and moves with the count), and HeapVectors the field
    // heap's size. A program packed at its own counts declares its exact counts with InstanceRoom = Instances; one packed
    // at a composition's seats declares the rooms SdfProgramSegments provisioned (SdfProgramPlacement), so a segment that
    // comes or goes moves no table base. The appearance section follows the heap (SdfAppearance.Pack).
    internal readonly record struct Layout(
        int Rows,
        int DirectoryRows,
        int Instances,
        int InstanceRoom,
        int WorldSegments,
        int HeapVectors
    ) {
        public int DataOffset => (ProgramHeaderVectors + Rows);
        public int BoundsOffset => BoundsVectorOf(dataOffset: DataOffset, instructions: Rows);
        public int SegmentOffset => checked((BoundsOffset + (BoundRecordVectors * Rows)));
        public int InstanceOffset => checked(((SegmentOffset + DirectoryHeaderVectors) + (BoundRecordVectors * DirectoryRows)));
        public int WorldSegmentOffset => checked(((InstanceOffset + DirectoryHeaderVectors) + (BoundRecordVectors * Instances)));
        public int RigidPlanOffset => checked((((InstanceOffset + DirectoryHeaderVectors) + (BoundRecordVectors * InstanceRoom)) + DirectoryHeaderVectors + WorldSegments));
        public int PartProgramOffset => checked((RigidPlanOffset + DirectoryRows));
        public int HeapOffset => checked(((PartProgramOffset + 1) + InstanceRoom));
        public int MaterialOffset => checked((HeapOffset + HeapVectors));

        // The layout of a program of this many instances packed at a placement's rooms.
        public static Layout At(SdfProgramPlacement placement, int instances) => new(
            DirectoryRows: placement.DirectoryRows,
            HeapVectors: placement.HeapVectors,
            InstanceRoom: placement.Instances,
            Instances: instances,
            Rows: placement.Rows,
            WorldSegments: 0
        );
        // The most a program of these counts packs, with every count only analysis decides at its ceiling: a world segment
        // per directory segment, and the heap at the bound HeapVectorBoundOf states for its instructions and side tables.
        // A capacity read from it holds every emission of the same tables, however a later one's analysis falls.
        public static Layout Ceiling(int instructions, int segments, int instances, int heapVectors) => new(
            DirectoryRows: segments,
            HeapVectors: heapVectors,
            InstanceRoom: instances,
            Instances: instances,
            Rows: instructions,
            WorldSegments: segments
        );
        // The words a capacity probe reserves for a stream of this layout and an appearance section of these vectors, with
        // the path words a probe reserves beyond the paths declared.
        public int CapacityWords(int appearanceVectors, int reservedPathWords) => checked((((MaterialOffset + appearanceVectors) * WordsPerVector) + reservedPathWords));
    }
}
