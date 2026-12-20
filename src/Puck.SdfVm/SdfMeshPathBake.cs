using Puck.Maths;
using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using BakeGate = Puck.SdfVm.SdfMeshBakeReport.Gate;
using BakeKind = Puck.SdfVm.SdfMeshBakeReport.Kind;
using BakeStage = Puck.SdfVm.SdfMeshBakeReport.Stage;

namespace Puck.SdfVm;

/// <summary>One dispatch of the mesh bake's field sampler: the lattice it samples and the instances it selects.</summary>
/// <param name="Origin">The position of the lattice's first sample: in world space, or in the slot's frame for a
/// non-negative <paramref name="Selector"/>.</param>
/// <param name="Cell">The spacing between samples along each axis, in world units.</param>
/// <param name="Dims">The samples along each axis.</param>
/// <param name="Selector">The selector of the group the lattice answers (<see cref="SdfMeshBakeGroup.Selector"/>), which
/// names the group to its answerer; the instances it samples are its <see cref="Selection"/>, and
/// <see cref="SdfMeshBakeGroup.WorldSelector"/> samples the segments no instance owns.</param>
/// <param name="Gradients">Whether the sampler measures the field's gradient at each sample: a points lattice's, at the
/// samples of the final lattice its contour reads one at.</param>
public readonly record struct SdfMeshBakeRequest(Vector3 Origin, Vector3 Cell, (int X, int Y, int Z) Dims, int Selector, bool Gradients) {
    /// <summary>Gets the lattice's local frame, independently of the instances selected by its mask.</summary>
    public int FrameSlot { get; init; } = ((Selector >= 0) ? Selector : -1);

    /// <summary>Gets how far each gradient tap lies from its sample along every axis, in the frame <see cref="Origin"/> is
    /// in: <see cref="SdfMeshBakeTaps.Spacing"/> of <see cref="Cell"/>. The bake kernel reads it from the lattice's record
    /// (<see cref="SdfMeshBakeBlock.Write"/>) and every CPU answer of the lattice starts from it, so where the taps lie is
    /// decided here alone.</summary>
    public float TapSpacing => SdfMeshBakeTaps.Spacing(cell: Cell);
    /// <summary>Gets the samples the dispatch writes.</summary>
    public int Samples => ((Window.Count == 0) ? ((Dims.X * Dims.Y) * Dims.Z) : Window.Count);

    internal (int First, int Count) Window { get; init; }
    // Final grid slabs carry materials even though their description requests gradients for planning.
    internal bool MaterialOnly { get; init; }
    internal bool WithMaterial { get; init; }
    internal bool WithGradient => (Gradients && !Points.IsEmpty);
    internal uint OutputMode => (WithGradient ? 3u : (MaterialOnly ? 2u : ((WithMaterial || (Slab >= 0)) ? 1u : 0u)));

    /// <summary>Number of bytes occupied by this lattice's output planes.</summary>
    public int OutputBytes => checked(((Samples * sizeof(uint)) * OutputWordsPerSample));

    internal int OutputWordsPerSample => OutputMode switch { 1 => 2, 3 => (Searches ? (1 + ((int)SdfEdgeRoot.AnswerWords)) : 4), _ => 1 };

    /// <summary>Writes the selected fields of one CPU sample into this lattice's output planes.</summary>
    /// <exception cref="InvalidOperationException">The lattice searches edges (<see cref="Searches"/>), whose samples
    /// <see cref="Search"/> answers.</exception>
    public void WriteSample(Span<byte> output, int local, float value, int material, Vector3 gradient) {
        if (Searches) { throw new InvalidOperationException(message: "A surface lattice's samples are its rows' searches; answer them with Search."); }

        var words = MemoryMarshal.Cast<byte, int>(span: output);
        var mode = OutputMode;

        words[local] = ((mode == 2) ? material : BitConverter.SingleToInt32Bits(value: value));
        if (mode == 1) { words[(Samples + local)] = material; }
        if (mode == 3) { MemoryMarshal.Cast<int, Vector3>(span: words[Samples..])[local] = gradient; }
    }

    /// <summary>Gets the edge rows a surface lattice searches, one a point (<see cref="SdfEdgeRoot.EdgeRow"/>; all zero
    /// for a plain sample), in the frame <see cref="Origin"/> is in; empty for every other lattice.</summary>
    public ReadOnlyMemory<Vector4> Edges {
        get => m_edges;
        init {
            m_edges = value;
            SearchedRows = SearchedIn(edges: value.Span);
        }
    }

    private readonly ReadOnlyMemory<Vector4> m_edges;

    /// <summary>Gets the rows of <see cref="Edges"/> the surface kernel searches: those whose edge row is not all zero.
    /// The rest are plain samples, answered by the gradient kernel.</summary>
    public int SearchedRows { get; private init; }

    // The instructions of the field the lattice's group samples, which its kernels' measured work is counted in
    // (SdfMeshBakeGpuWork); zero for a lattice no group asked.
    internal int Instructions { get; init; }

    // The rows of an edge table that are searched, not plain samples.
    internal static int SearchedIn(ReadOnlySpan<Vector4> edges) {
        var searched = 0;

        foreach (var edge in edges) { searched += ((edge != Vector4.Zero) ? 1 : 0); }
        return searched;
    }

    /// <summary>Gets whether the lattice searches its points' edges for their roots (a surface lattice of
    /// <see cref="SdfSampledLattice.SurfaceRows"/>), each sample answering its root's value and
    /// <see cref="SdfEdgeRoot.AnswerWords"/> words after the value plane.</summary>
    public bool Searches => (WithGradient && !Edges.IsEmpty);

    /// <summary>Answers a surface lattice on the CPU as the bake kernel answers it: every row searched by the rule both
    /// readers share (<see cref="SdfEdgeRoot.Search"/>), written in the kernel's output layout.</summary>
    /// <param name="output">The lattice's output planes, at least <see cref="OutputBytes"/> bytes.</param>
    /// <param name="probe">The field's reader, in the frame <see cref="Origin"/> is in.</param>
    /// <param name="tapped">One byte a sample, set to one where any of its probes took the four taps; empty to mark none.</param>
    /// <returns>The probes taken.</returns>
    /// <exception cref="InvalidOperationException">The lattice searches no edges.</exception>
    public long Search(Span<byte> output, SdfEdgeRootProbe probe, Span<byte> tapped = default) {
        if (!Searches) { throw new InvalidOperationException(message: "Only a surface lattice searches its rows."); }

        var words = MemoryMarshal.Cast<byte, float>(span: output[..OutputBytes]);

        var iso = SurfaceIso;

        return SdfEdgeRoot.Search(answers: words[Samples..], edges: Edges.Span, points: Points.Span,
            probe: ((iso == 0f) ? probe : Shifted), stepScale: StepScale, tapped: tapped, values: words[..Samples]);

        void Shifted(ReadOnlySpan<Vector3> points, Span<float> values, Span<Vector3> gradients, Span<byte> taps) {
            probe(points, values, gradients, taps);
            for (var i = 0; (i < values.Length); i++) { values[i] -= iso; }
        }
    }

    /// <summary>Gets the step scale of the field a surface lattice searches, in its frame: the reciprocal of the field's
    /// Lipschitz bound (<see cref="SdfProgram.StepScale"/>), so a measured end's value proves an edge holds no root
    /// (<see cref="SdfEdgeRoot.Search"/>); zero proves nothing.</summary>
    public float StepScale { get; init; }
    /// <summary>Gets the field value sought by this lattice's surface probes.</summary>
    public float SurfaceIso { get; init; }

    /// <summary>The work a sample that measures the gradient costs, in samples that do not: one walk of the field in
    /// forward mode (sdf-mesh-bake-gradient.comp.hlsl), whose value carries three partials through every operation. A
    /// sample whose walk meets an operation that keeps no derivatives still takes the stencil's five walks; the rate the
    /// bake measures its batches at absorbs them.</summary>
    public const int GradientCost = 2;
    /// <summary>The probes a surface lattice's row takes on average, as the bake prices it: one for a plain sample, about
    /// three for an edge's search (its Newton trials and, where none lies near the root, a final probe), in rows that are
    /// about half of each. A row's own search takes up to <see cref="SdfEdgeRoot.MostProbes"/>; the rate the bake
    /// measures its batches at absorbs the difference.</summary>
    public const int SurfaceProbes = 2;

    /// <summary>Gets the work the dispatch makes, in field walks of a sample that measures no gradient: one a sample,
    /// <see cref="GradientCost"/> a sample that measures the gradient, and <see cref="SurfaceProbes"/> times that a
    /// surface lattice's row.</summary>
    public int Taps => (TapsPerSample * Samples);

    internal int TapsPerSample => (Gradients ? (GradientCost * (Searches ? SurfaceProbes : 1)) : 1);
    internal int GpuTapsPerSample => (WithGradient ? TapsPerSample : 1);

    /// <summary>Gets the first plane along Z of its group's final lattice that a slab of it samples, or -1 for any other
    /// lattice. A slab keeps its final lattice's <see cref="Origin"/>: its sample at plane <c>z</c> of its own lies at
    /// <c>Origin + (x, y, Slab + z) * Cell</c>, where the whole lattice's would.</summary>
    public int Slab { get; init; } = -1;

    /// <summary>Returns where one of the lattice's samples lies, as the bake kernel places it: a points lattice's point,
    /// otherwise its grid position from <see cref="Origin"/>, a slab's planes counted from <see cref="Slab"/>.</summary>
    /// <param name="local">The sample's index within the lattice, from zero to <see cref="Samples"/>.</param>
    /// <returns>The sample's position, in the frame <see cref="Origin"/> is in.</returns>
    public Vector3 SampleAt(int local) {
        if (!Points.IsEmpty) {
            var point = Points.Span[local];

            return new Vector3(x: point.X, y: point.Y, z: point.Z);
        }
        local += Window.First;
        if (!Blocks.IsEmpty) {
            var (block, x, y, z) = BlockSample(local: local);
            var corner = Blocks.Span[block];

            return (Origin + (new Vector3(x: (corner.X + x), y: (corner.Y + y), z: (corner.Z + z)) * Cell));
        }

        return (Origin + (new Vector3(x: (local % Dims.X), y: ((local / Dims.X) % Dims.Y), z: ((local / (Dims.X * Dims.Y)) + Math.Max(val1: 0, val2: Slab))) * Cell));
    }
    /// <summary>Bounds every value in an axis-aligned box from the grid corners around its centre. A
    /// point list, a partial grid, or a box that may touch the surface yields no bound.</summary>
    /// <param name="samples">The coarse grid's signed field values, X first.</param>
    /// <param name="certificate">The field's step scale and the spatial error allowance for both lattices.</param>
    /// <param name="center">Centre of the target box, in this grid's frame.</param>
    /// <param name="half">Half extent of the target box, including the neighbours that could read it.</param>
    /// <param name="value">On success, a bound with the common sign and no greater magnitude than any value in the box.</param>
    /// <param name="band">Minimum field magnitude the bound must clear.</param>
    /// <returns>Whether the whole box is on one side of the surface and clear of the band.</returns>
    public bool TryEnclose(ReadOnlySpan<float> samples, SdfFieldCertificate certificate, Vector3 center, Vector3 half, out float value, float band = 0f) {
        value = default;
        if (!certificate.Enabled || !(band >= 0f) || !Points.IsEmpty || !Blocks.IsEmpty || (Window.First != 0) || (Slab >= 0) ||
            (samples.Length != ((((long)Dims.X) * Dims.Y) * Dims.Z)) || samples.IsEmpty ||
            !Vector3.GreaterThanAll(left: Cell, right: Vector3.Zero) || !Vector3.GreaterThanOrEqualAll(left: half, right: Vector3.Zero)) { return false; }
        var maximum = new Vector3(x: (Dims.X - 1), y: (Dims.Y - 1), z: (Dims.Z - 1));
        var grid = ((center - Origin) / Cell);

        if (!float.IsFinite(f: grid.LengthSquared())) { return false; }
        var nearest = Vector3.Clamp(value1: Vector3.Round(vector: grid), min: Vector3.Zero, max: maximum);
        var source = (((int)nearest.X) + (Dims.X * (((int)nearest.Y) + (Dims.Y * ((int)nearest.Z)))));
        var displacement = Vector3.Abs(value: (center - (Origin + (nearest * Cell))));
        var sample = samples[source];

        if (!float.IsFinite(f: sample)) { return false; }
        if (certificate.TryCertified(sample: sample, distance: (displacement + half).Length(), offset: 0f, value: out value) && (MathF.Abs(x: value) > band)) { return true; }

        // The nearest reading bounds the magnitude at the closest point in the box
        // from above. If that point cannot clear the band, no corner can prove it.
        var shortfall = (((band - MathF.Abs(x: sample)) * certificate.StepScale) - certificate.Padding);

        if ((shortfall >= 0f) && (Vector3.Max(value1: Vector3.Zero, value2: (displacement - half)).LengthSquared() <= (shortfall * shortfall))) { return false; }

        // The next sample can be farther from the surface as well as farther from
        // the box. Require a single reading to cover the entire padded box.
        var toward = (grid - nearest);
        var other = Vector3.Clamp(value1: (nearest + new Vector3(x: MathF.Sign(x: toward.X), y: MathF.Sign(x: toward.Y), z: MathF.Sign(x: toward.Z))), min: Vector3.Zero, max: maximum);
        var same = ((nearest.X == other.X) ? 1 : 0) | ((nearest.Y == other.Y) ? 2 : 0) | ((nearest.Z == other.Z) ? 4 : 0);

        for (var corner = 1; (corner < 8); corner++) {
            if ((corner & same) != 0) { continue; }
            var at = new Vector3(x: (((corner & 1) == 0) ? nearest.X : other.X),
                y: (((corner & 2) == 0) ? nearest.Y : other.Y), z: (((corner & 4) == 0) ? nearest.Z : other.Z));

            sample = samples[(((int)at.X) + (Dims.X * (((int)at.Y) + (Dims.Y * ((int)at.Z)))))];
            var room = (((MathF.Abs(x: sample) - band) * certificate.StepScale) - certificate.Padding);

            if (!(room > 0f)) { continue; }
            var farthest = (Vector3.Abs(value: (center - (Origin + (at * Cell)))) + half);

            if ((farthest.LengthSquared() < (room * room)) && certificate.TryCertified(sample: sample, distance: farthest.Length(), offset: 0f, value: out value) &&
                (MathF.Abs(x: value) > band)) { return true; }
        }
        return false;
    }

    /// <summary>Gets the surface points a points lattice samples, one a sample, in place of a grid, in the frame
    /// <see cref="Origin"/> is in; empty for a grid lattice.</summary>
    public ReadOnlyMemory<Vector4> Points { get; init; }
    /// <summary>Gets the blocks a block slab samples, one a row, each its low corner on the final lattice's grid in
    /// samples (whole numbers), empty for every other lattice. A block slab's <see cref="Dims"/> are one block's width and
    /// height and its depth times the blocks, so block <c>b</c>'s sample <c>(x, y, z)</c> is local sample
    /// <c>x + Dims.X · (y + Dims.Y · (b · depth + z))</c> and lies at <c>Origin + (corner + (x, y, z)) · Cell</c>. The
    /// final lattice's skipped samples are the host's (<c>SdfMeshPathBake.Bounds.cs</c>).</summary>
    public ReadOnlyMemory<Vector4> Blocks { get; init; }
    /// <summary>Gets the planes along Z of its final lattice a slab covers: <see cref="Dims"/>' Z for a slab of whole
    /// planes, the planes its blocks were chosen from for a block slab; zero for any other lattice.</summary>
    public int SlabPlanes => (Blocks.IsEmpty ? ((Slab >= 0) ? Dims.Z : 0) : BlockPlanes);

    internal int BlockPlanes { get; init; }
    // Whether the bake has asked the lattice's bounds (SdfMeshPathBake.QueueBounds), and the blocks' fills a block lattice
    // expands its answer with.
    internal bool Bounded { get; init; }
    internal SdfMeshPathBake.LatticeBlocks? BlockFill { get; init; }

    /// <summary>Gets a block's depth along Z, in samples: <see cref="Dims"/>' Z over the blocks.</summary>
    public int BlockDepth => (Blocks.IsEmpty ? 0 : (Dims.Z / Blocks.Length));
    /// <summary>Gets the point-table rows the lattice reads from its first sample's row: its points, or its blocks.</summary>
    public ReadOnlyMemory<Vector4> TableRows => (Points.IsEmpty ? Blocks : Points);

    // A dispatch window keeps the original grid coordinates. Explicit point and block rows are uploaded only where
    // the window reads them; for a block window, the grid offset is relative to its first uploaded block.
    internal SdfMeshBakeRequest SampleWindow(int first, int count) {
        if (!Points.IsEmpty) { return this with { Points = Points.Slice(length: count, start: first), Edges = (Edges.IsEmpty ? Edges : Edges.Slice(length: count, start: first)), Dims = (count, 1, 1) }; }
        if (Blocks.IsEmpty) { return this with { Window = (first, count) }; }

        var depth = BlockDepth;
        var samplesPerBlock = ((Dims.X * Dims.Y) * depth);
        var firstBlock = (first / samplesPerBlock);
        var blocks = (((((first + count) - 1) / samplesPerBlock) - firstBlock) + 1);

        return this with {
            Blocks = Blocks.Slice(length: blocks, start: firstBlock),
            Dims = (Dims.X, Dims.Y, (blocks * depth)),
            Window = ((first % samplesPerBlock), count),
        };
    }
    // Which block a block slab's local sample lies in and where within it.
    internal (int Block, int X, int Y, int Z) BlockSample(int local) {
        var perBlock = ((Dims.X * Dims.Y) * BlockDepth);
        var block = (local / perBlock);
        var within = (local - (block * perBlock));

        return (block, (within % Dims.X), ((within / Dims.X) % Dims.Y), (within / (Dims.X * Dims.Y)));
    }

    /// <summary>Gets the instances the lattice samples, which its mask selects alone: its group's
    /// (<see cref="SdfMeshBakeGroup.Selection"/>), none for the world selector, whose lattice samples the segments no
    /// instance owns.</summary>
    public SdfMeshBakeSelection Selection { get; init; } = SdfMeshBakeSelection.None;

    /// <summary>Gets whether the lattice samples the segments no instance owns (<see cref="SdfMeshBakeGroup.WorldSelector"/>)
    /// rather than its selected instances.</summary>
    public bool SamplesWorld => (Selector == SdfMeshBakeGroup.WorldSelector);
    /// <summary>Gets the cell the bake kernel thickens the lattice's glyphs to and the thinnest stroke it takes them to
    /// have, in units of a glyph's distance scale (the lettering stroke rule, <c>sdfGlyph</c>): its group's
    /// <see cref="SdfMeshBakeGroup.GlyphCell"/> and <see cref="SdfMeshGeometryBuilder.GlyphStroke"/>, the same for every
    /// lattice of the group, so its coarse samples, fine samples, gradient taps and material reads read one field. Zero
    /// cell, the default, thickens nothing.</summary>
    public (float Cell, float Stroke) Glyphs { get; init; }

    // Only a field slice observes live frame poses. A persisted bake uses its sealed pose rows.
    internal bool LivePoses { get; init; }
}
/// <summary>The lattices one bake dispatch samples, at most <see cref="SdfWorldPackage.MeshBakeBatch"/> holding at most
/// <see cref="SdfWorldPackage.MeshBakeMaxSamples"/> samples together, and the group each answers.</summary>
/// <param name="Lattices">The lattices, in dispatch order.</param>
/// <param name="Tickets">The group each lattice answers.</param>
public sealed record SdfMeshBakeBatch(SdfMeshBakeRequest[] Lattices, object[] Tickets) {
    // The readback bytes the take granted the batch (SdfMeshPathBake.ReadbackBytes): handed once to the copy of its samples,
    // which gives them back when freed, or given back by the bake when the batch is abandoned before any copy is made.
    private long m_readback;

    internal long Readback { init => m_readback = value; }

    // Hands over the batch's granted readback bytes once; zero after the first call.
    internal long TakeReadback() => Interlocked.Exchange(location1: ref m_readback, value: 0L);

    /// <summary>Gets each lattice's group's poses: the first slot they cover and three rows a slot from it, laid out as
    /// the dynamic-transform table lays a slot out, which the bake kernel reads in place of the frame's transforms; no
    /// rows for a group that reads no slot.</summary>
    public (int First, ReadOnlyMemory<Vector4> Rows)[] Poses { get; init; } = [];

    // Each lattice's sample keys as the take that dispatched it decided them, null for a lattice whose samples are not
    // kept: one an entry for every batch a bake takes (SdfMeshPathBake.TryTake), read by its completion alone.
    internal SdfMeshPathBake.SampleKeys?[] Keeps { get; init; } = [];

    /// <summary>Gets the snapshots the batch's lattices sample, each at its field's handle in the program the batch samples:
    /// the ones its groups' geometries hashed (<see cref="SdfMeshBakeGroup.SampledSnapshots"/>), one snapshot a handle.</summary>
    public (int Handle, SdfSampledSnapshot Snapshot)[] Sampled { get; init; } = [];

    /// <summary>Gets the handles of the program the batch samples (<see cref="SdfProgram.SampledFields"/>), which its sampled
    /// table's directory holds a word for.</summary>
    public int SampledHandles { get; init; }
    /// <summary>Gets the byte length of the packed output of every lattice.</summary>
    public int OutputBytes => Lattices.Sum(selector: static lattice => lattice.OutputBytes);

    internal long GpuWork { get; init; }
    internal long SplitSampleWork { get; init; }
    /// <summary>Gets what the dispatch holds as the bake's GPU rate measures it (<see cref="SdfMeshBakeGpuWork"/>): its
    /// taps (each lattice's samples times the field walks a sample takes on the GPU, <see cref="SdfMeshBakeRequest.GpuTapsPerSample"/>)
    /// and its masked work (each lattice's taps times the instructions its instance mask leaves it to walk).</summary>
    internal (double Taps, double MaskedWork) CostFeatures {
        get {
            var (taps, work) = (0.0, 0.0);

            foreach (var lattice in Lattices) {
                var walks = (((double)lattice.Samples) * lattice.GpuTapsPerSample);

                taps += walks;
                work += (walks * lattice.Instructions);
            }
            return (taps, work);
        }
    }

    /// <summary>Gets the words of the batch's sampled table (<see cref="WriteSampledDirectory"/>), at least one.</summary>
    public int SampledWords {
        get {
            var words = SampledHandles;

            foreach (var (_, snapshot) in Sampled) { words = checked((words + snapshot.Count)); }
            return Math.Max(val1: 1, val2: words);
        }
    }

    /// <summary>Writes each handle's snapshot offset, or the absent sentinel, into the sampled table directory.</summary>
    public void WriteSampledDirectory(Span<uint> directory) {
        directory.Fill(value: uint.MaxValue);
        var offset = SampledHandles;

        foreach (var (handle, snapshot) in Sampled) {
            directory[handle] = ((uint)offset);
            offset += snapshot.Count;
        }
    }

    /// <summary>Gets the input prefix the batch reads: the end of its last non-empty point-table run
    /// (<see cref="PointRuns"/>). Grid samples without poses, edge rows or a selection need no input rows, including
    /// trailing grid samples.</summary>
    public int InputRows => Runs(into: null);
    /// <summary>Gets the bake whose groups the batch's lattices answer, which its readback completes or abandons whatever
    /// residency the pass that dispatched it records by then; <see langword="null"/> for a batch no bake took.</summary>
    public SdfMeshPathBake? Bake { get; internal init; }
    /// <summary>Gets the samples the dispatch writes.</summary>
    public int Samples {
        get {
            var samples = 0;

            foreach (var lattice in Lattices) {
                samples += lattice.Samples;
            }

            return samples;
        }
    }

    // Each lattice's ticket, moved only by its one transition, a compare-and-exchange (SdfMeshPathBake.TryMoveTicket).
    internal SdfMeshBakeTicket[] States { get; } = new SdfMeshBakeTicket[Tickets.Length];

    /// <summary>Returns where a lattice's ticket stands: taken until its samples reach its group or slice, or it is handed
    /// back unanswered.</summary>
    /// <param name="lattice">The lattice's index in <see cref="Lattices"/>.</param>
    /// <returns>The ticket's state.</returns>
    public SdfMeshBakeTicket StateOf(int lattice) => SdfMeshPathBake.TicketOf(batch: this, lattice: lattice);
    /// <summary>Returns the runs of the batch's point table, in table rows of one <see cref="Vector4"/>, in this order:
    /// each points lattice's points or block slab's corners at its first sample's place in the dispatch; then each
    /// lattice's poses from <see cref="PoseBase"/>; then each surface lattice's edge rows from <see cref="EdgeBase"/>; then
    /// each lattice's selected instances' runs from <see cref="SelectionBase"/>. The rows between the runs are never read,
    /// so a table that holds the runs alone leaves no row the bake kernels read stale. KEEP IN SYNC with the readers of
    /// those bases: <c>sdf-mesh-bake-stage.hlsli</c> (edge rows at the lattice record's offset 36) and
    /// <c>sdf-mesh-bake-mask.comp.hlsl</c> (selection runs at offset 28), as <see cref="SdfMeshBakeBlock"/> lays the
    /// record out.</summary>
    /// <returns>The first table row of each run and its rows, in table order; empty when the batch reads no table.</returns>
    public (int Row, ReadOnlyMemory<Vector4> Rows)[] PointRuns() {
        var runs = new List<(int Row, ReadOnlyMemory<Vector4> Rows)>();

        _ = Runs(into: runs);
        return [.. runs];
    }

    // The walk of the point table's layout that InputRows and PointRuns read: the samples' own rows, then each section
    // from its base (Base), each lattice's run where the rows before it end (RowsOf, which Base sums too), in dispatch
    // order. Adds each non-empty run to `into` when given and returns the end of the last one, zero for none.
    private int Runs(List<(int Row, ReadOnlyMemory<Vector4> Rows)>? into) {
        var required = 0;

        void Add(int row, ReadOnlyMemory<Vector4> rows) {
            if (rows.IsEmpty) { return; }
            into?.Add(item: (row, rows));
            required = Math.Max(val1: required, val2: checked((row + rows.Length)));
        }

        var first = 0;

        foreach (var lattice in Lattices) {
            Add(row: first, rows: lattice.TableRows);
            first = checked((first + lattice.Samples));
        }
        foreach (var section in ((ReadOnlySpan<Section>)[Section.Poses, Section.Edges, Section.Selections])) {
            first = Base(lattice: 0, section: section);
            for (var index = 0; (index < RunsIn(section: section)); index++) {
                var rows = RowsOf(lattice: index, section: section);

                Add(row: first, rows: rows);
                first = checked((first + rows.Length));
            }
        }

        return required;
    }
    // The edge rows a lattice puts in the point table: a surface lattice's, none for any other.
    private static ReadOnlyMemory<Vector4> EdgeRowsOf(in SdfMeshBakeRequest lattice) => (lattice.Searches ? lattice.Edges : ReadOnlyMemory<Vector4>.Empty);

    /// <summary>Returns the point table entry a lattice's selected instances' runs start at
    /// (<see cref="SdfMeshBakeRequest.Selection"/>, one run a row): after every sample's point, every lattice's poses,
    /// every surface lattice's edge rows and every earlier lattice's selection (<see cref="PointRuns"/>). The mask kernel
    /// reads it from the lattice's record (<see cref="SdfMeshBakeBlock.Write"/>).</summary>
    /// <param name="lattice">The lattice's index in <see cref="Lattices"/>.</param>
    /// <returns>The entry.</returns>
    public int SelectionBase(int lattice) => Base(lattice: lattice, section: Section.Selections);
    /// <summary>Writes the batch's point table (<see cref="PointRuns"/>) into a table of rows, as an answerer on the CPU
    /// reads it.</summary>
    /// <param name="table">The table, at least <see cref="InputRows"/> rows.</param>
    /// <returns>Whether the batch wrote a row.</returns>
    public bool WritePoints(Span<Vector4> table) {
        var runs = PointRuns();

        foreach (var (row, rows) in runs) { rows.Span.CopyTo(destination: table[row..]); }
        return (runs.Length > 0);
    }
    /// <summary>Returns the point table entry a lattice's poses start at: after every sample's point and every earlier
    /// lattice's poses.</summary>
    /// <param name="lattice">The lattice's index in <see cref="Lattices"/>.</param>
    /// <returns>The entry.</returns>
    public int PoseBase(int lattice) => Base(lattice: lattice, section: Section.Poses);
    /// <summary>Returns the point table entry a surface lattice's edge rows start at: after every sample's point, every
    /// lattice's poses and every earlier surface lattice's edge rows. The bake kernel reads it from the lattice's record
    /// (<see cref="SdfMeshBakeBlock.Write"/>).</summary>
    /// <param name="lattice">The lattice's index in <see cref="Lattices"/>.</param>
    /// <returns>The entry.</returns>
    public int EdgeBase(int lattice) => Base(lattice: lattice, section: Section.Edges);

    // The point table's sections after the samples' own rows, in table order (PointRuns).
    private enum Section { Poses, Edges, Selections }

    // The entries a section holds one run each of: one a lattice, a pose run only for each lattice Poses names.
    private int RunsIn(Section section) => ((section == Section.Poses) ? Poses.Length : Lattices.Length);
    // The rows a section's run of one lattice puts in the point table, the one rule Runs and Base both read.
    private ReadOnlyMemory<Vector4> RowsOf(Section section, int lattice) => section switch {
        Section.Poses => Poses[lattice].Rows,
        Section.Edges => EdgeRowsOf(lattice: Lattices[lattice]),
        _ => Lattices[lattice].Selection.Rows,
    };
    // The point table entry a lattice's run of a section starts at: after the section before it and every earlier
    // lattice's run of this one; the first section follows every sample's row.
    private int Base(Section section, int lattice) {
        var entry = ((section == Section.Poses) ? Samples : Base(section: (section - 1), lattice: RunsIn(section: (section - 1))));

        for (var index = 0; (index < Math.Min(val1: lattice, val2: RunsIn(section: section))); index++) {
            entry = checked((entry + RowsOf(lattice: index, section: section).Length));
        }

        return entry;
    }
}
/// <summary>Where one lattice of a taken batch stands (<see cref="SdfMeshBakeBatch.StateOf"/>): each ticket leaves
/// <see cref="Taken"/> once and settles as <see cref="Answered"/> or <see cref="Returned"/>, so answering and abandoning a batch,
/// in either order or in part, settle each lattice exactly once.</summary>
public enum SdfMeshBakeTicket {
    /// <summary>The lattice is dispatched or awaiting its samples, and its group takes no other lattice.</summary>
    Taken,
    /// <summary>The answer owns the destination and is copying this lattice's samples.</summary>
    Decoding,
    /// <summary>The lattice's samples reached its group or slice.</summary>
    Answered,
    /// <summary>The lattice went back to its group or slice unanswered, to be taken again.</summary>
    Returned,
}
/// <summary>
/// The baked-mesh path's bake of one residency's program: a mesh per bake group, sampled from the program on the GPU and
/// contoured on the CPU, drawn in the frame's mesh draws by every view of the residency.
/// <para>A group is the instances one rigid frame moves: every active instance riding one dynamic-transform slot, or one
/// static copy, the run of adjacent static instances of one bake union (<see cref="SdfInstanceRange.BakeUnion"/>),
/// so shapes of one copy that share a face bake as their union. Each group's field is sampled through the frame's own
/// interpreter (<c>sdf-mesh-bake.comp.hlsl</c>) with only its instances in the walk's mask, lattices taken in the groups'
/// order into batches the residency's background GPU work dispatches (<see cref="TryTake(SdfProgram?, out SdfMeshBakeBatch?, long)"/>, <see cref="SdfGpuWork"/>),
/// each lattice at most <see cref="LatticeTaps"/> field evaluations: a coarse lattice over the group's bounding sphere, refinements over the box of
/// the cells the surface can cross until the box stops shrinking, then a final lattice of at most 65 samples a side
/// whose spacing follows the box's own proportions (a union's cubic, keeping each of its shapes at the resolution its own
/// lattice would give it), sampled in slabs of whole planes, values and materials; then the fine samples
/// of the cells the final lattice cannot resolve (<see cref="SdfSampledLattice.Refine"/>), and then the surface rows a
/// contour reads alone (<see cref="SdfSampledLattice.SurfaceRows"/>): each sign-changing edge's root, searched whole in
/// the surface kernel (<see cref="SdfKernel.MeshBakeSurface"/>), and the gradients about it, one round trip for every
/// row. The final samples contour on
/// the thread pool (<see cref="SdfSampledLattice"/>) and split at their creases (<see cref="SdfContour.SplitAtCreases"/>).
/// A dynamic group bakes in its slot's frame: its box, lattices and points are in that frame, and the kernel reads every
/// transform through the poses the group's geometry hashed (<see cref="SdfMeshGeometryBuilder.Poses"/>), never the frame
/// it dispatches in, so a mesh is a function of its geometry and a body moving while it bakes bakes whole. Its vertices stay in that frame, and
/// its draw follows the slot's live transform; a static group's are in world space.</para>
/// <para>A new program restarts the bake; the meshes of the last finished bake keep drawing until each group's new mesh
/// lands. A group whose geometry the library holds takes that mesh, and one its store kept from an earlier run under the
/// bake's <see cref="Identity"/> loads from disk off the frame's thread (<see cref="SdfMeshStore"/>), baking only when the
/// store refuses the entry. The bake reports its counted work, the groups it loaded and the wall time it took
/// (<see cref="Describe"/>).</para>
/// <para>A dynamic group whose shapes ride slots besides its own bakes a skin (<see cref="SdfMeshSkin"/>) from its own
/// sealed instructions (<see cref="SdfMeshSkinSource"/>), once at the pose its program arrived in. A group whose geometry
/// reads a frame input besides its program (<see cref="SdfMeshInputs"/>: a sampled field's snapshot, or an operand's pose
/// snapped to the group's step) is planned again when that input moves, and its new mesh replaces the drawn one when it
/// lands.</para>
/// </summary>
public sealed partial class SdfMeshPathBake {
    /// <summary>The field evaluations one lattice makes at most: long lattices and point runs are cut into chunks of this
    /// many evaluations. The GPU may dispatch a lattice in smaller windows.</summary>
    public const int LatticeTaps = 1_000_000;
    /// <summary>The field evaluations in an offline batch, past its first lattice.</summary>
    public const int BatchTaps = (8 * LatticeTaps);
    /// <summary>The frame, in seconds, a per-frame budget is sized for (<see cref="FrameShares"/>): a 60 Hz frame.</summary>
    public const double ReferenceFrameSeconds = (1.0 / 60.0);
    /// <summary>The most reference frames' shares one frame takes, however long it is.</summary>
    public const int MaxFrameShares = 8;

    // Samples along the longest axis of a coarse or refining lattice, and of the final one.
    private const int CoarseSamples = 33;
    private const int FinalSamples = (SdfWorldPackage.MeshBakeMaxSamplesPerAxis);
    // The fewest samples along any axis of a refining lattice, and of the final one, so a thin axis keeps an inside sample.
    private const int RefineMinimum = 17;
    private const int FinalMinimum = 9;
    // The fewest samples along any axis of a fitted text group's final lattice: one through the middle of its slab.
    private const int TextMinimum = 3;
    private const int MaxRefinements = 5;

    /// <summary>The finest spacing, in metres, of a final lattice along its longest axis: a part smaller than the lattice
    /// would resolve bakes at this spacing unless an instance declares a finer detail (<see cref="SdfInstanceRange.Detail"/>).
    /// A detail at or past it refines nothing the lattice does not already resolve.</summary>
    public const float MinimumCell = 0.015f;

    // A refinement whose box keeps this share of every extent has converged.
    private const float Converged = 0.7f;

    /// <summary>The spacing, in metres, a final lattice's refined cells aim for where no member declares a detail
    /// (<see cref="SdfInstanceRange.Detail"/>), floored by the group's tier (<see cref="SdfMeshTier"/>); the most fine cells
    /// a coarse cell splits into along each axis is <c>MaxRefinement</c> (<see cref="SdfSampledLattice.Refine"/>).</summary>
    public const float FineCell = 0.005f;

    private const int MaxRefinement = 4;
    // The most fine cells a coarse cell splits into along each axis when a member declares its own detail
    // (SdfInstanceRange.Detail), which the lattice's spacing does not reach at MaxRefinement.
    private const int MaxDetailRefinement = 8;
    // The samples a union's final lattice holds at most before it coarsens (UnionFinal), and how much finer than that
    // lattice a member's own spacing is before its region refines.
    private const float UnionSamples = 1_048_576f;
    // The samples one plane of a union's final lattice holds at most, which coarsens a union broad in X and Y.
    private const float UnionPlaneSamples = 75_000f;
    private const float RegionRatio = 1.5f;

    /// <summary>Gets the name of the residency whose program the bake meshes, which its start and done lines name.</summary>
    public string Residency { get; init; } = string.Empty;
    /// <summary>Gets the memory account the bake's groups, readback and parked copies reserve their host storage in: the
    /// process's (<see cref="MemoryAccount.Shared"/>) unless the bake is given one of its own.</summary>
    public MemoryAccount HostAccount { get; init; } = MemoryAccount.Shared;

    /// <summary>Gets how many groups, every bake's in the process, hold the reservation the refinement queue's door gave
    /// them: refinements in flight from their door to their group's end. Read from any thread.</summary>
    public static int RefinementsHeld => Volatile.Read(location: ref RefinementsHeldCount);

    private static int RefinementsHeldCount;

    /// <summary>Gets this residency's process-local diagnostic identity, independent of its display name and program.</summary>
    public string ResidencyId { get; } = Guid.NewGuid().ToString(format: "N");

    /// <summary>Gets the selectors of the groups the bake bakes, every group when <see langword="null"/>: a group outside
    /// it finishes unbaked, with no mesh, and no selected group of its geometry waits on it (an offline audit of chosen
    /// groups).</summary>
    public IReadOnlySet<int>? Selection { get; init; }
    /// <summary>Gets the observer handed each baked group's selector and its refinement and closure evidence after the
    /// contour is extracted, on the thread running that stage. An offline audit uses the evidence to identify flagged
    /// cells and discarded air. A residency leaves the observer <see langword="null"/> and copies nothing.</summary>
    public Action<int, SdfRefinementMap>? RefinementObserver { get; init; }

    /// <summary>Gets the library the bake stores each group's mesh in and takes a group of geometry it holds from, rather
    /// than baking the group again: in a later program of the residency, or in another residency holding the same
    /// library.</summary>
    public SdfMeshLibrary Library { get; init; } = new();

    /// <summary>Gets the test of whether a program's material emits light the irradiance volume samples from the triangles
    /// it traces (<see cref="SdfMeshIrradianceScene.Emits"/>), or <see langword="null"/> where no material does. A group
    /// carrying such a material traces what it draws, never its floor, since a floor need not keep a small emitter's
    /// surface or material. The bake reads it only to choose what a group traces, never what it makes, and its caller
    /// constructs it, so no appearance code enters the bake's code identity (<see cref="SdfMeshBakeClosure"/>).</summary>
    public Func<SdfProgram, int, bool>? Emitting { get; init; }

    // Whether a group carries a material the held program emits from, asked as its trace is chosen rather than kept from
    // its plan, so an appearance edit that keeps the group's geometry reaches it.
    private bool Emits(SdfMeshBakeGroup group) => EmitsUnder(group: group, program: Volatile.Read(location: ref m_program));
    private bool EmitsUnder(SdfMeshBakeGroup group, SdfProgram? program) {
        if ((Emitting is not { } emitting) || (program is null)) { return false; }
        foreach (var material in group.MaterialOrder) {
            if (emitting(arg1: program, arg2: material)) { return true; }
        }
        return false;
    }
    // The mesh the irradiance volume traces in a group's place (Group.Trace), or null for the drawn one, which an emitting
    // group always traces (Emits).
    private SdfMesh? TraceOf(Group group) => (Emits(group: group) ? null : group.Trace);
    // Touches every group that emits under one program and not under the other, whose trace (TraceOf) the dresser's looks
    // carry; asked through Emitting alone, so the bake reads no appearance.
    private void TouchEmissionMoved(SdfProgram? before, SdfProgram after) {
        if ((Emitting is null) || (before is null)) { return; }
        foreach (var group in m_groups) {
            if (!group.Retired && (EmitsUnder(group: group, program: before) != EmitsUnder(group: group, program: after))) {
                if (group.ProbeCandidate is not null) { m_floorRevision++; }
                Touch(group: group);
            }
        }
    }

    /// <summary>Gets or sets the identity of the bake on the kernels it dispatches (<see cref="SdfMeshStore.IdentityOf"/>),
    /// under which a new program's groups load from the library's store and its meshes are written there; the residency
    /// sets it from its kernel set. A group keeps the identity its program started under. A program that misses groups
    /// the store does not hold logs why, by the identity's parts (<see cref="SdfMeshStore.ExplainMisses"/>).</summary>
    public SdfMeshBakeIdentity Identity {
        get => m_generation.Identity;
        set {
            var current = m_generation.Identity;

            if ((current.Value != value.Value) || (current.CodeRevision != value.CodeRevision) || (current.HasParts != value.HasParts)) {
                m_generation = new BakeGeneration(identity: value);
            }
        }
    }

    private volatile BakeGeneration m_generation = new(identity: new SdfMeshBakeIdentity(value: UInt128.Zero));

    private BakeGeneration? m_plan;

    internal bool KernelIdentityPending => ((m_plan is { } plan) && (plan != m_generation));

    private readonly Lock m_gate = new();

    // Reads a taken batch's ticket, which moves by one compare-and-exchange (TryMoveTicket) (SdfMeshBakeBatch.StateOf).
    internal static SdfMeshBakeTicket TicketOf(SdfMeshBakeBatch batch, int lattice) => ((SdfMeshBakeTicket)Volatile.Read(location: ref System.Runtime.CompilerServices.Unsafe.As<SdfMeshBakeTicket, int>(source: ref batch.States[lattice])));

    private readonly GroupList m_groups = new();
    private readonly List<Group> m_retiredGroups = [];

    // How many of the first groups Pending found done; every write of a group lowers it to that group's index (Replace).
    private int m_doneThrough;
    // How many of the first groups StillPending found done or live and showing a mesh; lowered with m_doneThrough.
    private int m_stillThrough;
    // The program the bake meshes, under the bake's claim (SdfProgram.Exchange) from Adopt to Retire: everything that reads
    // it under the gate reads it claimed, and pool work that reads it outside the gate takes a claim of its own
    // (ClaimProgram).
    private SdfProgram? m_program;
    // The host's names for the instances of the latest prepared frame's program (SdfFrame.HostPickMap), which name a
    // group by its first instance in the lines and listings that report it (NameOf); null for a host that names none.
    private ISdfPickMap? m_picks;
    // The field m_program derives, counted: it moves when the bake adopts a program that does not share the held one's
    // field (SdfProgram.SharesField), and only then. Each group records the count its instructions were last placed under
    // (Group.FieldCount): a group a program's change set leaves untouched keeps its count, since its instructions stand at
    // the same instance ordinals in the program adopted, and so do its checkpoint keys (CheckpointKeys.Field), its
    // projected evaluator and the pool work queued for it. Keys name the field by this count, never by the program, so
    // keys held by many groups pin no program's tables.
    private long m_field;

    // Under the gate: holds a program, moving the field count when its field is not the held one's. A program that
    // replaces one the bake has finished once is an edit or a reload an author waits on (Awaited).
    private void Adopt(SdfProgram program) {
        if (!program.SharesField(other: m_program)) { Volatile.Write(location: ref m_field, value: (m_field + 1L)); }
        if ((m_program is not null) && !ReferenceEquals(objA: program, objB: m_program) && m_finishedOnce) { Volatile.Write(location: ref m_awaiting, value: 1); }
        Demand.Hide(cores: program.SolidCores);
        SdfProgram.Exchange(held: ref m_program, next: program);
    }
    // Records that a group's instructions stand where the held program puts them (Group.FieldCount): a group not yet placed
    // takes the held field's count, and a group a restart keeps from the program before takes it again (`renew`). Under
    // the gate.
    private void PlaceField(Group group, bool renew = false) {
        if (renew || (group.FieldCount < 0L)) { group.FieldCount = Volatile.Read(location: ref m_field); }
    }

    // Whether every group of a program has once been done (Prioritize), so a later program is an edit rather than the
    // boot's own; and whether the bake owes an author the bakes of the edit or reload since (Adopt) until they have landed.
    private bool m_finishedOnce;
    private int m_awaiting;

    /// <summary>Gets whether the work the bake owes the frame is work an author awaits: the boot's own arrival, before the
    /// bake has once finished, or an edit or a reload that replaced the program after it had, while the groups it owes the
    /// views (the forms drawing nothing of their own, and their first details) have not all landed. A cold bake's world is
    /// holes until it lands, so the author and the player wait on it as on an edit; ordinary streaming in play is not
    /// awaited. Read from any thread.</summary>
    public bool Awaited => (((Volatile.Read(location: ref m_awaiting) != 0) || !Volatile.Read(location: ref m_finishedOnce)) && ((OwedGroups > 0) || (Volatile.Read(location: ref m_firstDetailsOwed) > 0)));

    // A claim on the program the bake meshes, for pool work of a group that reads it outside the gate, while the group's
    // instructions still stand where they stood when the work was queued (Group.Stands); null once a program moved them,
    // the group was retired or the bake was retired. Taken without the gate, which no worker takes, as a reader of a
    // sequence lock: a restart holds the claim epoch odd from its adoption of a program until it has retired the groups
    // that program does not keep (PrepareUnderGate), and a claim taken across no such span, of the program the bake still
    // holds, for a group that still stands, is one a claim under the gate would have answered. A null answer is the one
    // a moved program gets, which every caller already takes as the group's field having moved. The caller releases it.
    private SdfProgram? ClaimProgram(Group group, long field) {
        var epoch = Volatile.Read(location: ref m_claimEpoch);

        if (((epoch & 1L) != 0L) || (Volatile.Read(location: ref m_program) is not { } program) || !group.Stands(field: field) || !program.TryAcquire()) { return null; }
        if ((Volatile.Read(location: ref m_claimEpoch) == epoch) && ReferenceEquals(objA: Volatile.Read(location: ref m_program), objB: program) && group.Stands(field: field)) { return program; }
        program.Release();
        return null;
    }

    // Odd while a restart moves the program and the groups it keeps (ClaimProgram); moved by the frame's thread alone.
    private long m_claimEpoch;

    // The local modulus a group's lattices admit cells by (SdfLatticeAdmission): the field's own over each cell, from the
    // instances whose bounds reach it and the reliefs whose masks do, which the coarse search's narrowing (Refine) and the
    // final lattice's region cells (SdfSampledLattice.Plan) both read, so the two admit by one rule. Only a static group of
    // instances has one: its lattices lie in world axes, as the instances' bounds do, and every instance's bound holds its
    // surface whole, which a group clamped to the reach does not promise. A group that reads glyphs (a bound past the
    // atlas band), a sampled snapshot or a moving operand, whose field no instruction alone states, has none, and neither
    // has a group whose instructions a later program moved (ClaimProgram); each admits by half a cell's diagonal, as a
    // unit-Lipschitz field would. Off the gate; the program is read under a claim of its own.
    private SdfLatticeAdmission? AdmissionOf(Group group) {
        if (group.Dynamic || group.IsWorld || group.Clamped || group.Geometry.ContainsGlyph || group.Geometry.ReadsOperands || (group.SampledSnapshots.Length > 0)) {
            return null;
        }
        if (ClaimProgram(field: group.FieldCount, group: group) is not { } program) { return null; }

        try {
            return SdfLatticeAdmission.Of(instances: group.InstanceIndices, program: program);
        } finally {
            program.Release();
        }
    }

    // The baked sampled set the groups were planned at (SdfSampledSet.Baked): a frame carrying another resamples the groups
    // that read a moved field.
    private SdfSampledSet m_sampled = SdfSampledSet.Empty;
    // The indices of the groups whose geometry reads a frame input (SdfMeshInputs): a sampled field or an operand, the
    // only groups a moved input can touch; and how many of them read an operand, which every frame visits.
    // Which groups read one is the program's (a group planned again at an index holds the same instances), so Restart, the
    // one writer of a program's group list, rebuilds it (ListReaders).
    private readonly List<int> m_inputReaders = [];

    private int m_operandReaders;
    // The groups holding a successor (Group.Successor), which Promote starts once their bake lands.
    private int m_successors;
    // Frames prepared; restarts and the groups they planned; resamples, the readers they walked, the groups an operand's
    // step planned again, the newer plans that replaced a waiting successor, and the successors started: what moved inputs
    // cost the frame thread, as counts.
    private long m_preparedFrames;
    private long m_restarts;
    private long m_restartGroups;
    // The programs adopted for the changes their deltas named (Restart with a change set), the groups those adoptions
    // planned and placed, and the groups they left standing untouched.
    private long m_adoptions;
    private long m_adoptPlaced;
    private long m_adoptKept;
    private long m_resamples;
    private long m_resampleGroups;
    private long m_operandReplans;
    private long m_coalesced;
    private long m_promoted;
    private bool m_reported;

    /// <summary>Gets the program the bake meshes: the one the last prepared frame carried, or
    /// <see langword="null"/> before the first. Never waits: the reference is written whole under the gate and read
    /// whole here, as <see cref="Pending"/> reads it.</summary>
    public SdfProgram? Program => Volatile.Read(location: ref m_program);

    /// <summary>Reads the mesh a group landed, whole: a chunked group's parent, whose surface concatenates the chunks
    /// <see cref="SdfMeshDresser"/> draws one by one.</summary>
    /// <param name="selector">The group's <see cref="SdfMeshBakeGroup.Selector"/>.</param>
    /// <param name="mesh">The landed mesh, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the group is planned and has landed a mesh.</returns>
    public bool TryLandedMesh(int selector, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh) {
        using (EnterGate(site: BakeGate.Read)) {
            foreach (var group in m_groups) {
                if ((group.Selector == selector) && (group.Mesh is { } landed)) {
                    mesh = landed;
                    return true;
                }
            }
        }

        mesh = null;
        return false;
    }
    /// <summary>Hands an offline consumer (the mesh audit's CPU bake) the mesh of each group that has landed one and that
    /// no follower still waits to take from it, and lets go of the bake's own hold on that mesh: the group stays done,
    /// drawing nothing, so the bake holds only the meshes still landing rather than every mesh it has made. A follower
    /// takes its leader's mesh from the library, never from the leader's group (<see cref="TakeLanded"/>), so a leader
    /// whose followers are handed over may let go. A residency, whose frames draw what it lands, never calls it.</summary>
    /// <param name="landed">Receives each handed group's selector and mesh; the caller holds the claim the group held.</param>
    /// <returns>How many groups were handed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="landed"/> is <see langword="null"/>.</exception>
    public int HandOverLanded(List<(int Selector, SdfMesh Mesh)> landed) {
        ArgumentNullException.ThrowIfNull(argument: landed);

        var handed = 0;

        using (EnterGate(site: BakeGate.Read)) {
            if (LandsAhead) { return 0; }
            foreach (var group in m_groups) {
                // Done and its own: not a stand-in, not landing ahead of the draws, not a replacement, and no follower
                // still to visit (Follow empties Followers when it hands them over).
                if (!group.Done || group.Retired || group.Ahead || (group.Replaces is not null) || (group.Followers is { Count: > 0 }) || (group.Mesh is not { } mesh) || !group.DrawsOwn) { continue; }
                landed.Add(item: (group.Selector, mesh.Acquire()));
                group.SetDraw(DrawChange.Extract);
                handed++;
            }
        }

        return handed;
    }

    /// <summary>Gets whether a group still owes a lattice the frame can dispatch, a contour still runs, a field slice
    /// (<see cref="Probe"/>) still samples, a newer plan of a resampled group waits to start, or a landed mesh has not
    /// reached the dressed frame yet: one the dresser has not listed, or one still landing in the mesh region ahead
    /// of the draws that will name it (<see cref="ObserveResidency"/>). Never waits: it reads what the latest release of
    /// the bake's lock left, and whether the dressed frame has taken the latest product.</summary>
    public bool Pending => (((Volatile.Read(location: ref m_owing) & (OwingWork | OwingAhead | OwingStill)) != 0) || DressOwed());
    /// <summary>Gets whether the frame's draws still follow the bake: <see cref="Pending"/> less the products landing
    /// in the mesh region ahead of the draws, which move no draw until they take them. A view whose latest render
    /// stands need not render again while only those wait. Never waits, as <see cref="Pending"/>.</summary>
    public bool DrawsPending => (((Volatile.Read(location: ref m_owing) & OwingWork) != 0) || DressOwed());
    /// <summary>Gets whether the bake owes anything besides live geometry's next plans (<see cref="Pending"/> less what a
    /// group reading an operand's pose or a moving sampled field owes once it draws a mesh of its own shape): what a wait
    /// on the bakes settling holds on. Live geometry is made as the world runs, so a body that keeps cutting or a field
    /// that keeps moving owes a newer plan for as long as it moves; each lands as it is baked, and the plan before it draws
    /// meanwhile. A live group that draws nothing holds the wait as any group does. Never waits, as
    /// <see cref="Pending"/>.</summary>
    public bool StillPending => (((Volatile.Read(location: ref m_owing) & OwingStill) != 0) || StillDressOwed());

    private int m_failedProducts;
    private int m_shapeRefusedProducts;

    private void CountRefused(Group group, int change) {
        if (!group.Room.Refused) { m_shapeRefusedProducts += change; }
    }

    private int m_placementRefusedProducts;
    private long m_staticProductRevision;

    private bool GoesIntoStaticScene(Group group) => ((!group.Dynamic || m_fixedAssetSlots.ContainsKey(key: group.Slot)) && !group.Glass);

    internal SdfProductOutcome GeometryOutcome => ((StillPending || KernelIdentityPending) ? SdfProductOutcome.Pending :
        ((Volatile.Read(location: ref m_failedProducts) > 0) ? SdfProductOutcome.Failed :
        ((Volatile.Read(location: ref m_shapeRefusedProducts) > 0) ? SdfProductOutcome.ShapeRefused :
        ((Volatile.Read(location: ref m_placementRefusedProducts) > 0) ? SdfProductOutcome.Refused :
        SdfProductOutcome.Ready))));

    // What the bake owed as the latest holder of its lock left it, for the frame's reads that must not wait on the
    // workers holding it (Pending, DrawsPending): products landing ahead of the draws, and work (Owes, less the dressed
    // frame's revision, which the dresser moves outside the lock and DressOwed reads live). Invariant: every change of
    // what it sums happens under the lock, and every release of the lock publishes the sum (GateScope.Dispose), so a
    // read answers as a read under the lock at the latest release would have.
    private int m_owing;

    private const int OwingAhead = 1;
    private const int OwingWork = 2;
    // Work or a product ahead of the draws that is not live geometry's next plan (StillPending).
    private const int OwingStill = 4;
    // Wake to check room even when a predecessor draws and the view has no outstanding work.
    private const int OwingRoom = 8;

    // Publishes what the bake owes, at a release of its lock. Under the gate.
    private void PublishOwing() => Volatile.Write(location: ref m_owing, value:
        (m_ahead.Exists(match: static group => (group.Ahead && !group.Retired)) ? OwingAhead : 0) | (OwesWork() ? OwingWork : 0) |
        (OwesStill() ? OwingStill : 0) |
        (((((m_roomWaits.Count + m_reloads.Count) + m_parked.Count) + m_waitingStages.Count) > 0) ? OwingRoom : 0));

    // Whether a landed product has not reached the dressed frame: the dresser acknowledges outside the lock.
    internal bool DressOwed() => DressedBefore(revision: Volatile.Read(location: ref m_productRevision));

    // Whether a landed product of anything but live geometry has not reached the dressed frame.
    private bool StillDressOwed() => DressedBefore(revision: Volatile.Read(location: ref m_stillRevision));
    // Whether the dressed frame has yet to take a product revision. The revisions only grow, and the dresser acknowledges
    // the product revision it read, so it has taken every change up to the one it names.
    private bool DressedBefore(long revision) => ((Volatile.Read(location: ref m_program) is not null) && (Volatile.Read(location: ref m_dressedRevision) < revision));

    /// <summary>Gets whether every group of the bake's program draws a mesh of its own geometry at some tier, or has
    /// finished with none: no group draws nothing while it bakes, and none still draws the mesh it took from the group it
    /// replaced, which shows the geometry before a change. The first frame that finds it true after a change shows the
    /// changed form whole, though finer tiers may still land. <see langword="false"/> before the first program. It walks
    /// every group under the bake's lock, so a caller reads it to measure, not every frame.</summary>
    public bool DrawsOwn {
        get {
            using (EnterGate(site: BakeGate.Read)) {
                if (m_program is null) { return false; }
                foreach (var group in m_groups) {
                    if (!group.DrawsOwn) { return false; }
                }
                return true;
            }
        }
    }
    /// <summary>Gets whether the frame shows every group's current form: each draws its own geometry
    /// (<see cref="DrawsOwn"/>) or, while a tier of its own still bakes or lands, a mesh of its own shape at another tier
    /// (its kept floor, or a predecessor of the same shape that showed its form), or has finished with none. A finer tier
    /// in flight refines a form already shown, so it holds nothing here; a group that draws nothing, or a shape from
    /// before a change, does. <see langword="false"/> before the first program. It walks every group under the bake's
    /// lock, so a caller reads it to measure, not every frame.</summary>
    public bool ShowsWhole {
        get {
            using (EnterGate(site: BakeGate.Read)) {
                if (m_program is null) { return false; }
                foreach (var group in m_groups) {
                    if (!group.ShowsOwnForm) { return false; }
                }
                return true;
            }
        }
    }

    /// <summary>Names what keeps the bake from settled: each part of <see cref="Pending"/> that holds (products landing
    /// ahead of the draws, a landed product the dressed frame has not taken, a field slice, successors, first details
    /// owed, groups still baking), then, when <see cref="DetailSettled"/> is false, what its latest tier decision found
    /// keeping the detail moving. A wait that releases unsettled prints it.</summary>
    /// <returns>The reasons, or an empty string when the bake is settled.</returns>
    public string DescribeUnsettled() {
        const int NamedUnsettled = 4;

        using (EnterGate(site: BakeGate.Read)) {
            var parts = new List<string>();

            if (KernelIdentityPending) { parts.Add(item: "the bake still holds the previous kernels' plan"); }
            if (m_failedProducts > 0) { parts.Add(item: $"{m_failedProducts} required mesh product(s) failed"); }
            if (m_shapeRefusedProducts > 0) { parts.Add(item: $"{m_shapeRefusedProducts} required mesh shape(s) refused"); }
            if (m_placementRefusedProducts > 0) { parts.Add(item: $"{m_placementRefusedProducts} required mesh placement(s) refused"); }
            if (LandsAhead && (m_drawRetries.Count > 0)) { parts.Add(item: $"{m_drawRetries.Count} mesh product(s) awaiting retry"); }
            if (m_roomWaits.Count > 0) { parts.Add(item: DescribeRoom(residency: false)); }
            var ahead = m_ahead.Count(predicate: static group => (group.Ahead && !group.Retired));

            if (ahead > 0) { parts.Add(item: $"{ahead} product(s) landing ahead of the draws"); }
            if ((m_program is not null) && (m_dressedRevision != m_productRevision)) { parts.Add(item: "a landed product the dressed frame has not taken"); }
            if (m_slice is not null) { parts.Add(item: "a field slice sampling"); }
            if (m_successors > 0) {
                // The groups holding them, by what keeps each from done, since Promote starts a successor only once its
                // group is.
                var holders = m_inputReaders.Select(selector: index => m_groups[index]).Where(predicate: static group => (group.Successor is not null)).Take(count: NamedUnsettled).Select(selector: static group => group.State());

                parts.Add(item: $"{m_successors} successor(s) waiting [{string.Join(separator: "; ", values: holders)}]");
            }
            if (m_firstDetailsOwed > 0) { parts.Add(item: $"{m_firstDetailsOwed} first detail(s) owed"); }

            var baking = 0;
            var live = 0;
            var named = new List<string>();

            for (var index = DoneThrough(); (index < m_groups.Count); index++) {
                if (m_groups[index].Done) { continue; }
                baking++;
                if (m_groups[index].Live) { live++; }
                if (named.Count < NamedUnsettled) { named.Add(item: m_groups[index].State()); }
            }
            if (baking > 0) { parts.Add(item: $"{baking} group(s) baking ({live} live) [{string.Join(separator: "; ", values: named)}]"); }
            if (!DetailSettled && m_detailHold.Holds) { parts.Add(item: $"detail held: {m_detailHold}"); }
            return string.Join(separator: "; ", values: parts);
        }
    }

    // Whether the bake still owes the dressed frame a mesh, a slice, a successor or the demanded tier of a floor planned
    // on arrival. Under the gate.
    private bool Owes() => (DressOwed() || OwesWork());
    // Owes, less a landed product the dressed frame has not taken. Under the gate.
    private bool OwesWork() {
        if ((m_slice is not null) || (m_successors > 0) || (m_firstDetailsOwed > 0) || (LandsAhead && ((m_drawRetries.Count > 0) || (m_roomArrivals > 0)))) { return true; }
        return (DoneThrough() < m_groups.Count);
    }
    // Advances and returns the done cursor: the index every group before which is done. A group's Done only turns on, so
    // the groups before the cursor stay done until one is replaced. Under the gate.
    private int DoneThrough() {
        while ((m_doneThrough < m_groups.Count) && m_groups[m_doneThrough].Done) { m_doneThrough++; }
        return m_doneThrough;
    }
    // OwesWork, less live geometry's next plans once it draws a mesh of its own shape (StillPending). Under the gate.
    private bool OwesStill() {
        if ((m_slice is not null) || (m_firstDetailsOwed > 0) ||
            (LandsAhead && ((m_drawRetries.Count > 0) || (m_roomArrivals > 0) || (m_formsHeld > 0) || (m_standIns.Count > 0)))) { return true; }
        foreach (var group in m_ahead) {
            if (!group.Retired && group.Ahead && !group.PlacementRefused && !group.Live) { return true; }
        }
        if (m_successors > 0) {
            foreach (var index in m_inputReaders) {
                if ((m_groups[index] is { Successor: not null } holder) && !holder.Live) { return true; }
            }
        }
        return (StillThrough() < m_groups.Count);
    }
    // Advances and returns the still cursor: the index every group before which is done or is live geometry showing a
    // mesh. Either only turns on while a group holds its place (Done, Live, a shown mesh), and every replacement of a place
    // moves the cursor back to it with the done cursor (Replace, Restart), so the groups before it stay so. Under the
    // gate.
    private int StillThrough() {
        while ((m_stillThrough < m_groups.Count) && (m_groups[m_stillThrough] is var group) && (group.Done || (group.Live && (group.Shown is not null)))) { m_stillThrough++; }
        return m_stillThrough;
    }

    /// <summary>Gets whether an opaque static group still owes a mesh, or a landed mesh has not reached the dressed
    /// frame. Only these groups enter the irradiance scene: animated groups, glass and diagnostic field slices must
    /// not hold its first lighting measurement or a later static-scene refresh behind unrelated work.</summary>
    public bool IrradiancePending {
        get {
            using (EnterGate(site: BakeGate.Read)) { return IrradiancePendingHeld(); }
        }
    }

    /// <summary>Gets <see cref="IrradiancePending"/> without waiting for the bake's gate: <see langword="true"/>, as if
    /// a static mesh were still owed, while another thread holds it. A frame whose lighting paces its scene refreshes by
    /// it reads it, so a worker's hold delays a refresh rather than the frame; a frame whose lighting converges reads
    /// <see cref="IrradiancePending"/>, whose answer never depends on the workers' timing.</summary>
    internal bool IrradiancePendingUnlessHeld {
        get {
            if (!TryEnterGateNow(site: BakeGate.Read, scope: out var scope)) { return true; }
            using (scope) { return IrradiancePendingHeld(); }
        }
    }

    // IrradiancePending's answer, under the gate.
    private bool IrradiancePendingHeld() {
        // A floor planned on arrival stands in for its detail, which the scene would be measured again for.
        if (DressedBefore(revision: m_staticProductRevision)) { return true; }
        foreach (var group in m_ahead) {
            if (!group.Retired && group.Ahead && !group.PlacementRefused && GoesIntoStaticScene(group: group)) { return true; }
        }
        if ((m_firstDetailsOwed > 0) && m_groups.Any(predicate: group => (group.FirstDetailOwed && GoesIntoStaticScene(group: group)))) { return true; }
        // Every group before the done cursor is done, so a settled bake answers without walking its groups.
        for (var index = DoneThrough(); (index < m_groups.Count); index++) {
            var group = m_groups[index];

            if (!group.Done && GoesIntoStaticScene(group: group)) { return true; }
        }
        return false;
    }

    /// <summary>Queues a field slice, whose lattices the frame's bake dispatch takes before any group's, one reference
    /// frame's share at a time; its completion action runs as a job of the bake's pool once its last lattice is answered, and a new program
    /// restarts it. One slice samples at a time.</summary>
    /// <param name="slice">The slice to sample.</param>
    /// <returns><see langword="false"/> when another slice still samples, which leaves the queue unchanged.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="slice"/> is <see langword="null"/>.</exception>
    public bool Probe(SdfFieldSlice slice) {
        ArgumentNullException.ThrowIfNull(argument: slice);

        using (EnterGate(site: BakeGate.Read)) {
            if (m_slice is not null) { return false; }
            m_slice = slice;
            return true;
        }
    }

    // The field slice still sampling, and the ticket each of its lattices answers through.
    private SdfFieldSlice? m_slice;

    private sealed record SliceTicket(SdfFieldSlice Slice, int Lattice, int Generation);

    // A changed landed product is acknowledged only after the dresser has published its draws and ownership claims.
    private long m_productRevision;
    // The product revision at the latest change Touch made of a group that is not live geometry, or of the whole list:
    // what StillPending asks the dresser to have taken.
    private long m_stillRevision;

    private long m_dressedRevision = -1;
    // The groups whose product lands in the mesh region ahead of the draws (Group.Ahead); the count of changes to
    // that list, the count the tables were last named its meshes at, and those tables; and the products that took
    // their draws, those the region had no room for beside the mesh they replace among them. Under the gate.
    private readonly List<Group> m_ahead = [];
    private readonly List<SdfMesh> m_aheadMeshes = [];
    // Where each waiting product stands this frame, by its place in m_ahead (ServeAhead).
    private readonly List<AheadState> m_aheadStates = [];

    private long m_aheadRevision;

    private long m_aheadNamed = -1L;

    private SdfWorldTables? m_aheadTables;
    private long m_handed;
    private int m_refusedAhead;

    // Presentation bakes can start before their tables install the grant. Offline bakes publish CPU results directly.
    internal bool LandsAhead { get; init; }

    // One more each time the group list or a group's kept floor changes, and its value when ServeAhead last named the
    // kept floors ahead.
    private long m_floorRevision;

    private long m_floorsNamed = -1L;

    private enum AheadState : byte { Landing, Stands, Refused }
    private enum DrawChange : byte { Offer, Keep, Clear, RefusePlacement, Publish, Extract }

    private void AwaitAhead(Group group) {
        if (!group.AheadListed) {
            group.AheadListed = true;
            m_ahead.Add(item: group);
        }
        m_aheadRevision++;
    }

    // The library's lost revision this bake last restarted at.
    private long m_lostRevision;

    // This is the only door from presentation to the bake's live groups. Preparation and reading share one gate;
    // workers cannot replace/release a landed mesh before the dresser has claimed it. No bake entry calls presentation.
    internal FrameAccess PrepareFrame(SdfFrame frame) {
        ArgumentNullException.ThrowIfNull(frame);
        // A frame whose measure still runs is dressed from what the groups hold, as the latest completed measure left
        // them, rather than waiting for it (StandsWhileMeasuring).
        if (StandsWhileMeasuring(frame: frame)) {
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.DemandFramesStood);
            return new FrameAccess(owner: this, scope: EnterFrameGate(site: BakeGate.Frame));
        }
        // The measure the frame before posted reads what this frame changes: the group list, the copy index and inputs.
        Span<long> marks = stackalloc long[(PrepareSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_measure.JoinMeasure();
        // An observation of the demand points held while that measure read them takes effect before the next is posted.
        Demand.ApplyStaged();
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();

        var scope = EnterFrameGate(site: BakeGate.Frame);

        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        return PrepareUnderGate(frame: frame, marks: marks, scope: scope);
    }
    /// <summary>Prepares the frame as <see cref="PrepareFrame"/> does when that waits for nothing: the frame stands while
    /// its demand measure runs, or the measure has finished, and no other thread holds the bake's gate. Otherwise it
    /// touches nothing and answers <see langword="false"/>, and the caller dresses from what it drew last
    /// (<see cref="SdfMeshDresser.Dress"/>) or prepares the frame later.</summary>
    /// <param name="frame">The frame to prepare.</param>
    /// <param name="access">The frame's access when prepared; <see langword="default"/>, which must not be disposed,
    /// otherwise.</param>
    /// <returns><see langword="true"/> when the frame is prepared.</returns>
    internal bool TryPrepareFrame(SdfFrame frame, out FrameAccess access) {
        ArgumentNullException.ThrowIfNull(frame);
        access = default;
        if (StandsWhileMeasuring(frame: frame)) {
            if (!TryEnterGateNow(site: BakeGate.Frame, scope: out var stood)) { return false; }
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.DemandFramesStood);
            access = new FrameAccess(owner: this, scope: stood);
            return true;
        }
        // The measure is posted only by this thread, so one that is not running now is collected without a wait.
        if (m_measure.Running) { return false; }

        Span<long> marks = stackalloc long[(PrepareSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_measure.JoinMeasure();
        Demand.ApplyStaged();
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!TryEnterGateNow(site: BakeGate.Frame, scope: out var scope)) { return false; }
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        access = PrepareUnderGate(frame: frame, marks: marks, scope: scope);
        return true;
    }

    // Takes the gate only when no other thread holds it, never waiting, and owes no offer back: false leaves the gate
    // alone and `scope` empty, which the caller does not dispose. The dress that asked stands on what it drew last
    // (TryPrepareFrame), and the measure's share goes on with the gate open (Prioritize).
    private bool TryEnterGateNow(SdfMeshBakeReport.Gate site, out GateScope scope) {
        if (!m_gate.TryEnter()) {
            scope = default;
            return false;
        }
        scope = new GateScope(owner: this, site: site, waited: 0L);
        return true;
    }
    // The frame's preparation once the measure is joined and the gate entered (PrepareFrame, TryPrepareFrame): `marks`
    // holds the join's and the gate's timestamps, and the access it answers holds the scope.
    private FrameAccess PrepareUnderGate(SdfFrame frame, scoped Span<long> marks, GateScope scope) {
        try {
            m_preparedFrames++;
            _ = m_retiredGroups.RemoveAll(match: static retired => retired.Released);
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.Prepared);
            // The copies are indexed and the frame's inputs copied in before anything plans: a plan measures a shared
            // geometry where they stand (Tiers).
            // Every group stands planned at m_planDistance: a frame planned at another distance plans every group again.
            var replanned = (m_unattended || (frame.PlanDistance != m_planDistance));

            if (m_unattended) { Volatile.Write(location: ref m_unattended, value: false); }

            m_planDistance = frame.PlanDistance;
            Volatile.Write(location: ref m_picks, value: frame.HostPickMap);
            var reindexed = (IndexCopies(frame: frame) == CopyIndexChange.Whole);

            m_copyCursor.Commit();
            (m_copyChangesSeen, m_copyChangesSerialSeen) = (frame.MeshCopyChanges, frame.MeshCopyChangesSerial);
            CopyFrameInputs(frame: frame, reindexed: reindexed);
            marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
            // The bake reads only the baked handles: a frame whose height fields' heights alone moved changes nothing here.
            // A lost mesh (SdfMeshLibrary.Lose) restarts the bake on the same program, which bakes again only the groups
            // whose meshes were lost (Keeps). An operand moves with the frame's transforms, so its readers are visited every
            // frame. A program that shares the held one's field (SdfProgram.SharesField: only its appearance moved) is
            // adopted as it stands: every group, plan and bake in flight reads the field alone.
            if (!ReferenceEquals(objA: frame.Program, objB: m_program) && frame.Program.SharesField(other: m_program)) {
                // Which groups trace what they draw (Emits) is read from the held program's appearance, and the dresser's
                // looks carry the trace (FrameAccess.TraceOf): an appearance that moves a group's emission touches it,
                // asked while both programs are held.
                TouchEmissionMoved(after: frame.Program, before: m_program);
                Adopt(program: frame.Program);
            }
            // A new program whose delta names what it changes from the held one is adopted for those changes alone; a lost
            // mesh, another plan distance or pending kernels restart every group.
            if (!ReferenceEquals(objA: frame.Program, objB: m_program) || (Library.LostRevision != m_lostRevision) || replanned || KernelIdentityPending) {
                var whole = ((Library.LostRevision != m_lostRevision) || replanned || KernelIdentityPending);

                m_lostRevision = Library.LostRevision;
                // From the program's adoption to the retirement of the groups it does not keep, no worker claims the
                // program (ClaimProgram): a group the restart is about to retire still stands under its old count.
                _ = Interlocked.Increment(location: ref m_claimEpoch);
                try {
                    Restart(changes: (whole ? null : ChangesFrom(delta: frame.ProgramDelta, held: m_program, program: frame.Program)), frame: frame);
                } finally {
                    _ = Interlocked.Increment(location: ref m_claimEpoch);
                }
            } else {
                Revisit(frame: frame, resampled: Resample(sampled: frame.Sampled.Baked));
            }
            marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
            if (m_successors > 0) { Promote(frame: frame); }
            TakeLandedRungs(frame: frame);
            scope.Continue(site: BakeGate.Retier);
            RetryDraws(frame: frame);
            if (m_evictions.Count > 0) {
                scope.Continue(site: BakeGate.Evict);
                Evict(frame: frame);
                scope.Continue(site: BakeGate.Retier);
            }
            FinishReplacements();
            marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();
            // The tiers are decided from the demand the frame before measured; this frame's measure and the groups' share
            // of priorities (Prioritize) run on the measure's lane while the frame is dressed and recorded.
            Retier(frame: frame);
            marks[6] = System.Diagnostics.Stopwatch.GetTimestamp();
            ReleaseStandIns();
            TakeForms(frame: frame);
            m_measure.Post();
            scope.Continue(site: BakeGate.Judge);
            JudgeFloors();
            marks[7] = System.Diagnostics.Stopwatch.GetTimestamp();
            Puck.Abstractions.LongSteps.Note(marks: marks, steps: PrepareSteps, source: "Puck.SdfVm", tag: (reindexed ? "[sdf.bake] long frame reindexed" : "[sdf.bake] long frame"));
            return new FrameAccess(owner: this, scope: scope);
        } catch { scope.Dispose(); throw; }
    }

    // The steps a long frame preparation's diagnostic line names, in the order PrepareFrame runs them: joining the posted
    // demand measure, entering the bake's gate, indexing the copies and inputs, restarting or revisiting groups, promoting
    // and landing, retiering, and the rest (stand-ins, forms, the next measure's post, floors).
    private static readonly string[] PrepareSteps = ["join-measure", "gate", "index", "restart", "land", "retier", "post"];

    // Invariant: a frame that prepares while the posted measure runs reads and writes nothing the measure reads or writes
    // (the demand watch, the group list, the copy index and the frame inputs copied in), and the dresser reads through its
    // access a copy index that describes the frame's copies. Enforced here: such a frame takes only the gate and the
    // access (no tier decision, landing, promotion, eviction, form, floor judgement or measure; those wait for the first
    // frame after the measure completes, which joins it), and it stands only while the frame names the program the bake
    // holds at the distance it planned it at, the library lost nothing since, and the copy journal names no change of the copy layout since the last full
    // preparation; any other frame joins the measure. Only a frame the host loop's pump prepares stands: a tick-locked
    // or lighting-converged frame, or one prepared off the pump (a device-free rig, an offline bake), always joins, so
    // what it draws never depends on how far the measure had got.
    private bool StandsWhileMeasuring(SdfFrame frame) {
        if (frame.TickLocked || frame.ConvergesLighting || (Puck.Abstractions.Waiting.HostWaits.PumpAllowance is null)) { return false; }
        if (!m_measure.Running) { return false; }
        if (m_unattended || KernelIdentityPending || !ReferenceEquals(objA: frame.Program, objB: m_program) || (Library.LostRevision != m_lostRevision) || (frame.PlanDistance != m_planDistance)) { return false; }
        if ((frame.MeshCopyChanges is not { } changes) || !ReferenceEquals(objA: changes, objB: m_copyChangesSeen) || (frame.MeshCopyChangesSerial != m_copyChangesSerialSeen)) { return false; }
        if ((m_copyLayout.Length != frame.MeshInstances.Count) || (m_copyAssetSlots.Length != frame.MeshAssetSlots.Count) || (m_copyTemplateRanges.Length != frame.MeshTemplateRanges.Count)) { return false; }
        for (var index = 0; (index < m_copyTemplateRanges.Length); index++) { if (m_copyTemplateRanges[index] != frame.MeshTemplateRanges[index]) { return false; } }
        for (var index = 0; (index < m_copyAssetSlots.Length); index++) { if (m_copyAssetSlots[index] != frame.MeshAssetSlots[index]) { return false; } }
        return true;
    }

    // The copy journal and its serial the latest full preparation read through (PrepareFrame), which a frame standing
    // while a measure runs must still name (StandsWhileMeasuring).
    private object? m_copyChangesSeen;
    private long m_copyChangesSerialSeen;

    // The groups whose drawn state (their mesh, its tier or trace, or their place in the list) changed since the dresser
    // last read the groups, so the dresser reconciles those alone. Invariant: every change of what the dresser reads of a
    // group goes through Touch, which also moves the product revision the dresser stands its whole walk on, and a change
    // no group names (the list replaced, a verdict declined, which moves every floor's trace) marks the whole list
    // changed. FrameAccess takes the list under the gate, so a change made after that lands in the next. Under the gate.
    private readonly MarkedGroups m_touched = new(mark: GroupMarks.Touched);
    private bool m_touchedAll = true;

    private void Touch(Group group) {
        m_productRevision++;
        if (!group.Live) { m_stillRevision = m_productRevision; }
        if (GoesIntoStaticScene(group: group)) { m_staticProductRevision = m_productRevision; }
        if (m_touchedAll) { return; }
        _ = m_touched.Add(group: group);
    }
    // Marks every group changed, for a change that names none.
    private void TouchAll() {
        m_productRevision++;
        m_stillRevision = m_productRevision;
        m_staticProductRevision = m_productRevision;
        m_touchedAll = true;
    }
    // Hands the dresser the groups changed since it last took them, and starts the next list.
    private List<Group> TakeTouched(out bool whole) {
        whole = m_touchedAll;
        m_touchedAll = false;

        return m_touched.Take();
    }

    // Invariant: the dresser reads the bake's groups (their list, drawn meshes, traces, tiers and copies) only while it
    // holds the gate, and a mesh it draws is claimed by its rows (SdfMeshRows) before the gate opens, so no worker
    // replaces or releases a landed mesh the dresser has not claimed. Enforced here: every group read throws once the
    // access is released (Release, or Dispose), so the dresser's work that reads no group (poses, uploads, publishing)
    // runs with the gate open, and a new read past the release cannot pass unseen.
    internal ref struct FrameAccess {
        private readonly SdfMeshPathBake m_owner;
        private readonly List<Group> m_touched;

        private GateScope m_scope;
        private bool m_released;

        internal FrameAccess(SdfMeshPathBake owner, GateScope scope) {
            m_owner = owner;
            m_scope = scope;
            m_scope.Continue(site: BakeGate.Dress);
            Revision = owner.m_productRevision;
            CopyLayoutRevision = owner.m_copyLayoutRevision;
            CopyLayoutWholeRevision = owner.m_copyLayoutWholeRevision;
            m_touched = owner.TakeTouched(whole: out var whole);
            Whole = whole;
        }

        internal long Revision { get; }
        // The copy index's revision, which moves on every change of a group's copies (CopiesOf), and the revision of its
        // changes that name no group. A change the bake can name touches every group whose copies it changed (TouchCopies)
        // in the same hold of the gate that moves the first revision and not the second.
        internal long CopyLayoutRevision { get; }
        internal long CopyLayoutWholeRevision { get; }
        // Whether the groups changed since the dresser last took the list are not named (the list was replaced, or a
        // change named none), so the dresser reads every group.
        internal bool Whole { get; }
        // The groups changed since the dresser last took the list (Touch), read by index and valid only while the
        // access holds the gate; with `Whole` the list is not the changes.
        internal readonly int TouchedCount {
            get {
                _ = Owner;

                return m_touched.Count;
            }
        }
        // The groups are read by index, so a dress allocates no enumerator.
        internal readonly int GroupCount => Owner.m_groups.Count;

        internal readonly SdfMeshBakeGroup GroupAt(int index) => Owner.m_groups[index];
        internal readonly SdfMeshBakeGroup TouchedAt(int index) => Held(group: m_touched[index]);
        // Whether the group stands in the bake's list, which the groups the dresser reads by index all do.
        internal readonly bool Lists(SdfMeshBakeGroup group) => Held(group: ((Group)group)).Listed;
        internal readonly SdfMesh? MeshOf(SdfMeshBakeGroup group) => Held(group: ((Group)group)).Shown;
        // The material word a draw of the group's drawn mesh carries (SdfMeshDraw.Material): the offset that takes the
        // ids the mesh's triangles carry onto the group's own (Group's numbering invariant), zero for a mesh numbered in them.
        internal readonly int MaterialOf(SdfMeshBakeGroup group) => MaterialOf(group: Held(group: ((Group)group)), numbering: Held(group: ((Group)group)).ShownNumbering);
        // The mesh the irradiance volume traces in place of the group's drawn one (Group.Trace), null for the drawn one. A
        // draw carries one material word for both, so a trace numbered apart from the drawn mesh is not traced.
        internal readonly SdfMesh? TraceOf(SdfMeshBakeGroup group) {
            var held = Held(group: ((Group)group));

            return (((Owner.TraceOf(group: held) is { } trace) && (held.TraceNumbering.ShiftTo(to: held.MaterialOrder) == held.ShownNumbering.ShiftTo(to: held.MaterialOrder))) ? trace : null);
        }
        // The tier the mesh a group draws was baked at: the replaced group's while a replacement lands ahead.
        internal readonly int TierOf(SdfMeshBakeGroup group) => (Held(group: ((Group)group)).Replaces ?? group).Tier;
        // The floor a group keeps of its own shape beside the finer tier it draws (Group.CurrentFloor), which a view too
        // coarse for that tier draws in its place (SdfMeshBand); null where the group draws its floor, keeps none, draws
        // another shape's stand-in, or is glass or skinned, whose passes take every mesh's own triangles.
        internal readonly SdfMesh? FloorOf(SdfMeshBakeGroup group) {
            return Held(group: ((Group)group)).DrawableFloor;
        }
        // The tier the floor a group keeps was baked at.
        internal readonly int FloorTierOf(SdfMeshBakeGroup group) => Held(group: ((Group)group)).KeptFloorTier;
        // The material word a draw of the group's kept floor carries, as MaterialOf's for its drawn mesh.
        internal readonly int FloorMaterialOf(SdfMeshBakeGroup group) => MaterialOf(group: Held(group: ((Group)group)), numbering: Held(group: ((Group)group)).FloorNumbering);

        private static int MaterialOf(Group group, SdfMeshNumbering numbering) =>
            (numbering.ShiftTo(to: group.MaterialOrder) ?? throw new InvalidOperationException(message: $"Mesh group {group.Selector} draws a mesh whose material ids no offset carries onto its own."));

        // The copies the dresser draws a group's mesh for: the copies that name it, with a copy standing in on the template
        // it drew while the one it names has no mesh yet (DressedCopiesOf).
        internal readonly IReadOnlyList<int>? CopiesOf(SdfMeshBakeGroup group) => Owner.DressedCopiesOf(group: group);
        // Records that the frame's draws stand at the captured product revision, once they are published; after the
        // release too, since it reads no group.
        internal readonly void Acknowledge() => Volatile.Write(location: ref m_owner.m_dressedRevision, value: Revision);
        // Opens the gate once the dress has read every group it reads and its rows claim every mesh it draws; a second
        // release, or the dispose after it, does nothing.
        internal void Release() {
            if (m_released) { return; }
            m_released = true;
            m_scope.Dispose();
        }

        public void Dispose() => Release();

        private readonly SdfMeshPathBake Owner => (m_released ? throw new InvalidOperationException(message: "The bake's groups are read only while the frame access holds its gate.") : m_owner);

        private readonly Group Held(Group group) => (m_released ? throw new InvalidOperationException(message: "The bake's groups are read only while the frame access holds its gate.") : group);
    }

    // The lattices and their groups while TryTake chooses them, reused take to take.
    private readonly List<SdfMeshBakeRequest> m_takenLattices = [];
    private readonly List<object> m_takenTickets = [];

    /// <summary>Returns the reference frames' shares a frame presented over <paramref name="frameSeconds"/> takes of a
    /// per-frame budget: one for each whole <see cref="ReferenceFrameSeconds"/> it spans, between one and
    /// <see cref="MaxFrameShares"/>. A budget sized for a 60 Hz frame then spends the same share of a longer frame's time
    /// (the mesh region's landing words).</summary>
    /// <param name="frameSeconds">The interval the frame's presentation spans, in seconds; zero or less is a reference
    /// frame.</param>
    /// <returns>The frame's shares.</returns>
    public static int FrameShares(double frameSeconds) =>
        ((int)Math.Clamp(value: Math.Floor(d: (frameSeconds / ReferenceFrameSeconds)), min: 1.0, max: MaxFrameShares));
    /// <summary>Takes the lattices of one dispatch: the next lattice of each group that owes one and has none in flight,
    /// the groups the demand points see largest first (<see cref="SdfMeshDemand"/>) and the plan's order among equals, up
    /// to <see cref="SdfWorldPackage.MeshBakeBatch"/> lattices, <see cref="SdfWorldPackage.MeshBakeMaxSamples"/> samples
    /// and <paramref name="mostTaps"/> evaluations. Each call takes a batch of its own, so several batches dispatch at
    /// once, each lattice in one of them, and a taken batch counts as the bake's work. Taking by priority rather than round
    /// robin finishes the groups about the views first, each landing in the mesh library as it finishes, so a residency the
    /// program leaves mid-bake (a body crossing into another world) leaves the groups it finished there for the residency
    /// it reaches.</summary>
    /// <param name="field">The program whose field the dispatch samples: the tables' uploaded program. The bake takes
    /// nothing unless it is the program the bake meshes (<see cref="Program"/>), so a batch never samples another
    /// program's field.</param>
    /// <param name="batch">The lattices to dispatch and the group each answers, handed back to
    /// <see cref="Complete(SdfMeshBakeBatch, ReadOnlySpan{byte})"/> or <see cref="Abandon"/>.</param>
    /// <param name="mostTaps">The field evaluations the batch makes at most past its first lattice, which is always taken
    /// and holds at most <see cref="LatticeTaps"/>; held to <see cref="BatchTaps"/>. No lattice reads it, so the meshes do
    /// not depend on it.</param>
    /// <returns><see langword="true"/> when the bake takes a lattice.</returns>
    public bool TryTake(SdfProgram? field, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMeshBakeBatch? batch, long mostTaps = BatchTaps) =>
        TryTake(field, out batch, new TakeLimit(Math.Clamp(max: BatchTaps, min: 1L, value: mostTaps)), owedOnly: false, out _);

    // GPU takes price a dispatch in instruction work. A first lattice past the allowance is taken alone, with
    // SplitSampleWork set so the client can dispatch windows of it under this and later allowances.
    // The device and program atlases the latest glyph wait named, so each pair is reported once.
    private (ulong Device, ulong Program) m_atlasWait;

    // Reports a glyph group held back because the device binds another atlas than the program's glyphs name, once a pair.
    private void NoteAtlasWait(ulong device, ulong program) {
        if (m_atlasWait == (device, program)) { return; }
        m_atlasWait = (device, program);
        Puck.Abstractions.EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"[sdf.mesh-bake] glyph groups wait: the device binds glyph atlas {device:x16} and the program's glyphs name {program:x16}"));
    }

    // A glyph group is taken only while the device binds the atlas its geometry hashed (glyphAtlas,
    // SdfWorldTables.GlyphAtlasContent).
    internal bool TryTakeGpu(SdfProgram field, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMeshBakeBatch? batch, long mostWork, bool queued, bool owedOnly, bool canSplit, BakePrice price, out long heldWork, ulong glyphAtlas, bool exact = false) {
        Volatile.Write(location: ref m_setupWork, value: price.Setup);
        if (owedOnly && (OwedGroups == 0)) {
            batch = null;
            heldWork = 0L;
            return false;
        }
        return TryTake(field: field, batch: out batch, limit: new TakeLimit(mostWork, Gpu: true, Queued: queued, CanSplit: canSplit, Exact: exact, GlyphAtlas: glyphAtlas) { Price = price }, owedOnly: owedOnly, heldWork: out heldWork);
    }

    // The setup of a walk the latest GPU take priced (BakePrice.Setup), which a bound's classification weighs its CPU
    // walks against in the same units.
    private double m_setupWork = SampleSetupWork;

    // Whether no producer of a lattice is working and no answer is outstanding: no group contouring or in flight, every
    // readback byte returned, and no bake's stage queued, running or carried to a later unit on the pool. An exact take
    // (SdfGpuWorkAllowance.Exact) waits for this, so the lattices it finds ready are exactly those the work so far leaves,
    // not those the answers' timing has reached.
    private bool ProducersRested() {
        var (flying, working, _, _, _) = m_tally.Read();

        return ((flying == 0) && (working == 0) && (ReadbackRoom == ReadbackBytes) && StagesIdle);
    }

    // The prior's cost of a walk's own setup (the interpreter's per-sample work even over an empty span), in the
    // instructions a walk runs. The prior prices an instruction at a quarter nanosecond, so a walk's setup at 4 ns.
    internal const int SampleSetupWork = 16;

    /// <summary>The GPU price of a lattice's samples by the kernel that answers them, in field work (instruction walks): a
    /// value sample's one walk of <see cref="Setup"/> and the instructions its instance mask leaves it, a plain gradient
    /// sample's walk times <see cref="Gradient"/>, and a searched surface row's walk times <see cref="Search"/>. Before any
    /// measurement those are <see cref="SampleSetupWork"/>, <see cref="SdfMeshBakeRequest.GradientCost"/> and that times
    /// <see cref="SdfMeshBakeRequest.SurfaceProbes"/>; the bake's client learns the setup from its jobs' measured times
    /// and the other two from its kernels' (<see cref="SdfMeshBakeGpuWork"/>).</summary>
    /// <param name="Gradient">A plain gradient sample's walks, in value samples' walks.</param>
    /// <param name="Search">A searched surface row's walks, in value samples' walks.</param>
    /// <param name="Setup">A walk's own cost, whatever its instructions, in instructions: what one tap costs beside the
    /// instructions it runs.</param>
    /// <remarks>A price decides how lattices are batched, split and charged, never a sample's answer, so the bake's code
    /// identity stops at it (<see cref="Puck.Abstractions.CodeIdentityBoundaryAttribute"/>).</remarks>
    [Puck.Abstractions.CodeIdentityBoundary]
    internal readonly record struct BakePrice(double Gradient, double Search, double Setup) {
        /// <summary>Gets the price before any kernel has been measured.</summary>
        public static BakePrice Prior => new(Gradient: SdfMeshBakeRequest.GradientCost, Search: (SdfMeshBakeRequest.GradientCost * SdfMeshBakeRequest.SurfaceProbes), Setup: SampleSetupWork);

        /// <summary>The fewest rows a window of a split lattice holds, unless fewer are left: sixteen groups of 64, under the
        /// lanes every device Puck is judged on runs at once. A dispatch narrower than the device takes its heaviest lane's
        /// walk whatever its rows, so a window of fewer rows costs about as long and does less: on the Steam Machine (RADV)
        /// a window of one sample of 37,000 instructions took 3.1 ms, the time of about 1,700 such samples at its
        /// throughput, and windows that shrank to a sample or two left the official world's bake unsettled.</summary>
        public const int LeastRows = 1024;

        /// <summary>Returns the work of a lattice's samples over a field of <paramref name="instructions"/> instructions,
        /// at least one.</summary>
        public long Of(in SdfMeshBakeRequest request, int instructions) =>
            Math.Max(val1: 1L, val2: ((long)Math.Ceiling(a: ((Setup + instructions) * Walks(request: in request)))));
        /// <summary>Returns the walks of a lattice's samples at this price: one a value sample, <see cref="Gradient"/> a
        /// plain gradient sample and <see cref="Search"/> a searched surface row. Its work is these walks each of the walk's
        /// setup and its instructions (<see cref="Of"/>), which the bake's rate measures as the two features it fits
        /// (<see cref="SdfMeshBakeGpuWork"/>), so the work a take prices a job at is the work the rate converts to time.</summary>
        /// <param name="request">The lattice.</param>
        /// <returns>The walks.</returns>
        public double Walks(in SdfMeshBakeRequest request) {
            if (!request.WithGradient) { return request.Samples; }
            var searched = request.SearchedRows;

            return (((request.Samples - searched) * Gradient) + (searched * Search));
        }
        /// <summary>Returns the work of one plain sample and of one searched row of a lattice whose samples average
        /// <paramref name="perSample"/>, each at least one: the shares this price gives them of the lattice's work.</summary>
        public (long Plain, long Searched) RowWork(in SdfMeshBakeRequest request, long perSample) {
            var searched = request.SearchedRows;
            var weight = (((request.Samples - searched) * Gradient) + (searched * Search));

            if (!request.Searches || !(weight > 0.0)) { return (perSample, perSample); }
            var walk = ((((double)perSample) * request.Samples) / weight);

            return (Math.Max(val1: 1L, val2: ((long)Math.Round(a: (walk * Gradient)))), Math.Max(val1: 1L, val2: ((long)Math.Round(a: (walk * Search)))));
        }
    }

    // GlyphAtlas: the content identity of the glyph atlas the device binds (SdfWorldTables.GlyphAtlasContent), zero for the
    // filler; read only by a GPU take. A limit decides which lattices a take batches and splits, never a sample's answer, so
    // the bake's code identity stops at it.
    [Puck.Abstractions.CodeIdentityBoundary]
    private readonly record struct TakeLimit(long Most, bool Gpu = false, bool Queued = false, bool CanSplit = true, bool Exact = false, ulong GlyphAtlas = 0UL) {
        public BakePrice Price { get; init; } = BakePrice.Prior;

        public long PerSample(in SdfMeshBakeRequest request, int instructions) => (Gpu
            ? Price.Of(instructions: instructions, request: in request).CeilingDivide(divisor: ((long)Math.Max(val1: 1, val2: request.Samples)))
            : request.TapsPerSample);
        // The work of a lattice's least window: BakePrice.LeastRows of its samples on the GPU, or all of them, and one on
        // the CPU.
        public long LeastWindow(in SdfMeshBakeRequest request, long perSample) =>
            (Math.Min(val1: request.Samples, val2: (Gpu ? BakePrice.LeastRows : 1)) * perSample);
        // Whether a lattice of `work` fits beside the batch's `used`, or alone, split into windows the least of which holds
        // `least` work. A queued take holds a lattice whose least window does not fit, naming that window (`held`) for the
        // queue to drain for.
        public bool Admits(long used, long work, long least, out long held) {
            held = 0L;
            if ((used + work) <= Most) { return true; }
            if ((used != 0) || !CanSplit) { return false; }
            if (!Queued || (least <= Most)) { return true; }
            held = least;
            return false;
        }
    }

    /// <summary>Gets how many groups owed the frame as of the latest prepared frame: an arrival's work, which a boot, a
    /// world reached through a portal and a form edit start with: a group still bringing its first mesh with nothing of
    /// its own drawn (a hole where a view looks, or a place none sees yet), or an arrival's first detail replacing the
    /// floor it landed first (<see cref="SdfMeshTier"/>). Ordinary background work in play (a tier the demand moved to, a
    /// resample, an eviction's floor) owes nothing. Read from any thread.</summary>
    public int OwedGroups => Volatile.Read(location: ref m_owedGroups);
    /// <summary>Gets how many groups still baking hold a stage on the pool now: a grid lattice's bounds
    /// (<c>QueueBounds</c>), a contour or a refinement. A group holding one offers no lattice, so a take made while any
    /// does chooses among fewer groups than it will once they finish; a driver that needs one take to choose among every
    /// group (an offline bake's ordering, a law) waits for this to read zero, through <see cref="WaitForProgress"/>.
    /// Read from any thread.</summary>
    public int WorkingGroups => m_tally.Read().Working;

    // The groups that owed the frame as of the latest Prioritize.
    private int m_owedGroups;

    // A consumer needs coverage before a reader with a usable surface needs
    // another refinement. A shared producer inherits its readers' minimum.
    private static bool NeedsCoverage(Group group) => ((group.Shown is null) ||
        (group.Priority == float.MaxValue) || group.ProductMinimum);
    private static bool OwesFrame(Group group) => (!group.Done && !group.Retired && !group.Fill &&
        (group.Leader is null) && (group.Joined is null) && (group.InView || group.ProductMinimum) &&
        (NeedsCoverage(group: group) || group.FirstDetail));

    // A split ticket belongs to the group the plan kept (Keeps requires the same
    // binding, materials and geometry or posed form). Its selection and saved poses
    // still apply. AdoptPlanned refreshes the snapshots at the new program's handles.
    // Defer while the tables catch up, just as a fresh take would wait for them.
    internal bool CanResume(SdfMeshBakeBatch batch, SdfProgram field, ulong glyphAtlas,
        out (int Handle, SdfSampledSnapshot Snapshot)[] sampled, out bool owed, out bool deferred) {
        sampled = batch.Sampled;
        owed = false;
        deferred = !TryEnterFrameGate(site: BakeGate.Take, scope: out var entered);
        if (deferred) { return false; }
        using (entered) {
            if (KernelIdentityPending) { return false; }
            if (batch.Tickets[0] is Group group) {
                if (group.Retired || (group.Identity != Identity.Value)) { return false; }
                deferred = (!field.SharesField(other: m_program) || (group.Geometry.ContainsGlyph && (glyphAtlas != field.GlyphAtlas)));
                if (deferred) { return false; }
                sampled = group.SampledSnapshots;
                owed = (OwesFrame(group: group) && !Dormant(group: group));
                return true;
            }
            // A diagnostic spans the field. A restart resets its entire generation.
            var slice = ((SliceTicket)batch.Tickets[0]);

            return (field.SharesField(other: m_program) && ReferenceEquals(objA: slice.Slice, objB: m_slice) && (slice.Generation == slice.Slice.Generation));
        }
    }

    // A refinement waiting for room is the pool's to admit (Refinement): the take never runs it.
    private bool TryTake(SdfProgram? field, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMeshBakeBatch? batch, TakeLimit limit, bool owedOnly, out long heldWork) =>
        TakeUnderGate(batch: out batch, field: field, heldWork: out heldWork, limit: limit, owedOnly: owedOnly);
    // The take under the bake's gate. However the take ends, what it promised of the readback window and did not grant is
    // promised no longer once it leaves, still under the gate (EndReadbackTake). A take that finds the gate held takes
    // nothing rather than wait behind a worker's hold: the pump that asked is offered the take again once that hold
    // ends (TryEnterFrameGate).
    private bool TakeUnderGate(SdfProgram? field, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMeshBakeBatch? batch, TakeLimit limit, bool owedOnly, out long heldWork) {
        batch = null;
        heldWork = 0L;
        if (!TryEnterFrameGate(site: BakeGate.Take, scope: out var entered)) { return false; }
        using var gate = entered;

        try {
            if ((field is null) || !ReferenceEquals(objA: field, objB: m_program) || KernelIdentityPending) { return false; }
            if (limit.Exact && !ProducersRested()) { return false; }
            RefreshReadbackRoom();
            // Work that finishes from here on offers the next take.
            Volatile.Write(location: ref m_offered, value: 0);

            var lattices = m_takenLattices;
            var tickets = m_takenTickets;

            lattices.Clear();
            tickets.Clear();
            m_takenPoses.Clear();
            m_takenKeys.Clear();
            m_takenSampled.Clear();
            var samples = 0;
            var work = 0L;
            var splitSampleWork = 0L;
            // The readback bytes the batch's lattices take, granted with the batch (SdfMeshPathBake.Readback).
            var readback = 0L;
            var from = DoneThrough();
            // The groups still baking are the ones from the done cursor on; their counts are kept as they change
            // (GroupTally), so a take walks no group for them. `awaiting` is the groups admitted whose first stage has not
            // reached the pool's queue: stages on their way. `waiting` counts the groups holding a lattice no dispatch has
            // taken, whether or not an owed take could take it.
            var pending = (from < m_groups.Count);

            // A slice's lattices come first, within the same batch, so a long bake never holds a diagnostic back; it owes
            // the frame no hole, so an owed take leaves it to the next.
            while (!owedOnly && (m_slice is { } slice) && (lattices.Count < SdfWorldPackage.MeshBakeBatch) && (splitSampleWork == 0L)) {
                if (slice.Take(instances: field.Instances.Count, ticket: out var lattice, worldSelector: SdfMeshBakeGroup.WorldSelector) is not { } next) { break; }
                var perSample = limit.PerSample(request: in next, instructions: ((next.Selector == SdfMeshBakeGroup.WorldSelector) ? field.WorldInstructionCount : field.ActiveInstanceInstructionCount));
                var nextWork = (perSample * next.Samples);

                if (!limit.Admits(used: work, work: nextWork, least: limit.LeastWindow(perSample: perSample, request: in next), held: out heldWork) || ((samples + next.Samples) > SdfWorldPackage.MeshBakeMaxSamples)) {
                    slice.Return(ticket: lattice);
                    break;
                }
                if (((readback + next.OutputBytes) > ReadbackRoom) || !PromiseReadback(taking: (readback + next.OutputBytes))) {
                    slice.Return(ticket: lattice);
                    break;
                }
                samples += next.Samples;
                work += nextWork;
                if (limit.Gpu && (nextWork > limit.Most)) { splitSampleWork = perSample; }
                readback += next.OutputBytes;
                lattices.Add(item: next);
                tickets.Add(item: new SliceTicket(Generation: slice.Generation, Lattice: lattice, Slice: slice));
                m_takenPoses.Add(item: (0, ReadOnlyMemory<Vector4>.Empty));
                m_takenKeys.Add(item: null);
                // A slice samples any instance, so it reads every field at the bake's set.
                for (var handle = 0; (handle < m_sampled.Count); handle++) { m_takenSampled[handle] = m_sampled[handle]; }
            }
            var (flying, working, admitted, awaiting, waiting) = (pending ? m_tally.Read() : default);

            if (pending) {
                if (m_parked.Count > 0) { ResumeParked(); }
                m_accounts.Takes++;
                m_accounts.WaitingGroups += waiting;
                m_accounts.FlyingGroups += flying;
                m_accounts.WorkingGroups += working;
            }
            var stop = 0;
            var admissionWaits = false;
            var leastDeferred = long.MaxValue;
            var queued = -1;
            var heap = m_takeHeap;
            // Set once a lattice of an admitted group in view or owed to the frame finds no readback room: the room the
            // answers in flight give back goes to the groups that finish, never to a group starting, so no lattice of a
            // group not admitted is taken after it.
            var startersWait = false;

            // A take that ended in a throw left its heap filled; nothing of it stands for this take.
            heap.Clear();
            if (waiting > 0) {
                if (admitted > 0) {
                    queued = QueuedStages();
                    admissionWaits = Backlogged(awaiting: awaiting, queued: queued);
                }
                m_tally.Offered(includeWanting: !admissionWaits, ready: m_offeredReady, wanting: m_offeredWanting);
                Rank(groups: m_offeredReady, heap: heap, owedOnly: owedOnly);
                Rank(groups: m_offeredWanting, heap: heap, owedOnly: owedOnly);
            }
            // The groups in the order TakeOrder gives: an admitted group's lattice finishes work the account admitted and
            // leads to the room it holds coming back, so it goes first within its view class, though never ahead of a
            // lattice the frame owes.
            while (heap.TryDequeue(element: out var group, priority: out var rank)) {
                var finisher = group.Admitted;

                if (startersWait && !finisher) { continue; }
                // A lattice split into windows is its batch's only one (SdfMeshBakeGpuWork.Sampling answers one lattice),
                // even where a later one would add nothing to its cost.
                if ((lattices.Count >= SdfWorldPackage.MeshBakeBatch) || (splitSampleWork != 0L)) { stop = 3; break; }

                var next = group.Next!.Value;

                // A batch reads one snapshot a handle: a group whose geometry hashed another waits for a later batch.
                if (!SamplesAlike(group: group)) { continue; }
                // A glyph samples the atlas its group's geometry hashed (SdfMeshGeometry.ContainsGlyph): on the device it
                // waits until the tables bind those pixels, or it would mesh the filler or another atlas and store that
                // under the key that names these.
                group.AtlasWaits = (limit.Gpu && group.Geometry.ContainsGlyph && (limit.GlyphAtlas != field!.GlyphAtlas));
                if (group.AtlasWaits) {
                    NoteAtlasWait(device: limit.GlyphAtlas, program: field!.GlyphAtlas);
                    continue;
                }

                // A lattice past the dispatch's remaining samples waits, and a smaller one behind it fills them: a
                // dispatch that stops at the first lattice too large for it leaves half its samples unused.
                if ((samples + next.Samples) > SdfWorldPackage.MeshBakeMaxSamples) {
                    stop = 2;
                    continue;
                }
                // Only sampled values consume the fixed readback budget. Saved poses follow the sample points
                // in a growable input table; charging them here strands a full 65-cubed lattice forever.
                var perSample = limit.PerSample(request: in next, instructions: group.FieldInstructions);
                var nextWork = (perSample * next.Samples);

                if (!limit.Admits(used: work, work: nextWork, least: limit.LeastWindow(perSample: perSample, request: in next), held: out var held)) {
                    heldWork = ((held == 0) ? heldWork : held);
                    stop = 1;
                    if ((work == 0) && !limit.CanSplit) { continue; }
                    break;
                }
                // A lattice whose answer the readback has no room left for, under ReadbackBytes or in the account, waits
                // until earlier answers end, and a smaller one behind it may fit; it is not admitted before then. Behind an
                // admitted group's lattice in view or owed that waits, only another admitted group's may fit
                // (startersWait).
                var answers = ((readback + next.OutputBytes) <= ReadbackRoom);

                if (!answers || !PromiseReadback(taking: (readback + next.OutputBytes))) {
                    if (answers && (m_readbackRefusedEpoch >= 0)) { AwaitWorkspace(group, ReadbackBytes, readback: true); }
                    startersWait |= (finisher && TakeOrder.Urgent(rank: rank));
                    stop = 4;
                    continue;
                }
                // A grid lattice (a coarse search's, or a final lattice before its first slab) is bounded once, on the pool,
                // before it is sampled: a final lattice before its group is admitted, so the admission prices and allocates
                // only the band its bounds leave (AdmissionPeakOf, FinalLattice.Allocate).
                if (next.Points.IsEmpty && next.Blocks.IsEmpty && ((next.Slab >= 0) ? (group.Final is { Bounded: false }) : !next.Bounded) && QueueBounds(group: group, next: in next)) { continue; }
                // A group starting its final lattice holds that lattice while its slabs are sampled, so the process
                // account admits what the lattice holds then (SampledPeakOf); its refinement reserves the rest once it
                // leaves the refinement queue (Refinement). The rest keep their small refining lattices. A first slab
                // returned unanswered keeps the admission it took.
                if ((next.Slab == 0) && !group.Admitted) {
                    if (admissionWaits) { continue; }
                    // A group admitted while the pool already holds the stages its workers drain in an admission's
                    // lead would only wait there holding its lattice: admission waits for the pool (Backlogged).
                    if (queued < 0) { queued = QueuedStages(); }
                    if ((admitted > 0) && Backlogged(awaiting: awaiting, queued: queued)) {
                        admissionWaits = true;
                        continue;
                    }

                    // The same owner holds this admission through storage. A miss says nothing about smaller groups.
                    var peak = checked((group.Memory.Bytes + AdmissionPeakOf(final: group.Final!)));

                    if (peak >= leastDeferred) { continue; }
                    if (!group.Memory.TryReserveWorkspace(peak: peak, windowBytes: SdfGpuWork.WorkspaceWindow)) {
                        leastDeferred = peak;
                        AwaitWorkspace(group, peak, readback: false);
                        if (!group.DeferredReported) {
                            SdfMeshBakeReport.Deferred(account: HostAccount, admitted: admitted, peak: peak, residency: Residency, selector: group.Selector);
                            group.DeferredReported = true;
                            group.DeferredAt = Stopwatch.GetTimestamp();
                            m_accounts.Deferrals++;
                        }
                        continue;
                    }
                    // A rung refused before holds the workspace peak it was refused from here on (ClaimFloorOf), so the
                    // room it resumed with stays its own while it samples and plans. The landing window prices only what
                    // the lattice itself holds; the claim is host room alone.
                    if ((ClaimFloorOf(group: group) is var claim and > 0L) && (claim > peak) && !group.Memory.TryReserve(peak: claim)) {
                        NarrowWork(group: group, peak: group.Memory.Bytes);
                        leastDeferred = peak;
                        AwaitWorkspace(group, claim, readback: false);
                        if (!group.DeferredReported) {
                            SdfMeshBakeReport.Deferred(account: HostAccount, admitted: admitted, peak: claim, residency: Residency, selector: group.Selector);
                            group.DeferredReported = true;
                            group.DeferredAt = Stopwatch.GetTimestamp();
                            m_accounts.Deferrals++;
                        }
                        continue;
                    }
                    // Price the admitted lattice until the mesh gives its actual size. Temporary
                    // crossing, contour and collapse tables never travel to the region.
                    group.Memory.SetWorkspacePayload(bytes: peak);
                    // The answers to its slabs land in storage the slot holds, made here, so the reader that decodes
                    // them allocates nothing (FinalLattice.Allocate, the one door that sizes it).
                    group.Final!.Allocate();
                    if (group.DeferredAt != 0L) {
                        m_accounts.AdmissionWaitTicks += (Stopwatch.GetTimestamp() - group.DeferredAt);
                        group.DeferredAt = 0L;
                    }
                    group.DeferredReported = false;
                    group.Admitted = true;
                    group.MarkAdmitted();
                    admitted++;
                    awaiting++;
                }

                var keys = SampleKeysOf(group: group);

                if (ProbeSamples(group: group, keys: keys, request: in next)) { continue; }
                group.InFlight = true;
                group.TakenSamples += next.Samples;
                samples += next.Samples;
                work += nextWork;
                if (limit.Gpu && (nextWork > limit.Most)) { splitSampleWork = perSample; }
                readback += next.OutputBytes;
                lattices.Add(item: next);
                tickets.Add(item: group);
                m_takenPoses.Add(item: (group.PoseFirst, group.PoseRows));
                m_takenKeys.Add(item: keys);
                foreach (var (handle, snapshot) in group.SampledSnapshots) { m_takenSampled[handle] = snapshot; }
            }
            // The heap holds no group between takes, so none outlives the list that held it.
            heap.Clear();
            if (pending) {
                if (lattices.Count == 0) { m_accounts.IdleTakes++; }
                switch (stop) {
                    case 1: m_accounts.StopTaps++; break;
                    case 2: m_accounts.StopSamples++; break;
                    case 3: m_accounts.StopBatch++; break;
                    case 4: m_accounts.StopReadback++; break;
                    default: m_accounts.StopDrained++; break;
                }
            }
            // A refused first slab can leave no submitted work to wake this residency. A take
            // confined to urgent rows cannot clear a refusal it did not revisit.
            if (!owedOnly || (leastDeferred != long.MaxValue)) {
                Volatile.Write(location: ref m_workspaceBlocked, value: ((leastDeferred != long.MaxValue) &&
                    (lattices.Count == 0) && (admitted == 0) && (working == 0) && (flying == 0)));
            }
            if (lattices.Count == 0) { return false; }
            if ((splitSampleWork != 0L) && (lattices.Count != 1)) {
                throw new InvalidOperationException(message: $"A batch whose lattice is split into windows holds that lattice alone, not {lattices.Count}.");
            }

            var sampled = new (int Handle, SdfSampledSnapshot Snapshot)[m_takenSampled.Count];
            var sampledAt = 0;

            foreach (var (handle, snapshot) in m_takenSampled) { sampled[sampledAt++] = (handle, snapshot); }
            batch = new SdfMeshBakeBatch(Lattices: [.. lattices], Tickets: [.. tickets]) {
                Bake = this,
                GpuWork = (limit.Gpu ? work : 0L),
                Keeps = [.. m_takenKeys],
                Poses = [.. m_takenPoses],
                Readback = readback,
                Sampled = sampled,
                SampledHandles = field.SampledFields.Count,
                SplitSampleWork = splitSampleWork,
            };
            m_accounts.Batches++;
            Library.Cache.Add(amount: batch.Lattices.Length, kind: SdfMeshCache.Dispatches);
            Library.Cache.Add(amount: batch.Samples, kind: SdfMeshCache.SamplesGranted);
            foreach (var ticket in batch.Tickets) {
                if (ticket is Group { Live: true }) { Library.Cache.Count(kind: SdfMeshCache.LiveDispatches); }
            }
            foreach (var lattice in batch.Lattices) {
                m_accounts.Dispatches++;
                m_accounts.Samples += lattice.Samples;
                m_accounts.Taps += lattice.Taps;
            }
            // Granted once the batch that gives the bytes back stands (Abandon, AnsweredSamples.Release).
            GrantReadback(bytes: readback);
            return true;
        } finally {
            EndReadbackTake();
        }
    }

    private readonly List<(int First, ReadOnlyMemory<Vector4> Rows)> m_takenPoses = [];
    private readonly List<SampleKeys?> m_takenKeys = [];
    // The snapshots the batch being taken samples, by handle.
    private readonly Dictionary<int, SdfSampledSnapshot> m_takenSampled = [];

    // Whether a group's snapshots agree with the batch being taken, handle by handle.
    private bool SamplesAlike(Group group) {
        foreach (var (handle, snapshot) in group.SampledSnapshots) {
            if (m_takenSampled.TryGetValue(key: handle, value: out var taken) && !ReferenceEquals(objA: taken, objB: snapshot)) { return false; }
        }
        return true;
    }

    // The order a take offers groups in. Invariant: a take offers its candidates in the order a sort of them by TakeOrder
    // would give, each at the class and rank it holds when the take reads it. A take reads only the groups the tally holds
    // as offering (GroupTally), the ready and, while admissions are open, the wanting, into one heap, so the cost of a
    // take is the groups holding a lattice, and a rank changing while Prioritize measures it needs no index kept in step.
    private readonly List<Group> m_offeredReady = [];
    private readonly List<Group> m_offeredWanting = [];
    private readonly PriorityQueue<Group, (int Class, float Priority, int Index)> m_takeHeap = new(comparer: new TakeOrder());

    // Puts the groups a take may take a lattice of into the heap by their classes and ranks. A group of a dormant form
    // (Dormant: a form its owner keeps resident ahead of a switch, which no row draws) owes the frame nothing it shows and
    // no view sees it, wherever its slots stand, so it ranks with the groups out of view that the frame does not owe and
    // an owed take passes it over: a body's resident forms bake in the background share behind everything the views
    // draw. Standing at the camera, it would otherwise lead every view's detail the frame does not owe.
    private void Rank(List<Group> groups, PriorityQueue<Group, (int Class, float Priority, int Index)> heap, bool owedOnly) {
        foreach (var group in groups) {
            var dormant = Dormant(group: group);
            var owed = (OwesFrame(group: group) && !dormant);

            if (Offers(group: group, owedOnly: owedOnly) && (!owedOnly || owed)) { heap.Enqueue(element: group, priority: (TakeOrder.ClassOf(group: group, owed: owed, seen: (group.InView && !dormant)), RankOf(group: group), group.Index)); }
        }
    }

    // Coverage, including work for another residency, leads every refinement.
    // Within each class complete a lattice already holding workspace first.
    private readonly struct TakeOrder : IComparer<(int Class, float Priority, int Index)> {
        private const int Covered = 8;
        private const int OutOfView = 4;
        private const int NotOwed = 2;
        private const int NotAdmitted = 1;

        public static int ClassOf(Group group, bool owed, bool seen) =>
            (((((owed && NeedsCoverage(group: group)) ? 0 : Covered) + (seen ? 0 : OutOfView)) +
            (owed ? 0 : NotOwed)) + (group.Admitted ? 0 : NotAdmitted));
        // Whether a group of the class is in view or owed to the frame.
        public static bool Urgent((int Class, float Priority, int Index) rank) => ((rank.Class & (OutOfView | NotOwed)) != (OutOfView | NotOwed));
        public int Compare((int Class, float Priority, int Index) x, (int Class, float Priority, int Index) y) =>
            ((x.Class.CompareTo(value: y.Class) is var order and not 0) ? order : ByRank.Compare(x: (x.Priority, x.Index), y: (y.Priority, y.Index)));
    }

    // Whether a take may take a lattice of a group: one it owes, with none in flight or being worked, and, for an owed
    // take, owed to the frame.
    private static bool Offers(Group group, bool owedOnly) =>
        !(group.Done || group.InFlight || group.Contouring || (group.Next is null) || (owedOnly && !OwesFrame(group: group)));
    // A group's rank among a take's candidates: every group in view (Group.InView) ahead of every group out of it, each
    // side by its priority. A priority is never negative, so an out-of-view group's rank is taken into [-1, 0) with its
    // order kept.
    private static float RankOf(Group group) => (group.InView ? group.Priority : (-1f / (1f + group.Priority)));

    // Higher priority first, then the plan's order.
    private static readonly SdfMeshPriorityOrder ByRank = new();

    /// <summary>Returns a taken batch's lattices still unanswered to their groups, as when its dispatch never completed or
    /// its answer stopped part way; each group dispatches its lattice again. Their samples count as discarded when the GPU
    /// sampled them, and as returned otherwise. A lattice already answered or returned stays as it is.</summary>
    /// <param name="batch">The batch <see cref="TryTake(SdfProgram?, out SdfMeshBakeBatch?, long)"/> took, or <see langword="null"/>.</param>
    /// <param name="sampled">Whether the batch's dispatch completed, so its samples were taken and are dropped.</param>
    public void Abandon(SdfMeshBakeBatch? batch, bool sampled = false) {
        if (batch is null) { return; }
        // A batch abandoned before its samples were copied gives back the readback bytes its take granted it; a copy
        // already made gives them back itself when it is freed.
        ReleaseReadback(bytes: batch.TakeReadback());

        var returned = false;

        for (var index = 0; (index < batch.Tickets.Length); index++) { returned |= MoveTicket(batch: batch, index: index, to: SdfMeshBakeTicket.Returned, sampled: sampled); }
        // A returned lattice is offered again, which a background service resting since it was taken learns only here.
        if (returned) { Offer(); }
    }
    /// <summary>Answers a dispatched batch with the samples its readback copied, each lattice its own slice: each group's
    /// lattice is decoded on the calling thread and answered on the bake's workers. A lattice answered or returned already
    /// takes nothing; a decode failure returns its request, and <see cref="Abandon"/> returns every untaken answer after
    /// it.</summary>
    /// <param name="batch">The batch <see cref="TryTake(SdfProgram?, out SdfMeshBakeBatch?, long)"/> took.</param>
    /// <param name="samples">The output planes of each lattice, back to back, which the bake copies into the readback
    /// storage its take granted the batch before it answers any lattice.</param>
    /// <exception cref="ArgumentNullException"><paramref name="batch"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="samples"/> is shorter than the batch's output.</exception>
    public void Complete(SdfMeshBakeBatch batch, ReadOnlySpan<byte> samples) {
        var copy = CopySamples(batch: batch, fill: static (destination, source) => source.CopyTo(destination: destination), length: samples.Length, state: samples);

        try {
            Complete(batch: batch, samples: copy);
        } finally {
            copy.Release();
        }
    }

    // Answers a batch from its samples' copy (CopySamples), as the public Complete describes: each group's answer reads
    // its lattice's slice of the copy in place and holds a reference to the copy until the answer ends.
    internal void Complete(SdfMeshBakeBatch batch, AnsweredSamples samples) {
        ArgumentNullException.ThrowIfNull(argument: batch);
        _ = CompleteFrom(batch: batch, first: 0, samples: samples, started: 0L);
    }
    // Answers a batch's lattices from `first` on, as Complete does, until every one is answered or, where `started` is a
    // unit's start (a Stopwatch timestamp; zero for no bound), the unit has held its worker for the pool's bound
    // (JobPool.UnitBound) after a lattice: the resume point between lattices of a readback's job, since a lattice's
    // decode copies a slab into its final lattice. Answers the lattice to go on from, the batch's lattice count once every
    // one is answered.
    internal int CompleteFrom(SdfMeshBakeBatch batch, AnsweredSamples samples, int first, long started) {
        ArgumentNullException.ThrowIfNull(argument: batch);

        var offset = 0;

        for (var index = 0; (index < first); index++) { offset += batch.Lattices[index].OutputBytes; }
        for (var index = first; (index < batch.Lattices.Length); index++) {
            if ((index > first) && (started != 0L) && (Stopwatch.GetElapsedTime(startingTimestamp: started) >= JobPool.UnitBound)) { return index; }

            var lattice = batch.Lattices[index];
            var bytes = lattice.OutputBytes;
            var at = offset;

            offset += bytes;
            // A copy that stops short of this lattice's slice answers it nothing: the reader refuses it here, on its own
            // thread, before the lattice's ticket moves, as a decode that runs out of samples does, so the lattices before
            // it stand answered and Abandon returns this one and every one after it. Past here every answer reads its slice
            // in place, off this thread (a group's answer job, a slice's publication), where a short copy would fail its
            // group or vanish instead of returning the lattice.
            ArgumentOutOfRangeException.ThrowIfGreaterThan(other: samples.Span.Length, paramName: nameof(samples), value: offset);
            // A group's lattice is answered off the caller's thread ahead of every other queued stage, reading its slice
            // of the copy in place; the group stays in flight until then, so the bake takes no lattice of it before its
            // answer lands. The queued job holds the copy until its answer ends and runs even for a retired group, and
            // one the pool discards unrun lets it go, so the copy is always let go.
            // Invariant: a dispatched request and the group workspace its points lie in (a final lattice's point
            // buffer, the group's crease and material points) belong to whoever holds its ticket: the take until
            // dispatch, this reader while the ticket is Decoding, and the group's answer job once it is Answered. That
            // job runs the group's next stage, which rewrites or frees those points (ChooseSurface, Contour), so the
            // reader reads the request and the group only inside Receive, before the ticket moves on; what the reader
            // needs of the group beyond that the take fixed in the batch (Poses, Keeps).
            if (batch.Tickets[index] is Group group) {
                // The reader claims the ticket (Taken to Decoding) before it holds the group's work, and hands a retired
                // group's lattice back as returned, its samples discarded.
                if (!TryMoveTicket(batch: batch, from: SdfMeshBakeTicket.Taken, index: index, to: SdfMeshBakeTicket.Decoding)) { continue; }
                if (!group.QueueWork()) {
                    _ = MoveTicket(batch, index, SdfMeshBakeTicket.Returned, from: SdfMeshBakeTicket.Decoding, sampled: true);
                    continue;
                }
                Answer answer;

                try {
                    answer = Receive(keys: batch.Keeps[index], request: in lattice, samples: samples, offset: at);
                } catch {
                    // No next lattice is published until AnswerGroup. Return the claimed request for retry.
                    _ = MoveTicket(batch, index, SdfMeshBakeTicket.Returned, from: SdfMeshBakeTicket.Decoding, sampled: true);
                    group.EndWork();
                    throw;
                }
                _ = TryMoveTicket(batch: batch, from: SdfMeshBakeTicket.Decoding, index: index, to: SdfMeshBakeTicket.Answered);
                EnqueueStage(dropped: answer.Dispose, group: group, urgent: true, work: () => {
                    using (answer) { AnswerGroup(answer: answer, group: group, request: in lattice); }
                });
                continue;
            }
            Complete(at: at, batch: batch, index: index, request: in lattice, samples: samples);
        }
        // A slice's answer readies its next lattice with no stage queued for it.
        Offer();
        return batch.Lattices.Length;
    }

    // The one transition of a batch's ticket out of a state, which the reader (Decoding, Answered), the take and its
    // abandonment (Returned) each pass: one compare-and-exchange, so exactly one of them moves a ticket out of a state,
    // whichever thread makes it and with no lock. False when the ticket had left `from` already.
    private static bool TryMoveTicket(SdfMeshBakeBatch batch, int index, SdfMeshBakeTicket from, SdfMeshBakeTicket to) =>
        (Interlocked.CompareExchange(comparand: from, location1: ref batch.States[index], value: to) == from);
    // A ticket's transition (TryMoveTicket) and, for Returned, the lattice handed back to be taken again: the group out of
    // flight or the slice's lattice offered again, and its samples counted discarded when the GPU took them (`sampled`),
    // GPU work spent for nothing, or returned when it never did. That hand-back is the bake's state: under the gate at once,
    // and off it (a reader on a worker, a job the pool discards) through the gate's holder (Publish). False when the
    // ticket had left `from` already.
    private bool MoveTicket(SdfMeshBakeBatch batch, int index, SdfMeshBakeTicket to, SdfMeshBakeTicket from = SdfMeshBakeTicket.Taken, bool sampled = false) {
        if (!TryMoveTicket(batch: batch, from: from, index: index, to: to)) { return false; }
        if (to != SdfMeshBakeTicket.Returned) { return true; }
        if (m_gate.IsHeldByCurrentThread) {
            HandBack(batch: batch, index: index, sampled: sampled);
        } else {
            Publish(apply: () => HandBack(batch: batch, index: index, sampled: sampled), site: BakeGate.Ticket);
        }
        return true;
    }
    // Under the gate: hands a returned lattice back to its group or slice (MoveTicket).
    private void HandBack(SdfMeshBakeBatch batch, int index, bool sampled) {
        if (batch.Tickets[index] is Group group) { group.InFlight = false; }
        if ((batch.Tickets[index] is SliceTicket ticket) && ReferenceEquals(objA: ticket.Slice, objB: m_slice) && (ticket.Generation == ticket.Slice.Generation)) {
            ticket.Slice.Return(ticket: ticket.Lattice);
        }
        if (sampled) { m_accounts.Discarded += batch.Lattices[index].Samples; } else { m_accounts.Returned += batch.Lattices[index].Samples; }
    }
    // Answers a field slice's lattice from its slice of the answered samples (at `at`): the ticket moves on the reader, and
    // the slice, the bake's state, takes the answer under the gate (Publish), holding a reference to the samples until it
    // does. A slice whose last lattice that answers completes on the pool, off the gate (SliceCompletion).
    private void Complete(SdfMeshBakeBatch batch, int index, in SdfMeshBakeRequest request, AnsweredSamples samples, int at) {
        if ((batch.Tickets[index] is not SliceTicket sliced) || !TryMoveTicket(batch: batch, from: SdfMeshBakeTicket.Taken, index: index, to: SdfMeshBakeTicket.Answered)) { return; }

        var held = samples.Share();
        var bytes = request.OutputBytes;

        Publish(site: BakeGate.Slice, apply: () => {
            try {
                // A slice a new program restarted, or one already finished, takes no answer from an earlier dispatch.
                if (!ReferenceEquals(objA: sliced.Slice, objB: m_slice) || (sliced.Slice.Generation != sliced.Generation)) { return; }
                if (!sliced.Slice.Answer(samples: held.Span.Slice(length: bytes, start: at), ticket: sliced.Lattice)) { return; }
                m_slice = null;
                SubmitJob(job: new SliceCompletion(slice: sliced.Slice));
            } finally {
                held.Release();
            }
        });
    }

    // A field slice whose last lattice answered, completing on the pool (SdfFieldSlice.Complete: its action writes what it
    // sampled), off the gate whose holder took the answer. One unit; a slice the pool discards completes nothing.
    [Puck.Abstractions.CodeIdentityBoundary]
    private sealed class SliceCompletion(SdfFieldSlice slice) : BakeJob(kind: BakeJob.Kind.Answer) {
        protected override JobStep Run(JobUnit unit) {
            slice.Complete();
            return JobStep.Done;
        }
        protected override void Drop() { }
    }

    // One lattice's answer, read in place from its slice of the answered samples (AnsweredSamples), whose reference it
    // holds until its group's answer job disposes it: each sample's value and material, or its value and gradient, or a
    // surface row's value and search answer (Gradients holds the words past the values either way), or, for a points
    // lattice without gradients, the slot that won at the point. A final lattice's slab answers nothing here: the reader
    // copied it into the lattice (Decode).
    internal sealed class Answer(AnsweredSamples samples, int offset, in SdfMeshBakeRequest request) : IDisposable {
        private readonly AnsweredSamples m_samples = samples.Share();
        private readonly int m_offset = offset;
        private readonly int m_length = request.OutputBytes;
        private readonly int m_count = request.Samples;
        private readonly bool m_slab = (request.Slab >= 0);
        private readonly bool m_materialOnly = request.MaterialOnly;
        private readonly bool m_withMaterial = request.WithMaterial;
        private readonly bool m_withGradient = request.WithGradient;

        public ReadOnlySpan<float> Gradients => ((!m_slab && !m_materialOnly && m_withGradient) ? MemoryMarshal.Cast<int, float>(span: Words[m_count..]) : default);
        public ReadOnlySpan<int> Materials => (m_slab ? default : (m_materialOnly ? Words : (m_withMaterial ? Words[m_count..] : default)));
        public ReadOnlySpan<float> Values => ((m_slab || m_materialOnly) ? default : MemoryMarshal.Cast<int, float>(span: Words[..m_count]));
        public ReadOnlySpan<int> Words => MemoryMarshal.Cast<byte, int>(span: m_samples.Span.Slice(length: m_length, start: m_offset));

        public Answer Share() {
            _ = m_samples.Share();
            return this;
        }
        public void Dispose() => m_samples.Release();
    }

    // Everything a reader does with a group's lattice while its ticket is Decoding (Complete's invariant): decodes its
    // samples and keeps them under the keys its take recorded, whose key reads the request's points.
    private static Answer Receive(SampleKeys? keys, in SdfMeshBakeRequest request, AnsweredSamples samples, int offset) {
        var answer = new Answer(offset: offset, request: in request, samples: samples);

        try {
            if (keys is not null) { KeepSamples(keys: keys, request: in request, samples: samples.Span.Slice(length: request.OutputBytes, start: offset)); }
            return answer;
        } catch {
            answer.Dispose();
            throw;
        }
    }
    // The ticket (or checkpoint worker) owns this group's slab until AnswerGroup publishes its successor. A slab is copied
    // into the group's final lattice, which its admission covers; every other answer reads the samples in place.
    // The readback ticket owns the bytes until the last slice consumes them. Cancellation before the first
    // MoveNext has no iterator finally to run, so explicitly return that one outstanding share on a drop.
    private static void Consume(Answer answer, IEnumerable<bool> steps, Action complete) {
        var started = false;
        var reading = new SdfLatticeSteps(Read());

        _ = answer.Share();
        Advance(work: reading, then: complete, dropped: () => {
            reading.Dispose();
            if (!started) { answer.Dispose(); }
        });

        IEnumerable<bool> Read() {
            started = true;
            using (answer) {
                foreach (var _ in steps) { yield return false; }
            }
        }
    }
    private static IEnumerable<bool> DecodeSlab(FinalLattice final, SdfMeshBakeRequest request, Answer answer) {
        var stored = final.Samples!;

        if (!request.Blocks.IsEmpty) {
            var blocks = request.BlockFill!;
            var first = (request.Slab / BoundBlock);
            var end = Math.Min(val1: blocks.Count.Z, val2: ((((request.Slab + request.SlabPlanes) + BoundBlock) - 1) / BoundBlock));

            foreach (var _ in blocks.Expand(answer: answer, end: end, first: first, request: request, samples: stored)) { yield return false; }
            yield break;
        }
        var count = request.Samples;

        var (dx, dy, dz) = request.Dims;
        var at = 0;

        for (var z = request.Slab; (z < (request.Slab + dz)); z++) {
            for (var y = 0; (y < dy); y++, at += dx) {
                if ((y & 15) == 15) { yield return false; }
                var words = answer.Words;

                stored.WriteRow(materials: words.Slice(length: dx, start: (count + at)), values: MemoryMarshal.Cast<int, float>(span: words.Slice(length: dx, start: at)), x: 0, y: y, z: z);
            }
        }
    }
    private void AnswerGroup(Group group, in SdfMeshBakeRequest request, Answer answer) {
        var answered = SdfMeshBakeReport.StageStart.Now();
        var materials = answer.Materials;

        if (!request.Points.IsEmpty) {
            if (group.Final is { } final) {
                AnswerFinal(group: group, final: final, samples: request.Samples, answer: answer);
            } else if (group.Creases is not null) {
                AnswerCreases(group: group, samples: request.Samples, answer: answer);
            } else if (group.CutBuild?.FanProbes is { Complete: false } probes) {
                AnswerFans(group: group, probes: probes, samples: request.Samples, answer: answer);
            } else {
                AnswerPoints(group: group, materials: materials, request: in request);
            }
        } else if (request.Slab >= 0) {
            var slab = request;

            Consume(answer: answer, steps: DecodeSlab(final: group.Final!, request: slab, answer: answer), complete: () => AnswerSlab(group: group, request: in slab));
        } else if (!request.Blocks.IsEmpty) {
            Consume(answer: answer, steps: RefineBlocks(answer: answer, group: group, request: request), complete: static () => { });
        } else {
            Consume(answer: answer, steps: Refine(group, request, answer, request.Samples), complete: static () => { });
        }
        Account(since: answered, stage: BakeStage.Answer);
    }

    /// <summary>Describes where the bake's work and waits go while it runs, as its done line counts them: its display
    /// weight, its groups admitted, on their way, in flight, on the workers and holding a lattice, its jobs on the pool
    /// (the stages queued every bake's, its jobs unsettled, the units they ran and those past the pool's unit bound with
    /// the longest, and the pool's background workers busy) and the refinements waiting for room, then its stages' thread
    /// seconds, what ended each take, the host account's refusals with the groups deferred and admitted past the room and
    /// the time the deferred groups waited for room, the kernels' GPU time and the bounds' walks and instructions.</summary>
    /// <returns>One line, beginning <c>bake-work</c>.</returns>
    public string DescribeWork() {
        var (flying, working, admitted, awaiting, offering) = m_tally.Read();

        return $"bake-work weight={Weight:0.000} admitted={admitted} awaiting={awaiting} flying={flying} working={working} offering={offering} {DescribeJobs()} refinements=[waiting:{Refinement.Waiting},refining:{Refinement.Refining}]{m_accounts.Describe(dispatches: null)}";
    }
    /// <summary>Describes the bake: its groups, the work it dispatched, and its meshes' triangles, vertices and bytes,
    /// with the wall time from its start to its last mesh.</summary>
    /// <returns>One line.</returns>
    public string Describe() {
        using (EnterGate(site: BakeGate.Read)) {
            var meshes = 0;
            var triangles = 0L;
            var vertices = 0L;
            var bytes = 0L;

            foreach (var group in m_groups) {
                if (group.Mesh is not { } mesh) { continue; }
                meshes++;
                triangles += mesh.TriangleCount;
                vertices += mesh.VertexCount;
                bytes += ((((((long)mesh.VertexCount) * (mesh.HasNormals ? 2 : 1)) * 3) * sizeof(float))
                    + (((3L * mesh.TriangleCount) + (mesh.HasTriangleMaterials ? mesh.TriangleCount : 0)) * sizeof(uint)));
            }

            var wall = m_tally.Wall();

            return $"[sdf.mesh-bake] residency={Residency} groups={m_groups.Count} meshes={meshes} pending={m_groups.Count(predicate: static group => !group.Done)} dispatches={m_accounts.Dispatches} samples-dispatched={m_accounts.Samples} field-rows={Interlocked.Read(location: ref m_accounts.FieldRows)} windows={Interlocked.Read(location: ref m_accounts.Windows)}/{Interlocked.Read(location: ref m_accounts.WindowSamples)}/masks-reused:{Interlocked.Read(location: ref m_accounts.MasksReused)} dispatch-gpu={(Interlocked.Read(location: ref m_accounts.GpuMicroseconds) / 1e6):0.000}s loads-declined={m_accounts.LoadsDeclined} reloads-held={m_reloads.Count} discarded={m_accounts.Discarded} returned={m_accounts.Returned} taps-dispatched={m_accounts.Taps} refined={m_accounts.RefinedCells} edges={m_accounts.CutEdges} softened={m_accounts.Softened} merged={m_accounts.Merged} loaded={m_accounts.Loaded} skinned={m_groups.Count(predicate: static group => (group.Mesh is { VertexMembers.IsEmpty: false }))} triangles={triangles} vertices={vertices} bytes={bytes} seconds={wall.Seconds:0.000} {wall} {m_accounts.DescribeCheckpoints()}";
        }
    }

    // Publish the identity and all decisions derived under it together. A worker finishing across a reload can only
    // write into its old generation. Even a reload back to the same value cannot publish an intervening plan.
    private sealed class BakeGeneration(SdfMeshBakeIdentity identity) {
        public SdfMeshBakeIdentity Identity { get; } = identity;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<UInt128, (SdfMeshGeometry Key, uint Rungs)> Rungs = new();
        public readonly Dictionary<SdfMeshGeometry, Ladder> Ladders = [];

        public (SdfProgram Program, SdfProgram? From, float FarDistance, DynamicTransform[] Transforms, List<Group> Groups)? Prepared;
    }

    /// <summary>Takes what a plan of a program a build is about to make reads of the bake, so the build plans the program's
    /// groups (<see cref="SdfMeshBakeGroup.Plan{T}"/>) as soon as it finishes it, without the bake's gate: the observation
    /// a frame source hands its build (<see cref="ISdfFrameSource.ObserveBuilds"/>). The thread that starts the build (the
    /// frame's, or its pack lane, which prepare the bake) calls it under no lock of the bake's, and it takes the gate once,
    /// to snapshot the generation the bake plans for, the program it holds (claimed until the plan ends) and each group by
    /// its place with what it stands at. The build's last step (<see cref="ISdfBuildObservation.Built"/>: a unit of the
    /// composition's build job on the pool, or an offline capture's own thread) plans from that snapshot at the dynamic
    /// transforms the program was emitted under, takes from the library the meshes it holds of their geometry,
    /// renumbering any whose materials moved, and publishes the plan (<see cref="Publish"/>), which the gate's next holder
    /// installs, so the frame that first draws the program restarts the bake without planning it or renumbering its
    /// meshes. That restart plans again at its own transforms only the groups it cannot keep from the program before
    /// whose box or geometry read a transform (<see cref="SdfMeshBakeGroup.Refresh{T}"/>). Where the build's delta names
    /// what the program changes from the one the bake held (<see cref="SdfProgramDelta.TryChangesFrom"/>), only the groups
    /// those changes reach are planned, so a build costs what it changed. The plan holds for the first restart of that
    /// program at that far distance from that held program; any other restart plans for itself.</summary>
    /// <param name="farDistance">The far distance of the frames the program is emitted for.</param>
    /// <returns>The observation, which the build runs once with the program it finished, or lets go of unrun.</returns>
    public ISdfBuildObservation PlanAhead(float farDistance) {
        using (EnterFrameGate(site: BakeGate.Read)) {
            return new PlanAheadSnapshot(bake: this, farDistance: farDistance);
        }
    }

    // Plans a program a build finished from what PlanAhead took of the bake, on the build's thread, without the gate, and
    // publishes the plan to the gate's next holder (Publish). What the groups the bake held stand at are values the frame's
    // thread left them: a group whose shape none of them draws arrives and plans its floor first, as the restart that
    // adopts this plan decides from the same groups. A change set from the held program reads only the groups it reaches,
    // and the instances their plan visits.
    private void PlanFrom(PlanAheadSnapshot snapshot, SdfProgram program, IReadOnlyList<DynamicTransform> transforms, SdfProgramDelta? delta) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: transforms);

        var planned = Stopwatch.GetTimestamp();
        var generation = snapshot.Generation;
        var farDistance = snapshot.FarDistance;
        HeldTiers held;
        SdfProgram? from = null;
        List<int>? instances = null;
        var world = false;

        if (snapshot.OfPlan && (ChangesFrom(delta: delta, held: snapshot.Held, program: program) is { } changes)) {
            from = snapshot.Held;
            var reached = Reached(changes: changes, from: from!, groups: snapshot, slots: out var slots, to: program);

            instances = ChangedInstances(changes: changes, groups: snapshot, slots: slots, to: program);
            world = changes.World;
            held = snapshot.HeldTiersAt(places: reached);
        } else {
            held = snapshot.HeldTiersAt(places: null);
        }

        var tier = KeepingHeldTiers(demanded: Tiers(generation, arrives: held.PlansFloor, copies: false, transforms: transforms), held: held);
        var groups = ((instances is null)
            ? SdfMeshBakeGroup.Plan(
                create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
                farDistance: farDistance,
                program: program,
                tier: tier,
                transforms: transforms
            )
            : SdfMeshBakeGroup.PlanInstances(
                create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
                farDistance: farDistance,
                instances: instances,
                program: program,
                sampled: program.Sampled,
                tier: tier,
                transforms: transforms,
                world: world
            ));

        var identity = generation.Identity.Value;
        var posed = new DynamicTransform[transforms.Count];

        for (var index = 0; (index < posed.Length); index++) {
            posed[index] = transforms[index];
        }

        // What Place takes on the frame's thread is taken here first, so the copy a take renumbers for the plan's materials
        // is already held: a geometry's mesh, or for a dynamic group, whose poses the frame that adopts the plan has
        // moved past, its form's.
        foreach (var group in groups) {
            if (TakeFor(copies: true, form: false, group: group, identity: identity, mesh: out var warmed, numbering: out _, renumbers: out _) ||
                (group.Dynamic && TakeFor(copies: true, form: true, group: group, identity: identity, mesh: out warmed, numbering: out _, renumbers: out _))) {
                warmed.Release();
            }
        }

        var spent = Stopwatch.GetElapsedTime(startingTimestamp: planned).TotalMilliseconds;

        // The plan is the gate's next holder's to install: a plan for a generation the bake has since left is dropped.
        Publish(site: BakeGate.Read, apply: () => {
            if (generation != m_generation) { return; }
            generation.Prepared = (program, from, farDistance, posed, groups);
            m_planMilliseconds = spent;
        });
    }
    // The mesh the library holds for a group, of its geometry or (`form`) of its form, and the numbering its triangles
    // carry: the group's own, or one that shifts onto it, which the group draws at the offset. A mesh held only under ids
    // that do not shift onto the group's is copied renumbered, arrays as large as the mesh: a worker's take makes the
    // copy (`copies`), and a take under the gate the frame takes answers `renumbers` instead and leaves the copy to a
    // worker (ScheduleFollowed). The one take Place, the tier decisions and PlanAhead share, so the plan a build makes
    // ahead has copied what the frame that places it would otherwise wait a worker for.
    private bool TakeFor(Group group, UInt128 identity, bool form, bool copies, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh, out SdfMeshNumbering numbering, out bool renumbers) {
        var wanted = new SdfMeshNumbering(Order: group.MaterialOrder, Closed: group.Geometry.MaterialsClosed);

        if (form
            ? Library.TryTakeFormCarried(carried: out numbering, form: group.Form, identity: identity, mesh: out mesh, renumbers: out renumbers, wanted: wanted)
            : Library.TryTakeCarried(carried: out numbering, geometry: group.Sealed, identity: identity, mesh: out mesh, renumbers: out renumbers, wanted: wanted)) {
            return true;
        }
        if (!renumbers || !copies) { return false; }
        renumbers = false;
        return (form
            ? Library.TryTakeForm(form: group.Form, identity: identity, materials: group.MaterialOrder, mesh: out mesh)
            : Library.TryTake(geometry: group.Sealed, identity: identity, materials: group.MaterialOrder, mesh: out mesh));
    }
    // Whether every row a group's plan read stands as the plan read it. A slot keeps its row while its owner stands
    // (SdfSlotSeats), so rows past those the group reads, and the table's length, name nothing the plan depends on: a
    // table laid again for other owners keeps the plan.
    private static bool PosesHeld(SdfMeshBakeGroup group, ReadOnlySpan<DynamicTransform> planned, IReadOnlyList<DynamicTransform> current) {
        var rows = Math.Min(val1: planned.Length, val2: current.Count);

        if (group.Dynamic && (group.Slot >= 0) && ((group.Slot >= rows) || (planned[group.Slot] != current[group.Slot]))) {
            return false;
        }
        var (first, last) = group.Geometry.PoseSlots;
        if (first < 0) { return true; }
        if (last >= rows) { return false; }
        for (var slot = first; (slot <= last); slot++) {
            if (planned[slot] != current[slot]) { return false; }
        }
        return true;
    }
    // Puts a group at an index of the list, under the gate: with Restart's clear, the list's one writer, so it moves the
    // product revision the dresser stands its group walk on (SdfMeshDresser).
    //
    // Invariant: a reader's newest plan (Group.Successor) and its liveness (Group.Live) belong to its place in the list,
    // not to the group that held the place when Revisit planned it. A tier's replacement taking the place, the group it
    // replaced taking it back (GiveBack) and an evicted floor all pass here, so each carries the successor and the
    // liveness of the group it displaces, and m_successors counts only successors Promote can reach.
    private void Replace(int index, Group group) {
        var displaced = m_groups[index];

        m_allResident = false;
        m_floorRevision++;
        group.Owner = this;
        PlaceField(group: group);
        if (!ReferenceEquals(objA: displaced, objB: group)) {
            group.InheritLive(from: displaced);
            if (displaced.Successor is { } successor) {
                displaced.Successor = null;
                // The displaced group's successor holds the newest inputs; one the incoming group held is older.
                if (group.Successor is not null) { m_successors--; }
                group.Successor = successor;
            }
        }
        // A group planned in a listed group's place ranks as that group last did, until a sweep measures it.
        if (!ReferenceEquals(objA: displaced, objB: group) && displaced.Listed) {
            if ((group.Shape == displaced.Shape) && (group.Generation == displaced.Generation)) {
                group.ViewTier = displaced.ViewTier;
            }
            group.Priority = displaced.Priority;
            group.InView = displaced.InView;
        }
        m_groups.Set(group: group, index: index);
        // A group set into a place may draw another tier than the one it demands: the tier decisions read it.
        Attend(group: group);
        Touch(group: group);
        if (!ReferenceEquals(objA: displaced, objB: group)) {
            Touch(group: displaced);
            CountHoles(group: displaced, listed: false);
        }
        CountHoles(group: group, listed: true);
        m_doneThrough = Math.Min(val1: m_doneThrough, val2: index);
        m_stillThrough = Math.Min(val1: m_stillThrough, val2: index);
    }
    // Adopts a new program: one group per dynamic slot and per run of static instances baked together (one rigid copy),
    // each starting at the coarse lattice over its bounding box, the meshes of the groups it replaces drawing until each
    // new mesh lands. Given the change set that leads from the program the bake holds (ChangesFrom), it plans and places
    // only the groups the change set reaches (Reached), in their places, and every other group stands as it is, with its
    // bake, rungs, rank and draws, at no cost of its own; without one, every group is planned and placed: the whole
    // restart is the change set that reaches every place. A frame of the same program whose frame inputs moved plans
    // their readers again instead (Revisit).
    //
    // Invariant: a group the change set does not reach reads nothing that differs between the two programs. Its instances'
    // instructions, materials, slots, bounds and step scales, and the instructions no instance owns, are the same at the
    // same ordinals (SdfProgramChanges); its static run never crosses a segment, since bake unions are relocated per
    // segment; its object key's head lies in its own segment (SdfMeshObjectKeys.HeadOf); and the sampled handles, glyph
    // inputs and program step scale it reads are the ones Localizes requires to stand. The step scales are those the two
    // programs computed, compared where the change set is made. Enforced by SdfProgramChanges.Between, the one place a
    // change set is made, and ChangesFrom, the one door by which one reaches the bake. Where it stops: a shape naming a
    // material of another segment's seat, which nothing refuses, keeps the glass and shadow flags its plan read.
    private void Restart(SdfFrame frame, SdfProgramChanges? changes) {
        var restarted = Stopwatch.GetTimestamp();
        var generation = m_generation;
        var identity = generation.Identity;

        if (m_plan != generation) { m_landedRungs.Clear(); }
        m_plan = generation;
        var program = frame.Program;
        var from = m_program;
        var sampled = frame.Sampled.Baked;
        // The places the program may change, ascending: every place, or those the change set reaches, and the slots whose
        // groups it reaches.
        List<int>? reached = null;
        HashSet<int>? slots = null;

        if (changes is not null) {
            reached = Reached(changes: changes, from: from!, groups: m_groups, slots: out var reachedSlots, to: program);
            slots = reachedSlots;
        }

        var previous = new Predecessors(groups: ((reached is null) ? [.. m_groups] : reached.ConvertAll(converter: index => m_groups[index])));

        var (plan, preparedTransforms) = (((generation.Prepared is { } prepared) && ReferenceEquals(objA: prepared.Program, objB: program) && ReferenceEquals(objA: prepared.From, objB: ((reached is null) ? null : from)) && (prepared.FarDistance == frame.PlanDistance))
            ? (prepared.Groups, prepared.Transforms)
            : (null, null));
        var planWhole = ((plan is null) && (reached is null));
        // The first details the places' groups owed before they leave them: groups outside the places keep theirs.
        var owedBefore = previous.All.Count(predicate: static old => old.FirstDetailOwed);

        m_allResident = false;
        Adopt(program: program);
        // The frame's sampled set is taken before anything is planned or placed, so the places' groups and the rungs they
        // ask for read it (Resample); a restart that keeps the rest visits the readers it keeps at the end, as any frame
        // that keeps groups does (Revisit).
        var resampled = Resample(sampled: sampled);
        // A slice samples one program and set: a new one takes every lattice again.
        m_slice?.Reset();
        // Read before the rungs being filled stand down below: such a rung stands at its group's own tier.
        var held = new HeldTiers(generation, groups: previous.All);

        // A successor waits on a group of the previous program; this program's plan is made at the frame's set already.
        foreach (var old in previous.All) {
            DropSuccessor(group: old);
            old.LeaveLadder();
        }

        // A new program takes the plan a build already made off the frame's thread (PlanAhead), with each group this restart
        // cannot keep that read the transforms or a moved field planned again at the frame's; otherwise its own plan.
        var tiers = KeepingHeldTiers(demanded: Tiers(generation, arrives: held.PlansFloor, transforms: frame.DynamicTransforms), held: held);

        if (plan is not null) {
            // A group that read a transform is planned again unless the previous program keeps it or PlanAhead already
            // sealed it at the same slot poses and tier; a static group that read none is planned again only when its
            // plan's tier is not the one the restart asks (KeepingHeldTiers).
            _ = SdfMeshBakeGroup.Refresh(
                create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
                farDistance: frame.PlanDistance,
                groups: plan,
                program: program,
                sampled: sampled,
                stale: group => ((group.Dynamic || group.Geometry.ReadsSlots)
                    ? (!((previous.Of(group: group, planned: null) is { } old) && Keeps(group: group, old: old)) &&
                       (Retiered(group: group, tiers: tiers) || !PosesHeld(current: frame.DynamicTransforms, group: group, planned: preparedTransforms)))
                    : Retiered(group: group, tiers: tiers)),
                tier: tiers,
                transforms: frame.DynamicTransforms
            );
        } else if (reached is null) {
            plan = SdfMeshBakeGroup.Plan(
                create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
                farDistance: frame.PlanDistance,
                program: program,
                sampled: sampled,
                tier: tiers,
                transforms: frame.DynamicTransforms
            );
        } else {
            plan = SdfMeshBakeGroup.PlanInstances(
                create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
                farDistance: frame.PlanDistance,
                instances: ChangedInstances(changes: changes!, groups: m_groups, slots: slots!, to: program),
                program: program,
                sampled: sampled,
                tier: tiers,
                transforms: frame.DynamicTransforms,
                world: changes!.World
            );
        }
        generation.Prepared = null;

        // The place each planned group takes, and the places a group the list moved now stands at.
        int[] places;
        List<int>? moved = null;

        if (reached is null) {
            m_groups.Clear();
            TouchAll();
            m_doneThrough = 0;
            m_stillThrough = 0;
            m_successors = 0;
            m_groups.Plan(groups: plan);
            places = [.. Enumerable.Range(start: 0, count: plan.Count)];
            m_restarts++;
            m_restartGroups += plan.Count;
        } else {
            places = Stage(moved: out moved, olds: previous.All, plan: plan, reached: reached);
            m_adoptions++;
            m_adoptPlaced += plan.Count;
            m_adoptKept += (m_groups.Count - plan.Count);
        }
        Span<long> marks = stackalloc long[(RestartSteps.Length + 1)];

        marks[0] = restarted;
        marks[1] = Stopwatch.GetTimestamp();

        // A program rebuilt with a group's instructions unchanged keeps that group, its bake and any lattice in flight; only
        // a group whose geometry moved bakes again (Place).
        var started = new PlaceCounts();
        // The group of this bake baking each geometry, which every later group of that geometry waits on (Follow); a
        // group of a geometry a group outside the places bakes joins that bake through the library (Start).
        var leaders = new Dictionary<SdfMeshGeometry, Group>();
        // Each planned group takes the place of what its part or shape held before (Predecessors), so instances or slots
        // that came or went before it change nothing it draws.
        var shapes = new HashSet<UInt128>(capacity: plan.Count);

        foreach (var group in plan) { _ = shapes.Add(item: group.Shape); }
        foreach (var index in places) {
            _ = Place(group: m_groups[index], identity: identity.Value, index: index, leaders: leaders, old: previous.Of(group: m_groups[index], planned: shapes), started: ref started);
        }
        marks[2] = Stopwatch.GetTimestamp();
        // A previous group this program does not keep is retired: its queued work is dropped (TakeWork).
        var placed = new HashSet<Group>(capacity: places.Length, comparer: ReferenceEqualityComparer.Instance);
        List<Group>? retired = null;

        foreach (var index in places) { _ = placed.Add(item: m_groups[index]); }
        foreach (var old in previous.All) {
            if (placed.Contains(item: old)) { continue; }
            m_retiredGroups.Add(item: old);
            old.Retired = true;
            (retired ??= []).Add(item: old);
        }
        ForgetRungKeys(retired: ((reached is null) ? null : (retired ?? [])));
        ListReaders(indices: ((reached is null) ? null : [.. places, .. (moved ?? [])]));
        // The groups a restart keeps hold their floors; a group the change set leaves untouched stands in the list as it is.
        if (reached is null) { ListKeepers(); }
        marks[3] = Stopwatch.GetTimestamp();
        BeginOrphans(indices: ((reached is null) ? null : OrphanPlaces(places: places, retired: retired)), started: ref started);

        var owedAfter = 0;

        foreach (var index in places) { owedAfter += (m_groups[index].FirstDetailOwed ? 1 : 0); }
        m_firstDetailsOwed = ((reached is null) ? owedAfter : Math.Max(val1: 0, val2: ((m_firstDetailsOwed - owedBefore) + owedAfter)));
        marks[4] = Stopwatch.GetTimestamp();
        if (reached is null) {
            Prioritize(whole: true);
        } else {
            // A restart ranks the groups it plans before its first take; the rest keep their ranks.
            var measured = (Demand.Count > 0);

            foreach (var index in places) { _ = Prioritized(group: m_groups[index], measured: measured); }
        }
        marks[5] = Stopwatch.GetTimestamp();
        BeginAccounts(cause: "program", fresh: (reached is null), instances: program.Instances.Count, restarted: restarted, started: started);
        // The groups the change set left untouched were planned at the inputs of the frames before: their readers are
        // visited as on any frame that keeps groups, every reader where the sampled set moved and the operands' readers
        // always, so a stream of adoptions never holds a cutter's reader back.
        if (reached is not null) { Revisit(frame: frame, resampled: resampled); }
        marks[6] = Stopwatch.GetTimestamp();
        m_restartMilliseconds = Stopwatch.GetElapsedTime(startingTimestamp: restarted).TotalMilliseconds;
        Puck.Abstractions.LongSteps.Note(marks: marks, steps: RestartSteps, source: "Puck.SdfVm", tag: ((reached is not null) ? "[sdf.bake] long adoption of changes" : (planWhole ? "[sdf.bake] long restart planned whole" : "[sdf.bake] long restart")), countName: "groups", count: places.Length);
    }

    // The steps a long restart's diagnostic line names, in the order Restart runs them: planning the program's groups
    // (the whole plan, the groups a change set reaches, or the groups a plan made ahead cannot keep), placing each over what
    // its shape held, retiring and listing, starting the groups nothing leads, ranking them, and opening the accounts.
    private static readonly string[] RestartSteps = ["plan", "place", "list", "orphans", "prioritize", "accounts"];

    // The change set that leads from the program the bake holds (`held`: the gate's m_program, or a plan's snapshot of it,
    // claimed) to `program` (SdfProgramDelta.TryChangesFrom), when the two programs agree in what a group outside it reads
    // (Localizes); null otherwise, which restarts every group.
    private static SdfProgramChanges? ChangesFrom(SdfProgram? held, SdfProgramDelta? delta, SdfProgram program) =>
        (((held is not null) && !ReferenceEquals(objA: held, objB: program) && (delta is not null) && ReferenceEquals(objA: delta.To, objB: program) &&
          delta.TryChangesFrom(changes: out var changes, program: held) && Localizes(from: held, to: program)) ? changes : null);
    // Whether two programs agree in what a group reads of a program beside its own instances (SdfProgramChanges): the glyph
    // atlas and stroke a glyph's geometry is keyed by, the sampled field at every handle, which a sampled instruction's
    // words and a displaced group's draw name, and the program's step scale, which a group's projected evaluator inherits
    // (SdfFieldProjection) and its bounds pad their taps by (Bound). The step scale is the bound of the program's steepest
    // root composition, which moves only when that composition comes, goes or is edited, so a moved one restarts every
    // group rather than each kept group carrying a mark of the scale its products read.
    private static bool Localizes(SdfProgram from, SdfProgram to) {
        if ((from.GlyphAtlas != to.GlyphAtlas) || !from.GlyphStroke.Equals(obj: to.GlyphStroke) || (from.BakedSampledFields != to.BakedSampledFields) || (from.SampledFields.Count != to.SampledFields.Count) ||
            !from.StepScale.Equals(obj: to.StepScale)) { return false; }
        for (var handle = 0; (handle < from.SampledFields.Count); handle++) {
            if (!ReferenceEquals(objA: from.SampledFields[handle], objB: to.SampledFields[handle])) { return false; }
        }
        return true;
    }
    // The places, ascending, whose groups a change set reaches (Restart's invariant): each static group whose run begins at
    // a changed ordinal (a run never crosses a segment, so it lies wholly inside the changes or wholly outside), each group
    // of an instance baked separately at a changed ordinal, the group of each slot a changed dynamic instance rides in either
    // program (those slots go in `slots`), and the world group where the instructions no instance owns may differ. It
    // costs the changed ordinals and the groups reached, never the program. Over the group list under the gate, or a
    // plan's snapshot of it off the gate (IPlacedGroups).
    private static List<int> Reached(SdfProgramChanges changes, SdfProgram from, SdfProgram to, IPlacedGroups groups, out HashSet<int> slots) {
        var places = new HashSet<int>();

        slots = [];
        foreach (var (first, end) in changes.Instances) {
            for (var ordinal = first; (ordinal < end); ordinal++) {
                for (var index = groups.FirstOf(dynamic: false, key: ordinal); (index >= 0); index = groups.NextOf(index: index)) { _ = places.Add(item: index); }
                ReachDynamic(groups: groups, ordinal: ordinal, places: places, program: from, slots: slots);
                ReachDynamic(groups: groups, ordinal: ordinal, places: places, program: to, slots: slots);
            }
        }
        foreach (var slot in slots) {
            for (var index = groups.FirstOf(dynamic: true, key: slot); (index >= 0); index = groups.NextOf(index: index)) {
                if (groups[index].Selector == slot) { _ = places.Add(item: index); }
            }
        }
        if (changes.World) {
            for (var index = groups.FirstOf(dynamic: false, key: -1); (index >= 0); index = groups.NextOf(index: index)) {
                if (groups[index].IsWorld) { _ = places.Add(item: index); }
            }
        }
        var sorted = new List<int>(collection: places);

        sorted.Sort();
        return sorted;
    }
    // Reaches the group a program's dynamic instance at a changed ordinal belongs to: its slot's, into `slots`, or its own
    // where it bakes separately.
    private static void ReachDynamic(IPlacedGroups groups, SdfProgram program, int ordinal, HashSet<int> places, HashSet<int> slots) {
        if ((ordinal >= program.Instances.Count) || (program.Instances[ordinal] is not { IsDynamic: true } instance)) { return; }
        if (!instance.BakesSeparately) {
            _ = slots.Add(item: instance.Slot);
            return;
        }
        for (var index = groups.FirstOf(dynamic: true, key: instance.Slot); (index >= 0); index = groups.NextOf(index: index)) {
            if (groups[index].Selector == -(ordinal + 1)) { _ = places.Add(item: index); }
        }
    }
    // The instances of `to` a plan of a change set visits, ascending, each group's whole: every ordinal of a changed range the
    // program holds, and every instance outside the changes riding a slot whose group the changes reach (Reached), which is
    // the same instance in both programs, so that slot's group is planned whole. Over the group list under the gate, or a
    // plan's snapshot of it off the gate.
    private static List<int> ChangedInstances(SdfProgramChanges changes, HashSet<int> slots, SdfProgram to, IPlacedGroups groups) {
        var instances = new List<int>();

        foreach (var (first, end) in changes.Instances) {
            for (var ordinal = first; (ordinal < Math.Min(val1: end, val2: to.Instances.Count)); ordinal++) { instances.Add(item: ordinal); }
        }
        foreach (var slot in slots) {
            for (var index = groups.FirstOf(dynamic: true, key: slot); (index >= 0); index = groups.NextOf(index: index)) {
                if (groups[index].Selector != slot) { continue; }
                foreach (var ordinal in groups[index].InstanceIndices) {
                    if (!changes.TouchesInstances(end: (ordinal + 1), first: ordinal)) { instances.Add(item: ordinal); }
                }
            }
        }
        instances.Sort();
        return instances;
    }
    // Takes the reached places' groups out of the list and leaves the plan's groups unlisted in their places, lowest first,
    // as Clear and Plan leave a whole plan: a plan of fewer groups gives the highest places back, each filled by the list's
    // last group (GroupList.RemoveAt), and one of more appends the rest. Returns the place of each planned group, in plan
    // order, and the places a group moved into. Each group taken out leaves the frame's holes and is touched, so the
    // dresser lets its rows go unless a place takes it back. Under the gate.
    private int[] Stage(List<int> reached, List<Group> plan, List<Group> olds, out List<int> moved) {
        moved = [];
        for (var at = (reached.Count - 1); (at >= plan.Count); at--) {
            var hole = reached[at];

            if (m_groups.RemoveAt(index: hole) is not null) {
                moved.Add(item: hole);
                m_doneThrough = Math.Min(val1: m_doneThrough, val2: hole);
                m_stillThrough = Math.Min(val1: m_stillThrough, val2: hole);
            }
        }
        var places = new int[plan.Count];

        for (var at = 0; (at < plan.Count); at++) {
            if (at < reached.Count) {
                places[at] = reached[at];
                m_groups.Stage(index: reached[at], planned: plan[at]);
            } else {
                places[at] = m_groups.Count;
                m_groups.Plan(groups: [plan[at]]);
            }
        }
        m_doneThrough = Math.Min(val1: m_doneThrough, val2: m_groups.Count);
        m_stillThrough = Math.Min(val1: m_stillThrough, val2: m_groups.Count);
        foreach (var old in olds) {
            CountHoles(group: old, listed: false);
            Touch(group: old);
        }
        return places;
    }
    // The places a restart that keeps the rest starts orphans among: its own, and each follower of a group it retired.
    private static List<int> OrphanPlaces(int[] places, List<Group>? retired) {
        var orphans = new List<int>(collection: places);

        foreach (var leader in (retired ?? [])) {
            if (leader.Followers is not { } followers) { continue; }
            for (var at = 0; (at < followers.Count); at++) {
                if ((followers[at] is { Listed: true } follower) && follower.Follows(leader: leader)) { orphans.Add(item: follower.Index); }
            }
        }
        return orphans;
    }
    // Starts each successor whose group has landed in that group's place (Revisit): the landed mesh draws until the
    // successor's lands.
    private void Promote(SdfFrame frame) {
        var restarted = Stopwatch.GetTimestamp();
        var identity = Identity.Value;
        var started = new PlaceCounts();
        Dictionary<SdfMeshGeometry, Group>? leaders = null;

        foreach (var index in m_inputReaders) {
            var old = m_groups[index];

            if (!old.Done || (old.Successor is not { } plan)) { continue; }
            m_promoted++;
            _ = Succeed(identity: identity, index: index, leaders: (leaders ??= Leaders(indices: m_inputReaders)), old: old, plan: plan, started: ref started);
        }
        if (leaders is null) { return; }
        BeginOrphans(indices: m_inputReaders, started: ref started);
        BeginAccounts(cause: "promote", fresh: false, instances: frame.Program.Instances.Count, restarted: restarted, started: started);
    }
    // Puts a reader's newer plan in the place of the reader, which has landed (Place), dropping any successor the reader
    // held, which the plan replaces, and retiring the reader once its place holds another group. The one door a replanned
    // plan reaches the group list by, so the successor count stays the readers' successors.
    private bool Succeed(Group old, Group plan, int index, UInt128 identity, Dictionary<SdfMeshGeometry, Group> leaders, ref PlaceCounts started) {
        DropSuccessor(group: old);

        var replaced = Place(group: plan, identity: identity, index: index, leaders: leaders, old: old, started: ref started);

        if (!ReferenceEquals(objA: m_groups[index], objB: old)) { m_retiredGroups.Add(item: old); old.Retired = true; }
        return replaced;
    }
    private void DropSuccessor(Group group) {
        if (group.Successor is null) { return; }
        group.Successor = null;
        m_successors--;
    }
    // The groups, of the listed indices or every one, baking a geometry no other waits on: the leaders a group placed
    // among them can follow. A group sharing geometry with an input's reader hashed the same snapshot and operand poses,
    // so it is a reader too, and the readers alone hold every leader a replanned reader can follow.
    private Dictionary<SdfMeshGeometry, Group> Leaders(IReadOnlyList<int>? indices) {
        var leaders = new Dictionary<SdfMeshGeometry, Group>();
        var count = (indices?.Count ?? m_groups.Count);

        for (var at = 0; (at < count); at++) {
            var group = m_groups[(indices?[at] ?? at)];

            if (!group.Done && !group.Retired && (group.Leader is null) && (group.Replaces is null)) { _ = leaders.TryAdd(key: group.Sealed, value: group); }
        }
        return leaders;
    }

    // What the groups a restart, resample or promotion placed began: a bake, a load from the store, a wait on another
    // group of the same geometry in this restart (Shared, Place), or a wait through the library on a group outside it
    // (Joined, Start).
    private struct PlaceCounts {
        public int Baking;
        public int Loading;
        public int Shared;
        public int Joined;
        // The first groups begun, which the start line names.
        public List<SdfMeshBakeReport.Begun>? Named;

        public void Begun(Group group, Started how) {
            if (how == Started.Joined) {
                Joined++;
                return;
            }
            var loading = (how == Started.Loading);

            if (loading) { Loading++; } else { Baking++; }
            if ((Named ??= []).Count < SdfMeshBakeReport.NamedMost) {
                Named.Add(item: new(Selector: group.Selector, Dynamic: group.Dynamic, Place: (group.Dynamic ? group.Slot : group.Instances), Loading: loading));
            }
        }
    }

    // Puts a newly planned group at an index in place of the group `old` it succeeds (Predecessors): `old` itself where it
    // is bound where the planned group is and the plan keeps it (the same geometry and materials, or a dynamic group's
    // form, Keeps), shifts its material ids under its meshes (Group.TryShift) or renumbers it (Renumbers); otherwise the new
    // group, finished from `old`'s own product (Group.TryAdopt), the library, its store or another group of its geometry
    // when it can be, and baking while `old`'s mesh draws otherwise. Returns whether the drawn product moved. Under the
    // gate; the caller retires `old` when the index no longer holds it.
    private bool Place(Group group, Group? old, int index, UInt128 identity, Dictionary<SdfMeshGeometry, Group> leaders, ref PlaceCounts started) {
        // A group the moved set did not touch stays the group it was, whatever it is doing.
        if ((old is not null) && ReferenceEquals(objA: old, objB: group)) {
            Replace(group: old, index: index);
            if (!old.Done && (old.Leader is null) && (old.Replaces is null)) { _ = leaders.TryAdd(key: old.Sealed, value: old); }
            return false;
        }
        group.Owner = this;
        group.TakeDemandBox();
        // Before StoredRung asks whether the group may bake: a later program's plan of a moved sampled reader is live.
        if (old is not null) { group.InheritLive(from: old); }
        if ((old is not null) && Keeps(group: group, old: old)) {
            old.AdoptPlanned(planned: group);
            // A group kept mid-bake carries on under the new program: its checkpoints are keyed again under it, so the
            // stages and lattices still to come are kept where a later bake of this program looks. Its sealed geometry,
            // and so its mesh, is the same under either program, as the library's key says.
            if (old.FieldCount != m_field) {
                PlaceField(group: old, renew: true);
                if (!old.Done && (old.Checkpoints is { Samples.Store: var store })) { KeyCheckpoints(group: old, store: store); }
            }
            Replace(group: old, index: index);
            if (!old.Done && (old.Leader is null) && (old.Replaces is null)) { _ = leaders.TryAdd(key: old.Sealed, value: old); }
            return false;
        }
        // A finished group whose shapes only took other material ids, every place moved alike because a palette
        // registered before them came or went, keeps its meshes as they stand and draws them at the offset: no
        // renumbered mesh, no landing.
        if ((old is not null) && Shifts(group: group, identity: identity, old: old) && old.TryShift(materials: group.MaterialOrder)) {
            old.AdoptPlanned(planned: group);
            PlaceField(group: old, renew: true);
            Replace(group: old, index: index);
            return true;
        }
        group.Generation = m_plan!;
        Replace(group: group, index: index);
        // A group outside the bake's selection finishes unbaked, so it neither bakes nor leads a selected group of
        // its geometry to its unsampled result.
        if ((Selection is { } selection) && !selection.Contains(item: group.Selector)) {
            group.Outcome = "not selected";
            group.Done = true;
            return true;
        }
        // A dynamic group whose shapes only took other material ids, because a palette registered before them came
        // or went (a body leaving or entering the world), keeps its mesh renumbered by place, as a mesh taken from
        // the library is.
        if (
            (old is not null) &&
            Renumbers(group: group, identity: identity, old: old) &&
            Library.TryTakeCarried(geometry: old.Sealed, identity: identity, wanted: new SdfMeshNumbering(Order: group.MaterialOrder, Closed: false), mesh: out var renumber, carried: out _, renumbers: out _)
        ) {
            old.Renumber(materials: group.MaterialOrder, mesh: renumber);
            old.AdoptPlanned(planned: group);
            old.ResidentAt = 0;
            PlaceField(group: old, renew: true);
            Replace(group: old, index: index);
            return true;
        }
        // A predecessor of the same geometry bound elsewhere (its selector or slot moved when instances or slots before it
        // came or went) hands the group its own landed product, which already stands in the mesh region.
        if ((old is not null) && group.TryAdopt(old: old)) {
            group.KeepFloorOf(old: old);
            QueueFloor(group: group);
            return true;
        }
        // Geometry the library holds a mesh of, baked at another index or slot, in an earlier program (a body that left
        // the world and came back) or by another residency (a body that crossed from another world), takes that mesh: a
        // static group's is in world space and a dynamic group's in its slot's frame, which its geometry holds.
        if (TakeFor(copies: false, form: false, group: group, identity: identity, mesh: out var baked, numbering: out var numbering, renumbers: out var renumbers)) {
            ShowReplaced(group: group, old: old);
            CompleteDraw(group, SdfProductOutcome.Ready, baked, numbering: numbering);
            return true;
        }
        if (renumbers) { return TakeOnWorker(form: false, group: group, old: old); }
        // Geometry an earlier bake found no surface in meshes nothing again.
        if (Library.HoldsEmpty(geometry: group.Sealed, identity: identity)) {
            group.FoundNoSurface(how: ", as baked before");
            CompleteDraw(group, SdfProductOutcome.Empty);
            return true;
        }
        // A dynamic group of a form the library holds a mesh of, baked with its other slots at another pose (a body
        // crossing from another world mid-stride, or wearing a creation another body wears), takes that skinned mesh,
        // whose skin carries each member through its own slot. An operand's snapped pose is in the form, so a group
        // reading one takes only a mesh cut where its operand stands.
        if (group.Dynamic && TakeFor(copies: false, form: true, group: group, identity: identity, mesh: out var shaped, numbering: out numbering, renumbers: out renumbers)) {
            ShowReplaced(group: group, old: old);
            CompleteDraw(group, SdfProductOutcome.Ready, shaped, numbering: numbering);
            group.Stored = true;
            return true;
        }
        if (group.Dynamic && renumbers) { return TakeOnWorker(form: true, group: group, old: old); }

        // A bake that draws stored rungs alone puts the nearest stored rung of the group's ladder in its place, and
        // places that rung as it would any plan.
        // A bake that bakes its demand puts a finer stored rung there instead of baking a tier the store lacks.
        if ((StoredRung(identity: identity, planned: group) ?? DemandRung(drawn: int.MaxValue, identity: identity, planned: group)) is { } rung) {
            group.Retired = true;
            return Place(group: rung, identity: identity, index: index, leaders: leaders, old: old, started: ref started);
        }
        ShowReplaced(group: group, old: old);
        if (leaders.TryGetValue(key: group.Sealed, value: out var leader)) {
            group.Leader = leader;
            started.Shared++;
            return true;
        }
        leaders.Add(key: group.Sealed, value: group);
        started.Begun(group: group, how: Start(group: group));
        return true;
    }
    // Sends the take of a mesh the library holds only under material ids no offset carries onto the group's to a worker,
    // whose take renumbers it (TakeLanded): the group draws what it replaced until that lands, as one that bakes does.
    private bool TakeOnWorker(Group group, Group? old, bool form) {
        ShowReplaced(group: group, old: old);
        group.Contouring = true;
        ScheduleFollowed(form: form, group: group);
        return true;
    }
    // Has a group newly put in a landed group's place draw what that group draws until its own mesh takes the draws
    // (Group.Mesh): a static mesh lies in world space and a dynamic one in its slot's frame, so only a group of the
    // same kind can.
    // It keeps the replaced group's floor (Group.KeepFloorOf) too: a floor of a geometry since replanned still stands
    // in for the group until its own lands, rather than a hole. The stand-in draws through the materials the replaced
    // group numbered it in (Group.TryStandIn), so a mesh whose ids no offset carries onto the group's is not drawn.
    private static void ShowReplaced(Group group, Group? old) {
        if ((old is null) || (old.Dynamic != group.Dynamic)) { return; }
        group.KeepFloorOf(old: old);
        if (old.Shown is { Lost: false } shown) { _ = group.TryStandIn(mesh: shown, numbering: old.ShownNumbering, showsForm: ((old.Shape == group.Shape) && old.ShowsOwnForm)); }
    }
    // Starts each group, of the listed indices or every one, still waiting on a leader the bake has retired: it starts its
    // geometry itself (Start). A follower owed the frame nothing (OwesFrame: its mesh was its leader's work), and one
    // started for itself may owe it now, so its part of the owed count moves here (CountHoles): a priority sweep that
    // passes it by before visiting it then never reads the count without it and ends an edit's wait early.
    private void BeginOrphans(IReadOnlyList<int>? indices, ref PlaceCounts started) {
        var count = (indices?.Count ?? m_groups.Count);

        for (var at = 0; (at < count); at++) {
            var group = m_groups[(indices?[at] ?? at)];

            if (group.Done || (group.Leader is not { Retired: true })) { continue; }
            group.Leader = null;
            started.Begun(group: group, how: Start(group: group));
            CountHoles(group: group, listed: group.Listed);
        }
    }

    // The ops whose walk keeps no derivatives (SdfShaderAction.Dual), so a gradient sample whose walk meets one takes the
    // stencil's five walks (sdf-mesh-bake-gradient.comp.hlsl). A masked relief's weight takes its own taps of the masks
    // alone (sdfMaskProductDual), so its rows force no stencil.
    private static readonly System.Collections.Frozen.FrozenSet<SdfOp> StencilOps = System.Collections.Frozen.FrozenSet.ToFrozenSet(source: SdfFieldOps.ShaderActions()
        .Where(predicate: static action => ((action.Action.Code is not null) && !action.Action.Dual))
        .Select(selector: static action => action.Value));

    // The stencil ops a program holds, by name, or "none": with none, every gradient sample of the bake is one walk.
    private static string StencilOpsOf(SdfProgram? program) {
        var held = (program?.Instructions.Select(selector: static instruction => instruction.Op).Where(predicate: StencilOps.Contains).Distinct().Order().ToArray() ?? []);

        return ((held.Length == 0) ? "none" : string.Join(separator: ',', values: held));
    }
    // Opens the accounts and the start line of the work a restart, resample or promotion began, if any: a new program's, or
    // any once the bake before it reported, whose counts and clock start again; otherwise work added to the bake still
    // running, whose done line then covers it. A bake whose accounts never opened reports no done line (SettleCompletion).
    private void BeginAccounts(string cause, bool fresh, int instances, long restarted, PlaceCounts started) {
        var begun = (((started.Baking + started.Loading) + started.Shared) + started.Joined);

        if ((begun > 0) && (fresh || m_reported || !m_tally.Running)) {
            m_accounts.Clear();
            m_accounts.Joined = started.Joined;
            m_reported = false;
            m_tally.Restart();
            m_bakeStarted = restarted;
            if (m_firstBakeStarted == 0) { m_firstBakeStarted = restarted; }
            m_loadsQueued = started.Loading;
            m_loadsDone = 0;
            m_loadFirst = ((started.Loading > 0) ? restarted : 0);
            m_loadLast = 0;
            m_bakingBegun = started.Baking;
            SdfMeshBakeReport.Start(baking: started.Baking, cause: cause, disk: Library.Disk, dynamic: m_groups.Count(predicate: static group => group.Dynamic), groups: m_groups.Count, identity: Identity, instances: instances, joined: started.Joined, loading: started.Loading, named: started.Named, residency: Residency, residencyId: ResidencyId, shared: started.Shared, stencil: StencilOpsOf(program: Program));
        } else if (begun > 0) {
            m_accounts.Joined += started.Joined;
            m_loadsQueued += started.Loading;
            if ((started.Loading > 0) && (m_loadFirst == 0)) { m_loadFirst = restarted; }
            // Groups joining the running bake as bakes grow what its start line announced, so the host reserving the bake's
            // memory hears the bake's new whole count.
            if (started.Baking > 0) {
                m_bakingBegun += started.Baking;
                SdfMeshBakeReport.Grow(added: started.Baking, baking: m_bakingBegun, cause: cause, groups: m_groups.Count, residency: Residency, residencyId: ResidencyId);
            }
        }
    }
    // Whether a new program's group stays its predecessor, bound where it is (SdfMeshBakeGroup.SameBinding, which a bake
    // still running samples): the same geometry and materials, or, for a dynamic group, the same form and materials, which
    // are the same shapes in another relative pose, so the skinned mesh drawing (or baking) carries on and rides each
    // member's slot. A group the previous program planned under another bake identity holds a product of other code or
    // kernels, so it is never kept.
    private bool Keeps(Group group, Group old) {
        if ((old.Mesh is { Lost: true }) || (old.Generation != m_plan) || !old.SameBinding(other: group) || !old.MaterialOrder.AsSpan().SequenceEqual(other: group.MaterialOrder)) { return false; }

        return ((old.Sealed == group.Sealed) || SameForm(group: group, old: old, unfinished: true));
    }
    // Whether two programs' dynamic groups are the same shapes in another relative pose (their forms agree), whose skinned
    // mesh carries each member through its own slot: with a mesh drawing, or, where `unfinished` admits one, still baking.
    private static bool SameForm(Group group, Group old, bool unfinished) =>
        (old.Dynamic && group.Dynamic && (old.Form == group.Form) && ((old.Mesh is not null) || (unfinished && !old.Done)));
    // Whether a new program's group is its finished predecessor bound where it is, baked under the current identity and
    // replacing nothing, with only its material ids perhaps moved: the ground both Shifts and Renumbers stand on.
    private static bool FinishedAtBinding(Group group, Group old, UInt128 identity) =>
        ((old.Identity == identity) && !old.Failed && old.Done && (old.Mesh is not { Lost: true }) && (old.Replaces is null) && old.SameBinding(other: group));
    // Whether such a predecessor has the same geometry or form: Group.TryShift then keeps it where its material ids all
    // moved alike.
    private static bool Shifts(Group group, Group old, UInt128 identity) =>
        (FinishedAtBinding(group: group, identity: identity, old: old) && ((old.Sealed == group.Sealed) || SameForm(group: group, old: old, unfinished: false)));
    // Whether such a predecessor is a dynamic group of the same form with a mesh drawing and as many materials, which the
    // library renumbers by place where its ids moved apart.
    private static bool Renumbers(Group group, Group old, UInt128 identity) =>
        (FinishedAtBinding(group: group, identity: identity, old: old) && SameForm(group: group, old: old, unfinished: false) && (old.MaterialOrder.Length == group.MaterialOrder.Length));
    // Starts a group the library holds no mesh of at the coarse lattice over its box, under the bake's identity. A group
    // whose box is fitted to its surface (SdfMeshBakeGroup.Fitted) starts at its final lattice instead: the box is
    // widened by one cell of the lattice a search would end on, as a searched box is, so the surface lies off the final
    // lattice's edge, and no coarse lattice, which would step over features thinner than its cells, narrows it. Geometry
    // the library's store kept from an earlier run loads from disk off the frame's thread instead, and bakes only when the
    // store refuses its entry; true when it loads.
    // Counts a group that reaches a lattice because neither the library nor its store held its geometry, and names why
    // its tier was asked; live geometry is counted apart and named by nothing, since no store holds it.
    private void CountBaked(Group group, bool loadMissed) {
        group.BegunAt = Stopwatch.GetTimestamp();
        if (group.Live) {
            Library.Cache.Count(kind: SdfMeshCache.LiveBaked);
            return;
        }
        Library.Cache.Count(kind: SdfMeshCache.GroupsBaked);

        var why = (group.Fill ? "fill"
            : (group.Evicted ? "evict"
            : ((group.Replaces is { } replaced) ? (group.FirstDetail ? "first-detail" : ((group.Tier < replaced.Tier) ? "finer" : ((group.Tier > replaced.Tier) ? "coarser" : "rebake")))
            : "arrival")));

        Library.Cache.Count(kind: why switch {
            "arrival" => SdfMeshCache.BegunArrival,
            "first-detail" => SdfMeshCache.BegunFirstDetail,
            "finer" => SdfMeshCache.BegunFiner,
            "coarser" => SdfMeshCache.BegunCoarser,
            _ => SdfMeshCache.BegunOther,
        });
        SdfMeshBakeReport.BakeBegun(identity: group.Identity, drawn: (group.Replaces?.Tier ?? -1), group: group, loadMissed: loadMissed, name: NameOf(group: group, picks: Volatile.Read(location: ref m_picks)), residency: Residency, why: why);
    }
    // The host's name for a group's first instance; null for the world group, which holds none, or a host naming nothing.
    private static string? NameOf(SdfMeshBakeGroup group, ISdfPickMap? picks) =>
        (((picks is not null) && (group.FirstInstance >= 0)) ? picks.Name(identity: SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Sdf, source: ((uint)(group.FirstInstance + 1)))) : null);
    private bool Begin(Group group) {
        group.Allocator = Library.Allocator;
        group.TakeDemandBox();
        if (group.Fitted) {
            var cell = Lattice(gradients: false, group: group, longest: CoarseSamples, minimum: RefineMinimum).Cell;

            group.Low -= cell;
            group.High += cell;
            StartFinal(group: group);
        } else {
            // The coarse lattice is a cube about the bounding box's center, so its cells are cubes.
            var center = ((group.Low + group.High) * 0.5f);
            var half = (MathF.Max(x: (group.High.X - group.Low.X), y: MathF.Max(x: (group.High.Y - group.Low.Y), y: (group.High.Z - group.Low.Z))) * 0.5f);

            group.Low = (center - new Vector3(value: half));
            group.High = (center + new Vector3(value: half));
            group.Next = Lattice(gradients: false, group: group, longest: CoarseSamples, minimum: CoarseSamples);
        }
        if (group.Generation.Identity.HasParts && (Library.Disk is { } disk)) { KeyCheckpoints(group: group, store: disk); }
        if (!Library.MayHold(geometry: group.Sealed, identity: group.Identity) && !MayHoldCheckpoint(group: group)) {
            // A dynamic group whose form the store holds a mesh of, baked at another pose, loads that mesh, as one the
            // library holds is taken (Place): its skin carries each member through its own slot.
            if (!HoldsForm(group: group)) {
                CountBaked(group: group, loadMissed: false);
                return false;
            }
            group.LoadsForm = true;
        }
        group.Deferred = group.Next;
        group.Next = null;
        group.Contouring = true;
        ScheduleLoad(group: group);
        return true;
    }
    // The lattice over a group's box: `longest` samples along its longest axis and the same spacing along the others,
    // never fewer than `minimum` samples along any. MinimumCell limits the density at the group's metre, except where
    // those minimum counts would leave a compact detailed shape with too few rows or long narrow cells.
    private static SdfMeshBakeRequest Lattice(Group group, int longest, int minimum, bool gradients) =>
        Lattice(group: group, longest: longest, minimum: minimum, gradients: gradients, box: (group.Low, group.High));
    private static SdfMeshBakeRequest Lattice(Group group, int longest, int minimum, bool gradients, (Vector3 Low, Vector3 High) box) {
        var extent = Vector3.Max(value1: (box.High - box.Low), value2: new Vector3(value: 1.0e-4f));
        var target = (VectorFunctions.MaxComponent(value: extent) / (longest - 1));

        if (gradients) {
            var least = (MinimumCell * group.Metre);
            // On a compact body a tier can suppress all regional refinement. A whole band of relief
            // then fits between two rows of the minimum grid. Allow one more split of the long axis,
            // up to the declared detail, and keep the aspect bound for narrow sweeps.
            if ((longest == FinalSamples) && (minimum == FinalMinimum) && (group.Detail > 0f)) {
                var wide = (VectorFunctions.MaxComponent(value: extent) / (minimum - 1));
                var step = (0.5f * wide);

                if (wide <= least) {
                    var narrow = (VectorFunctions.MinComponent(value: extent) / (minimum - 1));

                    step = MathF.Min(x: step, y: (1.5f * narrow));
                }
                least = MathF.Min(x: least, y: MathF.Max(x: group.Detail, y: step));
            }
            target = MathF.Max(x: target, y: least);
        }

        var (x, y, z) = SdfMeshLattice.Dims(cell: target, extent: extent, minimum: minimum);

        return Spanning(dims: (Math.Min(val1: x, val2: FinalSamples), Math.Min(val1: y, val2: FinalSamples), Math.Min(val1: z, val2: FinalSamples)), extent: extent, gradients: gradients, group: group, origin: box.Low);
    }
    // The request for a lattice of `dims` samples spanning a group's box of `extent` from its low corner, each axis's
    // spacing the extent over its cells.
    private static SdfMeshBakeRequest Spanning(Group group, Vector3 origin, Vector3 extent, (int X, int Y, int Z) dims, bool gradients) {
        var cell = new Vector3(x: (extent.X / (dims.X - 1)), y: (extent.Y / (dims.Y - 1)), z: (extent.Z / (dims.Z - 1)));

        return RequestOf(cell: cell, dims: dims, gradients: gradients, group: group, origin: origin);
    }
    // A lattice of a group: the one place a request takes its group's selector, frame, selected instances and glyph
    // thickening (SdfMeshBakeRequest.Glyphs), so every lattice of the group samples one field.
    private static SdfMeshBakeRequest RequestOf(Group group, Vector3 cell, (int X, int Y, int Z) dims, bool gradients, Vector3 origin) =>
        new(Cell: cell, Dims: dims, Gradients: gradients, Origin: origin, Selector: group.Selector) {
            FrameSlot = (group.Dynamic ? group.Slot : -1),
            Glyphs = (group.GlyphCell, group.Geometry.GlyphStroke),
            Instructions = group.FieldInstructions,
            Selection = group.Selection,
        };
    // Narrows a group's box to the cells the surface can cross: every cell whose corners change sign and every sample
    // whose value is within half the lattice's finest spacing of the surface, widened by one cell along each axis, and
    // every pair of samples neither of which is within that reach that a sheet thinner than the spacing passes between
    // (SdfSampledLattice.SheetsBetween: a plate lying between two sample rows of a lattice narrowed to a flat box, whose
    // long axes are sampled coarsely; kept within half the cell's diagonal instead, the box stays so fat the final
    // lattice steps over the plate). A pair with a sample within reach is left to that sample, so the pair test moves
    // the box only where the distance test loses the sheet. A group with no such cell has no surface. Once the box
    // stops shrinking, the group's next lattice is the final one.
    //
    // "Within half the finest spacing" reads the field's local modulus at that distance about each sample
    // (AdmissionOf, SdfLatticeAdmission.Samples), as the final lattice's region cells do at half a cell's diagonal: a
    // sample whose value passes it has no surface within that distance.
    private IEnumerable<bool> Refine(Group group, SdfMeshBakeRequest request, Answer answer, int dispatched, float[]? expanded = null) {
        ReadOnlySpan<float> Values() => ((expanded is null) ? answer.Values : expanded.AsSpan(start: 0, length: request.Samples));
        var (sx, sy, sz) = request.Dims;
        var near = (0.5f * VectorFunctions.MinComponent(value: request.Cell));
        var nearAt = AdmissionOf(group: group)?.Samples(cell: request.Cell, origin: request.Origin, radius: near, samples: request.Dims);
        var low = new Vector3(value: float.PositiveInfinity);
        var high = new Vector3(value: float.NegativeInfinity);
        var scan = new SdfSampledLattice.SheetScan(dims: request.Dims, cell: request.Cell, near: near, nearAt: nearAt);

        while (!scan.Advance(values: Values(), budget: StageJob.Budget)) { yield return false; }
        var between = scan.Between;
        // A sample of a pair a sheet passes between joins the box with one cell about it: the sheet lies between the
        // pair along the line and within the line's reach of the sample across it, and the cell beyond the pair keeps
        // the sheet off the next lattice's edge, whose outermost pair no line can test. A sample near the surface or
        // beside a sign change can hold the surface anywhere within its cell, so its cell joins and the box widens by one.
        var sheetLow = new Vector3(value: float.PositiveInfinity);
        var sheetHigh = new Vector3(value: float.NegativeInfinity);

        int Index(int x, int y, int z) => BoxCells3.Flatten(height: sy, width: sx, x: x, y: y, z: z);

        for (var z = 0; (z < sz); z++) {
            for (var y = 0; (y < sy); y++) {
                if ((y & 15) == 15) { yield return false; }
                var values = Values();

                for (var x = 0; (x < sx); x++) {
                    var value = values[Index(x: x, y: y, z: z)];
                    var point = (request.Origin + (new Vector3(x: x, y: y, z: z) * request.Cell));

                    if (between[Index(x: x, y: y, z: z)] != 0) {
                        sheetLow = Vector3.Min(value1: sheetLow, value2: (point - request.Cell));
                        sheetHigh = Vector3.Max(value1: sheetHigh, value2: (point + request.Cell));
                    }

                    var candidate = (MathF.Abs(x: value) <= (nearAt?.At(x: x, y: y, z: z) ?? near));

                    if (!candidate) {
                        var inside = (value < 0f);

                        candidate = ((((x + 1) < sx) && ((values[Index(x: (x + 1), y: y, z: z)] < 0f) != inside)) ||
                            (((y + 1) < sy) && ((values[Index(x: x, y: (y + 1), z: z)] < 0f) != inside)) ||
                            (((z + 1) < sz) && ((values[Index(x: x, y: y, z: (z + 1))] < 0f) != inside)));
                    }
                    if (!candidate) { continue; }
                    low = Vector3.Min(value1: low, value2: point);
                    high = Vector3.Max(value1: high, value2: (point + request.Cell));
                }
            }
        }

        if (low.X <= high.X) {
            low -= request.Cell;
            high += request.Cell;
        }
        low = Vector3.Min(value1: low, value2: sheetLow);
        high = Vector3.Max(value1: high, value2: sheetHigh);

        group.KeepBoxSupport(cell: request.Cell, low: ref low, high: ref high);
        // A part thin in two axes (a fold's copy of a rope strand or a rail) can pass between the lattice's lines, where
        // neither the distance test nor the sheet test sees it. A part the box does not reach is such a miss: its box
        // joins, with one step of room beyond it. A part the box reaches was seen, and adds nothing.
        if (!group.Clamped) {
            var (seenLow, seenHigh) = (low, high);

            foreach (var (partLow, partHigh) in group.PartBoxes) {
                if ((partLow.X <= seenHigh.X) && (partHigh.X >= seenLow.X) && (partLow.Y <= seenHigh.Y) && (partHigh.Y >= seenLow.Y) && (partLow.Z <= seenHigh.Z) && (partHigh.Z >= seenLow.Z)) { continue; }

                low = Vector3.Min(value1: low, value2: (partLow - request.Cell));
                high = Vector3.Max(value1: high, value2: (partHigh + request.Cell));
            }
        }
        var empty = !(low.X <= high.X);

        // An empty result is a fact about the geometry, stored whether or not the group is still planned.
        FinalLattice? final = null;

        if (empty) {
            StoreEmpty(group: group);
        } else {
            var before = (group.High - group.Low);
            var after = (high - low);
            var converged = ((after.X >= (Converged * before.X)) && (after.Y >= (Converged * before.Y)) && (after.Z >= (Converged * before.Z)));

            if (converged || ((group.Refinements + 1) >= MaxRefinements)) {
                // The answer belongs to this worker only until Refine returns. Prove far blocks here, without
                // holding a readback through the gate, copying a coarse volume, or writing the group's new box early.
                final = FinalFor(group: group, tier: group.Tier, box: (low, high));
                if (group.BoundsPricedOut && !final.PastFloor && Boundable(group: group) && (final.Lattice.Samples >= BoundLeastSamples)) {
                    var certificate = CertificateOf(group: group, lattice: final.Lattice);

                    if (certificate.Enabled) {
                        var blocks = new LatticeBlocks(dims: final.Lattice.Dims);

                        for (var z = 0; (z < blocks.Count.Z); z++) {
                            yield return false;
                            blocks.CertifyLayer(coarse: request, samples: Values(), final: final.Lattice, certificate: certificate, z: z);
                        }
                        if ((blocks.Sampled > 0) && (blocks.Skipped > 0)) {
                            final.Blocks = blocks;
                            final.Bounded = true;
                        }
                    }
                }
            }
        }
        Publish(group: group, site: BakeGate.Refine, apply: () => Refined(dispatched: dispatched, empty: empty, final: final, group: group, high: high, low: low));
    }
    // Under the gate: narrows the group's box to a refinement's, and gives it its next coarse lattice, or ends it as empty,
    // or, once the box has converged, compares its final lattice with nearby rungs on the pool (SizeFinal).
    private void Refined(Group group, Vector3 low, Vector3 high, bool empty, int dispatched, FinalLattice? final) {
        if (!GroupList.Holds(group: group)) {
            group.InFlight = false;
            return;
        }
        m_accounts.KindSamples[((int)BakeKind.Refine)] += dispatched;
        if (empty) {
            group.InFlight = false;
            group.FoundNoSurface(how: $" after {group.Refinements} refinements");
            CompleteDraw(group, SdfProductOutcome.Empty);
            return;
        }

        group.Low = low;
        group.High = high;
        group.Refinements++;
        if (final is null) {
            group.Next = Lattice(gradients: false, group: group, longest: CoarseSamples, minimum: RefineMinimum);
            group.InFlight = false;
            return;
        }
        if (!group.QueueWork()) {
            group.InFlight = false;
            return;
        }
        EnqueueStage(group: group, urgent: true, work: () => SizeFinal(final: final, group: group));
    }
    // Compares a converged group's final lattice with the other rungs on the pool, keeping the group in flight,
    // and publishes it (StartFinal) or the equal rung its ladder holds (TakesEqualRung).
    private void SizeFinal(Group group, FinalLattice final) {
        if ((RungsKnowable(group: group) ? KnownRungs(group: group) : 0u) is { } known) {
            Sized(final: final, group: group, rungs: known);
            return;
        }
        var rungs = 0u;
        var sizing = new SdfLatticeSteps(TierRungs(group: group, ready: mask => rungs = mask));

        Advance(work: sizing, then: () => Sized(final: final, group: group, rungs: rungs), dropped: () => {
            sizing.Dispose();
            final.Dispose();
        });
    }
    private void Sized(Group group, FinalLattice final, uint rungs) {
        Publish(group: group, site: BakeGate.Refine, apply: () => {
            group.InFlight = false;
            if (GroupList.Holds(group: group) && (group.Generation == m_generation)) {
                if ((rungs != 0u) && TakesEqualRung(final: final, group: group, rungs: rungs)) { return; }
                if (final.Blocks is { } certified) {
                    m_accounts.BoundLattices++;
                    m_accounts.BoundSkipped += certified.Skipped;
                    m_accounts.CertifiedSlab += certified.Skipped;
                }
                StartFinal(final: final, group: group);
                return;
            }
            final.Dispose();
        });
    }
    // Gives a group its final lattice over its box as it stands, a union's for several members, and makes that lattice's
    // first slab its next request. The lattice holds its description alone until that slab is answered (FinalLattice).
    // Built for any tier as it would be for the group planned at that tier: the tier enters the lattice only through its
    // cell and whether it lies past the floor, since the box it spans is the coarse search's, which no tier reads
    // (TierRungs compares the lattices of several tiers over one box).
    private static FinalLattice FinalFor(Group group, int tier) => FinalFor(group: group, tier: tier, box: (group.Low, group.High));
    private static FinalLattice FinalFor(Group group, int tier, (Vector3 Low, Vector3 High) box) =>
        ((group.Members.Count > 1) ? UnionFinal(box: box, group: group, tier: tier) : OwnFinal(bounds: box, group: group, tier: tier));
    // A narrowed sheet may be thinner than the offset on both sides. Use
    // the same exterior samples as ContourLevel to close the shifted surface.
    private static SdfMeshBakeRequest EncloseOffset((Vector3 Low, Vector3 High) box, SdfMeshBakeRequest lattice) {
        var cell = VectorFunctions.MaxComponent(value: lattice.Cell);
        var spacing = new Vector3(value: cell);

        var (origin, dims) = SdfMeshLattice.Over(low: box.Low, high: box.High, cell: cell, offset: (spacing.Length() * 0.5f));
        return lattice with { Origin = origin, Cell = spacing, Dims = dims };
    }
    private static void StartFinal(Group group, FinalLattice? final = null) {
        group.Final = (final ?? FinalFor(group, tier: group.Tier));
        group.Next = SlabOf(group: group);
    }
    // The final lattice of a single member (SdfMeshBakeGroup.Members) uses at most FinalSamples on its longest axis.
    // An instance that declares its own detail (SdfInstanceRange.Detail), static or riding a slot, refines
    // its bound's part of the box toward that spacing wherever the surface can enter a cell, as finely as
    // MaxDetailRefinement allows. A fitted group (SdfMeshBakeGroup.Fitted: a run of text, whose box is its glyphs') whose
    // lattice that refinement cannot take to its detail is spaced MaxDetailRefinement details apart instead, as budgeted
    // as a union's (BudgetedLattice), so its refinement reaches what it declares: a line of lettering is long and thin, and
    // a feature narrower than a fine cell is lost or bridged by the contour. Its box holds its surface, so the finer
    // lattice costs only the cells that box spans. Its glyphs (SdfMeshBakeGroup.Glyphs, or a fitted text group's own box)
    // are a region of their own at their own detail, in which every cell the surface can enter refines, since a glyph's
    // field is a bound past its atlas band (SdfLatticeRegion.Bound); the rest of the group refines toward its own detail,
    // so lettering engraved in a large creation refines that creation's surface no finer than the creation asks. An air gap
    // narrower than a cell between its flat boxes' faces (AddGapRegions) refines as a union's does: one instance of many
    // panes, a stained-glass window, is a group of one member, and a gap its lattice steps over is capped inside the
    // solid where the contour sees it and lost where it does not, and those caps fold and flip.
    private static FinalLattice OwnFinal(Group group, int tier, (Vector3 Low, Vector3 High) bounds) {
        // A fitted group holding glyphs is text alone: its glyphs' box is its own (a dynamic one's included), at its detail.
        var text = (group.Fitted && group.Geometry.ContainsGlyph);
        // Every cell of text the surface can enter refines (its glyph region is a bound's), so the slab's thin axis needs
        // only a sample through its middle; FinalMinimum there would have the refinement split cells already finer than
        // the stroke detail as many times again, spending the fine-sample budget across the slab's depth.
        var longest = FinalLongest(box: bounds, group: group, tier: tier);
        var minimum = Math.Min(val1: (text ? TextMinimum : FinalMinimum), val2: longest);
        var lattice = Lattice(box: bounds, gradients: true, group: group, longest: longest, minimum: minimum) with { Gradients = false };
        var coarse = VectorFunctions.MaxComponent(value: lattice.Cell);
        // The group's tier floors every spacing it asks: a view that resolves no finer cell is baked none.
        var tierCell = SdfMeshTier.Cell(tier: tier);
        var glyphs = (group.Glyphs ?? ((text && (group.Detail > 0f)) ? new SdfGlyphSpan(Detail: group.Detail, High: bounds.High, Low: bounds.Low) : null));
        var detail = ((group.Detail > 0f) ? MathF.Max(x: group.Detail, y: tierCell) : float.PositiveInfinity);
        var glyphDetail = ((glyphs is { Detail: > 0f } span) ? MathF.Max(x: span.Detail, y: tierCell) : float.PositiveInfinity);
        var finest = MathF.Min(x: detail, y: glyphDetail);

        if (group.Fitted && float.IsFinite(f: finest) && ((finest * MaxDetailRefinement) < coarse)) {
            lattice = BudgetedLattice(box: bounds, finest: (finest * MaxDetailRefinement), group: group, minimum: minimum, widest: coarse);
            coarse = VectorFunctions.MaxComponent(value: lattice.Cell);
        }

        if (tier > group.FloorTier) { lattice = EncloseOffset(box: bounds, lattice: lattice); }
        // A detail at or past the lattice's own spacing is one the lattice already resolves, as a union's member's is.
        var regions = new List<SdfLatticeRegion>(capacity: 2);
        var low = Vector3.Max(value1: bounds.Low, value2: group.DetailLow);
        var high = Vector3.Min(value1: bounds.High, value2: group.DetailHigh);

        if ((detail < coarse) && (low.X <= high.X) && (low.Y <= high.Y) && (low.Z <= high.Z)) {
            regions.Add(item: new SdfLatticeRegion(Factor: RegionFactor(coarse: coarse, most: MaxDetailRefinement, spacing: detail), High: high, Low: low));
        }
        if ((glyphs is { } box) && (glyphDetail < coarse)) {
            var glyphLow = Vector3.Max(value1: bounds.Low, value2: box.Low);
            var glyphHigh = Vector3.Min(value1: bounds.High, value2: box.High);

            if ((glyphLow.X <= glyphHigh.X) && (glyphLow.Y <= glyphHigh.Y) && (glyphLow.Z <= glyphHigh.Z)) {
                regions.Add(item: new SdfLatticeRegion(Bound: true, Factor: RegionFactor(coarse: coarse, most: MaxDetailRefinement, spacing: glyphDetail), High: glyphHigh, Low: glyphLow));
            }
        }
        // The gap regions ask their own split of the refinement (SdfLatticeRegion.Gap), so the lattice's factor is its
        // detail's alone.
        var detailed = regions.Count;

        AddGapRegions(group: group, cell: lattice.Cell, regions: regions, tierCell: tierCell);
        if (regions.Count == 0) {
            return new FinalLattice(lattice: lattice, allocator: group.Allocator, owner: group.Memory) {
                FineCell = (FineCell * group.Metre),
                MostRefinement = MostRefinementOf(group: group),
                PastFloor = (tier > group.FloorTier),
                TierCell = tierCell,
            };
        }

        return new FinalLattice(lattice: lattice, allocator: group.Allocator, owner: group.Memory) {
            Factor = ((detailed > 0) ? regions[..detailed].Max(selector: static region => region.Factor) : 0),
            FineCell = (FineCell * group.Metre),
            MostRefinement = MostRefinementOf(group: group),
            Regions = [.. regions],
            PastFloor = (tier > group.FloorTier),
            TierCell = tierCell,
        };
    }
    // The most fine cells a coarse cell splits into by the FineCell rule: MaxRefinement at a group's own size, times the
    // scale its slot scales it up by (one over SdfMeshBakeGroup.Metre), to MaxDetailRefinement. A final lattice's samples
    // are a share of the group's own extent, so a body scaled up reaches the world spacing it bakes at its own size only by
    // splitting each cell further; one scaled down splits as at its own size, its coarser metre already asking less.
    private static int MostRefinementOf(Group group) =>
        Math.Clamp(value: ((int)MathF.Ceiling(x: (MaxRefinement / group.Metre))), min: MaxRefinement, max: MaxDetailRefinement);
    // A two-cell span can lose the original interior of a single body or an
    // overlapping blend. Keep the minimum span before adding its exterior
    // ring. Widely spaced members can still coarsen together at the requested
    // tier, where a denser grid across the gaps need not resolve any member.
    private static int FinalLongest(Group group, int tier, (Vector3 Low, Vector3 High) box) {
        var samples = SdfMeshTier.LatticeSamples(floor: group.FloorTier, longestExtent: VectorFunctions.MaxComponent(value: (box.High - box.Low)), most: FinalSamples, tier: tier);

        if (samples >= FinalMinimum) { return samples; }

        var (low, high) = box;
        foreach (var member in group.Members) {
            low = Vector3.Max(value1: low, value2: member.Low);
            high = Vector3.Min(value1: high, value2: member.High);
            if ((low.X >= high.X) || (low.Y >= high.Y) || (low.Z >= high.Z)) { return samples; }
        }
        return FinalMinimum;
    }
    // The fine cells along each axis a region whose own spacing is `spacing` asks a final lattice of `coarse` spacing to
    // split a coarse cell into: the fewest that reach it, from two to `most`. The lattice splits each region cell the
    // fewest times the finest region's factor divides into by a power of two that still reach its own
    // (SdfSampledLattice.Refine).
    private static int RegionFactor(float coarse, float spacing, int most) =>
        Math.Clamp(value: ((int)MathF.Ceiling(x: (coarse / spacing))), min: 2, max: most);
    // The final lattice of a union of members (a static copy's run, a dynamic slot's several instances, or the parts a pooled
    // group declares), which keeps each member at the resolution its own final lattice would give it, in the group's frame
    // and alike for static and dynamic groups: a cubic lattice past the per-axis cap, at the finest member's spacing where that fits
    // UnionSamples and coarser where it does not, never coarser than the capped lattice over the union's box; a member
    // whose own spacing stays finer than that by more than RegionRatio, or that declares a detail finer than it, is a
    // region its refinement measures at its own factor (SdfSampledLattice.Refine), so one fine member refines no other
    // member's box. A member's own spacing is its bounding sphere's box at FinalSamples a side.
    private static FinalLattice UnionFinal(Group group, int tier, (Vector3 Low, Vector3 High) box) {
        var extent = Vector3.Max(value1: (box.High - box.Low), value2: new Vector3(value: 1.0e-4f));
        var longest = VectorFunctions.MaxComponent(value: extent);
        var finest = float.PositiveInfinity;

        foreach (var (_, radius, _, _, _) in group.Members) {
            finest = MathF.Min(x: finest, y: MemberCell(metre: group.Metre, radius: radius));
        }

        // A tier past the group's floor coarsens the lattice itself: no member's own spacing is finer than its cell.
        var samples = FinalLongest(box: box, group: group, tier: tier);
        var widest = (longest / (samples - 1));
        var lattice = BudgetedLattice(group: group, box: box, widest: widest, finest: ((samples < FinalSamples) ? widest : finest), minimum: Math.Min(val1: FinalMinimum, val2: samples));

        if (tier > group.FloorTier) { lattice = EncloseOffset(box: box, lattice: lattice); }
        var spacing = lattice.Cell;
        var coarse = VectorFunctions.MaxComponent(value: spacing);
        var regions = new List<SdfLatticeRegion>();
        var factor = 0;
        var tierCell = SdfMeshTier.Cell(tier: tier);

        foreach (var (_, radius, detail, low, high) in group.Members) {
            // The group's tier floors each member's own spacing: a view that resolves no finer cell is baked none.
            var memberCell = MemberCell(metre: group.Metre, radius: radius);
            var own = MathF.Max(x: ((detail > 0f) ? MathF.Min(x: memberCell, y: detail) : memberCell), y: tierCell);

            // A member the lattice already resolves refines nothing: a declared detail at or past the coarse spacing (a
            // slab's half thickness over a lattice finer than it) would only spend the refinement's sample budget on
            // surface the coarse contour holds, leaving the thin members that need it the coarse cell.
            if ((detail > 0f) ? (own >= coarse) : ((own * RegionRatio) >= coarse)) { continue; }

            // Each member refines toward its own spacing, so one fine member refines no other member's box.
            var ownFactor = RegionFactor(coarse: coarse, most: ((detail > 0f) ? MaxDetailRefinement : MostRefinementOf(group: group)), spacing: own);

            regions.Add(item: new SdfLatticeRegion(
                High: Vector3.Min(value1: box.High, value2: high),
                Low: Vector3.Max(value1: box.Low, value2: low),
                Factor: ownFactor
            ));
            factor = Math.Max(val1: factor, val2: ownFactor);
        }

        AddGapRegions(cell: spacing, group: group, regions: regions, tierCell: tierCell);

        return new FinalLattice(lattice: lattice, allocator: group.Allocator, owner: group.Memory) {
            Factor = factor,
            FineCell = (FineCell * group.Metre),
            MostRefinement = MostRefinementOf(group: group),
            Regions = [.. regions],
            PastFloor = (tier > group.FloorTier),
            TierCell = tierCell,
        };
    }
    // A final lattice over a group's box with cubic cells past the per-axis cap: `finest` apart where that fits
    // UnionSamples and coarser where it does not, never coarser than `widest`; then no plane along Z holds more than
    // UnionPlaneSamples and no axis more samples than a slab's first plane can name (SdfMeshBakeLattice.MaxSlabPlanes),
    // whatever `widest` says. Every axis keeps `minimum` samples.
    private static SdfMeshBakeRequest BudgetedLattice(Group group, (Vector3 Low, Vector3 High) box, float widest, float finest, int minimum) {
        var extent = Vector3.Max(value1: (box.High - box.Low), value2: new Vector3(value: 1.0e-4f));
        var longest = VectorFunctions.MaxComponent(value: extent);
        var cell = MathF.Max(
            x: MathF.Max(
                x: MathF.Min(x: widest, y: MathF.Max(x: finest, y: MathF.Cbrt(x: (((extent.X * extent.Y) * extent.Z) / UnionSamples)))),
                y: MathF.Sqrt(x: ((extent.X * extent.Y) / UnionPlaneSamples))
            ),
            y: (longest / (SdfMeshBakeLattice.MaxSlabPlanes - 2))
        );

        return Spanning(dims: SdfMeshLattice.Dims(cell: cell, extent: extent, minimum: minimum), extent: extent, gradients: false, group: group, origin: box.Low);
    }
    // The spacing a static member's own final lattice would have: its bounding sphere's box at FinalSamples a side, no finer
    // than MinimumCell at the group's metre (SdfMeshBakeGroup.Metre).
    private static float MemberCell(float radius, float metre) => MathF.Max(x: (MinimumCell * metre), y: ((2f * radius) / (FinalSamples - 1)));
    // The next slab of a group's final lattice: whole planes along Z, as many as a frame's share of field evaluations
    // takes, at least one.
    private static SdfMeshBakeRequest SlabOf(Group group) {
        var final = group.Final!;

        if (final.Blocks is { } blocks) { return BlockSlabOf(blocks: blocks, final: final); }

        var (x, y, z) = final.Lattice.Dims;
        var planes = Math.Clamp(value: (LatticeTaps / (x * y)), min: 1, max: (z - final.Planes));

        return final.Lattice with {
            Dims = (x, y, planes),
            Slab = final.Planes,
        };
    }
    // Answers a slab of a group's final lattice. Once every plane is answered, the lattice chooses the cells it
    // refines on the thread pool (Prepare).
    private void AnswerSlab(Group group, in SdfMeshBakeRequest request) {
        var final = group.Final!;

        final.Planes += request.SlabPlanes;

        var samples = request.Samples;

        if (final.Planes < final.Lattice.Dims.Z) {
            PublishSlab(complete: false, empty: false, final: final, group: group, planned: false, samples: samples);
            return;
        }
        var mixed = false;

        if (final.PastFloor) {
            var shift = new SdfLatticeSteps(OffsetFloor());

            Advance(dropped: shift.Dispose, then: CheckSigns, work: shift);
        } else {
            CheckSigns();
        }

        // ContourLevel measures its offset in field units using the unshifted surface.
        // Shift the group's own decoded blocks once, before checking for an empty
        // lattice. The bounds exclude three diagonals around the surface, so the
        // constant fill of a skipped block keeps its certified sign.
        IEnumerable<bool> OffsetFloor() {
            var sampled = final.Sampled = SampledLattice(final: final, group: group);
            using var offset = sampled.BeginFloorOffset();

            while (!offset.Advance(budget: StageJob.Budget)) { yield return false; }
            var iso = final.Iso = sampled.FloorOffset;

            for (var block = 0; (block < final.Band.BlockCount); block++) {
                if ((block & 15) == 15) { yield return false; }
                if (final.Band.Skipped(block: block)) { continue; }
                var values = final.Samples!.BlockValues(block: block);

                for (var i = 0; (i < values.Length); i++) { values[i] -= iso; }
            }
        }

        void CheckSigns() {
            var signs = final.Samples!.BeginSigns(complete: (inside, outside, _) => mixed = (inside && outside));

            Advance(dropped: signs.Dispose, then: CheckSheets, work: signs);
        }

        void CheckSheets() {
            if (mixed) { PublishSlab(complete: true, empty: false, final: final, group: group, planned: false, samples: samples); return; }
            var empty = true;
            var search = SdfSampledLattice.BeginSheetSearch(samples: final.Samples!, cell: final.Lattice.Cell, complete: found => empty = !found);

            Advance(work: search, then: () => {
                if (empty && (final.Regions.Length > 0)) {
                    PlanRefinement(group: group, final: final, then: () => PublishSlab(group: group, final: final, samples: samples, complete: true, empty: ((final.PlannedFine ?? 0L) == 0L), planned: true));
                    return;
                }
                PublishSlab(complete: true, empty: empty, final: final, group: group, planned: false, samples: samples);
            }, dropped: search.Dispose);
        }
    }
    private void PublishSlab(Group group, FinalLattice final, int samples, bool complete, bool empty, bool planned) {
        if (empty) { StoreEmpty(group: group); }
        Publish(group: group, site: BakeGate.Slab, apply: () => {
            group.InFlight = false;
            if (!GroupList.Holds(group: group)) { return; }
            m_accounts.KindSamples[((int)BakeKind.Slab)] += samples;
            if (!complete) {
                group.Next = SlabOf(group: group);
                return;
            }
            if (empty) {
                EndEmptyFinal(group: group)?.Dispose();
                return;
            }
            group.Next = null;
            group.Contouring = true;
            EndLead(group: group);
            ScheduleRefinement(final: final, group: group, planned: planned);
        });
    }
    // Queues a final lattice's refinement once its last slab is answered, as urgent work of the group's answer: its plan, a
    // sampled lattice over the whole band and the cells it refines, then the door that grows the group's reservation for
    // the fine samples (Refinement), which are counted inside the first reservation before their storage is asked for.
    // What it carries is the group's own final lattice, which the group's release lets go of. Under the gate.
    private void ScheduleRefinement(Group group, FinalLattice final, bool planned) {
        if (!group.QueueWork()) { return; }
        EnqueueStage(group: group, urgent: true, work: () => {
            if (planned) { Admit(); } else { PlanRefinement(final: final, group: group, then: Admit); }
        });

        void Admit() => Refinement.Enqueue(bake: this, group: group, final: final, peak: PeakOf(final),
            run: static (bake, group, final) => bake.Prepare(final: final, group: group));
    }
    private SdfFieldCertificate CertificateOf(Group group, in SdfMeshBakeRequest lattice) {
        var certificate = default(SdfFieldCertificate);

        if (!group.Geometry.ContainsGlyph && !group.Geometry.ReadsOperands && (group.SampledSnapshots.Length == 0) &&
            (ClaimProgram(group: group, field: group.FieldCount) is { } program)) {
            try {
                // A projected group can have a tighter step scale than the program that surrounds it.
                // Its fixed-point evaluator rounds that bound down before exposing it.
                var scale = ((group.TryGetProjectedEvaluator(field: group.FieldCount, evaluator: out var field) && (field is not null))
                    ? MathF.Max(x: program.StepScale, y: ((float)((double)field.StepScale)))
                    : program.StepScale);

                certificate = new(StepScale: scale, Padding: BoundsPad(lattice: lattice, cellReach: lattice.Cell.Length()).Length());
            } finally {
                program.Release();
            }
        }
        return certificate;
    }
    private SdfSampledLattice SampledLattice(Group group, FinalLattice final) {
        var lattice = final.Lattice;

        return new SdfSampledLattice(allocator: group.Allocator, observer: group.Memory,
            cell: lattice.Cell, origin: lattice.Origin, samples: final.Samples!) {
            Certificate = CertificateOf(group: group, lattice: lattice),
            ContactField = ((!final.PastFloor && group.TryGetProjectedEvaluator(field: group.FieldCount, evaluator: out var field)) ? field : null),
            Geometry = (SamplesOnGpu ? new SdfGeometryPackets(allocator: group.Allocator, observer: group.Memory) : null),
        };
    }
    private void PlanRefinement(Group group, FinalLattice final, Action then) {
        var started = SdfMeshBakeReport.StageStart.Now();

        if (!group.SiblingFaces.IsEmpty && !final.PastFloor && (group.Tier < group.CoarsestTier) &&
            group.TryGetProjectedEvaluator(field: group.FieldCount, evaluator: out var field) && (field is not null)) {
            final.Sampled ??= SampledLattice(final: final, group: group);
            var closing = new SdfLatticeSteps(ClosingFaces(field: field, final: final, group: group));

            Advance(work: closing, then: () => PlanRegions(final: final, group: group, started: started, then: then), dropped: closing.Dispose);
            return;
        }
        PlanRegions(final: final, group: group, started: started, then: then);
    }
    private void PlanRegions(Group group, FinalLattice final, Action then, SdfMeshBakeReport.StageStart started) {
        SdfLatticeSteps? steps = null;

        try {
            final.Sampled ??= SampledLattice(final: final, group: group);
            var (factor, axis) = FactorOf(final: final);
            if (factor >= 2) {
                steps = final.Sampled.BeginPlan(factor: factor, referenceAxis: axis, regions: final.Regions, thinFactor: ThinSplit(factor: factor, final: final), admission: AdmissionOf(group: group));
            }
        } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
            final.PlanRefusal = exception.Message;
        }
        if (steps is null) { Planned(refusal: final.PlanRefusal); return; }
        var planning = new Refusable(work: steps);

        Advance(work: planning, then: () => Planned(refusal: planning.Refusal), dropped: steps.Dispose);

        void Planned(string? refusal) {
            final.PlanRefusal = refusal;
            final.PlannedFine = ((refusal is null) ? final.Sampled!.PlannedSamples : 0L);
            Account(detail: new(Count: ((int)final.PlannedFine.Value), Dims: final.Lattice.Dims, Factor: null, Measured: null),
                group: group, since: started, stage: BakeStage.Prepare);
            NarrowWork(group: group, peak: group.Memory.Bytes);
            Resume(then);
        }
    }
    private void Prepare(Group group, FinalLattice final) {
        if (!RefinementIsCurrent(final: final, group: group)) { return; }
        var started = SdfMeshBakeReport.StageStart.Now();

        if ((final.PlanRefusal is null) && (final.PlannedFine > 0L)) {
            var steps = final.Sampled!.BeginRefinePlanned();
            var refining = new Refusable(work: steps);

            Advance(work: refining, then: () => {
                if (refining.Refusal is null) { AccountFineCauses(before: default, after: final.Sampled.FineCauses); }
                List(points: ((refining.Refusal is null) ? final.Sampled.RefinedPoints : default), refusal: refining.Refusal);
            }, dropped: steps.Dispose);
        } else {
            List(points: default, refusal: final.PlanRefusal);
        }

        void List(ReadOnlyMemory<Vector4> points, string? refusal) {
            if ((refusal is null) && points.IsEmpty) {
                var listing = final.Sampled!.BeginSurfaceRowsPlan(maximumRows: SurfaceChunkRows);
                var planning = new Refusable(work: listing);

                Advance(dropped: listing.Dispose, work: planning, then: () => Prepared(final: final, group: group, points: default,
                    refusal: planning.Refusal, started: started, surface: ((planning.Refusal is null) ? final.Sampled.PlanSurfaceRows(maximumRows: SurfaceChunkRows) : default)));
                return;
            }
            if (!points.IsEmpty) { final.Stage = FinalStage.Refinement; }
            Prepared(final: final, group: group, points: points, refusal: refusal, started: started, surface: default);
        }
    }
    private void Prepared(Group group, FinalLattice final, ReadOnlyMemory<Vector4> points, string? refusal, SdfMeshBakeReport.StageStart started, (int Rows, long Bytes, long ReleasedBytes) surface) {
        Account(detail: new(Count: points.Length, Dims: final.Lattice.Dims, Factor: final.Sampled?.Refinement, Measured: final.Sampled?.MeasuredCells), group: group, since: started, stage: BakeStage.Prepare);

        if ((refusal is null) && (surface.Rows > 0)) {
            AwaitSurfaceRoom(final: final, group: group, surface: surface);
            return;
        }
        var empty = ((refusal is not null) || points.IsEmpty);

        if (empty) {
            if (refusal is not null) { SdfMeshBakeReport.Refused(refusal: refusal, selector: group.Selector); } else if (RefinementIsCurrent(final: final, group: group)) { StoreEmpty(group: group); }
        } else {
            NarrowWork(group: group, peak: PeakOf(final: final, fineSamples: final.Sampled!.MostFineSamples));
            final.Points = points;
        }

        Publish(group: group, site: BakeGate.Prepare, apply: () => {
            if (!RefinementIsCurrent(final: final, group: group) || !GroupList.Holds(group: group)) { return; }
            group.Contouring = false;
            if (empty) {
                var emptied = group.Final;

                group.Final = null;
                CompleteDraw(group, ((refusal is null) ? SdfProductOutcome.Empty : SdfProductOutcome.ShapeRefused),
                    reason: ((refusal is null) ? "no crossed cell in the final lattice" : "lattice refused"));
                emptied?.Dispose();
                return;
            }
            final.Answered = 0;
            group.Next = FinalChunk(final: final, group: group);
        });
    }
    // The fine cells along each axis a final lattice's coarse cell refines into at most: a union's own factor, or as many
    // as reach FineCell (in the group's units) floored by the group's tier, from two to the lattice's most refinement. A
    // lattice already at that spacing still refines twofold where its samples cannot resolve the surface at all
    // (SdfSampledLattice.Refine's essential cells: a sheet or gap thinner than a cell, two patches in one cell): those lose
    // a feature's whole extent, not a fraction of a cell, so no tier's pixel bound covers them; with no region, only those
    // cells refine.
    private static (int Split, int Axis) FactorOf(FinalLattice final) {
        var cell = final.Lattice.Cell;

        if (final.Factor > 0) {
            return (final.Factor, VectorFunctions.ComponentAxis(value: cell, component: VectorFunctions.MaxComponent(value: cell)));
        }

        var shortest = VectorFunctions.MinComponent(value: cell);
        var split = Math.Clamp(value: ((int)MathF.Ceiling(x: (shortest / MathF.Max(x: final.FineCell, y: final.TierCell)))), min: 2, max: final.MostRefinement);

        return (split, VectorFunctions.ComponentAxis(component: shortest, value: cell));
    }

    // The workspace bytes a final lattice's bake holds at once, per sample its band stores, per cell its band keeps
    // (SdfLatticeBand) and per fine sample: a stored sample's value and material; a kept cell's gradient sample, its
    // refinement state and contour; the fine samples' keys, values, materials and points, and the crossing and gradient
    // rounds' points. The fine estimate includes up to four slots per sample: one per holder along a coarse edge.
    private const long WorkspaceBytesPerStoredSample = (sizeof(float) + sizeof(int));
    private const long WorkspaceBytesPerCell = 88;
    private const long WorkspaceBytesPerFineSample = ((WorkspaceBytesPerStoredSample + WorkspaceBytesPerCell) + (4 * sizeof(int)));

    // Let detected sheets use a finer split when a part's ordinary grid still leaves room above the bake's fine spacing.
    // A finer virtual grid also subdivides transition cells, so keep a lattice already near that spacing on its own grid.
    // A lattice past its group's floor (FinalLattice.PastFloor) splits a sheet's cells no finer than PastFloorThinShare of
    // its tier's cell: the view that demanded the tier resolves no finer, and a sheet split to the bake's fine spacing
    // would cost such a rung the triangles the tier exists to drop.
    private static int ThinSplit(FinalLattice final, int factor) {
        var cell = final.Lattice.Cell;
        var shortest = VectorFunctions.MinComponent(value: cell);
        var finest = (final.PastFloor ? MathF.Max(x: final.FineCell, y: (final.TierCell * PastFloorThinShare)) : final.FineCell);

        while ((factor <= (MaxDetailRefinement / 2)) && (shortest >= ((2 * factor) * finest))) { factor *= 2; }

        return factor;
    }

    // The share of its tier's cell a lattice past its group's floor splits a sheet's cells to at the finest.
    private const float PastFloorThinShare = 0.25f;

    // A final lattice's simultaneous peak: its band's samples and cells, the tables its sampled lattice keeps over the
    // whole volume once planned (SdfSampledLattice.VolumeBytes: its crossing marks and fine sign cache), and the fine
    // samples its refinement measures: the count given, else the plan's bound of them (FinalLattice.PlannedFine, which
    // bounds what RefinePlanned measures), else the bound its band's cells and factor allow
    // (SdfSampledLattice.FineSampleBound).
    private static long PeakOf(FinalLattice final, long? fineSamples = null) {
        var band = final.Band;
        var fine = (fineSamples ?? (final.PlannedFine ?? SdfSampledLattice.FineSampleBound(band: band, factor: ThinSplit(final: final, factor: FactorOf(final: final).Split))));

        var geometry = ((final.Sampled is { Geometry: not null } sampled)
            ? (sampled.CrossingWorkspaceBytes + SdfGeometryPackets.Bytes(kind: SdfGeometryKind.Crossings, rows: SdfGeometryPackets.MaxRows)) : 0L);

        return checked((((((band.StoredSamples * WorkspaceBytesPerStoredSample) + (band.CellCapacity * WorkspaceBytesPerCell)) + (final.Sampled?.VolumeBytes ?? 0L)) + (fine * WorkspaceBytesPerFineSample)) + geometry));
    }
    // What a group's admission reserves for its final lattice: its band's samples while its slabs are sampled
    // (SampledPeakOf), and the sampled lattice's plan masks (SdfSampledLattice.PlanBytes), since the refinement is planned
    // as the last slab lands, before the queue's door reserves the refinement's peak.
    private static long AdmissionPeakOf(FinalLattice final) => checked((SampledPeakOf(final: final) + SdfSampledLattice.PlanBytes(band: final.Band)));

    // The next chunk of a group's fine samples or surface rows, as many as a frame's share of field evaluations takes. A
    // surface row's search runs whole in the surface kernel (SdfSampledLattice.SurfaceRows), so the rows take one round
    // trip however many probes their searches take; a chunk is priced at SurfaceProbes probes a row. Gradient taps are
    // spaced by the contour's finest cell. The rows' searches prove edges empty by the adopted field's step scale: a
    // group's lattice lies in the world's frame or rigidly in its slot's, so the field's Lipschitz bound holds there.
    private const int SurfaceChunkRows = (LatticeTaps / (SdfMeshBakeRequest.GradientCost * SdfMeshBakeRequest.SurfaceProbes));

    private SdfMeshBakeRequest FinalChunk(Group group, FinalLattice final) {
        var surface = (final.Stage == FinalStage.Surface);
        var count = (surface ? final.Points.Length : Math.Min(val1: LatticeTaps, val2: (final.Points.Length - final.Answered)));

        return RequestOf(cell: final.Sampled!.ContourCell, dims: (count, 1, 1), gradients: surface, group: group, origin: Vector3.Zero) with {
            WithMaterial = !surface,
            Points = (surface ? final.Points : final.Points.Slice(start: final.Answered, length: count)),
            Edges = (surface ? final.Edges : default),
            SurfaceIso = (surface ? final.Iso : 0f),
            StepScale = ((surface && (Volatile.Read(location: ref m_program) is { } program)) ? program.StepScale : 0f),
        };
    }
    // Answers fine samples or surface rows. The surface rows are chosen on the thread pool once the fine samples are
    // answered; once every row is answered, the group contours there.
    private void AnswerFinal(Group group, FinalLattice final, int samples, Answer answer) {
        var sampled = final.Sampled!;

        Consume(answer: answer, steps: Apply(), complete: () => AppliedFinal(final: final, group: group, samples: samples));

        IEnumerable<bool> Apply() {
            var fine = (final.Stage == FinalStage.Refinement);
            var stride = (fine ? 8192 : 512);

            for (var at = 0; (at < samples); at += stride) {
                var count = Math.Min(val1: stride, val2: (samples - at));
                var values = answer.Values.Slice(length: count, start: at);

                if (fine) {
                    sampled.AnswerRefinement(first: (final.Answered + at), values: values, materials: answer.Materials.Slice(length: count, start: at), iso: final.Iso);
                } else {
                    var words = (answer.Gradients.Length / samples);

                    sampled.AnswerSurface(first: (final.Answered + at), values: values, answers: answer.Gradients.Slice(length: (count * words), start: (at * words)));
                }
                yield return false;
            }
        }
    }
    private void AppliedFinal(Group group, FinalLattice final, int samples) {
        final.Answered += samples;
        Publish(group: group, site: BakeGate.Final, apply: () => {
            group.InFlight = false;
            if (!RefinementIsCurrent(final: final, group: group) || !GroupList.Holds(group: group)) { return; }
            m_accounts.KindSamples[((int)((final.Stage == FinalStage.Refinement) ? BakeKind.Fine : BakeKind.Surface))] += samples;
            if (final.Stage == FinalStage.Refinement) { Library.Cache.Add(amount: samples, kind: SdfMeshCache.FineSamples); }
            if ((final.Stage == FinalStage.Refinement) && (final.Answered < final.Points.Length)) {
                group.Next = FinalChunk(final: final, group: group);
                return;
            }

            group.Next = null;
            group.Contouring = true;
            if (final.Stage == FinalStage.Refinement) {
                ScheduleChooseSurface(final: final, group: group);
                return;
            }

            if (final.Answered < final.SurfaceRows) {
                // Only an answered ticket reaches here. A returned request keeps its input
                // unchanged for checkpoint lookup, retry or another dispatch.
                ScheduleStage(group, () => PublishSurface(final: final, group: group));
                return;
            }
            ScheduleContour(final: final, group: group);
        });
    }
    private void ChooseSurface(Group group, FinalLattice final) {
        var sampled = final.Sampled!;

        if (sampled.NearPending) {
            ChooseNear(final: final, group: group);
            return;
        }

        var started = SdfMeshBakeReport.StageStart.Now();
        // The rows' listing is resumable work (SdfSampledLattice.BeginSurfaceRowsPlan), run from resume points across the
        // stage's units (Advance), the running stage owning the final lattice meanwhile.
        final.Points = default;
        var planning = sampled.BeginSurfaceRowsPlan(maximumRows: SurfaceChunkRows);

        Advance(dropped: planning.Dispose, work: planning, then: () => {
            var surface = sampled.PlanSurfaceRows(maximumRows: SurfaceChunkRows);

            final.CrossingTicks = Account(detail: new(Count: surface.Rows, Dims: final.Lattice.Dims, Factor: sampled.Refinement, Measured: sampled.MeasuredCells),
                group: group, since: started, stage: BakeStage.Crossings);
            _ = Interlocked.Add(location1: ref m_accounts.NearMissed, value: sampled.NearCells.Missed);
            AwaitSurfaceRoom(final: final, group: group, surface: surface);
        });
    }
    // Every answer stays indexed until contouring, while only one ticket's input vectors
    // stand at a time. Later windows reuse that reservation without waiting for more room.
    private void AwaitSurfaceRoom(Group group, FinalLattice final, (int Rows, long Bytes, long ReleasedBytes) surface) {
        final.SurfaceRows = surface.Rows;
        final.Answered = 0;
        // The keys already price extraction. Under a host bar reserve the larger simultaneous peak
        // before buying any answers. Otherwise an impossible tier can fill millions of rows and
        // hold them through the entire exchange window only to give them all back.
        var peak = checked((group.Memory.Bytes + surface.Bytes));

        if (LandsAhead && HostAccount.BoundsAuthoring) {
            peak = checked((peak + Math.Max(val1: 0L, val2: (ExtractionBytes(lattice: final.Sampled!) - surface.ReleasedBytes))));
        }
        SdfMeshBakeReport.Workspace(contour: final.Sampled!.ContourWorkspaceBytes, held: group.Memory.Bytes, lattice: final.Sampled!,
            packet: ((final.Sampled!.Geometry is null) ? 0L : SdfGeometryPackets.Bytes(kind: SdfGeometryKind.Contour, rows: SdfGeometryPackets.MaxContourRows)),
            peak: peak, released: surface.ReleasedBytes, residency: Residency, selector: group.Selector, surface: surface.Bytes, tier: group.Tier);
        Refinement.Enqueue(bake: this, group: group, final: final, peak: peak,
            run: static (bake, group, final) => bake.PublishSurface(final: final, group: group));
    }
    private static long ExtractionBytes(SdfSampledLattice lattice) => checked((lattice.ContourWorkspaceBytes +
        ((lattice.Geometry is null) ? 0L : SdfGeometryPackets.Bytes(kind: SdfGeometryKind.Contour, rows: SdfGeometryPackets.MaxContourRows))));
    // List the next window on a worker. Nothing can take the group until this input is complete.
    private void PublishSurface(Group group, FinalLattice final) {
        if (!RefinementIsCurrent(final: final, group: group)) { return; }
        var started = SdfMeshBakeReport.StageStart.Now();
        var listing = final.Sampled!.BeginSurfaceRows(first: final.Answered, maximumRows: SurfaceChunkRows);

        Advance(work: listing, then: () => SurfaceListed(final: final, group: group, started: started), dropped: listing.Dispose);
    }
    private void SurfaceListed(Group group, FinalLattice final, SdfMeshBakeReport.StageStart started) {
        var sampled = final.Sampled!;

        if (final.Answered == 0) {
            _ = Interlocked.Add(location1: ref m_accounts.CertifiedFine, value: sampled.CertifiedSamples);
            _ = Interlocked.Add(location1: ref m_accounts.CertifiedGradientCells, value: sampled.CertifiedGradientCells);
            if (!LandsAhead || !HostAccount.BoundsAuthoring) { NarrowWork(group: group, peak: group.Memory.Bytes); }
        }
        (final.Points, final.Edges) = sampled.ListedSurfaceRows;
        final.Stage = FinalStage.Surface;
        final.CrossingTicks += Account(detail: new(Count: final.Points.Length, Dims: final.Lattice.Dims, Factor: sampled.Refinement, Measured: sampled.MeasuredCells),
            group: group, since: started, stage: BakeStage.Crossings);
        if (group.Surface is { } surface) {
            final.SurfaceCounts = surface.Crossings(points: final.Points.Span, reach: final.Lattice.Cell.Length(), counts: final.SurfaceCounts);
        }
        if ((final.Answered + final.Points.Length) == final.SurfaceRows) {
            m_accounts.SurfaceWork(column: 0, total: final.CrossingTicks, counts: final.SurfaceCounts);
        }
        Publish(group: group, site: BakeGate.Crossings, apply: () => {
            group.Contouring = false;
            if (!RefinementIsCurrent(final: final, group: group) || !GroupList.Holds(group: group)) { return; }
            if (final.SurfaceRows == 0) {
                group.Next = null;
                group.Contouring = true;
                ScheduleContour(final: final, group: group);
                return;
            }
            group.Next = FinalChunk(final: final, group: group);
        });
    }
    // Chooses the second round of a lattice whose region cells measure in two (SdfSampledLattice.RefineNear), on the
    // worker that answered the first round's last chunk, and narrows the group's reservation from the plan's bound to both
    // rounds' fine samples. The round's points are measured next, as the first round's were; with none, the surface rows
    // are chosen at once.
    private void ChooseNear(Group group, FinalLattice final) {
        var sampled = final.Sampled!;
        var started = SdfMeshBakeReport.StageStart.Now();
        var before = sampled.FineCauses;
        var steps = sampled.BeginRefineNear();

        Advance(dropped: steps.Dispose, then: Chosen, work: steps);

        void Chosen() {
            var points = sampled.RefinedPoints;

            var (measured, interpolated, _) = sampled.NearCells;

            AccountFineCauses(before: before, after: sampled.FineCauses);
            _ = Interlocked.Add(location1: ref m_accounts.NearMeasured, value: measured);
            _ = Interlocked.Add(location1: ref m_accounts.NearInterpolated, value: interpolated);
            Account(detail: new(Count: points.Length, Dims: final.Lattice.Dims, Factor: sampled.Refinement, Measured: sampled.MeasuredCells), group: group, since: started, stage: BakeStage.Prepare);
            NarrowWork(group: group, peak: PeakOf(final: final, fineSamples: sampled.MostFineSamples));
            if (points.Length == 0) {
                ChooseSurface(final: final, group: group);
                return;
            }

            Publish(group: group, site: BakeGate.Prepare, apply: () => {
                group.Contouring = false;
                if (!GroupList.Holds(group: group)) { return; }
                final.Points = points;
                final.Answered = 0;
                group.Next = FinalChunk(final: final, group: group);
            });
        }
        // Adds the fine samples a refinement's round named to the bake's accounts, by why their cells were measured: the
        // lattice's causes after the round less those before it (SdfSampledLattice.FineCauses counts every round's).
    }
    private void AccountFineCauses((long Thin, long Patches, long Region, long Gap) before, (long Thin, long Patches, long Region, long Gap) after) {
        _ = Interlocked.Add(location1: ref m_accounts.FineThin, value: (after.Thin - before.Thin));
        _ = Interlocked.Add(location1: ref m_accounts.FinePatches, value: (after.Patches - before.Patches));
        _ = Interlocked.Add(location1: ref m_accounts.FineRegion, value: (after.Region - before.Region));
        _ = Interlocked.Add(location1: ref m_accounts.FineGap, value: (after.Gap - before.Gap));
    }
    // Contours a group's final lattice, then queues the first round of points its materials are sampled at
    // (SdfMeshMaterialCut). The extraction is resumable work (SdfContourExtraction), run from resume points across the
    // stage's units (Advance), the lattice unchanged meanwhile. The running stage owns the final lattice, which the group
    // gives up under the gate with the next stage published, so the answer dispatcher selects that stage, and which that
    // publication frees; a stage that throws or that the pool drops leaves it to the group's release.
    private void Contour(Group group, SdfSampledLattice lattice) {
        var final = group.Final;

        group.DiagnosticCell = lattice.ContourCell;
        group.RefinedCells = lattice.MeasuredCells;
        var diagnostic = ((RefinementObserver is null) ? null : lattice.RefinementMap());
        var started = SdfMeshBakeReport.StageStart.Now();
        // What the contour holds past what the group held before it, against its estimate (ContourWorkspaceBytes), so the
        // done line shows how well the contour's door sized it: its peak across every unit it ran in.
        var crossings = lattice.CrossingEdgeCount;
        var estimate = lattice.ContourWorkspaceBytes;

        _ = group.Memory.TakeSpanPeaks();
        var before = group.Memory.Bytes;
        var run = lattice.BeginContour(diagnostic: diagnostic, helpersIdle: PoolFork.Idle, products: group.ContourProducts);
        var extraction = new Refusable(work: run);

        Advance(dropped: run.Dispose, work: extraction, then: () => {
            SdfContour? contour = null;

            if (extraction.Refusal is { } refusal) {
                SdfMeshBakeReport.Refused(refusal: refusal, selector: group.Selector);
            } else {
                contour = run.Take();
                if (diagnostic is not null) { RefinementObserver?.Invoke(arg1: group.Selector, arg2: diagnostic); }
            }
            run.Dispose();
            Contoured(before: before, contour: contour, crossings: crossings, estimate: estimate, final: final, group: group, lattice: lattice, started: started);
        });
    }
    // Ends a group's contour once its extraction has ended: accounts it, finds the vertices its field check measures and
    // publishes the group's next step.
    private void Contoured(Group group, FinalLattice? final, SdfSampledLattice lattice, SdfContour? contour, long before, int crossings, long estimate, SdfMeshBakeReport.StageStart started) {
        var span = group.Memory.TakeSpanPeaks();

        m_accounts.Contoured(crossings: crossings, estimate: estimate, held: (span.Held - before));
        var ticks = Account(detail: new(Count: contour?.QuadCount, Factor: lattice.Refinement, Measured: lattice.MeasuredCells), group: group, overrun: span.PastReservation, since: started, stage: BakeStage.Contour);

        m_accounts.SurfaceWork(column: 1, total: ticks, counts: ((contour is null) ? default : (group.Surface?.Quads(contour: contour, reach: lattice.ContourCell.Length()) ?? default)));

        var empty = ((contour is null) || (contour.QuadCount == 0));
        ReadOnlyMemory<int> creases = default;

        var preparing = new SdfLatticeSteps(Prepare());

        Advance(work: preparing, then: () => PublishContour(contour: contour, creases: creases, empty: empty, final: final, group: group), dropped: preparing.Dispose);

        IEnumerable<bool> Prepare() {
            if (empty) {
                if (contour is not null) { StoreEmpty(group: group); }
            } else if (contour is not null) {
                using var found = new OwnedBuffer<int>(allocator: group.Allocator, observer: group.Memory);
                // If the shift alone puts the shell more than half a cell from the
                // surface, the sign bracket does not pin ordinary points to the field
                // either. Give those points the same checked projection as the creases.
                var shifted = ((final is { Iso: > 0f }) && lattice.Certificate.Enabled &&
                    ((final.Iso * lattice.Certificate.StepScale) > (0.5f * VectorFunctions.MinComponent(value: lattice.ContourCell))));

                foreach (var _ in FindCreases(contour: contour, found: found, shifted: shifted)) { yield return false; }
                creases = RentedScope.Copy<int>(scope: group.ContourProducts, values: found.GetSpan());
                if (creases.Length > 0) {
                    group.Projection = new ContourProjection(allocator: group.Allocator, observer: group.Memory);
                    foreach (var _ in group.Projection.Prepare(contour: contour, allocator: group.Allocator, observer: group.Memory)) { yield return false; }
                    group.CreaseSpacing = lattice.ContourCell;
                    using var slope = lattice.BeginSurfaceSlope();

                    while (!slope.Advance(budget: StageJob.Budget)) { yield return false; }
                    group.CreaseSlope = lattice.SurfaceSlope();
                    group.CreaseIso = (final?.Iso ?? 0f);
                    group.Points.Resize(creases.Length, clear: false, preserve: false);
                    group.CreaseTolerances.Resize(creases.Length, clear: false, preserve: false);
                    for (var index = 0; (index < creases.Length); index++) {
                        if ((index & 255) == 255) { yield return false; }
                        var vertex = creases.Span[index];
                        var position = new Vector3(x: contour.Positions.Span[(3 * vertex)], y: contour.Positions.Span[((3 * vertex) + 1)], z: contour.Positions.Span[((3 * vertex) + 2)]);

                        group.Points[index] = new Vector4(value: position, w: 1f);
                        group.CreaseTolerances[index] = (CreaseTolerance * lattice.CellAt(point: position));
                    }
                }
            }
        }
    }
    private void PublishContour(Group group, FinalLattice? final, SdfContour? contour, bool empty, ReadOnlyMemory<int> creases) {
        Publish(group: group, site: BakeGate.Contour, apply: () => {
            group.Contouring = false;
            group.Final = null;
            final?.Dispose();
            // A crease answer needs only the retained contour and projection. The lattice and the extraction's
            // temporary planes must stop counting against every producer's start window as soon as they are gone.
            var retained = group.Memory.Bytes;

            NarrowWork(group: group, peak: retained);
            group.Memory.SetWorkspacePayload(bytes: retained);
            if (empty) {
                if (contour is null) {
                    CompleteDraw(group, SdfProductOutcome.ShapeRefused, reason: "contour refused");
                    return;
                }
                CompleteDraw(group, SdfProductOutcome.Empty, reason: "contour empty");
                return;
            }
            group.Contour = contour;
            if (creases.Length == 0) {
                group.Contouring = true;
                ScheduleSplit(group: group);
                return;
            }
            group.Creases = creases;
            group.PointsAnswered = 0;
            group.Next = PointsChunk(gradients: true, group: group);
        });
    }
    // The vertices a contour's field check measures (AnswerCreases): every vertex no crossing pins to the surface.
    private static ReadOnlyMemory<int> CreaseVertices(SdfContour contour, IAllocationObserver? workspace, IAllocator? allocator, RentedScope? products = null) {
        using var found = new OwnedBuffer<int>(allocator: allocator, observer: workspace);

        foreach (var _ in FindCreases(contour, found)) { }
        return RentedScope.Copy<int>(scope: products, values: found.GetSpan());
    }
    private static IEnumerable<bool> FindCreases(SdfContour contour, OwnedBuffer<int> found, bool shifted = false) {
        for (var vertex = 0; (vertex < contour.VertexCount); vertex++) {
            if ((vertex & 1023) == 1023) { yield return false; }
            if (shifted || Solved(contour: contour, vertex: vertex)) { found.Add(item: vertex); }
        }
    }
    private static bool Solved(SdfContour contour, int vertex) =>
        (((vertex < contour.Features.Length) && contour.Features.Span[vertex]) ||
        ((vertex < contour.Solved.Length) && contour.Solved.Span[vertex]));
    // The next chunk of the vertices a group's field check measures (gradients at taps the crease spacing apart) or of its
    // material points (values alone), as many as a frame's share of field evaluations takes.
    private static SdfMeshBakeRequest PointsChunk(Group group, bool gradients) {
        var count = Math.Min(val1: (group.Points!.Length - group.PointsAnswered), val2: (LatticeTaps / (gradients ? SdfMeshBakeRequest.GradientCost : 1)));

        return RequestOf(cell: (gradients ? group.CreaseSpacing : Vector3.One), dims: (count, 1, 1), gradients: gradients, group: group, origin: Vector3.Zero) with {
            MaterialOnly = !gradients,
            Points = group.Points.Memory.Slice(start: group.PointsAnswered, length: count),
        };
    }
    // Answers a chunk of a group's field check with the field's value and gradient at each vertex no crossing pins to the
    // surface (SdfContour.Features and SdfContour.Solved): a vertex its crossings' tangent planes placed, and a refined
    // cell's merged vertex. The planes meet on the surface only at a sharp crease: where an edge is rounded by a fillet,
    // chamfer or rounding near the cell's size (a smooth blend's), a cell whose crossings all lie on the two faces puts its
    // vertex at the faces' meeting line, proud of the rounding, while a neighbour with a crossing on the rounding puts its
    // own there, so the rim steps in and out from cell to cell and its flat faces dent where the vertices beside it split.
    // A vertex the field puts farther off the surface than CreaseTolerance of the contour's cell moves onto the surface
    // along the gradient, takes the gradient for its normal and is no crease, except one the contour put inside its cell
    // beside a sharp convex crease past it (SdfContour.Beside) that the field puts inside the solid: moved onto the face
    // nearer it, its quads still turn across the crease, and as no crease its face's normal would shade the other face's
    // quads up to 90 degrees off, where a vertex proud of a rounding lies outside. A vertex whose gradient reads shorter
    // than KinkGradient of the field's typical slope sits on a crease the gradient's taps straddle and stays, and so does
    // one whose gradient turns away from the way its own triangles face: inside a union, the field of a layer thinner than
    // a cell (a slab's ceiling finish, a tread on its riser) measures to the face it shares with its neighbour, so its
    // gradient points at that seam, and the move would lift the vertex off the surface onto it. Once every vertex is answered, the
    // contour splits at the creases that remain on the thread pool. Every movement is clipped before an incident
    // triangle reverses its original facing; an incomplete projection keeps its original crease and shading normal.
    private void AnswerCreases(Group group, int samples, Answer answer) {
        var contour = group.Contour!;
        var step = VectorFunctions.MinComponent(value: group.CreaseSpacing);
        var fallbackTolerance = (CreaseTolerance * step);
        var support = (0.25f * step);
        var softened = 0;

        Consume(answer: answer, steps: Project(), complete: () => ProjectedCreases(group: group, samples: samples, softened: softened));

        IEnumerable<bool> Project() {
            for (var index = 0; (index < samples); index++) {
                if ((index & 63) == 63) { yield return false; }
                var gradients = answer.Gradients;
                var tolerances = group.CreaseTolerances.GetSpan();
                var at = (group.PointsAnswered + index);
                var vertex = group.Creases!.Value.Span[at];
                var tolerance = ((at < tolerances.Length) ? tolerances[at] : fallbackTolerance);
                var gradient = new Vector3(x: gradients[(3 * index)], y: gradients[((3 * index) + 1)], z: gradients[((3 * index) + 2)]);
                // A rung beyond the floor needs its full outward offset to find every
                // component. Once connected, a solved point can return toward the
                // authored surface within its facing cone. Keep at least a quarter of the
                // offset. Keep all of it where dividing by a weak local slope would
                // more than double the move estimated from the lattice as a whole.
                var iso = group.CreaseIso;

                if (iso > 0f) {
                    var slope = gradient.Length();

                    if (slope >= (0.5f * group.CreaseSlope)) {
                        var minimum = (Solved(contour: contour, vertex: vertex) ? 0.25f : 0.5f);

                        iso = Math.Clamp(max: iso, min: (minimum * iso), value: (support * slope));
                    }
                }
                softened += (ProjectCrease(contour: contour, gradient: gradient, projection: group.Projection!, slope: group.CreaseSlope, tolerance: tolerance, value: (answer.Values[index] - iso), vertex: vertex) ? 1 : 0);
            }
        }
    }
    private void ProjectedCreases(Group group, int samples, int softened) {
        group.PointsAnswered += samples;

        var more = (group.PointsAnswered < group.Points!.Length);

        if (!more) {
            group.Creases = null;
            group.Projection?.Dispose();
            group.Projection = null;
            group.Points.Resize(0);
            group.CreaseTolerances.Resize(0);
        }

        Publish(group: group, site: BakeGate.Creases, apply: () => {
            group.InFlight = false;
            if (!GroupList.Holds(group: group)) { return; }
            m_accounts.KindSamples[((int)BakeKind.Crease)] += samples;
            m_accounts.Softened += softened;
            if (more) {
                group.Next = PointsChunk(gradients: true, group: group);
                return;
            }
            group.Next = null;
            group.Contouring = true;
            ScheduleSplit(group: group);
        });
    }
    // A stage's scheduling is a method of its own: a lambda that captures a parameter makes its method allocate the
    // closure on entry, before any early return, and the answer methods return early on every chunk but a round's last.
    private void ScheduleLoad(Group group) => ScheduleStage(group: group, work: () => Load(group: group));
    private void ScheduleChooseSurface(Group group, FinalLattice final) => ScheduleStage(group: group, work: () => ChooseSurface(final: final, group: group));
    // By the last answer every ticket has consumed both vectors. Release the input and the
    // row-to-sample maps on a worker before growing this same admission for extraction.
    private void ScheduleContour(Group group, FinalLattice final) => ScheduleStage(group, () => {
        if (!RefinementIsCurrent(final: final, group: group)) { return; }
        var lattice = final.Sampled!;

        final.Points = final.Edges = default;
        var release = lattice.BeginReleaseSurfaceRows();

        Advance(work: release, then: () => WithWorkspace(group: group, extra: ExtractionBytes(lattice: lattice), work: () => Contour(group: group, lattice: lattice)), dropped: release.Dispose);
    });
    private void ScheduleSplit(Group group) => ScheduleStage(group, () =>
        WithWorkspace(group: group, extra: FinishBytes(contour: group.Contour!), work: () => Split(group: group)));
    private void ScheduleAdvance(Group group) => ScheduleStage(group: group, work: () => Advance(group: group));
    // Moves one vertex no crossing pins onto the field's surface by its value and gradient there, as AnswerCreases
    // describes; whether it moved.
    private static bool ProjectCrease(SdfContour contour, ContourProjection projection, int vertex, float value, Vector3 gradient, float tolerance, float slope) {
        var length = gradient.Length();

        if (!(length > (KinkGradient * slope))) { return false; }

        var distance = (value / length);

        if (!(MathF.Abs(x: distance) > tolerance)) { return false; }
        gradient /= length;
        if (!(Vector3.Dot(vector1: gradient, vector2: projection.Outward(vertex: vertex)) > 0f)) { return false; }
        var beside = ((vertex < contour.Beside.Length) ? contour.Beside.Span[vertex] : ((sbyte)0));
        var cut = (((beside == -1) && (distance < 0f)) || ((beside == 1) && (distance > 0f)));
        var point = projection.Move(amount: out var amount, contour: contour, displacement: (-distance * gradient), vertex: vertex);

        if (!(amount > 0f)) { return false; }
        contour.Positions.Span[(3 * vertex)] = point.X;
        contour.Positions.Span[((3 * vertex) + 1)] = point.Y;
        contour.Positions.Span[((3 * vertex) + 2)] = point.Z;
        if ((MathF.Abs(x: distance) * (1f - amount)) <= tolerance) {
            if ((vertex < contour.Features.Length) && !cut) { contour.Features.Span[vertex] = false; }
            contour.Normals.Span[(3 * vertex)] = gradient.X;
            contour.Normals.Span[((3 * vertex) + 1)] = gradient.Y;
            contour.Normals.Span[((3 * vertex) + 2)] = gradient.Z;
        }

        return true;
    }
    // Splits a group's contour at its creases, then queues the first round of points its materials are sampled at
    // (SdfMeshMaterialCut).
    private void Split(Group group) {
        var started = SdfMeshBakeReport.StageStart.Now();

        // Direct projections shape the weld. Regional projections check the complete
        // mesh in one field walk after material and shell cuts have fixed its topology.
        var field = (((group.CreaseIso == 0f) && group.TryGetProjectedEvaluator(field: group.FieldCount, evaluator: out var projected))
            ? projected : null);
        var finishing = group.Contour!.BeginFinish(cell: group.DiagnosticCell, workspace: group.Memory, allocator: group.Allocator,
            field: ((field is { IndexesRegions: false }) ? field : null));

        Advance(work: finishing, then: () => Materials(group: group, contour: finishing.Take(), started: started, field: field), dropped: finishing.Dispose);
    }
    private void Materials(Group group, SdfContour contour, SdfMeshBakeReport.StageStart started, SdfFieldEvaluator? field) {
        var cut = new SdfMeshMaterialCut(allocator: group.Allocator, contour: contour, owner: group.Memory,
            uniform: (((group.MaterialOrder.Length == 1) && group.Geometry.MaterialsClosed) ? group.MaterialOrder[0] : null)) {
            SeamField = ((field is null) ? null : (field, VectorFunctions.MinComponent(value: group.DiagnosticCell))),
        };

        var remaining = 0;

        group.Cut = cut;
        var preparation = new SdfLatticeSteps(PrepareCut());

        Advance(work: preparation, then: () => StartRound(gate: BakeGate.Split, group: group, points: remaining), dropped: preparation.Dispose);
        IEnumerable<bool> PrepareCut() {
            var writing = cut.BeginPoints(into: group.Points);

            while (!writing.Advance(budget: StageJob.Budget)) { yield return false; }
            var points = writing.Count;
            var decided = 0;
            var walks = 0;

            try {
                if (points > 0) {
                    foreach (var _ in DecideMaterials(group: group, points: points, completed: (count, visited) => (decided, walks) = (count, visited))) {
                        yield return false;
                    }
                }
            } finally { group.ReleaseProjectedField(); }
            points -= decided;
            while ((points == 0) && (group.PointDecided.Length > 0)) {
                yield return false;
                var answering = cut.BeginAnswer(materials: group.PointDecided.Memory);

                while (!answering.Advance(budget: StageJob.Budget)) { yield return false; }
                group.PointDecided.Resize(clear: false, length: 0, preserve: false);
                writing = cut.BeginPoints(into: group.Points);
                while (!writing.Advance(budget: StageJob.Budget)) { yield return false; }
                points = writing.Count;
            }
            Account(group: group, since: started, stage: BakeStage.Split);
            _ = Interlocked.Add(location1: ref m_accounts.MaterialsDecided, value: decided);
            _ = Interlocked.Add(location1: ref m_accounts.MaterialWalks, value: walks);
            group.Contour = contour;
            remaining = points;
        }
    }
    private void StartRound(Group group, int points, BakeGate gate) {
        if (points == 0) {
            ResumeBuild(group: group);
            return;
        }
        group.PointMaterials.Resize(points, clear: false, preserve: false);
        group.PointsAnswered = 0;
        Publish(group: group, site: gate, apply: () => {
            group.Contouring = false;
            if (!GroupList.Holds(group: group)) { return; }
            group.Next = PointsChunk(gradients: false, group: group);
        });
    }
    // Answers a chunk of a group's material points; once a round's every point is answered, its material cut takes them
    // on the thread pool (Advance).
    private void AnswerPoints(Group group, in SdfMeshBakeRequest request, ReadOnlySpan<int> materials) {
        materials[..request.Samples].CopyTo(destination: group.PointMaterials.GetSpan()[group.PointsAnswered..]);
        group.PointsAnswered += request.Samples;

        var samples = request.Samples;

        Publish(group: group, site: BakeGate.Points, apply: () => {
            group.InFlight = false;
            if (!GroupList.Holds(group: group)) { return; }
            m_accounts.KindSamples[((int)BakeKind.Material)] += samples;
            if (group.PointsAnswered < group.Points!.Length) {
                group.Next = PointsChunk(gradients: false, group: group);
                return;
            }

            group.Next = null;
            group.Contouring = true;
            ScheduleAdvance(group: group);
        });
    }

    // The edge, in contour cells, of the boxes the material cut's first round is decided in: each box the round's points
    // fall in costs one walk of the group's CPU field.
    private const int MaterialBoxCells = 8;
    // The walks a group's material decision takes before judging whether they pay, and the points each walk must decide on
    // average for it to go on walking.
    private const int MaterialTrialWalks = 32;
    private const int MaterialWalkPoints = 8;

    // Decides the material cut's first-round points that lie in a box whose every point the group's CPU field proves reads
    // one material (SdfFieldEvaluator.TryUniformMaterial), on the worker running the group's stage. Their materials go in
    // PointDecided (-1 for a point the round samples) and group.Points keeps the rest, in their order; returns how many it
    // decided and the walks it took. A group with no CPU field for the bake's field version decides none.
    //
    // Invariant: a decided point's material is the one the field's own walk answers there, so the cut reads the round as
    // the fully sampled one. Enforced by TryUniformMaterial alone, the only source of a decided material, whose walk keeps
    // every shape that can win at a point of the box. Where it stops: the CPU field is the render reading of the group's
    // admitted-subtree projection used by the bounds, so a group whose GPU field the CPU cannot see samples every point.
    private IEnumerable<bool> DecideMaterials(Group group, int points, Action<int, int> completed) {
        if (!group.TryGetProjectedEvaluator(field: group.FieldCount, evaluator: out var evaluator) || (evaluator is null)) { yield break; }

        var cell = group.DiagnosticCell;
        var side = (MaterialBoxCells * VectorFunctions.MinComponent(value: cell));

        if (!(side > 0f)) { yield break; }


        var decided = group.PointDecided;
        using var xy = new OwnedLongMap<int>(group.Allocator, group.Memory);
        using var boxes = new OwnedLongMap<int>(group.Allocator, group.Memory);
        var walks = 0;
        var count = 0;
        var kept = 0;
        // Past every float position a point carries and the sampler reads it at.
        var pad = new Vector3(value: (side / 64f));

        decided.Resize(clear: false, length: points, preserve: false);
        for (var index = 0; (index < points); index++) {
            if ((index & 31) == 0) { yield return false; }
            var span = group.Points.GetSpan()[..points];
            var point = new Vector3(x: span[index].X, y: span[index].Y, z: span[index].Z);
            var key = (((int)MathF.Floor(x: (point.X / side))), ((int)MathF.Floor(x: (point.Y / side))), ((int)MathF.Floor(x: (point.Z / side))));

            var packed = PackedIntPair.Pack(high: xy.NumberOf(key: PackedIntPair.Pack(high: key.Item1, low: key.Item2)), low: key.Item3);

            if (!boxes.TryGetValue(key: packed, value: out var material)) {
                var low = (new Vector3(x: key.Item1, y: key.Item2, z: key.Item3) * side);
                // A group whose boxes hold several materials pays a walk for few points: past MaterialTrialWalks, it
                // walks on only while each walk decides MaterialWalkPoints points.
                var worth = ((walks < MaterialTrialWalks) || (count >= (MaterialWalkPoints * walks)));

                walks += (worth ? 1 : 0);
                material = ((worth && evaluator.TryUniformMaterial(lower: SdfMeshAudit.Fixed(point: (low - pad)), material: out var found, upper: SdfMeshAudit.Fixed(point: ((low + new Vector3(value: side)) + pad)))) ? found : -1);
                boxes.Add(key: packed, value: material);
            }
            decided[index] = material;
            if (material >= 0) {
                count++;
            } else {
                span[kept++] = span[index];
            }
        }
        if (count == 0) {
            decided.Resize(clear: false, length: 0, preserve: false);
        } else {
            group.Points.Resize(length: kept, clear: false);
        }

        completed(count, walks);
    }
    // A round's materials as the cut takes them: the decided points' with the sampled points' answers in their places.
    private static ReadOnlyMemory<int> RoundMaterials(Group group) {
        if (group.PointDecided.Length == 0) { return group.PointMaterials.Memory; }

        var decided = group.PointDecided.GetSpan();
        var sampled = group.PointMaterials.GetSpan();
        var next = 0;

        for (var index = 0; (index < decided.Length); index++) {
            if (decided[index] < 0) { decided[index] = sampled[next++]; }
        }

        return group.PointDecided.Memory;
    }
    // Hands a round's materials to the group's cut, then queues its next round, or meshes the group once none is left. The
    // answer and the next round's points are resumable work (SdfMeshMaterialCut.Answering, Writing), run from resume
    // points across the stage's units (Advance), the round's materials and points unchanged meanwhile.
    private void Advance(Group group) {
        var cut = group.Cut!;
        var started = SdfMeshBakeReport.StageStart.Now();

        Advance(work: cut.BeginAnswer(materials: RoundMaterials(group: group)), then: () => {
            group.PointDecided.Resize(clear: false, length: 0, preserve: false);

            var writing = cut.BeginPoints(into: group.Points);

            Advance(work: writing, then: () => {
                Account(group: group, since: started, stage: BakeStage.Cut);
                StartRound(gate: BakeGate.Advance, group: group, points: writing.Count);
            });
        });
    }
    // Builds a group's mesh from its contour, cut along its material boundaries: resumable work
    // (SdfMeshMaterialCut.Building) run from resume points across the stage's units (Advance), the cut kept until it ends.
    private void Build(Group group) {
        var started = SdfMeshBakeReport.StageStart.Now();
        SdfMeshMaterialCut.Building building;

        try {
            building = group.CutBuild ??= group.Cut!.BeginBuild(products: group.MeshProducts, sampleFans: SamplesOnGpu);
        } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
            SdfMeshBakeReport.Refused(refusal: exception.Message, selector: group.Selector);
            Built(group: group, mesh: null, started: started);
            return;
        }

        var cut = new Refusable(work: building);

        Advance(dropped: building.Dispose, work: cut, then: () => {
            SdfMesh? mesh = null;

            if (cut.Refusal is { } refusal) {
                SdfMeshBakeReport.Refused(refusal: refusal, selector: group.Selector);
            } else if (building.FanProbes is { Complete: false } probes) {
                Account(group: group, since: started, stage: BakeStage.Cut);
                var points = probes.Points;
                var request = RequestOf(group, new Vector3(value: (probes.TapSpacing / SdfMeshBakeTaps.SpacingShare)),
                    (points.Length, 1, 1), gradients: true, origin: Vector3.Zero) with { Points = points };

                Publish(group: group, site: BakeGate.Advance, apply: () => {
                    group.Contouring = false;
                    if (GroupList.Holds(group: group)) { group.Next = request; }
                });
                return;
            } else {
                mesh = building.Take();
            }
            group.CutBuild = null;
            building.Dispose();
            Built(group: group, mesh: mesh, started: started);
        });
    }
    // The ticket keeps the cut and its points alive, exactly as for material rounds. Finish
    // reading the answer before resuming the build, which reuses the same window.
    private void AnswerFans(Group group, SdfFanProbes probes, int samples, Answer answer) {
        Consume(answer: answer, steps: Read(), complete: () => Publish(group: group, site: BakeGate.Points, apply: () => {
            group.InFlight = false;
            if (!GroupList.Holds(group: group)) { return; }
            m_accounts.KindSamples[((int)BakeKind.Fan)] += samples;
            group.Next = null;
            group.Contouring = true;
            ScheduleStage(group, () => Build(group: group));
        }));

        IEnumerable<bool> Read() {
            const int Step = (256 * SdfFanProbes.RowsPerFace);

            for (var first = 0; (first < samples); first += Step) {
                var count = Math.Min(val1: Step, val2: (samples - first));

                probes.Answer(values: answer.Values.Slice(length: count, start: first),
                    gradients: MemoryMarshal.Cast<float, Vector3>(span: answer.Gradients).Slice(length: count, start: first));
                yield return false;
            }
        }
    }
    // Ends a group's material cut once its build has ended: lets the contour and the cut go, skins the mesh, keeps its
    // checkpoint and lands it from a resume point.
    private void Built(Group group, SdfMesh? mesh, SdfMeshBakeReport.StageStart started) {
        Account(group: group, since: started, stage: BakeStage.Cut);

        var edges = group.Cut!.Edges;

        group.Contour = null;
        group.Creases = null;
        group.Cut = null;
        group.ReleaseContourProducts();
        // The CPU influence reading propagates owners through composition once per exact position. Copies at a
        // crease or material cut carry the same motion, independently of their normals. It reads the group's own
        // instructions (SdfMeshSkinSource), so the skin stays a function of the geometry the mesh is stored under.
        _ = Interlocked.Add(location1: ref m_accounts.CutEdges, value: edges);
        if ((mesh is null) || (group.Skin is not { } skin)) { CheckpointContour(group: group, mesh: mesh); return; }

        SdfMesh? result = null;
        string? refusal = null;
        var binding = new SdfLatticeSteps(SdfMeshSkin.Bind(mesh: mesh, skin: skin, complete: (built, reason) => (result, refusal) = (built, reason)));

        Advance(work: binding, then: () => {
            if (result is null) {
                SdfMeshBakeReport.SkinSplit(selector: group.Selector, geometry: group.Sealed, reason: refusal);
                result = SdfMeshSkin.Split(skin: skin);
            }
            CheckpointContour(group: group, mesh: result);
        }, dropped: binding.Dispose);
    }
    private void CheckpointContour(Group group, SdfMesh? mesh) {
        // The optional skin's position weld and influence planes use the cut's reservation until binding ends.
        NarrowWork(group: group, peak: group.Memory.Bytes);
        if (mesh is not null) {
            mesh = mesh with { BakeCell = group.DiagnosticCell };
            if (CurrentCheckpoints(group: group) is { } keys) {
                // Checkpoint encoding reads all the original planes. Hold the group's products until the writer
                // has captured them, before simplification can release or reuse their storage.
                if (!group.QueueWork()) { return; }
                keys.Samples.Store.FinishMesh(write: () => {
                    try {
                        if (!group.Retired) { KeepCheckpoint(group, mesh, simplified: false); }
                    } catch (Exception exception) {
                        EnqueueStage(group, () => Fail(exception: exception, group: group), urgent: true);
                        return;
                    }
                    EnqueueStage(group, () => Land(group: group, mesh: mesh), urgent: true);
                });
                return;
            }
        }
        ResumeLand(group: group, mesh: mesh);
    }
    // The resume points of a group's landing (Resume), each its own method so a stage passing it allocates the closure
    // only there: a split stage that meshes the group at once, or an advance past its last round, runs the material cut's
    // build, the merge of the cut mesh, its levels and its publication into the library one after another, each tens of
    // milliseconds on a large mesh, so each starts a unit of its own once the stage's unit has held its worker for the
    // pool's bound, and the build, the merge (or the split) and the levels are resumable work besides, which runs from
    // their own resume points across the stage's units (Advance). What each carries is the group's state or a mesh no
    // claim holds yet, which the group's release lets go of as it does a stage's; a run the pool drops lets its workspace
    // go.
    private void ResumeBuild(Group group) => Resume(() => {
        group.ReleasePoints();
        WithWorkspace(group: group, extra: CutBytes(contour: group.Contour!, cut: group.Cut!), work: () => Build(group: group));
    });
    private void ResumeLand(Group group, SdfMesh? mesh) => Resume(next: () => Land(group: group, mesh: mesh));
    private void ResumeCollapse(Group group, SdfMesh whole, int contoured) => Resume(next: () => {
        var started = SdfMeshBakeReport.StageStart.Now();

        if (SimplificationStage.BeginCollapse(merged: whole, glass: group.Glass, preserveFeatures: group.Geometry.ContainsGlyph, owner: group.Memory, allocator: group.Allocator, surfaceOnly: Library.SurfaceOnly) is not { } levelling) {
            Landed(contoured: contoured, group: group, mesh: whole, started: started);
            return;
        }
        Advance(dropped: levelling.Dispose, work: levelling, then: () => {
            var levelled = levelling.Take();

            levelling.Dispose();
            Landed(contoured: contoured, group: group, mesh: levelled, started: started);
        });
    });
    private void ResumeLevel(Group group, SdfMeshChunks.Pieces pieces, int contoured) => Resume(next: () => {
        var started = SdfMeshBakeReport.StageStart.Now();
        var levelling = SimplificationStage.BeginLevel(pieces, part: 0, group.Geometry.ContainsGlyph, group.Memory, group.Allocator);

        Advance(dropped: levelling.Dispose, work: levelling, then: () => {
            levelling.Dispose();
            JoinPieces(contoured: contoured, group: group, pieces: pieces, started: started);
        });
    });
    private void ResumePublish(Group group, SdfMesh mesh, int merged) => Resume(next: () => PublishMesh(group: group, merged: merged, mesh: mesh));
    // Lands a group's finished mesh, its coplanar triangles merged into the polygons they tile (SdfMeshPlanarMerge) and its
    // coarser levels collapsed from those (SdfMeshCollapse): in the library, which keeps it for another program or
    // residency and its store, and as the group's drawn mesh. A mesh cut into several pieces (SdfMeshChunks.Split) levels
    // each piece as a pool stage of its own (LandPieces); any other is simplified here, on this worker, its levels from a
    // resume point after the merge (ResumeCollapse, ResumeLevel). The merge, or the split with its merge, runs as resumable
    // work across the stage's units (Advance).
    private void Land(Group group, SdfMesh? mesh) {
        if (mesh is null) {
            PublishMesh(group: group, merged: 0, mesh: null);
            return;
        }
        group.Memory.SetWorkspacePayload(bytes: SdfMeshRegion.PlacedBytesOf(mesh: mesh));
        WithWorkspace(group: group, extra: SimplifyBytes(mesh: mesh), work: () => Simplify(group: group, mesh: mesh));
    }
    private void Simplify(Group group, SdfMesh mesh) {
        var contoured = mesh.TriangleCount;
        var started = SdfMeshBakeReport.StageStart.Now();

        // The merge (and a large static mesh's cut into pieces) and the level chain are accounted as two stages, since
        // one is linear in the contour's triangles and the other runs up to every level's passes.
        if (SimplificationStage.BeginSplit(mesh: mesh, dynamic: group.Dynamic, glass: group.Glass, instances: group.Instances, owner: group.Memory, allocator: group.Allocator, surfaceOnly: Library.SurfaceOnly) is { } splitting) {
            Advance(dropped: splitting.Dispose, work: splitting, then: () => {
                var pieces = splitting.Take();

                splitting.Dispose();
                LandSplit(contoured: contoured, group: group, pieces: pieces, started: started);
            });
            return;
        }

        var merging = SimplificationStage.BeginMerge(mesh: mesh, glass: group.Glass, preserveFeatures: group.Geometry.ContainsGlyph, owner: group.Memory, allocator: group.Allocator);

        Advance(dropped: merging.Dispose, work: merging, then: () => {
            var whole = merging.Take();

            merging.Dispose();
            Account(detail: new(Count: contoured, Kept: whole.TriangleCount), group: group, since: started, stage: BakeStage.Merge);
            ResumeCollapse(contoured: contoured, group: group, whole: whole);
        });
    }
    // Lands a mesh cut into pieces once its split has ended: one piece levels from a resume point, several as stages of
    // their own (LandPieces).
    private void LandSplit(Group group, SdfMeshChunks.Pieces pieces, int contoured, SdfMeshBakeReport.StageStart started) {
        var merged = 0;

        for (var part = 0; (part < pieces.Count); part++) { merged += pieces.TriangleCount(part: part); }
        Account(detail: new(Count: contoured, Kept: merged), group: group, since: started, stage: BakeStage.Merge);
        if (pieces.Count == 1) {
            ResumeLevel(contoured: contoured, group: group, pieces: pieces);
            return;
        }
        LandPieces(contoured: contoured, group: group, pieces: pieces);
    }
    // Finishes a group's landing with its simplified mesh: the collapse stage's last account, the simplified checkpoint,
    // and, from a resume point, the mesh published.
    private void Landed(Group group, SdfMesh mesh, int contoured, SdfMeshBakeReport.StageStart started) {
        Account(detail: new(Count: contoured, Kept: mesh.TriangleCount), group: group, since: started, stage: BakeStage.Collapse);
        ResumePublish(group: group, merged: (contoured - mesh.TriangleCount), mesh: mesh);
    }
    // Queues each piece of a group's mesh as a pool stage that levels it (LandPiece), largest first, which the workers take
    // by the group's rank like any of its stages and, among work of equal rank, the larger first (TakeWork). The worker
    // that levels the last piece joins them and publishes the mesh. A group retired meanwhile levels no further piece and
    // publishes nothing.
    //
    // Invariant: the landed mesh is the same function of the contour whichever workers level the pieces and in whatever
    // order they finish. Enforced by SdfMeshChunks.Pieces, the one holder of the pieces: each piece's levels read only its
    // own input (its open edges fixed), Level writes only its own slot, and Join reads the slots in piece order once the
    // landing's count (PieceLanding.Finish) shows every piece levelled. A piece that throws is rethrown on the last worker
    // as the lowest-numbered failure, as PoolFork rethrows a fork's, so the stage fails its group as before.
    private void LandPieces(SdfMeshChunks.Pieces pieces, Group group, int contoured) {
        var landing = new PieceLanding(contoured: contoured, pieces: pieces);
        var order = new (int Triangles, int Part)[pieces.Count];

        for (var part = 0; (part < order.Length); part++) { order[part] = (-pieces.TriangleCount(part: part), part); }
        order.AsSpan().Sort(comparer: default(Puck.Abstractions.Collections.ItemThenIndexOrder<int>));
        foreach (var (_, part) in order) {
            if (!SchedulePiece(group: group, landing: landing, part: part)) { return; }
        }
    }
    // Its own method, so each piece's closure captures its own part.
    private bool SchedulePiece(Group group, PieceLanding landing, int part) => ScheduleStage(group: group, size: landing.Pieces.TriangleCount(part: part), work: () => LandPiece(group: group, landing: landing, part: part));
    // Levels one piece of a group's mesh, on the pool, as resumable work across the stage's units (Advance); the last
    // piece's worker joins them and lands the mesh.
    private void LandPiece(Group group, PieceLanding landing, int part) {
        var started = SdfMeshBakeReport.StageStart.Now();
        var levelling = new PieceLevel(landing: landing, part: part, start: () => SimplificationStage.BeginLevel(pieces: landing.Pieces, part: part, preserveFeatures: group.Geometry.ContainsGlyph, owner: group.Memory, allocator: group.Allocator));

        Advance(dropped: levelling.Dispose, work: levelling, then: () => {
            levelling.Dispose();
            LevelledPiece(group: group, landing: landing, part: part, started: started);
        });
    }

    // A piece's levelling as resumable work whose failure is the landing's (PieceLanding.Fail): it ends at an exception,
    // which the last piece's worker rethrows as the lowest-numbered failure.
    private sealed class PieceLevel(PieceLanding landing, int part, Func<SdfMeshChunks.PieceLevelling> start) : Puck.Abstractions.Jobs.IResumableWork, IDisposable {
        private SdfMeshChunks.PieceLevelling? m_levelling;
        private bool m_ended;

        public bool Advance(Puck.Abstractions.Jobs.WorkBudget budget) {
            if (m_ended) { return true; }
            try {
                m_levelling ??= start();
                if (!m_levelling.Advance(budget: budget)) { return false; }
            } catch (Exception exception) {
                landing.Fail(exception: exception, part: part);
            }
            m_ended = true;
            return true;
        }
        public void Dispose() {
            m_levelling?.Dispose();
            m_levelling = null;
        }
    }

    // Ends one piece's levelling: the last piece's worker joins the pieces and lands the mesh.
    private void LevelledPiece(Group group, PieceLanding landing, int part, SdfMeshBakeReport.StageStart started) {
        var triangles = landing.Pieces.TriangleCount(part: part);

        Account(detail: new(Count: triangles, Kept: triangles), group: group, since: started, stage: BakeStage.Collapse);
        if (!landing.Finish()) { return; }
        landing.Rethrow();
        started = SdfMeshBakeReport.StageStart.Now();
        JoinPieces(group: group, pieces: landing.Pieces, contoured: landing.Contoured, started: started);
    }
    private void JoinPieces(Group group, SdfMeshChunks.Pieces pieces, int contoured, SdfMeshBakeReport.StageStart started) {
        SdfMesh? joined = null;
        var joining = new SdfLatticeSteps(SimplificationStage.Join(pieces: pieces, complete: result => joined = result));

        Advance(work: joining, then: () => Landed(contoured: contoured, group: group, mesh: joined!, started: started), dropped: joining.Dispose);
    }

    // A group's mesh being levelled piece by piece on the pool (LandPieces): the pieces, the contour's triangle count, the
    // pieces still to level, and the lowest-numbered piece that threw.
    private sealed class PieceLanding(SdfMeshChunks.Pieces pieces, int contoured) {
        private readonly Lock m_failureGate = new();
        private int m_left = pieces.Count;

        private PartitionFailure m_failure;

        public SdfMeshChunks.Pieces Pieces { get; } = pieces;
        public int Contoured { get; } = contoured;

        public void Fail(int part, Exception exception) {
            lock (m_failureGate) { m_failure.Record(error: exception, partition: part); }
        }
        // Counts a piece levelled, or failed; true for the last, whose worker then sees every piece's slot and failure.
        public bool Finish() => (Interlocked.Decrement(location: ref m_left) == 0);
        public void Rethrow() {
            lock (m_failureGate) { m_failure.Rethrow(); }
        }
    }

    // Price the store's encoding before submitting it to the disk lane, including a checkpoint hit or a parked
    // copy's retry. The copy into the library has its own owners. A copy refused by play waits until the group can
    // reserve the bytes again (ResumeParked) or the residency settles coarser (ObserveCopies).
    private void PublishMesh(Group group, SdfMesh? mesh, int merged) {
        if (mesh is null) { StoreMesh(group: group, merged: merged, mesh: mesh); return; }
        var extra = ((Library.Disk is null) ? 0L : SdfMeshStoreCodec.PayloadSize(mesh, exact: false).Peak);

        WithWorkspace(group: group, extra: extra, work: () => StoreMesh(group: group, merged: merged, mesh: mesh));
    }
    private void StoreMesh(Group group, SdfMesh? mesh, int merged) {
        if ((Library.Disk is not { } disk) || !StageCodeCurrent(group: group)) {
            SdfMesh? stored;

            try { stored = Store(); } catch (HostMemoryRefusedException refused) { Handle(error: refused); return; }
            LandStored(group: group, merged: merged, mesh: stored);
            return;
        }
        if (!group.QueueWork()) { return; }
        disk.FinishMesh(write: () => {
            SdfMesh? stored;

            try {
                if (group.Retired) { group.EndWork(); return; }
                if (mesh is not null) { KeepCheckpoint(group, mesh, simplified: true); }
                stored = Store();
            } catch (Exception error) {
                EnqueueStage(group, () => Handle(error: error), urgent: true);
                return;
            }
            EnqueueStage(group, () => LandStored(group: group, merged: merged, mesh: stored), urgent: true, dropped: () => stored?.Release());
        });
        return;

        void Handle(Exception error) {
            if ((error is HostMemoryRefusedException refused) && (mesh is not null)) {
                Park(bytes: Math.Max(val1: refused.Bytes, val2: mesh.StorageBytes), group: group, refused: refused, work: () => PublishMesh(group: group, merged: merged, mesh: mesh));
                return;
            }
            Fail(exception: error, group: group);
        }

        SdfMesh? Store() {
            if (mesh is null) {
                if ((group.Outcome is not null) && StageCodeCurrent(group: group)) {
                    Library.StoreEmpty(geometry: group.Sealed, identity: group.Identity, persist: true);
                }
                return null;
            }
            var started = SdfMeshBakeReport.StageStart.Now();
            var baked = mesh;

            var stored = (StageCodeCurrent(group: group)
                ? Library.Store(form: (group.Dynamic ? group.Form : null), geometry: group.Sealed, identity: group.Identity, materials: group.MaterialOrder, mesh: baked, workspace: group.Memory)
                : Library.CopyUnstored(mesh: baked));

            Account(since: started, stage: BakeStage.Store);
            return stored;
        }
    }
    private void LandStored(Group group, SdfMesh? mesh, int merged) {
        if (mesh is not null) {
            m_accounts.SurfaceWork(column: 2, total: mesh.TriangleCount, counts: (group.Surface?.Triangles(mesh: mesh, reach: group.DiagnosticCell.Length()) ?? default));
        }
        group.ReleaseMeshProducts();

        var published = mesh;

        Publish(group: group, site: BakeGate.Land, apply: () => {
            m_accounts.Merged += merged;
            m_accounts.RefinedCells += group.RefinedCells;
            group.RefinedCells = 0;
            group.Contouring = false;
            CompleteDraw(group, ((published is not null) ? SdfProductOutcome.Ready :
                ((group.Outcome is not null) ? SdfProductOutcome.Empty : SdfProductOutcome.ShapeRefused)),
                published, reason: ((published is null) ? (group.Outcome ?? "mesh refused") : null));

            group.Points.Resize(0);
            group.PointMaterials.Resize(0);
        });
    }
    // Takes a group's mesh from the library's store; a group whose entry the store refuses or no longer holds bakes from
    // its coarse lattice.
    // A group whose final lattice found an equal rung stored (TakesEqualRung) loads that rung's entry instead, and bakes
    // its own final lattice when the read misses.
    // The load is resumable work (SdfMeshLibrary.Load: the entry's read and decode), run from resume points across the
    // stage's units (Advance); a load another group's shares the read of waits for its turn in later units.
    private void Load(Group group) {
        var equal = group.LoadsRung;
        var load = Library.BeginLoad(form: (group.Dynamic ? group.Form : null), geometry: (equal ?? (group.LoadsForm ? SdfMeshLibrary.FormGeometry(form: group.Form) : group.Sealed)), identity: group.Identity, materials: group.MaterialOrder);

        Advance(dropped: load.Dispose, work: load, then: () => {
            var (loaded, declined, mesh, refusal, shortfall) = (load.Found, load.Declined, load.Mesh, load.Refusal, load.Shortfall);

            load.Dispose();
            Loaded(declined: declined, equal: equal, group: group, loaded: loaded, mesh: mesh, refusal: refusal, shortfall: shortfall);
        });
    }
    // Ends a group's load once its read has ended: retries a declined read, falls back to the form, a checkpoint or the
    // bake, or publishes the loaded mesh.
    private void Loaded(Group group, SdfMeshGeometry? equal, bool loaded, bool declined, SdfMesh? mesh, string? refusal, SdfMeshReadShortfall shortfall) {
        // A bake never bakes what the store holds because the account had no room to read it at once (a worker never
        // waits for room, MemoryAccount.NeverWaitOnThisThread), since the bake would need more room than the read.
        // Interactive loads share the publication refusal window. Offline work retains the entry and backs off.
        if (!loaded && declined) {
            Library.Cache.Count(kind: SdfMeshCache.LoadsDeclined);
            Reload(group: group, shortfall: shortfall);
            return;
        }
        // A dynamic group whose own entry the store turned out not to hold loads the mesh stored of its form.
        if (!loaded && (equal is null) && !declined && !group.LoadsForm && HoldsForm(group: group)) {
            group.LoadsForm = true;
            ScheduleLoad(group: group);
            return;
        }
        if (!loaded && (equal is null)) {
            ResumeCheckpoint(group: group, complete: found => {
                if (!found) { LoadResult(equal: equal, group: group, loaded: false, mesh: mesh, refusal: refusal); return; }
                var ended = Stopwatch.GetTimestamp();

                Publish(group: group, site: BakeGate.Load, apply: () => {
                    m_loadsDone++;
                    m_loadLast = ended;
                });
            });
            return;
        }
        LoadResult(equal: equal, group: group, loaded: loaded, mesh: mesh, refusal: refusal);
    }
    private void LoadResult(Group group, SdfMeshGeometry? equal, bool loaded, SdfMesh? mesh, string? refusal) {
        var read = Stopwatch.GetTimestamp();

        Publish(group: group, site: BakeGate.Load, apply: () => {
            group.Contouring = false;
            group.LoadsRung = null;
            m_loadsDone++;
            m_loadLast = read;
            if (refusal is not null) {
                SdfMeshBakeReport.StoreRefused(refusal: refusal, selector: group.Selector);
            }
            if (!loaded) {
                group.LoadsForm = false;
                group.Next = group.Deferred;
                // A group that read an equal rung was counted when it began, and samples its own final lattice now.
                if (equal is null) { CountBaked(group: group, loadMissed: true); }
                return;
            }
            m_accounts.Loaded++;
            group.Stored = true;

            FinalLattice? unsampled = null;

            if (equal is not null) {
                Library.Cache.Count(kind: SdfMeshCache.RungsEqual);
                unsampled = group.Final;
                group.Final = null;
                group.Deferred = null;
            }
            if (mesh is null) { group.FoundNoSurface(how: ", as stored before"); }
            CompleteDraw(group, ((mesh is null) ? SdfProductOutcome.Empty : SdfProductOutcome.Ready), mesh);
            unsampled?.Dispose();
        });
    }
    private void CompleteDraw(Group group, SdfProductOutcome outcome, SdfMesh? mesh = null, string? reason = null, SdfWorldTables? tables = null, SdfMeshNumbering? numbering = null) {
        var retry = ((outcome == SdfProductOutcome.Failed) && LandsAhead && !group.Fill && !group.Retired && !group.FailureRetried);

        if (group.Fill) {
            group.FillOutcome = outcome;
            if (group.FillingTrace && (group.Replaces is { Retired: false } reader) && (mesh is not null) &&
                (outcome == SdfProductOutcome.Ready) && !group.Retired) {
                reader.TakeTrace(source: group, mesh: mesh, numbering: (numbering ?? group.OwnNumbering));
            }
            if (group.FillingFloor && (group.Replaces is { } drawing)) {
                drawing.FloorOutcome = outcome;
                if (outcome == SdfProductOutcome.Empty) { Interlocked.Increment(location: ref m_promotedFloors); }
                if ((mesh is not null) && (outcome == SdfProductOutcome.Ready)) {
                    drawing.KeepFloor(old: group, floor: mesh, numbering: (numbering ?? group.OwnNumbering));
                }
            }
            mesh?.Release();
        } else {
            var change = ((outcome == SdfProductOutcome.Ready) ? DrawChange.Offer :
                ((retry || (group.Replaces is { DrawsOwn: true, Shown: not null })) ? DrawChange.Keep : DrawChange.Clear));

            group.SetDraw(change, mesh, numbering: numbering, tables: tables);
        }
        group.Failed = (outcome == SdfProductOutcome.Failed);
        group.ShapeRefused = (outcome == SdfProductOutcome.ShapeRefused);
        if ((outcome == SdfProductOutcome.Ready) || (reason is not null)) { group.Outcome = reason; }
        // A rung that lands needs no claim when it is baked again: its stages reserve as they go.
        if (outcome == SdfProductOutcome.Ready) { ReleaseClaim(group: group); }
        group.Next = null;
        if ((group.BegunAt != 0) && !group.Live) { SdfMeshBakeReport.BakeEnded(residency: Residency, identity: group.Identity, group: group, outcome: outcome); }
        group.Done = true;
        group.ResidentAt = 0;
        m_allResident = false;
        if ((mesh is not null) && !group.Fill) {
            m_landedRungs.Add(item: (group.Shape, group.Tier));
            QueueFloor(group: group);
        }
        if (retry) { QueueDrawRetry(group, (m_preparedFrames + SdfMeshTier.HandFrames)); }
    }
    // Finishes the followers of the leaders done since it last ran (Follow), then records the bake's wall time once every
    // group is done, no floor owes its first detail and no arrival waits for host room, and reports it: the done line of
    // the work its accounts opened (BeginAccounts), once.
    //
    // Invariant: a live bake whose accounts are open, whose groups are all done and whose arrivals owe no first detail
    // and wait for no room reports, whatever path made the last group done (a landing, a load, a library take a replacement starts with, a
    // replacement given back, an evicted floor, a follower), and a retiring bake never does: its groups end because the
    // residency let them go, not because their work finished. Every change to a group happens under the gate, and
    // GateScope.Dispose, the one release of the gate, calls this before it publishes what the bake owes, so no path that
    // changes a group can skip it; m_retiring is set under the gate before the release lets go of anything
    // (EndReports, Retire). Under the gate.
    private void SettleCompletion() {
        if (m_followable.Count > 0) { Follow(); }
        if (m_reported || m_retiring || !m_tally.Running || (m_firstDetailsOwed > 0) || (m_roomArrivals > 0) || (DoneThrough() < m_groups.Count)) { return; }
        var wall = m_tally.Wall(stop: true);

        m_reported = true;
        // The large pool keeps its arrays past the bake: a world in play restarts a bake at every program change, in each
        // residency, and the next one rents the same scratch. The process account trims the pool under pressure
        // (MemoryAccount.TrimCaches), which is what bounds the memory it holds.
        SdfMeshBakeReport.Done(accounts: m_accounts, dispatches: DispatchReport, groups: [.. m_groups.Select(selector: static group => new SdfMeshBakeReport.Finished(Mesh: group.Mesh, Outcome: group.Outcome, Selector: group.Selector))], residency: Residency, residencyId: ResidencyId, wall: wall);
    }

    // How far off the surface, in the contour's finest cells, an unpinned vertex may lie and stay where the contour put it
    // (AnswerCreases): past the field's noise at a sharp crease, short of where a rounding near a cell's size leaves its
    // faces' meeting line.
    private const float CreaseTolerance = 0.02f;
    // The shortest field gradient at a vertex, as a share of the field's typical slope across its surface
    // (SdfSampledLattice.SurfaceSlope), that gives AnswerCreases a direction and distance to the surface. Gradient taps
    // straddling a sharp crease the vertex lies on read the two faces' gradients cancelling, a few hundredths of the
    // slope, and the value over that length puts the surface many cells off. A field that is no true distance reads well
    // under its slope where curved geometry differs from the projection, and those vertices still move.
    private const float KinkGradient = 0.1f;

    // The contour's initial triangle facings and vertex-to-triangle rows, retained only during field projection.
    // A triangle's area normal is affine in one moving vertex, so its dot with this fixed reference clips a proposed
    // displacement exactly before the triangle reverses. Fixed references preserve orientation across all sequential
    // vertex moves; comparing only against each step's new normal would permit a cumulative reversal. A triangle is held
    // the same way to the lattice edge its quad crosses (SdfContour.QuadAxes, SdfContourFacing), which the contour's
    // settle left it facing out along: its own facing can turn edge-on to that direction and past it without reversing
    // against where it began.
    // It lives across the group's field-check rounds, each a GPU round trip, so its tables are the group's owned storage,
    // charged to the group's account, never collected garbage: the field check disposes it once its last vertex moves, a
    // retired group's release once its last job ends.
    private sealed class ContourProjection : IDisposable {
        private readonly OwnedBuffer<int> m_starts;
        private readonly OwnedBuffer<int> m_incident;
        private readonly OwnedBuffer<Triangle> m_triangles;

        private int m_triangleCount;

        public void Dispose() {
            m_starts.Dispose();
            m_incident.Dispose();
            m_triangles.Dispose();
            m_triangleCount = 0;
        }

        // `Axis` is zero where the contour records no lattice edge; `Patches` is the sum of the corners' patch facings
        // (SdfContour.Patches), zero where it records none.
        private readonly record struct Triangle(int A, int B, int C, (double X, double Y, double Z) Reference, sbyte Axis, (double X, double Y, double Z) Patches);

        public ContourProjection(SdfContour contour) : this(null, null) {
            foreach (var _ in Prepare(allocator: null, contour: contour, observer: null)) { }
        }
        public ContourProjection(IAllocator? allocator, IAllocationObserver? observer) {
            m_triangles = new(allocator: allocator, observer: observer);
            m_starts = new(allocator: allocator, observer: observer);
            m_incident = new(allocator: allocator, observer: observer);
        }

        public IEnumerable<bool> Prepare(SdfContour contour, IAllocator? allocator, IAllocationObserver? observer) {
            m_triangles.Resize((2 * contour.QuadCount), clear: false, preserve: false);
            m_starts.Resize((contour.VertexCount + 1), clear: true, preserve: false);

            var triangles = m_triangles;

            double Patch(int vertex, int axis) => ((((3 * vertex) + axis) < contour.Patches.Length) ? contour.Patches.Span[((3 * vertex) + axis)] : 0.0);
            void Add(int a, int b, int c, sbyte axis) {
                if ((a == b) || (a == c) || (b == c)) { return; }
                var pa = contour.PositionOf(vertex: a);
                var pb = contour.PositionOf(vertex: b);
                var pc = contour.PositionOf(vertex: c);
                var normal = Area(a: pa, b: pb, c: pc);
                var longest = Math.Max(val1: Vector3.DistanceSquared(value1: pa, value2: pb), val2: Math.Max(val1: Vector3.DistanceSquared(value1: pa, value2: pc), val2: Vector3.DistanceSquared(value1: pb, value2: pc)));

                // A collinear triangle has no orientation to retain. Ignoring it lets a neighbouring move open it
                // into a valid triangle instead of making one degenerate face immobilize the whole fan.
                if (!(Dot(a: normal, b: normal) > ((1e-12 * longest) * longest))) { return; }
                triangles[m_triangleCount++] = (new Triangle(A: a, Axis: axis, B: b, C: c, Patches: (((Patch(axis: 0, vertex: a) + Patch(axis: 0, vertex: b)) + Patch(axis: 0, vertex: c)), ((Patch(axis: 1, vertex: a) + Patch(axis: 1, vertex: b)) + Patch(axis: 1, vertex: c)), ((Patch(axis: 2, vertex: a) + Patch(axis: 2, vertex: b)) + Patch(axis: 2, vertex: c))), Reference: normal));
                m_starts[(a + 1)]++;
                m_starts[(b + 1)]++;
                m_starts[(c + 1)]++;
            }

            for (var quad = 0; (quad < contour.QuadCount); quad++) {
                if ((quad & 127) == 127) { yield return false; }
                var at = (4 * quad);

                var (a, b, c, d) = (contour.Quads.Span[at], contour.Quads.Span[(at + 1)], contour.Quads.Span[(at + 2)], contour.Quads.Span[(at + 3)]);
                var axis = ((quad < contour.QuadAxes.Length) ? contour.QuadAxes.Span[quad] : ((sbyte)0));

                Add(a: a, axis: axis, b: b, c: c);
                Add(a: a, axis: axis, b: c, c: d);
            }
            for (var vertex = 0; (vertex < contour.VertexCount); vertex++) {
                if ((vertex & 2047) == 2047) { yield return false; }
                m_starts[(vertex + 1)] += m_starts[vertex];
            }
            m_incident.Resize(m_starts[contour.VertexCount], clear: false, preserve: false);
            using var filled = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: contour.VertexCount, observer: observer);

            filled.AsSpan(start: 0, length: contour.VertexCount).Clear();
            for (var index = 0; (index < m_triangleCount); index++) {
                var triangle = m_triangles[index];

                foreach (var vertex in ((ReadOnlySpan<int>)[triangle.A, triangle.B, triangle.C])) {
                    m_incident[(m_starts[vertex] + filled[vertex]++)] = index;
                }
            }
        }
        // The way a vertex's own surface faces: the sum of its triangles' original area normals.
        public Vector3 Outward(int vertex) {
            var (x, y, z) = (0.0, 0.0, 0.0);

            for (var at = m_starts[vertex]; (at < m_starts[(vertex + 1)]); at++) {
                var reference = m_triangles[m_incident[at]].Reference;

                (x, y, z) = ((x + reference.X), (y + reference.Y), (z + reference.Z));
            }

            return new Vector3(x: ((float)x), y: ((float)y), z: ((float)z));
        }
        public Vector3 Move(SdfContour contour, int vertex, Vector3 displacement, out float amount) {
            var original = contour.PositionOf(vertex: vertex);
            var target = (original + displacement);

            amount = 0f;
            if ((target == original) || !float.IsFinite(f: target.X) || !float.IsFinite(f: target.Y) || !float.IsFinite(f: target.Z)) { return original; }
            var limit = 1.0;

            for (var at = m_starts[vertex]; (at < m_starts[(vertex + 1)]); at++) {
                var triangle = m_triangles[m_incident[at]];
                var before = Facing(contour: contour, point: original, triangle: triangle, vertex: vertex);
                var after = Facing(contour: contour, point: target, triangle: triangle, vertex: vertex);
                var floor = Math.Min(val1: (Dot(a: triangle.Reference, b: triangle.Reference) * 1e-5), val2: (before * 0.5));

                if ((after < floor) && (after < before)) {
                    limit = Math.Min(val1: limit, val2: (0.99 * Math.Max(val1: 0.0, val2: ((before - floor) / (before - after)))));
                }
                if (triangle.Axis == 0) { continue; }

                var alongBefore = Along(contour: contour, point: original, triangle: triangle, vertex: vertex);
                var alongAfter = Along(contour: contour, point: target, triangle: triangle, vertex: vertex);
                var alongFloor = Math.Min(val1: (Math.Sqrt(d: Dot(a: triangle.Reference, b: triangle.Reference)) * 1e-5), val2: (alongBefore * 0.5));

                if ((alongAfter < alongFloor) && (alongAfter < alongBefore)) {
                    limit = Math.Min(val1: limit, val2: (0.99 * Math.Max(val1: 0.0, val2: ((alongBefore - alongFloor) / (alongBefore - alongAfter)))));
                }
            }

            // Positions are ultimately floats. Check the actual rounded point too, backing off when a very narrow
            // triangle loses the analytic margin to coordinate rounding.
            for (var attempt = 0; ((attempt < 8) && (limit > 0.0)); attempt++, limit *= 0.5) {
                var point = ((limit >= 1.0) ? target : Vector3.Lerp(amount: ((float)limit), value1: original, value2: target));
                var valid = (point != original);

                for (var at = m_starts[vertex]; (valid && (at < m_starts[(vertex + 1)])); at++) {
                    var triangle = m_triangles[m_incident[at]];

                    valid = ((Facing(contour: contour, point: point, triangle: triangle, vertex: vertex) > 0.0) &&
                        ((triangle.Axis == 0) || FacesOut(contour: contour, point: point, triangle: triangle, vertex: vertex) || !FacesOut(contour: contour, point: original, triangle: triangle, vertex: vertex)));
                }
                if (valid) {
                    amount = ((float)limit);
                    return point;
                }
            }

            return original;
        }

        private static double Facing(SdfContour contour, Triangle triangle, int vertex, Vector3 point) => Dot(a: triangle.Reference, b: Area(
            a: ((triangle.A == vertex) ? point : contour.PositionOf(vertex: triangle.A)),
            b: ((triangle.B == vertex) ? point : contour.PositionOf(vertex: triangle.B)),
            c: ((triangle.C == vertex) ? point : contour.PositionOf(vertex: triangle.C))));
        // The triangle's area normal along its quad's lattice edge with `vertex` at `point` (SdfContourFacing.Along).
        private static double Along(SdfContour contour, Triangle triangle, int vertex, Vector3 point) {
            var (a, b, c) = Corners(contour: contour, point: point, triangle: triangle, vertex: vertex);

            return SdfContourFacing.Along(a: a, axis: triangle.Axis, b: b, c: c);
        }
        // Whether the triangle faces out as the lattice fixed its quad's facing with `vertex` at `point`
        // (SdfContourFacing.FacesOut): the analytic clip keeps it facing out along its edge, and this also refuses a move
        // that leaves it edge-on to that edge and turned against its corners' patches.
        private static bool FacesOut(SdfContour contour, Triangle triangle, int vertex, Vector3 point) {
            var (a, b, c) = Corners(contour: contour, point: point, triangle: triangle, vertex: vertex);

            return SdfContourFacing.FacesOut(a: a, axis: triangle.Axis, b: b, c: c, patches: triangle.Patches);
        }
        // The triangle's corners with `vertex` at `point`.
        private static ((double X, double Y, double Z) A, (double X, double Y, double Z) B, (double X, double Y, double Z) C) Corners(SdfContour contour, Triangle triangle, int vertex, Vector3 point) {
            var a = ((triangle.A == vertex) ? point : contour.PositionOf(vertex: triangle.A));
            var b = ((triangle.B == vertex) ? point : contour.PositionOf(vertex: triangle.B));
            var c = ((triangle.C == vertex) ? point : contour.PositionOf(vertex: triangle.C));

            return ((a.X, a.Y, a.Z), (b.X, b.Y, b.Z), (c.X, c.Y, c.Z));
        }
        private static (double X, double Y, double Z) Area(Vector3 a, Vector3 b, Vector3 c) {
            var (ux, uy, uz) = ((((double)b.X) - a.X), (((double)b.Y) - a.Y), (((double)b.Z) - a.Z));
            var (vx, vy, vz) = ((((double)c.X) - a.X), (((double)c.Y) - a.Y), (((double)c.Z) - a.Z));

            return (((uy * vz) - (uz * vy)), ((uz * vx) - (ux * vz)), ((ux * vy) - (uy * vx)));
        }
        private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (((a.X * b.X) + (a.Y * b.Y)) + (a.Z * b.Z));
    }
    // One bake group as the plan formed it (SdfMeshBakeGroup), and where its bake stands.
    private sealed partial class Group(int selector, bool dynamic) : SdfMeshBakeGroup(dynamic: dynamic, selector: selector) {
        // Where the group's moving operands last snapped (SdfMeshGeometry.OperandSignature) and for how many successive
        // frames they have stood there, which Revisit waits on before planning the group again (OperandSettleFrames).
        public ulong SettlingSignature { get; set; }
        public int SettlingFrames { get; set; }
        public bool Contouring { get => m_contouring; set { m_contouring = value; Settle(); } }
        // Whether the group stands at an index of its bake's group list (GroupList, its one writer).
        public bool Listed {
            get => m_listed;
            set {
                if ((value != m_listed) && Failed && (Owner is { } owner)) { owner.m_failedProducts += (value ? 1 : -1); }
                if ((value != m_listed) && ShapeRefused && (Owner is { } refusedOwner)) { refusedOwner.CountRefused(change: (value ? 1 : -1), group: this); }
                if ((value != m_listed) && PlacementRefused && (Owner is { } placementOwner)) { placementOwner.m_placementRefusedProducts += (value ? 1 : -1); }
                if (value != m_listed) { CountShape(listed: value); }
                if (!value) { CancelDrawExchange(); }
                m_listed = value;
                Settle();
                if (value) { AwaitResidency(); }
            }
        }
        // The index the group stands at in its bake's group list (GroupList.Set), which breaks ties among equal ranks.
        public int Index { get; set; }

        // The bake whose listed shapes count this group (m_listedShapes) and the shape it counted, so leaving the list takes
        // back exactly what joining it added.
        private SdfMeshPathBake? m_shapeCountedBy;
        private UInt128 m_countedShape;

        private void CountShape(bool listed) {
            if (listed) {
                if (Owner is not { } owner) { return; }
                (m_shapeCountedBy, m_countedShape) = (owner, Shape);
                owner.ListShape(by: 1, shape: Shape);
            } else if (m_shapeCountedBy is { } counted) {
                counted.ListShape(by: -1, shape: m_countedShape);
                m_shapeCountedBy = null;
            }
        }

        // The count of the field (m_field) the group's instructions were last placed under, -1 before it is placed
        // (PlaceField), and RetiredField once the group is retired, whatever was written: written on the frame's thread
        // under the gate, read by the pool work queued for the group.
        public long FieldCount { get => (Retired ? RetiredField : Volatile.Read(location: ref m_fieldCount)); set => Volatile.Write(location: ref m_fieldCount, value: value); }

        // Whether the group's instructions still stand where they stood under a field count taken from it (FieldCount)
        // when work was queued for it: the one test every claim of the program for the group's pool work (ClaimProgram),
        // every use of its checkpoint keys (CurrentCheckpoints) and the store of an empty its bounds found (Bound) pass. A
        // retired group's place may hold other instructions in the program the bake now holds, so it stands under no
        // count: its pool work never reads that program, and nothing it finds is kept under its checkpoint keys.
        public bool Stands(long field) => ((field >= 0L) && (FieldCount == field));

        // What a retired group's field count reads: below every count a placed group holds.
        private const long RetiredField = long.MinValue;

        private long m_fieldCount = -1L;

        private bool m_contouring;
        private bool m_done;
        private bool m_inFlight;
        private bool m_listed;
        private long m_residentAt;
        private int m_awaitsResidency;

        // What the group adds to its bake's counts (GroupTally), as recorded under the tally's lock, and where it stands
        // in the set of groups holding a lattice it is in.
        public int Tallied { get; set; }
        public int OfferedAt { get; set; }
        // What the group last added to the counts of the frame's holes, and the epoch it was counted in (CountHoles).
        public int HoleBits { get; set; }
        public int HoleEpoch { get; set; }

        private int m_awaitsJudging;

        // Takes the group's place in the queue of groups the trace judge may owe a verdict on (Judgeable): true once until
        // the scan reads it.
        public bool TryQueueJudging() => (Interlocked.CompareExchange(comparand: 0, location1: ref m_awaitsJudging, value: 1) == 0);
        public void ClearJudging() => Volatile.Write(location: ref m_awaitsJudging, value: 0);
        public int TallyOf() {
            var next = Next;

            return GroupTally.Of(admitted: Admitted, awaiting: AwaitsStage, contouring: m_contouring, done: m_done, firstSlab: (next is { Slab: 0 }), hasNext: (next is not null), inFlight: m_inFlight, listed: m_listed, parked: m_parked, retired: Retired);
        }

        // Moves the group's contribution to its bake's counts to what its state now is; a group no bake owns yet adds none.
        // The counts' lock is taken under the bake's gate alone: a change made off it (a stage's end on a worker) is
        // settled by the gate's holder (Publish), so no worker takes a lock the frame holds.
        private void Settle() {
            if (Owner is not { } owner) { return; }
            if (owner.m_gate.IsHeldByCurrentThread) {
                owner.m_tally.Settle(group: this);
                return;
            }
            owner.Publish(apply: () => owner.m_tally.Settle(group: this), site: BakeGate.Read);
        }
        // Hands a landed group whose mesh has not stood in the mesh region to its bake's observer (ObserveResidency): the
        // one door by which a group joins the set it walks, from every change that can make a listed group owe it (done,
        // listed, or drawn again). The observer drops it once it stands.
        private void AwaitResidency() {
            if (m_done && (m_residentAt == 0) && (Owner is { } owner) && (Interlocked.CompareExchange(comparand: 0, location1: ref m_awaitsResidency, value: 1) == 0)) { owner.m_landed.Enqueue(item: this); }
        }

        // Lets go of the group once the observer has dropped it, so a later change can hand it over again.
        public void StoodOrLeft() => Volatile.Write(location: ref m_awaitsResidency, value: 0);

        public IAllocator? Allocator { get; set; }
        public bool Done {
            get => m_done;
            set {
                m_done = value;
                Settle();
                if (value) {
                    // A done group may now be the trace of its own floor (Trace), which the dresser reads, and owe the
                    // judge a verdict on it.
                    Owner?.Touch(group: this);
                    Owner?.Judgeable(group: this);
                    // A missing surface at or beyond the nominal floor needs a finer check.
                    if ((m_mesh is null) && AtFloor && (Tier > FinestTier)) { Owner?.Attend(group: this); }
                    AwaitResidency();
                    EndRefinement();
                    Memory.ReleaseReservation();
                    // Its followers are finished at the next Follow, which visits only the leaders done since it last ran.
                    if ((m_followers is { Count: > 0 }) && (Owner is { } owner)) { owner.m_followable.Add(item: this); }
                }
                TryRelease();
            }
        }
        public bool InFlight { get => m_inFlight; set { m_inFlight = value; TryRelease(); Settle(); } }
        // The group's workspace owner, in its bake's account (the process's for a group no bake holds yet), made when first
        // asked for.
        public MemoryAccount.Owner Memory => (Volatile.Read(location: ref m_memory) ?? CreateOwnerOnce(account: (Owner?.HostAccount ?? MemoryAccount.Shared), owner: ref m_memory, name: "mesh-bake-group"));

        private MemoryAccount.Owner? m_memory;
        private SdfMesh? m_mesh;

        // The bake whose group list holds the group, set by Restart and Replace, the list's only writers. Every change of
        // the mesh a listed group draws moves that bake's product revision here, the one door, so the dresser can trust
        // the revision: a group no list holds yet draws nothing.
        public SdfMeshPathBake? Owner { get; set; }

        // The mesh whose region bytes PlacedBytes last read, and those bytes: Retier and FinerBytes read a drawn group's
        // bytes on every decision and every recount, and a mesh's bytes never change, so each mesh is read once.
        private SdfMesh? m_bytesOf;
        private long m_placedBytes;

        // The bytes the group's product takes of the mesh region (SdfMeshRegion.PlacedBytesOf), zero with none. On the
        // frame's thread, under the gate.
        public long PlacedBytes {
            get {
                if (m_mesh is not { } mesh) {
                    m_bytesOf = null;
                    return 0L;
                }
                if (!ReferenceEquals(objA: mesh, objB: m_bytesOf)) {
                    m_placedBytes = SdfMeshRegion.PlacedBytesOf(mesh: mesh);
                    m_bytesOf = mesh;
                }
                return m_placedBytes;
            }
        }
        // The CPU product is available to the bake and the mesh library before it can become the group's draw.
        public SdfMesh? Mesh => m_mesh;

        // Every live draw claim and its exchange change together here, under the bake gate.
        public bool SetDraw(DrawChange change, SdfMesh? value = null, SdfMeshNumbering? numbering = null, SdfWorldTables? tables = null) {
            if (Retired) {
                value?.Release();
                return false;
            }
            if (change == DrawChange.Publish) {
                if (!NamesAhead || (m_mesh is not { } candidate)) { return false; }
                var unshown = ((Owner is { } holding) && ((holding.Dormant(group: this) && !holding.HeldForm(group: this)) ||
                    ((tables is not null) && holding.BeyondReach(group: this, grant: tables.Grant))));

                if (!unshown && ((tables is null) || (PlacementOf(mesh: candidate, tables: tables) != AheadState.Stands))) { return false; }
                CancelDrawExchange();
                m_shown?.Release();
                m_shown = null;
                m_standIn = null;
                PlacementRefused = false;
                Owner?.Touch(group: this);
                return true;
            }
            if (change is DrawChange.Clear or DrawChange.RefusePlacement) {
                var named = NamesAhead;

                CancelDrawExchange();
                if (change == DrawChange.Clear) {
                    m_shown?.Release();
                    m_shown = null;
                    m_standIn = null;
                    m_mesh?.Release();
                    m_mesh = null;
                } else if (!named) {
                    Owner?.AwaitAhead(group: this);
                }
                PlacementRefused = (change == DrawChange.RefusePlacement);
                ReleaseKeptFloor();
                Owner?.Touch(group: this);
                return true;
            }
            if (change == DrawChange.Keep) {
                CancelDrawExchange();
                if (m_mesh is { } product) {
                    if (m_shown is null) {
                        m_shown = product;
                        m_shownNumbering = m_meshNumbering;
                        m_standIn = product;
                    } else {
                        product.Release();
                    }
                    m_mesh = null;
                    Owner?.Touch(group: this);
                }
                return true;
            }
            var old = m_mesh;
            var owner = Owner;

            if (change == DrawChange.Extract) {
                if ((owner is { LandsAhead: true }) || (m_shown is not null)) { return false; }
                m_mesh = null;
                old?.Release();
                owner?.Touch(group: this);
                return true;
            }

            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(objA: old, objB: value)) {
                // The group's own product can be the same mesh it already draws as a stand-in.
                value.Release();
                if ((m_shown is null) && ReferenceEquals(objA: value, objB: m_standIn)) {
                    m_standIn = null;
                    owner?.Touch(group: this);
                    owner?.Judgeable(group: this);
                }
                return true;
            }

            CancelDrawExchange();
            PlacementRefused = false;
            RefusedFrames = 0;
            var stage = ((Shown is { Lost: false }) && (ShownNumbering.ShiftTo(to: MaterialOrder) is not null) &&
                (owner is { LandsAhead: true }) && !owner.Dormant(group: this) && ((tables is null) || (PlacementOf(mesh: value, tables: tables) != AheadState.Stands)));

            if (stage) {
                owner!.AwaitAhead(group: this);
                if (m_shown is null) {
                    m_shown = old;
                    m_shownNumbering = m_meshNumbering;
                } else {
                    old?.Release();
                }
                AheadFrames = 0;
            } else {
                m_shown?.Release();
                m_shown = null;
                m_standIn = null;
                old?.Release();
            }
            m_mesh = value;
            m_meshNumbering = (numbering ?? OwnNumbering);
            if (owner is not null) {
                if (!stage) { owner.Touch(group: this); }
                owner.Judgeable(group: this);
                SdfMeshSkin.Count(counters: owner.Library.Skins, mesh: value);
            }
            return true;
        }

        // The mesh the frame draws for the group: the one its product replaces while that lands ahead, else its product.
        public SdfMesh? Shown => (m_shown ?? (PlacementRefused ? null : m_mesh));
        // Whether the group's product waits for its words to stand in the mesh region before it takes the draws.
        public bool Ahead => (!PlacementRefused && (m_shown is not null) && (m_mesh is not null));
        public bool NamesAhead => (Ahead || PlacementRefused);
        public bool AheadListed { get; set; }

        private void CancelDrawExchange() {
            if ((Owner is not { } owner) || !Listed) { return; }
            if (NamesAhead && (m_mesh is { } mesh) && (owner.m_aheadTables is { } tables)) {
                tables.MeshStore.CancelExchange(client: tables, next: mesh, previous: this);
            }
            if (Dynamic) { owner.CancelFormExchangesAt(slot: Slot); }
        }

        // The frames the product has waited ahead of the draws (SdfMeshPathBake.ServeAhead).
        public int AheadFrames { get; set; }
        public int RefusedFrames { get; set; }
        public bool RetryPending { get; set; }
        // The host room the account refused the group's product for (RefuseHostProduct), which its rung waits for
        // (AwaitRoom), or none for a product the host never refused. Set once, before the refused outcome, which counts the
        // group by it (ShapeRefused); a later rung is another group.
        public SdfHostRoom Room { get; set; }
        public bool FailureRetried { get; set; }

        public void ReleaseKeptFloor() => SetFloor(floor: null, geometry: null);
        // Invariant: every mesh the group draws or keeps (its product, the mesh it shows while a product lands ahead, its
        // kept floor) names the group's own materials, place for place, at the offset its numbering shifts to the group's
        // material order (SdfMeshNumbering.ShiftTo), and that offset is defined. The setter numbers a product in the
        // group's own order; the only doors that take a mesh numbered in another order (TryStandIn, TryAdopt, KeepFloorOf)
        // or move the order under the meshes (TryShift, Renumber) check the shift first and refuse, hand the draws over, or
        // take a renumbered copy, where it is not defined. The dresser draws each mesh at its offset (FrameAccess.MaterialOf, FloorMaterialOf), so a stand-in
        // draws a predecessor's mesh through the predecessor's own materials, never through the new program's ids
        // misread.
        //
        // Takes a predecessor's mesh as the stand-in the group draws until a product of its own takes the draws: the
        // mesh before the change, numbered as the predecessor numbered it. Refused (false, no claim taken) where that
        // numbering does not shift onto the group's order. Only a group drawing nothing yet takes one.
        public bool TryStandIn(SdfMesh mesh, SdfMeshNumbering numbering, bool showsForm = false) {
            if ((m_mesh is not null) || (m_shown is not null) || (numbering.ShiftTo(to: MaterialOrder) is null)) { return false; }
            SetDraw(DrawChange.Offer, mesh.Acquire(), numbering);
            m_standIn = m_mesh;
            m_standInShowsForm = showsForm;
            return true;
        }
        // Takes a predecessor's own landed product as the group's product, without a bake or a landing: the predecessor
        // was sealed with the group's geometry (or, dynamic, its form, whose skin rides each member's own slot) under the
        // same bake identity, so its mesh is the group's at the predecessor's numbering, which must shift onto the group's
        // order. The group finishes. False, taking nothing, otherwise.
        public bool TryAdopt(Group old) {
            if ((m_mesh is not null) || old.Failed || !old.Done || old.Ahead || !old.DrawsOwn || (old.Identity != Identity) ||
                ((old.Sealed != Sealed) && !SameForm(group: this, old: old, unfinished: false)) ||
                (old.m_mesh is not { Lost: false } mesh) || (old.m_meshNumbering.ShiftTo(to: MaterialOrder) is null)) { return false; }
            SetDraw(DrawChange.Offer, mesh.Acquire(), old.m_meshNumbering);
            Done = true;
            return true;
        }
        // Keeps a finished group under a program whose palette numbers its materials at other ids, every place moved
        // alike: its meshes keep the ids they carry, and each draw adds the offset (no renumbering, no landing). False,
        // changing nothing, where a mesh it draws would not shift onto the new order or its bake has not finished (samples
        // it already took carry the ids of the program they were taken under).
        public bool TryShift(int[] materials) {
            if (!Done || (m_meshNumbering.ShiftTo(to: materials) is null) || ((m_shown is not null) && (m_shownNumbering.ShiftTo(to: materials) is null))) { return false; }
            Renumber(materials: materials);
            Owner?.Touch(group: this);
            return true;
        }

        // The numbering of a product the group made or took in its own material ids.
        public SdfMeshNumbering OwnNumbering => new(Order: MaterialOrder, Closed: Geometry.MaterialsClosed);
        // The numbering of the mesh the group draws (Shown) and of its kept floor, read by the dresser through the frame
        // access.
        public SdfMeshNumbering ProductNumbering => m_meshNumbering;
        public SdfMeshNumbering ShownNumbering => ((m_shown is null) ? m_meshNumbering : m_shownNumbering);
        public SdfMeshNumbering FloorNumbering => new(Order: m_floorMaterials, Closed: Geometry.MaterialsClosed);
        // The numbering of the mesh the irradiance volume traces in place of the drawn one (Trace), as Trace chooses it.
        public SdfMeshNumbering TraceNumbering {
            get {
                if (ProbeTrace is { } product) { return product.Numbering; }
                if (CurrentFloor is not null) { return FloorNumbering; }
                if (!Ahead && (OwnProduct is not null)) { return m_meshNumbering; }
                return (((Replaces is { } replaced) && (replaced.Shape == Shape)) ? replaced.TraceNumbering : ShownNumbering);
            }
        }
        // Whether the group draws a mesh of its own geometry at some tier, or has finished with none: not the stand-in
        // it took from the group it replaced, and not nothing while it bakes.
        public bool DrawsOwn => (!Failed && !ShapeRefused && !PlacementRefused &&
            ((Shown is { } shown) ? !ReferenceEquals(objA: shown, objB: m_standIn) : Done));
        // Whether the frame shows the group's current form: it draws its own geometry (DrawsOwn), or, while a tier of its
        // own still bakes or lands, a mesh of its own shape at another tier, its kept floor or the stand-in of a
        // predecessor of the same shape that itself showed its form. A finer tier on its way is a refinement of a form
        // already shown; only a mesh of a shape before a change, or nothing, leaves the form unshown.
        public bool ShowsOwnForm => (DrawsOwn || (!Failed && !ShapeRefused && !PlacementRefused &&
            ((Shown is { } shown) ? (ReferenceEquals(objA: shown, objB: m_standIn) && m_standInShowsForm) : (CurrentFloor is not null))));
        public bool EmptyResult => (CpuOutcome == SdfProductOutcome.Empty);
        public SdfProductOutcome CpuOutcome => (!Done ? SdfProductOutcome.Pending
            : (Failed ? SdfProductOutcome.Failed
            : (ShapeRefused ? SdfProductOutcome.ShapeRefused
            : (FillOutcome ?? ((OwnProduct is null) ? SdfProductOutcome.Empty : SdfProductOutcome.Ready)))));

        private SdfMesh? m_shown;

        private SdfMeshNumbering m_meshNumbering = new(Closed: true, Order: []);
        private SdfMeshNumbering m_shownNumbering = new(Closed: true, Order: []);

        // The replaced group's mesh the group draws until a product of its own takes the draws; held only for that
        // comparison and cleared once the stand-in no longer draws, so it never keeps a released mesh reachable.
        private SdfMesh? m_standIn;
        // Whether the stand-in shows the group's own form: its predecessor was of the group's shape and showed its form.
        private bool m_standInShowsForm;

        public SdfMeshBakeRequest? Next { get => m_next; set { m_next = value; Settle(); } }

        private SdfMeshBakeRequest? m_next;

        public int Refinements { get; set; }

        // Stage-scoped evaluator compiled from the group's admitted-subtree projection (Bound): reused
        // across Bound lattices and DecideMaterials for one field version, then released immediately after
        // DecideMaterials (and on empty bounds, readmission, completion or retirement).
        // Replaced whole (an evaluator and the field version it was compiled for), so a worker and the gate's holder read
        // and write it without a lock.
        private ProjectedField? m_projected;

        private sealed record ProjectedField(long Version, SdfFieldEvaluator? Evaluator);

        public bool TryGetProjectedEvaluator(long field, out SdfFieldEvaluator? evaluator) {
            if ((Volatile.Read(location: ref m_projected) is { } projected) && (projected.Version == field)) {
                evaluator = projected.Evaluator;
                return true;
            }

            evaluator = null;
            return false;
        }
        public void SetProjectedEvaluator(long field, SdfFieldEvaluator? evaluator) => Volatile.Write(location: ref m_projected, value: new ProjectedField(Evaluator: evaluator, Version: field));
        public void ReleaseProjectedField() => Volatile.Write(location: ref m_projected, value: null);

        // The affine walks the group's bounds took across its lattices and the boxes they settled past the interval
        // reading (BoundsDescent), which decide whether its next lattice asks the affine reading at all.
        public (long Walks, long Settled) AffineTrial { get; set; }
        // The interval walks stopped paying for this group. Refine can still certify the final slabs from the
        // last coarse answer. QueueBounds writes this under the gate before handing that answer to the worker.
        public bool BoundsPricedOut { get; set; }

        // The final lattice's contour, its material cut, the points the cut's round samples, and their answers so far.
        private RentedScope? m_contourProducts;
        private RentedScope? m_meshProducts;

        public RentedScope ContourProducts => m_contourProducts ??= new(owner: Memory, allocator: Allocator);
        public RentedScope MeshProducts => m_meshProducts ??= new(owner: Memory, allocator: Allocator);

        public void ReleaseContourProducts() { m_contourProducts?.Dispose(); m_contourProducts = null; }
        public void ReleaseMeshProducts() { m_meshProducts?.Dispose(); m_meshProducts = null; }

        public SdfContour? Contour { get; set; }
        // The cut holds native storage, which letting go of it (a null or another cut) releases.
        public SdfMeshMaterialCut? Cut {
            get => m_cut;
            set {
                var old = m_cut;

                m_cut = value;
                if (!ReferenceEquals(objA: old, objB: value)) {
                    CutBuild?.Dispose();
                    CutBuild = null;
                    old?.Dispose();
                }
            }
        }
        public SdfMeshMaterialCut.Building? CutBuild { get; set; }

        private SdfMeshMaterialCut? m_cut;

        // While the contour's unpinned vertices are checked against the field, the vertices, the spacing their
        // gradient taps scale by, and the field's typical slope across its surface (SdfSampledLattice.SurfaceSlope).
        public ReadOnlyMemory<int>? Creases { get; set; }
        public ContourProjection? Projection { get; set; }

        public Vector3 CreaseSpacing { get; set; } = Vector3.One;

        public Vector3 DiagnosticCell { get; set; }

        public float CreaseSlope { get; set; } = 1f;

        public float CreaseIso { get; set; }

        private OwnedBuffer<Vector4>? m_points;

        public OwnedBuffer<Vector4> Points => m_points ??= new(allocator: Allocator, observer: Memory);

        private OwnedBuffer<float>? m_creaseTolerances;

        public OwnedBuffer<float> CreaseTolerances => m_creaseTolerances ??= new(allocator: Allocator, observer: Memory);

        private OwnedBuffer<int>? m_pointMaterials;

        public OwnedBuffer<int> PointMaterials => m_pointMaterials ??= new(allocator: Allocator, observer: Memory);
        public int PointsAnswered { get; set; }

        private OwnedBuffer<int>? m_pointDecided;

        // The material cut's first round as the group's CPU field decided it (DecideMaterials): each point's material, or
        // -1 for one the round samples; empty while no round holds decided points.
        public OwnedBuffer<int> PointDecided => m_pointDecided ??= new(allocator: Allocator, observer: Memory);

        // No later stage reads a material round's answers once the cut starts building its mesh.
        public void ReleasePoints() {
            m_points?.Dispose(); m_points = null;
            m_creaseTolerances?.Dispose(); m_creaseTolerances = null;
            m_pointMaterials?.Dispose(); m_pointMaterials = null;
            m_pointDecided?.Dispose(); m_pointDecided = null;
        }

        // The final lattice while its slabs and corner gradients are sampled.
        public FinalLattice? Final { get; set; }
        // Why a finished group has no mesh, or null.
        public string? Outcome { get; set; }

        // Records that the group found no surface, `how` saying where the answer came from. A group whose bound the plan
        // clamped to the frame's far distance (a world that authors none bakes 40 m about each instance's centre) says so,
        // since its empty answer is about the clamp, not the geometry.
        public void FoundNoSurface(string how) =>
            Outcome = (Clamped ? $"no surface{how} (bound clamped to the far distance)" : $"no surface{how}");

        // The identity of the bake the group started under, and the coarse lattice it bakes from when its load fails.
        public BakeGeneration Generation { get; set; } = null!;

        public UInt128 Identity => Generation.Identity.Value;

        // The keys the group's checkpoints and sample sets are kept under (KeyCheckpoints), replaced whole and read by
        // workers off the gate; null for a group that keeps none.
        private CheckpointKeys? m_checkpoints;

        public CheckpointKeys? Checkpoints { get => Volatile.Read(location: ref m_checkpoints); set => Volatile.Write(location: ref m_checkpoints, value: value); }
        public bool CheckedCheckpoints { get; set; }
        // Whether the group's next lattice missed its probe, so the next take dispatches it unprobed (ProbeSamples).
        public bool ProbeMissed { get; set; }
        public SdfMeshBakeRequest? Deferred { get; set; }
        // Whether the mesh came from the library or its store rather than a bake of this group.
        public bool Stored { get; set; }
        // Whether the group, a tier's replacement, took the library's mesh the moment it started (Retier), with no bake or
        // load: it moves the detail between meshes already held, so no tier decision counts it as holding the detail.
        public bool Took { get; set; }
        // Whether the group has reserved its final lattice and result peak. An admission, given or taken back, ends a park.
        public bool Admitted { get => m_admitted; set { m_admitted = value; m_parked = false; Settle(); } }
        // Whether the group's copy into the library waits parked or ran from a park (Park): its answers are behind it, so
        // its admission no longer holds the bake's readback window (GroupTally), which gives way to the copy's room.
        public bool Parked { get => m_parked; set { m_parked = value; Settle(); } }

        private bool m_admitted;
        private bool m_parked;
        // Set from the group's admission until its first stage is queued: the mark of a group still on its way to the
        // workers, which the pool's backlog counts as a stage (SdfMeshBakeBacklog).
        private int m_awaitsStage;

        public bool AwaitsStage => (Volatile.Read(location: ref m_awaitsStage) != 0);

        public void MarkAdmitted() {
            Volatile.Write(location: ref m_awaitsStage, value: 1);
            Settle();
        }
        public void EndAwaiting() {
            if (Interlocked.Exchange(location1: ref m_awaitsStage, value: 0) != 0) { Settle(); }
        }

        public bool DeferredReported { get; set; }
        public SdfBakeBoxSign? BoxSign { get; set; }
        public bool RefusedBox => (ClosingBox.HasValue && (BoxSign == SdfBakeBoxSign.Empty));
        // When the account first deferred the group's admission (a Stopwatch timestamp), zero once admitted; under the gate.
        public long DeferredAt { get; set; }
        // When the group began baking because nothing held its geometry (CountBaked), zero for one that took or loaded its
        // mesh: the age the wait census reads (DescribeWaits).
        public long BegunAt { get; set; }
        // Whether a stage of the group threw, so no later program keeps it.
        public bool Failed {
            get => m_failed;
            set {
                if ((value != m_failed) && Listed && (Owner is { } owner)) { owner.m_failedProducts += (value ? 1 : -1); }
                m_failed = value;
            }
        }

        private bool m_failed;

        public bool ShapeRefused {
            get => m_shapeRefused;
            set {
                if ((value != m_shapeRefused) && Listed && (Owner is { } owner)) { owner.CountRefused(change: (value ? 1 : -1), group: this); }
                m_shapeRefused = value;
            }
        }

        private bool m_shapeRefused;

        public bool PlacementRefused {
            get => m_placementRefused;
            private set {
                if ((value != m_placementRefused) && Listed && (Owner is { } owner)) { owner.m_placementRefusedProducts += (value ? 1 : -1); }
                m_placementRefused = value;
            }
        }

        private bool m_placementRefused;

        // The cells the final lattice the group last contoured measured at the fine spacing, which its landing adds to the
        // bake's refined count and clears (PublishMesh).
        public int RefinedCells { get; set; }
        // Whether the bake no longer plans the group (a later program replaced it, or its residency was released): the
        // pool drops its queued work. Written under the bake's gate, read under the pool's.
        public bool Retired {
            get => Volatile.Read(location: ref m_retired);
            set {
                Volatile.Write(location: ref m_retired, value: value);
                Settle();
                if (value) {
                    LeaveLadder();
                    CancelDrawExchange();
                    EndRefinement();
                    Memory.Classify(category: MemoryCategory.Retirement);
                    if ((Joined is { } joined) && (Waiter is { } place)) { joined.Bake.Library.Leave(share: joined, waiter: place); }
                }
                TryRelease();
            }
        }

        // Whether the group holds the refinement reservation the queue's door gave it (RefinementsHeld counts them), from
        // that door until it is done or retired.
        private int m_holdsRefinement;

        public void HoldRefinement() {
            if (Interlocked.Exchange(location1: ref m_holdsRefinement, value: 1) == 0) { _ = Interlocked.Increment(location: ref RefinementsHeldCount); }
            if (Retired) { EndRefinement(); }
        }
        public void EndRefinement() {
            if (Interlocked.Exchange(location1: ref m_holdsRefinement, value: 0) == 1) { _ = Interlocked.Decrement(location: ref RefinementsHeldCount); }
        }

        private bool m_retired;
        // The share of the group's geometry the group leads (SdfMeshLibrary.Share), until it is done or retired; the
        // share it waits on instead, with its place among the waiters, until it takes the leader's mesh, starts again or
        // retires (Joined, Waiter: written under the bake's gate). While it waits it holds no lattice (Next is null).
        private SdfMeshBakeShare? m_share;

        public SdfMeshBakeShare? Share { get => Volatile.Read(location: ref m_share); set => Volatile.Write(location: ref m_share, value: value); }
        public SdfMeshBakeShare? Joined { get; set; }
        public bool SharedMinimum { get; set; }
        public SdfMeshBakeShare.Waiter? Waiter { get; set; }
        // The samples the group's lattices dispatched, which a waiter on its share saves.
        public long TakenSamples { get; set; }

        // Keep the key listed until this attempt has returned its GPU and worker work.
        private void EndShare() {
            if (Interlocked.Exchange(location1: ref m_share, value: null) is { } led) {
                foreach (var waiter in led.Bake.Library.Resolve(samples: TakenSamples, share: led, outcome: CpuOutcome, room: Room)) {
                    _ = waiter.Bake.ScheduleJoined(group: ((Group)waiter.Group), share: led);
                }
            }
        }

        // The group's work held (its queued and running stages and its publications), and the one claim of each release
        // (TryRelease). No lock: the pool's workers and the gate's holder move them by interlocked operations, and each
        // side reads the other's state after a full fence of its own, so the last of them to let the group go releases it.
        private int m_jobs;
        private int m_workspaceReleased;
        private int m_released;

        public bool Released => (Volatile.Read(location: ref m_released) != 0);

        // Holds the group's work for a stage about to be queued; false, holding nothing, for a retired group.
        public bool QueueWork() {
            if (Retired) { return false; }
            _ = Interlocked.Increment(location: ref m_jobs);
            if (!Retired) { return true; }
            // Retired meanwhile: the hold is given back, and the release it held off runs now.
            EndWork();
            return false;
        }
        // Holds the group's work once more for a section a stage or an answer of it publishes (Publish), whose own hold
        // keeps the group from releasing meanwhile, so it holds whether or not the group has retired since.
        public void HoldWork() => _ = Interlocked.Increment(location: ref m_jobs);
        // Where the group stands in its bake, for a wait that releases unsettled (SdfMeshPathBake.DescribeUnsettled): its
        // place and tier, then each state that keeps it from done. Under the bake's gate.
        public string State() {
            var line = new System.Text.StringBuilder();

            _ = line.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{Selector}/{(Dynamic ? "slot" : "instances")}{(Dynamic ? Slot : Instances)} tier{Tier} shape={((ulong)Shape):x16}");
            if (Done) { _ = line.Append(value: " done"); }
            if (Live) { _ = line.Append(value: " live"); }
            if (!Listed) { _ = line.Append(value: " unlisted"); }
            if (Retired) { _ = line.Append(value: " retired"); }
            if (Leader is { } leader) { _ = line.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $" leader={leader.Selector}{(leader.Done ? "(done)" : string.Empty)}{(leader.Retired ? "(retired)" : string.Empty)}"); }
            if (Joined is { } joined) { _ = line.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $" joined={joined.Bake.Residency}{(joined.Resolved ? "(resolved)" : string.Empty)}"); }
            if (Share is not null) { _ = line.Append(value: " leads-share"); }
            if (Contouring) { _ = line.Append(value: " contouring"); }
            if (InFlight) { _ = line.Append(value: " in-flight"); }
            if (Next is { } next) { _ = line.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $" next=slab{next.Slab}"); }
            if (Deferred is not null) { _ = line.Append(value: " deferred-lattice"); }
            if (Final is not null) { _ = line.Append(value: " final"); }
            if (Admitted) { _ = line.Append(value: " admitted"); }
            if (AwaitsStage) { _ = line.Append(value: " awaits-stage"); }
            if (DeferredReported) { _ = line.Append(value: " admission-deferred"); }
            if (Replaces is { } replaced) { _ = line.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $" replaces={replaced.Selector}/tier{replaced.Tier}"); }
            if (Ahead) { _ = line.Append(value: " ahead"); }
            if (Fill) { _ = line.Append(value: " fill"); }
            if (Successor is { } successor) { _ = line.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $" successor=tier{successor.Tier}"); }
            if (LoadRetries > 0) { _ = line.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $" load-retries={LoadRetries}"); }
            if (Failed) { _ = line.Append(value: " failed"); }
            _ = line.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $" jobs={Volatile.Read(location: ref m_jobs)}");
            return line.ToString();
        }
        public void EndWork() {
            if (Interlocked.Decrement(location: ref m_jobs) == 0) { TryRelease(); }
        }

        // Lets go of the group's workspace once it is done or retired and none of its work runs, flies or waits to be
        // published, and of what it draws once it is retired: each once, by whichever thread meets the conditions last (a
        // stage's end on a worker, or a setter under the gate), each reading them after a full fence, so two threads
        // changing them at once never both miss the release. What a retired group draws is the frame's, so off the gate
        // its release is published to the gate's holder (ReleaseDraws).
        private void TryRelease() {
            Interlocked.MemoryBarrier();
            if ((Volatile.Read(location: ref m_jobs) != 0) || Volatile.Read(location: ref m_inFlight)) { return; }
            if ((Volatile.Read(location: ref m_done) || Retired) && (Interlocked.Exchange(location1: ref m_workspaceReleased, value: 1) == 0)) {
                EndShare();
                Final?.Dispose(); Final = null;
                ReleasePoints();
                Contour = null; Cut = null; Creases = null; Projection?.Dispose(); Projection = null;
                ReleaseProjectedField();
                Next = null; Deferred = null;
                ReleaseContourProducts(); ReleaseMeshProducts();
                Memory.Dispose();
            }
            if (Retired && (Interlocked.Exchange(location1: ref m_released, value: 1) == 0)) {
                if ((Owner is { } owner) && !owner.m_gate.IsHeldByCurrentThread) {
                    owner.Publish(apply: ReleaseDraws, site: BakeGate.Read);
                } else {
                    ReleaseDraws();
                }
            }
        }
        // Lets go of what a retired group draws and retires the group it replaced. Under the gate, or where no bake holds
        // the group.
        private void ReleaseDraws() {
            m_mesh?.Release(); m_mesh = null;
            m_shown?.Release(); m_shown = null;
            m_floor?.Release(); m_floor = null;
            ReleaseTrace();
            Replaces?.RetireReplaced();
        }
        private void RetireReplaced() { Retired = true; }

        // The group of the same bake baking this group's geometry, whose mesh this one takes when it finishes, or null.
        // Setting a leader lists the group among the leader's followers, the index Follow reads; a follower that leaves
        // its leader (null, or another) stays listed and is passed over there.
        public Group? Leader {
            get => m_leader;
            set {
                m_leader = value;
                if (value is not null) { (value.m_followers ??= []).Add(item: this); }
            }
        }

        private Group? m_leader;
        private List<Group>? m_followers;

        // Whether the group still waits on a leader for its mesh: not done, not retired, and naming that leader. A
        // follower that finished, retired or left keeps its place in the leader's list (Followers), and every reader of
        // that list passes it over through this test, so a group gone from the bake neither ranks its leader nor takes
        // its mesh.
        public bool Follows(Group leader) => (!Done && !Retired && ReferenceEquals(objA: m_leader, objB: leader));

        // The groups that named this group their leader and have not been handed over (TakeFollowers), some of which have
        // since left it.
        public IReadOnlyList<Group>? Followers => m_followers;

        // Hands over the groups that named this group their leader since the last hand-over.
        public List<Group> TakeFollowers() {
            var followers = (m_followers ?? []);

            m_followers = null;
            return followers;
        }

        // The plan of this group at its newest frame inputs, while this group still bakes older ones (Revisit): never
        // begun, so it holds nothing, and started in this group's place once this group lands (Promote).
        public Group? Successor { get; set; }
        // The group a tier's replacement (Retier) replaces until it lands and takes the draws.
        public Group? Replaces { get; set; }
        // The box a demand point measures the group by: its planned box, taken before the bake narrows it, as a center and
        // half extents in world space or, for a dynamic group, its slot's frame and units.
        public Vector3 DemandCenter { get; private set; }
        public Vector3 DemandHalf { get; private set; }

        private bool m_hasDemandBox;

        public bool HasDemandBox => (m_hasDemandBox && !RefusedBox);
        // When the frame thread first saw the group done, and its mesh's words in the mesh region (Stopwatch timestamps;
        // zero not yet).
        public long LandedAt { get; set; }
        public long ResidentAt {
            get => m_residentAt;
            set {
                m_residentAt = value;
                if (value == 0) { AwaitResidency(); }
            }
        }
        // The display pixels its demand box projects at the demand point that sees it largest, as of the latest frame
        // that measured it (SdfMeshDemand.Priority); zero with no demand point.
        public float Priority { get; set; }

        // Whether a view may see the group as of the latest frame that measured it (SdfMeshDemand.Sees), which every group
        // is before its first measure: the bake takes those in view first (RankOf), and only one arriving in view plans
        // its floor first (Tiers).
        public bool InView { get; set; } = true;

        // The tier the demand asked of the group at the latest frame (Retier), the frames in a row it has owed a finer
        // tier than it draws, and whether a finer tier's bake meshed nothing at the demanded tier, so none is tried until
        // the demand asks another.
        public int DemandedTier { get; set; }
        // The metres one display pixel covers at its demand box, as the bake last measured it (MeasureDemands); not a
        // number before the first measure.
        public float DemandPixel {
            get {
                Owner?.m_measure.ThrowIfMeasuring();
                return m_demandPixel;
            }
            set {
                Owner?.m_measure.ThrowIfMeasuring();
                m_demandPixel = value;
            }
        }

        private float m_demandPixel = float.NaN;

        // What the demand watch's latest measure stood on and when each of its clocks next makes it due (DemandWatch).
        public DemandWatch Watch;
        // The marked lists the group stands in (MarkedGroups): each list's own bit, set while the group is in it; the demand
        // watch's lists apart (GroupMarks.Demand), since its measure writes them off the frame's thread.
        public GroupMarks Marks;
        public GroupMarks DemandMarks;

        public int OwedFrames { get; set; }
        // The frames in a row the demand has asked a coarser tier than it draws, and, for a tier's replacement, the
        // bytes of mesh region it is expected to add (a finer tier) or give back (a coarser one, negative).
        public int SpareFrames { get; set; }

        // Last choice from measured pixels, before equivalence and far demand. Only view measurements move it.
        public int ViewTier { get; set; } = -1;

        public long RetierDeltaBytes { get; set; }
        public TierDecline DeclinedTier { get; set; }
        // Whether the latest GPU take passed the group over because the device did not bind the glyph atlas its geometry
        // hashed (TakeUnderGate); world.residency says so.
        public bool AtlasWaits { get; set; }
        public bool FarHeldBack { get; set; }
        // Whether the group arrived with nothing to draw and planned its floor first, so it owes its demanded tier, which
        // Retier starts as soon as the floor stands, outside the budget's hold and its replacements in flight; whether
        // the group is that first replacement; and whether it is a floor a refused or evicted detail fell back to, whose
        // detail returns only through the budget.
        public bool FirstDetailOwed { get; set; }
        public bool FirstDetail { get; set; }
        public bool Evicted { get; set; }
        public bool Speculative { get; set; }

        public SdfSpeculativeDetail DetailHistory;

        // Whether the group is a rung a ladder bake fills (SdfMeshPathBake.FillLadders): its product is its store entry
        // alone, so it never takes the draws, and the group it stands in for takes its place back when it is done.
        public Ladder? Filling { get; set; }
        public bool FillingFloor { get; set; }
        public bool Fill => ((Filling is not null) || FillingFloor || FillingTrace);
        public SdfProductOutcome? FloorOutcome { get; set; }
        public bool NeedsFloor => (!Retired && Done && !Live && !Fill && !AtFloor && (CurrentFloor is null) &&
            (FloorOutcome is null) && (OwnProduct is not null));
        // A fill releases the mesh in CompleteDraw, so a missing draw says nothing about its result.
        public SdfProductOutcome? FillOutcome { get; set; }

        public void LeaveLadder() {
            if ((Filling is { } ladder) && (ladder.Filling == this)) { ladder.Filling = null; }
            Filling = null;
        }

        // Whether the group loads the mesh the store holds of its form, baked at another pose, in place of its own
        // geometry's (SdfMeshLibrary.FormGeometry).
        public bool LoadsForm { get; set; }
        // The stored rung of the group's ladder whose mesh its own tier's equals, which the group loads in place of
        // sampling its final lattice (TakesEqualRung); null otherwise.
        public SdfMeshGeometry? LoadsRung { get; set; }
        // Whether the group's geometry is made as the world runs: it reads an operand's pose, which no two runs stand
        // at alike, or it was planned again because a sampled field it reads published another snapshot (Revisit). No
        // cache made beforehand holds such geometry, so it bakes under every cache policy, is counted apart, and has
        // no ladder filled.
        public bool Live { get => (m_live || Geometry.ReadsOperands); set => m_live = value; }

        private bool m_live;

        // Takes the liveness of a group planned at the same place: a sampled reader planned again at another tier, by a
        // later program or in an evicted floor's place reads the moved snapshot its predecessor was planned again for, so
        // it is live too (SdfMeshPathBake.Replace, Place, StartReplacement). An operand reader is live by its geometry.
        public void InheritLive(Group from) {
            if (from.m_live && Geometry.ReadsSampled) { m_live = true; }
        }

        // The loads of the group the account has had no room for in a row (SdfMeshPathBake.Reload).
        public int LoadRetries { get; set; }

        private SdfMesh? m_floor;

        // The material ids, by place, the kept floor's triangles carry: always the group's own (SetFloor).
        private int[] m_floorMaterials = [];

        // The mesh a group planned at or past its floor tier landed, kept with its own claim while a finer tier draws, so
        // the group shows it again the moment that tier is refused or evicted (SdfMeshPathBake.Evict); the geometry it
        // was baked from, which a floor carried across a replan no longer matches, and the tier it was baked at. The
        // group's own product is its floor when it is planned at or past its floor tier (Floor).
        public SdfMesh? KeptFloor => m_floor;
        public SdfMeshGeometry? FloorGeometry { get; private set; }
        public int KeptFloorTier { get; private set; }

        // The shape (Shape) of the group the kept floor was baked for: a floor of another shape (an edit since, or a
        // selector another placement now holds) stands in for the group but is not its geometry.
        private UInt128 m_floorShape;

        // What the trace judge said of the kept floor (SdfMeshTraceJudge), shared by every group that keeps the same
        // floor, so a verdict reaching a group the floor has since passed to still counts.
        public TraceVerdict? FloorVerdict { get; private set; }
        // The group's floor: its own product at or past its floor tier, else the one it keeps.
        public bool AtDisplayFloor => (AtFloor || ((Tier == DisplayLimit) && (OwnProduct is not null)));
        public SdfMesh? Floor => (AtDisplayFloor ? Mesh : CurrentFloor);
        // The kept floor where it is of the group's own shape.
        public SdfMesh? CurrentFloor => (((m_floor is { } floor) && (m_floorShape == Shape)) ? floor : null);
        // The kept floor a view too coarse for the drawn tier draws in its place (SdfMeshBand): none where the group draws
        // its floor, keeps none of its own shape, or is glass or skinned, whose passes take every mesh's own triangles.
        public bool FloorDrawable => ((FloorVerdict is { Drawable: true }) && (CurrentFloor is not null));
        public int DisplayLimit => ((FloorOutcome == SdfProductOutcome.Empty) ? Tier :
            ((CurrentFloor is null) ? SdfMeshTier.Last : (FloorVerdict?.DisplayLimit ?? SdfMeshTier.Last)));
        public SdfMesh? DrawableFloor => ((FloorDrawable && (CurrentFloor is { } floor) && (Shown is { } shown) && !ReferenceEquals(objA: floor, objB: shown) &&
            !(Replaces ?? this).AtFloor && !Glass && shown.Members.IsEmpty && floor.Members.IsEmpty && (FloorNumbering.ShiftTo(to: MaterialOrder) is not null))
            ? floor
            : null);

        // A replacement at the exact baked geometry may use this floor immediately, in its own material order.
        public SdfMesh? AcquireFloorFor(Group planned) => ((FloorDrawable && !planned.Live && (FloorGeometry == planned.Sealed) && (CurrentFloor is { } kept))
            ? FloorIn(carried: m_floorMaterials, floor: kept, geometry: FloorGeometry, wanted: planned.MaterialOrder)
            : null);

        // The group's own product, once it has landed: not the stand-in it took from the group it replaced.
        private SdfMesh? OwnProduct => ((Done && (m_mesh is { } mesh) && !ReferenceEquals(objA: mesh, objB: m_standIn)) ? mesh : null);

        // The mesh the irradiance volume traces in place of the one the group draws (SdfMeshDraw.Trace), or null to trace
        // the drawn one: the group's floor, which the plan alone chooses, so a view's retier or the budget's bias leaves
        // the trace scene standing. A floor of the group's own shape kept beside a finer tier, unless the trace judge
        // declined it, in which case a separately admitted probe tier may stand. At or past the floor tier the group's own floor product once it draws it, and until then what the
        // group it replaces traces, where that group is of the same shape. Nothing else: a group drawing its stand-in of
        // another shape, or no floor of its own shape, traces what it draws. A group whose shapes emit traces what it
        // draws too, which the bake's TraceOf decides over this (Emits).
        public SdfMesh? Trace {
            get {
                if (ProbeTrace is { } product) { return product.Mesh; }
                if (CurrentFloor is { } kept) { return ((FloorVerdict?.Declined ?? false) ? null : kept); }
                if (!AtFloor) { return null; }
                if (!Ahead && (OwnProduct is { } own)) { return own; }
                return (((Replaces is { } replaced) && (replaced.Shape == Shape)) ? replaced.Trace : null);
            }
        }
        // Whether the trace judge owes a verdict on the kept floor: it is of the group's shape, unjudged, and the group's
        // own finer product has landed to hold it to.
        public bool OwesVerdict => ((CurrentFloor is not null) && (FloorVerdict is { State: TraceVerdict.Unjudged }) && !AtFloor && (OwnProduct is not null));
        // The finer product a verdict holds the kept floor to (OwesVerdict).
        public SdfMesh? JudgedAgainst => OwnProduct;

        // Keeps the floor of the group this one replaces: that group's own product at or past its floor tier, or the
        // floor it kept, with its shape, its tier and its verdict. A floor whose ids shift onto this group's, every place
        // alike (a palette registered before them came or went), is kept as it stands and drawn and traced at that offset
        // (FloorNumbering), as an adopted product is (TryAdopt); only one whose ids moved apart is taken from the library
        // in this group's ids (FloorIn). A group planned at or past its floor tier keeps none, since its product is its
        // floor. Takes a claim of its own.
        public void KeepFloorOf(Group old) {
            if (old.Generation != Generation) { return; }
            KeepTraceOf(old: old);
            if (AtFloor) { return; }

            if (old.EmptyResult && old.AtFloor && (old.Shape == Shape)) {
                FloorOutcome = SdfProductOutcome.Empty;
                return;
            }
            var atFloor = (old.AtDisplayFloor && (old.CurrentFloor is null));

            var (floor, numbering) = (atFloor ? (old.Mesh, old.m_meshNumbering) : (old.m_floor, old.FloorNumbering));

            if ((floor is null) || ReferenceEquals(objA: floor, objB: m_floor)) { return; }
            KeepFloor(floor: floor, numbering: numbering, old: old);
        }
        public void KeepFloor(Group old, SdfMesh floor, SdfMeshNumbering numbering) {
            var atFloor = (old.AtDisplayFloor && (old.CurrentFloor is null));
            var geometry = (atFloor ? old.Sealed : old.FloorGeometry);

            KeptFloorTier = (atFloor ? old.Tier : old.KeptFloorTier);
            m_floorShape = (atFloor ? old.Shape : old.m_floorShape);
            FloorVerdict = (atFloor ? new TraceVerdict() : old.FloorVerdict);
            if (numbering.ShiftTo(to: MaterialOrder) is not null) {
                SetFloor(floor: floor.Acquire(), geometry: geometry, order: numbering.Order);
            } else {
                SetFloor(floor: FloorIn(carried: numbering.Order, floor: floor, geometry: geometry, wanted: MaterialOrder), geometry: geometry);
            }
        }

        // The one door a kept floor changes through: takes the claim on the floor, lets the one it replaces go, and tells
        // the bake. The floor's triangles carry the ids of `order`, which shift onto the group's own; null for the
        // group's own order, and for no floor.
        private void SetFloor(SdfMesh? floor, SdfMeshGeometry? geometry, int[]? order = null) {
            m_floor?.Release();
            m_floor = floor;
            m_floorMaterials = (order ?? MaterialOrder);
            FloorGeometry = ((floor is null) ? null : geometry);
            if (Owner is not { } owner) { return; }
            owner.m_floorRevision++;
            owner.Touch(group: this);
            if (floor is null) { return; }
            owner.Keep(group: this);
            owner.Judgeable(group: this);
        }

        // Takes the demand box from the planned box, once.
        public void TakeDemandBox() {
            if (m_hasDemandBox) { return; }
            DemandCenter = ((Low + High) * 0.5f);
            DemandHalf = Vector3.Abs(value: ((High - Low) * 0.5f));
            m_hasDemandBox = true;
        }
        // Draws its mesh renumbered into a later program's material ids, which number its shapes place for place, and
        // keeps its floor in the same ids.
        public void Renumber(int[] materials, SdfMesh mesh) {
            var carried = m_floorMaterials;

            Renumber(materials: materials);
            SetDraw(DrawChange.Offer, mesh);
            if (m_floor is { } floor) { SetFloor(floor: FloorIn(carried: carried, floor: floor, geometry: FloorGeometry, wanted: materials), geometry: FloorGeometry); }
        }

        // A claim on a floor whose triangles carry the ids `carried` numbers its shapes with, in the ids `wanted` numbers
        // them with: the floor itself where they agree, else the library's renumbered copy of its geometry, or null where
        // the library holds none, so no group draws or traces a floor in another program's material ids.
        private SdfMesh? FloorIn(SdfMesh floor, SdfMeshGeometry? geometry, int[] carried, int[] wanted) {
            if (carried.AsSpan().SequenceEqual(other: wanted)) { return floor.Acquire(); }
            if ((Owner is not { } owner) || (geometry is not { } key)) { return null; }
            // A publication may hold the bake gate. A remap requiring a restore
            // goes through the deferred floor job, never through a blocking take.
            if (!owner.Library.TryTakeCarried(geometry: key, wanted: new SdfMeshNumbering(Order: wanted, Closed: Geometry.MaterialsClosed),
                mesh: out var renumbered, carried: out var numbering, renumbers: out _, identity: Identity)) { return null; }
            if (numbering.Order.AsSpan().SequenceEqual(other: wanted)) { return renumbered; }
            renumbered.Release();
            return null;
        }
    }
    // A group's final lattice: its values and materials, sampled a slab at a time, then the sampled lattice built from
    // them and the stage of points it is answering: refinement's fine samples, bracketed edge roots, then the samples
    // its contour reads a gradient at.
    private sealed class FinalLattice(SdfMeshBakeRequest lattice, IAllocator? allocator, MemoryAccount.Owner owner) : IDisposable {
        public SdfMeshBakeRequest Lattice { get; } = lattice;

        // Invariant: a slab's answer never allocates. The samples are allocated once, by the take that admits the group's
        // sampling job, right after its slot is taken and before the first slab is submitted (Allocate, the one door that
        // sizes them), and only for the band its bounds left (Band); a group waiting for admission holds its lattice's
        // description alone, and every reader below reads the storage as it stands. A read before Allocate finds no
        // samples.
        public void Allocate() => Samples = new SdfLatticeSamples(allocator: allocator, band: Band, observer: owner);

        public int Planes { get; set; }
        public SdfLatticeSamples? Samples { get; private set; }
        // Whether the take handed the lattice to be bounded (QueueBounds), and the blocks its bounds skip, when they skip.
        public bool Bounded { get; set; }
        public LatticeBlocks? Blocks {
            get;
            set {
                field = value;
                m_band = value?.Band();
            }
        }
        // The band the lattice's samples follow: its bounds' (LatticeBlocks.Band), or the whole lattice where it was not
        // bounded or its bounds skipped nothing; made off the take, where the bounds settle.
        public SdfLatticeBand Band => (m_band ??= SdfLatticeBand.Whole(samples: Lattice.Dims));

        private SdfLatticeBand? m_band;

        public long CrossingTicks { get; set; }
        public SdfSampledLattice? Sampled { get; set; }
        public FinalStage Stage { get; set; }
        public SdfMeshBakeSurface.Counts SurfaceCounts { get; set; }
        public int SurfaceRows { get; set; }
        // Refinement keeps all its points. A surface ticket borrows one window from
        // the lattice, beginning at Answered in the global gradient and crossing order.
        public ReadOnlyMemory<Vector4> Points { get; set; }
        // The surface rows' edge rows, one a point of Points, the lattice's own storage as Points is
        // (SdfSampledLattice.SurfaceRows); empty for the fine samples.
        public ReadOnlyMemory<Vector4> Edges { get; set; }

        public void Dispose() { Sampled?.Dispose(); Samples?.Dispose(); }

        public int Answered { get; set; }
        // A union's refinement: the fine cells a coarse cell splits into (zero for the FineCell rule) and the members'
        // regions it measures whatever their samples show.
        public int Factor { get; init; }

        public SdfLatticeRegion[] Regions { get; init; } = [];

        // The group's tier's cell (SdfMeshTier), which floors FineCell for the essential cells' split.
        public float TierCell { get; init; }
        // FineCell in the group's lattice units (SdfMeshBakeGroup.Metre), and the most fine cells a coarse cell splits
        // into by the FineCell rule (MostRefinementOf). Required, so no final lattice refines by metres of another scale.
        public required float FineCell { get; init; }
        public required int MostRefinement { get; init; }
        // The plan's bound of the fine samples the refinement measures (SdfSampledLattice.Plan), null until the last slab
        // lands; and why the lattice was refused, when it was.
        public long? PlannedFine { get; set; }
        public string? PlanRefusal { get; set; }
        // Whether the group bakes past its floor tier, where the tier coarsened the lattice itself.
        public bool PastFloor { get; init; }
        public float Iso { get; set; }
    }
    private enum FinalStage {
        Refinement,
        Surface,
    }
}
