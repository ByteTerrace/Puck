namespace Puck.SignedDistance;

// Where the segments of a composition stand in the packed stream (SdfProgramSegments seats them; SdfProgram.PackField and
// SdfAppearance.Pack write at these addresses). A program built with one declares its tables at the rooms here, not at its
// own counts, and writes each segment's rows where the segment's seats say, so a segment that comes, goes or changes moves
// no other segment's words. Immutable.
//
// Invariant: every address a span names is the segment's alone for as long as a composition holds the segment at those
// seats, and lies inside the room of its lane. The spans that hold instances are in ascending order of their instance
// ordinals, and their directory rows ascend with them, which is the order the field interpreter walks the segment
// directory in (mapCore's merge refuses a directory index that does not ascend).
internal sealed class SdfProgramPlacement {
    // One linked segment's seats. Rows are instruction rows (a header, its data and its shape bound); directory rows are
    // entries of the segment directory and of the rigid plan's directory beside it; heap vectors hold what the field
    // locates by an absolute vector (rigid leaves, side tables, part leaves and bindings), counted from the field heap's
    // first; appearance vectors hold what its material rows locate the same way (paints, their side tables, shade
    // programs), counted from the appearance section's first.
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
    );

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
    // The material rows the material table holds room for, and the appearance vector the table starts at.
    public required int Materials { get; init; }
    public required int MaterialTable { get; init; }
    // The appearance section's vectors: one past the highest any span or the material table holds.
    public required int AppearanceVectors { get; init; }

    // Whether another placement seats the same field: the same rooms and, span for span, the same instances at the same
    // rows, directory rows and heap vectors. Two programs of one field key packed under placements that differ here hold
    // different field words.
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

            if ((mine.InstanceBase != theirs.InstanceBase) || (mine.InstanceCount != theirs.InstanceCount) || (mine.RowBase != theirs.RowBase) ||
                (mine.DirectoryBase != theirs.DirectoryBase) || (mine.HeapBase != theirs.HeapBase)) {
                return false;
            }
        }
    }
}
