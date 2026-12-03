namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    /// <summary>Returns the vector the per-shape bound table starts at: right after the instruction data. The one C#
    /// statement of the bound table's place; the kernels read the same sum as <c>SDF_PROGRAM_BOUNDS_OFFSET</c>, which
    /// <c>SdfIsaHlsl</c> generates beside the lanes and counts it adds.</summary>
    /// <param name="dataOffset">The data table's vector (the header's data offset lane).</param>
    /// <param name="instructions">The instruction count (the header's instruction count lane).</param>
    /// <returns>The bound table's first vector.</returns>
    public static int BoundsVectorOf(int dataOffset, int instructions) => (dataOffset + (InstructionDataVectors * instructions));
    // The packed stream's field sections in vectors, from the counts that size them: the one statement of the field's
    // layout. The constructor packs at these offsets from a program's exact counts, and SdfProgramBuilder.MeasureCapacity
    // bounds PartCompilationWordCapacity from upper counts it reads off the builder, so a capacity probe never packs. No
    // appearance count sizes a field section: the appearance section follows the part programs (SdfAppearance.VectorsOf).
    internal readonly record struct Layout(
        int Instructions,
        int Segments,
        int Instances,
        int WorldSegments,
        int RigidLeaves,
        int ConvexPolygonVectors,
        int SweepCurves,
        int PathEdges
    ) {
        public int DataOffset => (ProgramHeaderVectors + Instructions);
        public int BoundsOffset => BoundsVectorOf(dataOffset: DataOffset, instructions: Instructions);
        public int SegmentOffset => (BoundsOffset + (BoundRecordVectors * Instructions));
        public int InstanceOffset => ((SegmentOffset + DirectoryHeaderVectors) + (BoundRecordVectors * Segments));
        public int WorldSegmentOffset => ((InstanceOffset + DirectoryHeaderVectors) + (BoundRecordVectors * Instances));
        public int RigidPlanOffset => ((WorldSegmentOffset + DirectoryHeaderVectors) + WorldSegments);
        public int ConvexPolygonOffset => ((RigidPlanOffset + Segments) + (3 * RigidLeaves));
        public int SweepOffset => (ConvexPolygonOffset + ConvexPolygonVectors);
        public int PathOffset => (SweepOffset + (SweepCurveVectorsPerEntry * SweepCurves));
        public int PartProgramOffset => checked((PathOffset + (2 * PathEdges)));

        // This layout with the counts only analysis decides at their ceilings: world segments at the segments, and rigid
        // leaves at two per shape (a leaf and its fold extension). A capacity read from it holds every emission of the
        // same tables, however a later one's analysis falls, as the part programs' reserve below does for compilation.
        public Layout AtAnalysisCeilings(int shapes) => (this with { RigidLeaves = checked((2 * shapes)), WorldSegments = Segments });

        // A probe cannot rely on shared or ineligible parts staying that way in every later emission. Each leaf needs
        // at least ResetPoint + ShapeBlend, so its shared record plus placement binding consume at most Instructions
        // vectors in total, even if no two placements share geometry. The appearance section follows the part programs.
        public int PartCompilationWordCapacity(int reservedPathWords, int appearanceVectors) => checked((((PartProgramOffset + ((Instances == 0)
            ? 0
            : ((1 + Instances) + Instructions)) + appearanceVectors) * WordsPerVector) + reservedPathWords));
    }
}
