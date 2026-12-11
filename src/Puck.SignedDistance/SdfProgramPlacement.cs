namespace Puck.SignedDistance;

// Where the segments of a composition stand in the packed stream (SdfProgramSegments seats them; SdfProgram.PackField and
// SdfAppearance.Pack write at these addresses). A program built with one declares its tables at the rooms here, not at its
// own counts (SdfProgram.Layout), and writes each segment's rows where the segment's seats say, so a segment that comes,
// goes or changes moves no other segment's words. Immutable.
//
// Invariant: every address a span names is the segment's alone for as long as a composition holds the segment at those
// seats, and lies inside the room of its lane. The spans that hold instances are in ascending order of their instance
// ordinals, and their directory rows ascend with them, which is the order the field interpreter walks the segment
// directory in (mapCore refuses a directory index that does not ascend). SdfProgramSegments enforces both where it takes a
// seat (Seats.TakeAt for every lane; the directory gap between a segment's instance neighbours for the order); the program
// checks every span against what it packs and refuses one that does not hold it.
internal sealed class SdfProgramPlacement {
    // One linked segment's seats. Rows are instruction rows (a header, its data and its shape bound); directory rows are
    // entries of the segment directory and of the rigid plan's directory beside it; heap vectors hold what the field
    // locates by an absolute vector (rigid leaves, side tables, part leaves and bindings), counted from the field heap's
    // first; appearance vectors hold what its material rows locate the same way (paints, their side tables, shade
    // programs), counted from the appearance heap's first, which follows the material table.
    internal readonly record struct Span(
        int InstanceBase,
        int InstanceCount,
        int RowBase,
        int Rows,
        int DirectoryBase,
        int DirectoryRows,
        int HeapBase,
        int HeapVectors,
        int MaterialBase,
        int MaterialCount,
        int AppearanceBase,
        int AppearanceVectors
    ) {
        // The words of the stream the span holds, by lane, at a layout whose field section is fieldWords long: its
        // instruction headers, data and bounds, its directory entries and rigid plan entries, its heap, its material rows
        // and its appearance heap, which starts at the vector appearanceHeap. A lane's range is empty where the span holds
        // none of it.
        public void WordRangesOf(SdfProgram.Layout layout, int appearanceHeap, Span<(int Start, int Length)> ranges) {
            const int Words = 4;

            ranges[0] = (((SdfProgram.ProgramHeaderVectors + RowBase) * Words), (Rows * Words));
            ranges[1] = (((layout.DataOffset + (SdfProgram.InstructionDataVectors * RowBase)) * Words), ((SdfProgram.InstructionDataVectors * Rows) * Words));
            ranges[2] = (((layout.BoundsOffset + (SdfProgram.BoundRecordVectors * RowBase)) * Words), ((SdfProgram.BoundRecordVectors * Rows) * Words));
            ranges[3] = ((((layout.SegmentOffset + SdfProgram.DirectoryHeaderVectors) + (SdfProgram.BoundRecordVectors * DirectoryBase)) * Words), ((SdfProgram.BoundRecordVectors * DirectoryRows) * Words));
            ranges[4] = (((layout.RigidPlanOffset + DirectoryBase) * Words), (DirectoryRows * Words));
            ranges[5] = (((layout.HeapOffset + HeapBase) * Words), (HeapVectors * Words));
            ranges[6] = (((layout.MaterialOffset + (SdfAppearance.MaterialVectorsPerEntry * MaterialBase)) * Words), ((SdfAppearance.MaterialVectorsPerEntry * MaterialCount) * Words));
            ranges[7] = (((appearanceHeap + AppearanceBase) * Words), (AppearanceVectors * Words));
        }
        // The lanes WordRangesOf names, and how many of them lie in the field section.
        public const int Lanes = 8;
        public const int FieldLanes = 6;
    }

    // The segments' seats, in link order.
    public required Span[] Spans { get; init; }
    // The instruction rows the stream declares.
    public required int Rows { get; init; }
    // The directory rows the stream declares.
    public required int DirectoryRows { get; init; }
    // The instance rows the stream holds room for; it declares the program's own count.
    public required int Instances { get; init; }
    // The field heap's vectors.
    public required int HeapVectors { get; init; }
    // The material rows the material table holds room for; it declares the program's own count.
    public required int Materials { get; init; }
    // The appearance heap's vectors, after the material table.
    public required int AppearanceVectors { get; init; }

    // The appearance section's vectors: the material table's room, then the appearance heap.
    public int AppearanceSectionVectors => checked(((SdfAppearance.MaterialVectorsPerEntry * Materials) + AppearanceVectors));

    // Whether another placement seats the same appearance: the same rooms and, span for span, the same materials at the
    // same appearance vectors.
    public bool SeatsAppearanceAs(SdfProgramPlacement? other) {
        if (other is null) { return false; }
        if (ReferenceEquals(objA: this, objB: other)) { return true; }
        if ((Materials != other.Materials) || (AppearanceVectors != other.AppearanceVectors) || (Spans.Length != other.Spans.Length)) { return false; }
        for (var index = 0; (index < Spans.Length); index++) {
            var (mine, theirs) = (Spans[index], other.Spans[index]);

            if ((mine.MaterialBase != theirs.MaterialBase) || (mine.MaterialCount != theirs.MaterialCount) ||
                (mine.AppearanceBase != theirs.AppearanceBase) || (mine.AppearanceVectors != theirs.AppearanceVectors)) {
                return false;
            }
        }
        return true;
    }
    // Whether another placement seats the same field: the same rooms and, span for span, the same instances at the same
    // rows, directory rows and heap vectors. Two programs of one field key packed under placements that differ here hold
    // different field words; appearance seats are not compared, since a program sharing a field packs its own appearance.
    public bool SeatsFieldAs(SdfProgramPlacement? other) {
        if (other is null) { return false; }
        if (ReferenceEquals(objA: this, objB: other)) { return true; }
        if ((Rows != other.Rows) || (DirectoryRows != other.DirectoryRows) || (Instances != other.Instances) || (HeapVectors != other.HeapVectors)) { return false; }
        var (left, right) = (0, 0);

        while (true) {
            while ((left < Spans.Length) && (Spans[left].InstanceCount == 0)) { left++; }
            while ((right < other.Spans.Length) && (other.Spans[right].InstanceCount == 0)) { right++; }
            if ((left == Spans.Length) || (right == other.Spans.Length)) { return ((left == Spans.Length) && (right == other.Spans.Length)); }
            var (mine, theirs) = (Spans[left++], other.Spans[right++]);

            // The lengths are compared with the bases: a delta compares the words of a seat both programs hold exactly, so a
            // program that took another's field must hold each field seat at the extent the field's words were packed at.
            if ((mine.InstanceBase != theirs.InstanceBase) || (mine.InstanceCount != theirs.InstanceCount) || (mine.RowBase != theirs.RowBase) || (mine.Rows != theirs.Rows) ||
                (mine.DirectoryBase != theirs.DirectoryBase) || (mine.DirectoryRows != theirs.DirectoryRows) || (mine.HeapBase != theirs.HeapBase) || (mine.HeapVectors != theirs.HeapVectors)) {
                return false;
            }
        }
    }
}
