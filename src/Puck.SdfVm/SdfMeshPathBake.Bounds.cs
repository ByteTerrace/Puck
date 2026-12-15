using System.Buffers;
using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using BakeGate = Puck.SdfVm.SdfMeshBakeReport.Gate;
using BakeStage = Puck.SdfVm.SdfMeshBakeReport.Stage;

namespace Puck.SdfVm;

// The grid lattices' blocks the surface cannot reach, proved before the lattice is sampled: a coarse search's lattice
// (Refine) and a final lattice (its slabs). The lattice is cut into blocks of BoundBlock samples a side (the last block
// of an axis ends on the lattice's last sample, overlapping its neighbour), and the group's own field (SdfMeshAudit.Field,
// the render reading the audit measures a mesh against) encloses every value its fixed-point evaluator answers over a box
// of blocks (SdfFieldEvaluator.TryDistanceBounds, in its interval reading and, where that is loose, its affine one),
// splitting the box where the enclosure straddles the band, down to one block, so the coarse boxes far from the surface
// settle whole and only the boxes near it refine. A block whose enclosure lies wholly past the band, outside or inside,
// is never sampled: each of its samples reads the enclosure's nearer end, which keeps the sample's sign and holds it at
// least the band from zero. Every other block is sampled as a block lattice (SdfMeshBakeRequest.Blocks). A final lattice
// stores only what that leaves to store (SdfLatticeBand, LatticeBlocks.Band): a skipped block keeps its one value, and
// the sampled blocks, with any skipped block a neighbour's pulled-back answer overlaps, hold their samples.
//
// Invariant: no lattice cell with a corner in a skipped block holds a zero, and every skipped sample reads at least the
// band from zero with its true sign. Every reader of a lattice judges a sample near the surface only by a small value or
// a sign change across a cell (Refine's narrowing, SdfSampledLattice's crossed cells, rings, sheet and gap tests), so it
// judges the lattice exactly as it judges the fully sampled one. Enforced by the one descent that classifies a box
// (BoundsDescent): its only skip is an enclosure that excludes [-band, band] over the block's samples, padded past
// every float position the kernel computes. Where the band's step scale cannot already keep the incident cells
// clear of zero, the enclosure covers an additional cell on every side. The render reading's bounds take every
// parameter as the enclosure of the packed float the kernel reads (SdfFieldEvaluator's parameter enclosures), so the
// enclosure holds the field over the kernel's parameters, not only over the raws the CPU's point walk rounds them to.
// Where it stops: a group whose GPU field the CPU cannot read (glyph thickening, a sampled snapshot, slot lanes, an op
// the render reading refuses) samples every block, and the band absorbs the two readers' arithmetic rounding apart.
public sealed partial class SdfMeshPathBake {
    // A block's edge, in samples: the band's own, so a bounds block below the last along an axis is a band block.
    private const int BoundBlock = SdfLatticeBand.Edge;
    // A lattice of fewer samples is sampled whole: its bounds would cost more walks than the samples they save.
    private const int BoundLeastSamples = 4096;
    // A field below this cost is walked directly. Above it the projection keeps a
    // regional index and the material cut limits its CPU probes to sparse candidates.
    private const int DirectInstructions = 32;
    // The band, in cell diagonals, a sampled block's samples may lie within of the surface: the crossed cells' corners lie
    // within one diagonal of a zero, and their ring, sheet and gap tests read one more cell about them.
    private const float BoundBandDiagonals = 3f;
    // At this field scale every reading past the band is at least one whole diagonal
    // from a zero. Otherwise the box must also contain the incident cells.
    private static Vector3 IncidentReach(float scale) =>
        (double)scale * BoundBandDiagonals >= 1.0 ? Vector3.Zero : Vector3.One;
    // The affine walks a group's bounds take before judging whether they pay, and the affine walks each box they settle
    // past the interval reading may cost for the group to go on asking (BoundsDescent).
    private const int AffineTrialWalks = 64;
    private const int AffineWalksPerSettle = 32;
    // The walks a lattice's bounds take before judging whether they pay for the sampling they save (BoundsDescent).
    private const int BoundTrialWalks = 64;

    /// <summary>Gets or sets whether the bake samples on the GPU, which prices a sample its bounds would skip against the
    /// walks that skip it, both in counted work (<see cref="WalkWork"/>): set by the bake's GPU client; <see langword="false"/>
    /// for a bake that samples on the CPU, where a walk costs a few samples and the bounds always pay.</summary>
    internal bool SamplesOnGpu { get; set; }
    // The GPU work units (TakeLimit.PerSample) one instruction of an interval walk costs: a fixed ratio, so what a lattice
    // bounds never depends on the machine's load. A walk instruction is a fixed-point interval operation on a CPU thread
    // (tens of nanoseconds, several operations over scalar fixed-point words); a GPU work unit is one interpreter
    // instruction of one sample at the estimator's prior of a quarter of a nanosecond (SdfMeshBakeGpuWork), which the
    // GPU's parallel width spreads over a lattice. Sixty-four units an instruction prices a walk at what the discrete GPU
    // of the lead machine class spends on the samples it skips, so a walk goes on while it skips more than that.
    private const long WalkWork = 64;
    // The resources a group's GPU field reads that its CPU field cannot see.
    private const SdfFieldResource BoundUnseen = (SdfFieldResource.GlyphAtlas | SdfFieldResource.SampledHandle | SdfFieldResource.SlotLanes);

    // A grid lattice's blocks and what each takes: NaN for a sampled block, else the value every sample of it takes.
    internal sealed class LatticeBlocks {
        public LatticeBlocks((int X, int Y, int Z) dims) {
            Size = (Math.Min(val1: BoundBlock, val2: dims.X), Math.Min(val1: BoundBlock, val2: dims.Y), Math.Min(val1: BoundBlock, val2: dims.Z));
            Count = (Blocks(samples: dims.X), Blocks(samples: dims.Y), Blocks(samples: dims.Z));
            Dims = dims;
            Fill = new float[(Count.X * Count.Y) * Count.Z];
        }

        public (int X, int Y, int Z) Dims { get; }
        public (int X, int Y, int Z) Size { get; }
        public (int X, int Y, int Z) Count { get; }
        public float[] Fill { get; }
        public int Sampled { get; set; }
        public int PerBlock => ((Size.X * Size.Y) * Size.Z);
        // The samples no block samples, counted once however many blocks overlap them.
        public long Skipped => Math.Max(val1: 0L, val2: ((((long)Dims.X * Dims.Y) * Dims.Z) - ((long)Sampled * PerBlock)));

        private static int Blocks(int samples) => ((samples + BoundBlock - 1) / BoundBlock);

        public int Index(int x, int y, int z) => BoxCells3.Flatten(x: x, y: y, z: z, width: Count.X, height: Count.Y);

        // A block's low corner along an axis: its multiple of the block edge, the last pulled back to end on the last sample.
        public static int Corner(int block, int size, int samples) => Math.Min(val1: (block * BoundBlock), val2: (samples - size));

        public Vector3 CornerOf(int x, int y, int z) => new(
            x: Corner(block: x, samples: Dims.X, size: Size.X),
            y: Corner(block: y, samples: Dims.Y, size: Size.Y),
            z: Corner(block: z, samples: Dims.Z, size: Size.Z)
        );

        // If the coarse search priced out the interval walk, its last answers can still enclose a whole block.
        // Bound the farthest corner from a surrounding coarse sample with the same
        // band as the interval walk. A skipped coarse block's conservative fill also suffices.
        // Visiting even the pulled-back final block by its actual corner preserves the overlap rule in Band.
        internal void CertifyLayer(in SdfMeshBakeRequest coarse, ReadOnlySpan<float> samples,
            in SdfMeshBakeRequest final, SdfFieldCertificate certificate, int z) {
            var half = (new Vector3(Size.X, Size.Y, Size.Z) - Vector3.One) * 0.5f;
            var radius = (half + IncidentReach(certificate.StepScale)) * final.Cell;
            var band = BoundBand(final);
            certificate = certificate with { Padding = certificate.Padding + BoundsPad(coarse, coarse.Cell.Length()).Length() };
            for (var y = 0; y < Count.Y; y++) {
                for (var x = 0; x < Count.X; x++) {
                    var center = final.Origin + (CornerOf(x, y, z) + half) * final.Cell;
                    if (coarse.TryEnclose(samples, certificate, center, radius, out var value, band)) {
                        Fill[Index(x, y, z)] = value;
                    } else {
                        Fill[Index(x, y, z)] = float.NaN;
                        Sampled++;
                    }
                }
            }
        }

        public int SampledIn(int layer) {
            var sampled = 0;

            for (var y = 0; (y < Count.Y); y++) {
                for (var x = 0; (x < Count.X); x++) {
                    if (float.IsNaN(f: Fill[Index(x: x, y: y, z: layer)])) { sampled++; }
                }
            }
            return sampled;
        }

        // The block lattice of `lattice` sampling the sampled blocks of layers [first, end), or of every layer.
        public SdfMeshBakeRequest Request(in SdfMeshBakeRequest lattice, int first, int end) {
            var rows = new Vector4[Enumerable.Range(start: first, count: (end - first)).Sum(selector: SampledIn)];
            var at = 0;

            for (var z = first; (z < end); z++) {
                for (var y = 0; (y < Count.Y); y++) {
                    for (var x = 0; (x < Count.X); x++) {
                        if (float.IsNaN(f: Fill[Index(x: x, y: y, z: z)])) { rows[at++] = new Vector4(value: CornerOf(x: x, y: y, z: z), w: 0f); }
                    }
                }
            }

            return lattice with { Dims = (Size.X, Size.Y, (Size.Z * rows.Length)), Blocks = rows, BlockFill = this };
        }

        // Writes a coarse search's block lattice answer into the whole lattice's values: first the skipped blocks of layers
        // [first, end), each sample its block's fill, then every sampled block's samples over them, so a sample two blocks
        // share takes its measure.
        public void ExpandWhole(in SdfMeshBakeRequest request, ReadOnlySpan<int> words, int first, int end, Span<float> values) {
            var (dx, dy, dz) = Dims;

            for (var bz = first; (bz < end); bz++) {
                var cz = Corner(block: bz, samples: dz, size: Size.Z);

                for (var by = 0; (by < Count.Y); by++) {
                    var cy = Corner(block: by, samples: dy, size: Size.Y);

                    for (var bx = 0; (bx < Count.X); bx++) {
                        var fill = Fill[Index(x: bx, y: by, z: bz)];

                        if (float.IsNaN(f: fill)) { continue; }

                        var cx = Corner(block: bx, samples: dx, size: Size.X);

                        for (var z = 0; (z < Size.Z); z++) {
                            for (var y = 0; (y < Size.Y); y++) {
                                values.Slice(start: (cx + (dx * ((cy + y) + (dy * (cz + z))))), length: Size.X).Fill(value: fill);
                            }
                        }
                    }
                }
            }

            var count = request.Samples;
            var corners = request.Blocks.Span;

            for (var local = 0; (local < count); local++) {
                var (block, x, y, z) = request.BlockSample(local: local);
                var corner = corners[block];

                values[(((int)corner.X + x) + (dx * (((int)corner.Y + y) + (dy * ((int)corner.Z + z)))))] = BitConverter.Int32BitsToSingle(value: words[local]);
            }
        }

        // The band of a final lattice these blocks bound (SdfLatticeBand): its blocks are these, aligned, so band block b
        // is bounds block b, the last along an axis holding the samples past its predecessor that the pulled-back bounds
        // block reaches. A band block is skipped where its bounds block is; it stores its samples where its bounds block
        // was sampled, or where a bounds block whose samples overlap it (the pulled-back last, over the block before it)
        // answers a value of its own, so every sample reads what a whole lattice expanded slab by slab would hold (Expand).
        public SdfLatticeBand Band() {
            var count = Fill.Length;
            var stored = new bool[count];

            for (var bz = 0; (bz < Count.Z); bz++) {
                for (var by = 0; (by < Count.Y); by++) {
                    for (var bx = 0; (bx < Count.X); bx++) {
                        var block = Index(x: bx, y: by, z: bz);
                        var fill = Fill[block];

                        stored[block] = (float.IsNaN(f: fill) || OverlapDiffers(bx: bx, by: by, bz: bz, fill: fill));
                    }
                }
            }
            return new SdfLatticeBand(fill: Fill, samples: Dims, stored: stored);
        }

        // Whether a bounds block other than band block (bx, by, bz)'s own overlaps its samples with another fill or a
        // sample: only the pulled-back last block along an axis overlaps, and only the block before it.
        private bool OverlapDiffers(int bx, int by, int bz, float fill) {
            var (ox, oy, oz) = (Overlapping(block: bx, count: Count.X, samples: Dims.X), Overlapping(block: by, count: Count.Y, samples: Dims.Y), Overlapping(block: bz, count: Count.Z, samples: Dims.Z));

            if ((ox < 0) && (oy < 0) && (oz < 0)) { return false; }
            foreach (var z in (ReadOnlySpan<int>)[bz, oz]) {
                if (z < 0) { continue; }
                foreach (var y in (ReadOnlySpan<int>)[by, oy]) {
                    if (y < 0) { continue; }
                    foreach (var x in (ReadOnlySpan<int>)[bx, ox]) {
                        if ((x >= 0) && (BitConverter.SingleToInt32Bits(value: Fill[Index(x: x, y: y, z: z)]) != BitConverter.SingleToInt32Bits(value: fill))) { return true; }
                    }
                }
            }
            return false;
        }

        // The pulled-back last block along an axis whose samples overlap band block `block`, or -1.
        private static int Overlapping(int block, int count, int samples) => (((count >= 2) && (block == (count - 2)) && ((samples % BoundBlock) != 0)) ? (count - 1) : -1);

        // Writes a final lattice's block slab answer into its band's samples, as a whole lattice would take it slab by
        // slab: first the skipped bounds blocks of layers [first, end), each sample its block's fill and material zero,
        // then every sampled block's samples over them. A band block that stores no samples reads its fill already, so
        // only a skipped bounds block overlapping a stored band block is written, and only there: no skipped sample is
        // written anywhere else.
        public IEnumerable<bool> Expand(SdfMeshBakeRequest request, Answer answer, int first, int end, SdfLatticeSamples samples) {
            var band = samples.Band;
            var (dx, dy, dz) = Dims;

            var seen = 0;
            for (var bz = first; (bz < end); bz++) {
                for (var by = 0; (by < Count.Y); by++) {
                    for (var bx = 0; (bx < Count.X); bx++) {
                        if ((++seen & 15) == 0) { yield return false; }
                        var fill = Fill[Index(x: bx, y: by, z: bz)];

                        if (float.IsNaN(f: fill) || !OverlapsStored(band: band, bx: bx, by: by, bz: bz)) { continue; }

                        var (cx, cy, cz) = (Corner(block: bx, samples: dx, size: Size.X), Corner(block: by, samples: dy, size: Size.Y), Corner(block: bz, samples: dz, size: Size.Z));

                        for (var z = cz; (z < (cz + Size.Z)); z++) {
                            for (var y = cy; (y < (cy + Size.Y)); y++) {
                                for (var x = cx; (x < (cx + Size.X)); x++) {
                                    if (samples.StoresAt(x: x, y: y, z: z)) { samples.Write(material: 0, value: fill, x: x, y: y, z: z); }
                                }
                            }
                        }
                    }
                }
            }

            var count = request.Samples;

            for (var local = 0; (local < count); local++) {
                if ((local & 1023) == 1023) { yield return false; }
                var words = answer.Words;
                var (block, x, y, z) = request.BlockSample(local: local);
                var corner = request.Blocks.Span[block];

                samples.Write(material: words[count + local], value: BitConverter.Int32BitsToSingle(value: words[local]), x: ((int)corner.X + x), y: ((int)corner.Y + y), z: ((int)corner.Z + z));
            }
        }

        // Whether bounds block (bx, by, bz)'s samples reach a band block that stores its samples: its own, or, for the
        // pulled-back last along an axis, the one before it.
        private static bool OverlapsStored(SdfLatticeBand band, int bx, int by, int bz) {
            var (ox, oy, oz) = (Before(block: bx, count: band.Blocks.X, samples: band.Samples.X), Before(block: by, count: band.Blocks.Y, samples: band.Samples.Y), Before(block: bz, count: band.Blocks.Z, samples: band.Samples.Z));

            foreach (var z in (ReadOnlySpan<int>)[bz, oz]) {
                if (z < 0) { continue; }
                foreach (var y in (ReadOnlySpan<int>)[by, oy]) {
                    if (y < 0) { continue; }
                    foreach (var x in (ReadOnlySpan<int>)[bx, ox]) {
                        if ((x >= 0) && band.Stored(block: band.Block(bx: x, by: y, bz: z))) { return true; }
                    }
                }
            }
            return false;

            static int Before(int block, int count, int samples) => (((count >= 2) && (block == (count - 1)) && ((samples % BoundBlock) != 0)) ? (count - 2) : -1);
        }
    }

    /// <summary>Returns whether a group's GPU field is one its CPU projection reads, so the bake's interval and affine
    /// bounds may stand in for its samples: the group's resource closure (<see cref="SdfMeshGeometryBuilder.Resources"/>,
    /// each instruction asked with its shape and blend, the closure its geometry keys) holds nothing the CPU projection
    /// cannot see, and no glyph is thickened. A group refused here samples every block, so its bounds never clear a block
    /// that holds its kernel's surface.</summary>
    /// <param name="group">The group.</param>
    /// <returns>Whether the bounds may skip the group's samples.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> is <see langword="null"/>.</exception>
    public static bool Boundable(SdfMeshBakeGroup group) {
        ArgumentNullException.ThrowIfNull(argument: group);

        return ((group.GlyphCell <= 0f) && ((group.Geometry.Resources & BoundUnseen) == 0));
    }

    // In the take, under the gate: hands a group's grid lattice to the pool to be bounded before it is sampled, once: a
    // coarse search's lattice, or a final lattice before its first slab. True when the group is held by that job (or
    // retired), so the take passes it by.
    private bool QueueBounds(Group group, in SdfMeshBakeRequest next) {
        var final = ((next.Slab >= 0) ? group.Final : null);

        if (final is not null) { final.Bounded = true; }

        var lattice = (final?.Lattice ?? next);

        // A group one of whose lattices priced its walks out skips subsequent descents: they cover its box no more
        // emptily than the one before (a coarse search narrows toward the surface, and the final lattice spans the box it
        // converged on). Refine can still enclose the final blocks from samples the coarse search already paid for.
        var checksTile = !group.BoxSign.HasValue && group.ClosingBox.HasValue;
        if ((!checksTile && ((lattice.Samples < BoundLeastSamples) || group.BoundsPricedOut)) || !Boundable(group: group) || (m_program is null)) {
            if (final is null) { group.Next = (next with { Bounded = true }); }
            return false;
        }
        if (!group.QueueWork()) { return true; }

        var field = group.FieldCount;
        var request = next;

        group.Contouring = true;
        EnqueueStage(group: group, urgent: true, work: () => Bound(field: field, final: final, group: group, request: request));
        return true;
    }

    // A box of blocks [Low, High) the bounds' descent asks about.
    private readonly record struct BoundBox((int X, int Y, int Z) Low, (int X, int Y, int Z) High) {
        // Whether the box is one block, which must settle.
        public bool Single => (((High.X - Low.X) == 1) && ((High.Y - Low.Y) == 1) && ((High.Z - Low.Z) == 1));
        public int Blocks => (((High.X - Low.X) * (High.Y - Low.Y)) * (High.Z - Low.Z));

        // Its two halves across its longest run, the low half first.
        public (BoundBox Low, BoundBox High) Halves() {
            var (sx, sy, sz) = ((High.X - Low.X), (High.Y - Low.Y), (High.Z - Low.Z));

            if ((sx >= sy) && (sx >= sz)) {
                var middle = (Low.X + (sx / 2));
                return (new(Low: Low, High: (middle, High.Y, High.Z)), new(Low: (middle, Low.Y, Low.Z), High: High));
            }
            if (sy >= sz) {
                var middle = (Low.Y + (sy / 2));
                return (new(Low: Low, High: (High.X, middle, High.Z)), new(Low: (Low.X, middle, Low.Z), High: High));
            }

            var half = (Low.Z + (sz / 2));
            return (new(Low: Low, High: (High.X, High.Y, half)), new(Low: (Low.X, Low.Y, half), High: High));
        }
    }

    // On the pool, holding the group: classifies the lattice's blocks and gives the group the lattice it samples next (the
    // coarse lattice's blocks, or the final lattice's first slab), or finishes the group as empty when no block can hold the
    // surface. The program is read under a claim of the job's own, and only while the group's instructions still stand
    // where they stood when the job was queued (Group.FieldCount); a program that moved them since leaves the lattice
    // unbounded, as a moved field does below.
    private void Bound(Group group, FinalLattice? final, in SdfMeshBakeRequest request, long field) {
        var started = SdfMeshBakeReport.StageStart.Now();
        var pending = request;
        if (group.TryGetProjectedEvaluator(field: field, evaluator: out var existing)) {
            Classify(group, final, pending, field, existing, started);
            return;
        }
        if (ClaimProgram(field: field, group: group) is not { } program) {
            group.ReleaseProjectedField();
            Classify(group, final, pending, field, null, started);
            return;
        }

        // The projection holds snapshots claimed from this version of the program. Release that claim
        // on disposal or once the fixed interpreter has incorporated them, even if the job changes workers.
        SdfFieldEvaluator? evaluator = null;
        var projecting = new SdfLatticeSteps(Project());
        var reading = false;
        Advance(projecting, () => Classify(group, final, pending, field, evaluator, started), () => {
            projecting.Dispose();
            if (!reading) { program.Release(); }
        });

        IEnumerable<bool> Project() {
            reading = true;
            try {
                var projection = SdfMeshAudit.Field(group: group, program: program);
                yield return false;
                var build = new SdfFieldEvaluator.ProjectionBuild(projection, SdfFieldReading.Render, regional: projection.InstructionCount > DirectInstructions);
                while (true) {
                    try {
                        if (build.Advance(StageJob.Budget)) { evaluator = build.Result; break; }
                    } catch (Exception exception) when (exception is ArgumentException or ArithmeticException) {
                        // The same optional projection as SdfMeshAudit.TryEvaluator. A refusal samples the field.
                        break;
                    }
                    yield return false;
                }
                group.SetProjectedEvaluator(field: field, evaluator: evaluator);
            } finally { program.Release(); }
        }
    }

    private void Classify(Group group, FinalLattice? final, in SdfMeshBakeRequest request, long field,
        SdfFieldEvaluator? evaluator, SdfMeshBakeReport.StageStart started) {
        var lattice = (final?.Lattice ?? request);
        var tile = group.ClosingBox;
        var firstBox = !group.BoxSign.HasValue && (tile.HasValue || (!group.Dynamic && !group.IsWorld && SdfMeshBakeReport.ReadsSurfaces));
        var sign = SdfBakeBoxSign.Unknown;
        var heightFunction = false;
        var pending = request;
        if (!firstBox || evaluator is null) { Classified(); return; }
        var scan = new SdfLatticeSteps(ReadBox());
        Advance(scan, Classified, scan.Dispose);

        IEnumerable<bool> ReadBox() {
            var (low, high) = (tile ?? (group.PlannedLow, group.PlannedHigh));
            // A tier can sample as coarsely as the fewest cells allowed across the group. The stencil's farthest
            // offset at that spacing also covers every finer region, including the CPU reader's minimum spacing.
            var widestCell = VectorFunctions.MaxComponent(group.High - group.Low) / (SdfMeshTier.CoarsestSamples - 1);
            var tapSpacing = SdfMeshCpuField.TapSpacing(SdfMeshBakeTaps.Spacing(new Vector3(widestCell)));
            var tapReach = SdfMeshBakeTaps.Offsets[0].Length() * tapSpacing;
            var numericPad = BoundsPad(lattice, lattice.Cell.Length());
            var stepScale = (double)evaluator.StepScale;
            var tapPad = (float)(tapReach / stepScale);

            if ((stepScale > 0f) && float.IsFinite(tapPad)) {
                var pad = numericPad + new Vector3(float.BitIncrement(tapPad));
                // Keep the block walk's clearance from zero for the CPU and device readers' arithmetic rounding.
                var lower = SdfMeshAudit.Fixed(low - pad);
                var upper = SdfMeshAudit.Fixed(high + pad);
                var walk = new SdfFieldEvaluator.DistanceWalk(evaluator);
                walk.Begin(lower, upper, SdfBoundsReading.Interval);
                while (!walk.Advance(StageJob.Budget)) { yield return false; }
                sign = walk.Answered ? SignOf(walk.Distance, BoundBand(lattice)) : SdfBakeBoxSign.Unknown;
                if (tile.HasValue && sign == SdfBakeBoxSign.MixedOrUndecided && SdfMeshBakeReport.ReadsSurfaces) {
                    yield return false;
                    walk.BeginBeforeClosingBox(lower, upper);
                    while (!walk.Advance(StageJob.Budget)) { yield return false; }
                    if (walk.Answered && SignOf(walk.Distance, numericPad.Length()) == SdfBakeBoxSign.Solid) {
                        sign = SdfBakeBoxSign.SolidWithCaps;
                    }
                }
            }
            if (tile.HasValue && (sign == SdfBakeBoxSign.MixedOrUndecided) && SdfMeshBakeReport.ReadsSurfaces) {
                yield return false;
                var slope = new SdfFieldEvaluator.ChartSlopeWalk(evaluator, low - numericPad, high + numericPad, group.ChartSphereCenter, beforeClosingBox: true);
                // A strict sign makes each chart column monotone through the box. An occupied column crosses once.
                while (!slope.Advance(StageJob.Budget)) { yield return false; }
                heightFunction = !slope.Slope.Contains(FixedQ4816.Zero);
            }
        }

        void Classified() {
            var refusedTile = tile.HasValue && (sign == SdfBakeBoxSign.Empty);
            // What one sample of the lattice costs the GPU in the work units a take prices it in (TakeLimit.PerSample); zero
            // for a bake that samples on the CPU, whose bounds are never priced.
            var sampleWork = (SamplesOnGpu ? (((long)Math.Ceiling(Volatile.Read(location: ref m_setupWork)) + group.FieldInstructions) * lattice.GpuTapsPerSample) : 0L);

            if ((evaluator is null) || refusedTile) {
                Bounded(descent: null, field: field, final: final, firstBox: firstBox, group: group, heightFunction: heightFunction, refusedTile: refusedTile, request: in pending, sign: sign, started: started);
                return;
            }

            // Cost decisions span entire batches. The interpreter can stop within a single box or region.
            var descent = new BoundsDescent(evaluator: evaluator, helpersIdle: PoolFork.Idle, lattice: in lattice, sampleWork: sampleWork, trial: group.AffineTrial);
            var carried = pending;

            Resume(() => Advance(work: descent, then: () => Bounded(descent: descent, field: field, final: final, firstBox: firstBox, group: group, heightFunction: heightFunction, refusedTile: refusedTile, request: in carried, sign: sign, started: started)));
        }
    }
    // Ends a lattice's bounds once its descent has classified its blocks (or none was asked): accounts the walks and gives
    // the group its next lattice, or finishes it as empty when no block can hold the surface.
    private void Bounded(Group group, FinalLattice? final, in SdfMeshBakeRequest request, long field, SdfMeshBakeReport.StageStart started, BoundsDescent? descent, bool firstBox, SdfBakeBoxSign sign, bool heightFunction, bool refusedTile) {
        var lattice = (final?.Lattice ?? request);
        var blocks = descent?.Blocks;
        var walks = (descent?.Walks ?? 0L);
        var instructions = (descent?.Instructions ?? 0L);
        var affineWalks = (descent?.AffineWalks ?? 0L);
        var affineSettled = (descent?.AffineSettled ?? 0L);
        var pricedOut = (descent?.PricedOut ?? false);
        var empty = refusedTile || (blocks is { Sampled: 0 });

        Account(detail: new(Count: ((int)Math.Min(val1: walks, val2: int.MaxValue)), Dims: lattice.Dims, Factor: null, Measured: null), group: group, since: started, stage: BakeStage.Bound);
        // Only the group's one running job reads or writes its trial.
        group.AffineTrial = ((group.AffineTrial.Walks + affineWalks), (group.AffineTrial.Settled + affineSettled));

        if (empty && group.Stands(field: field)) { StoreEmpty(group); }

        var asked = request;

        Publish(group: group, site: BakeGate.Slab, apply: () => {
            group.Contouring = false;
            if (!GroupList.Holds(group: group) || !ReferenceEquals(objA: group.Final, objB: final)) { return; }
            var current = group.Stands(field: field);
            if (firstBox && current) {
                group.BoxSign = sign;
                m_accounts.SurfaceBox(sign, heightFunction);
            }
            m_accounts.BoundWalks += walks;
            m_accounts.BoundInstructions += instructions;
            m_accounts.BoundAffineWalks += affineWalks;
            m_accounts.BoundAffineSettled += affineSettled;
            if (pricedOut) {
                m_accounts.BoundPricedOut++;
                group.BoundsPricedOut = true;
            }
            // A field adopted since the bounds' program was read may have moved the surface: the lattice samples whole.
            var bounded = ((refusedTile || (blocks is not null)) && current);

            if (bounded) {
                m_accounts.BoundLattices++;
                m_accounts.BoundSkipped += (blocks?.Skipped ?? lattice.Samples);
            } else {
                m_accounts.BoundRefused++;
            }
            if (final is not null) {
                if (bounded && empty) {
                    EndEmptyFinal(group: group)?.Dispose();
                } else {
                    final.Blocks = (bounded ? blocks : null);
                    group.Next = SlabOf(group: group);
                }
            } else if (bounded && empty) {
                group.ReleaseProjectedField();
                group.FoundNoSurface(how: $" after {group.Refinements} refinements, by its bounds");
                CompleteDraw(group, SdfProductOutcome.Empty);
            } else {
                group.Next = (bounded ? blocks!.Request(end: blocks.Count.Z, first: 0, lattice: in asked) : asked) with { Bounded = true };
            }
            if (refusedTile && current) { group.Outcome = "padded closing box is empty"; }
        });
    }

    // Siblings describe only which cuts overlap. The proof reads this tile's own field before
    // intersection, padded past the cell corners and gradient taps. A patch may merge only when
    // the whole slab is solid. Subdivide uncertain patches so a groove leaves a fine strip at the
    // rim without forcing the rest of a long face to the exterior's tier.
    private static IEnumerable<bool> ClosingFaces(Group group, FinalLattice final, SdfFieldEvaluator field) {
        if (group.ClosingBox is not { } box || !((double)field.StepScale > 0d)) { yield break; }
        var lattice = final.Lattice;
        var cell = lattice.Cell;
        var numeric = BoundsPad(lattice, cell.Length());
        var taps = SdfMeshBakeTaps.Offsets[0].Length() * SdfMeshCpuField.TapSpacing(SdfMeshBakeTaps.Spacing(cell));
        var pad = numeric + new Vector3(float.BitIncrement((float)(taps / (double)field.StepScale)));
        if (!float.IsFinite(pad.LengthSquared())) { yield break; }

        var coarsest = SdfMeshTier.Cell(group.CoarsestTier);
        var walk = new SdfFieldEvaluator.DistanceWalk(field);
        var pending = new Stack<BoundBox>();
        int[] cells = [lattice.Dims.X - 1, lattice.Dims.Y - 1, lattice.Dims.Z - 1];
        var low = new int[3];
        var high = new int[3];
        using var mask = new Puck.Abstractions.Memory.OwnedBuffer<byte>(group.Allocator, group.Memory);
        static int At((int X, int Y, int Z) point, int axis) => axis switch { 0 => point.X, 1 => point.Y, _ => point.Z };
        for (var face = 0; face < group.SiblingFaces.Length; face++) {
            var (first, last) = group.SiblingFaces.Span[face];
            var axis = first.X == last.X ? 0 : first.Y == last.Y ? 1 : 2;
            var positive = first[axis] == box.High[axis];
            if (last[axis] != first[axis] || (!positive && first[axis] != box.Low[axis])) { continue; }

            for (var a = 0; a < 3; a++) {
                var start = (first[a] - lattice.Origin[a]) / cell[a];
                if (a == axis) {
                    low[a] = positive ? (int)MathF.Ceiling(start) - 1 : (int)MathF.Floor(start);
                    high[a] = low[a] + 1;
                } else {
                    // Leave a complete band at every edge for the ordinary crease solver.
                    low[a] = Math.Max(0, (int)MathF.Ceiling(start) + 1);
                    high[a] = Math.Min(cells[a], (int)MathF.Floor((last[a] - lattice.Origin[a]) / cell[a]) - 1);
                }
            }
            if (low[axis] < 0 || high[axis] > cells[axis] || low[0] >= high[0] || low[1] >= high[1] || low[2] >= high[2]) { continue; }
            var u = (axis + 1) % 3;
            var v = (axis + 2) % 3;
            var width = high[u] - low[u];
            var height = high[v] - low[v];
            mask.Resize(width * height, clear: false, preserve: false);
            mask.GetSpan().Clear();
            pending.Push(new((low[0], low[1], low[2]), (high[0], high[1], high[2])));
            while (pending.TryPop(out var patch)) {
                yield return false;
                var lower = lattice.Origin + new Vector3(patch.Low.X, patch.Low.Y, patch.Low.Z) * cell;
                var upper = lattice.Origin + new Vector3(patch.High.X, patch.High.Y, patch.High.Z) * cell;
                walk.BeginBeforeClosingBox(SdfMeshAudit.Fixed(lower - pad), SdfMeshAudit.Fixed(upper + pad));
                while (!walk.Advance(StageJob.Budget)) { yield return false; }
                if (!walk.Answered) { continue; }
                var sign = SignOf(walk.Distance, numeric.Length());
                if (sign is SdfBakeBoxSign.Empty or SdfBakeBoxSign.Unknown) { continue; }
                if (sign == SdfBakeBoxSign.Solid) {
                    var x = At(patch.Low, u) - low[u];
                    var span = At(patch.High, u) - At(patch.Low, u);
                    for (var y = At(patch.Low, v); y < At(patch.High, v); y++) {
                        mask.AsSpan(x + width * (y - low[v]), span).Fill(1);
                    }
                    continue;
                }
                if (patch.Single) { continue; }
                var halves = patch.Halves();
                pending.Push(halves.High);
                pending.Push(halves.Low);
            }

            // A certified strip can be one cell wide and dozens long. One vertex for
            // that strip would fan triangles from its centre across adjacent creases.
            // A block needs half its span of certified surface on all four sides.
            // Split the longest run until it fits, leaving at least one complete cell
            // around the uncertain rim to the regular solver.
            var stepU = Math.Max(1, (int)MathF.Floor(coarsest / cell[u]));
            var stepV = Math.Max(1, (int)MathF.Floor(coarsest / cell[v]));
            if ((stepU == 1 && stepV == 1) || width < 3 || height < 3) { continue; }
            pending.Push(new((low[0], low[1], low[2]), (high[0], high[1], high[2])));
            while (pending.TryPop(out var tile)) {
                yield return false;
                if (tile.Single) { continue; }
                var x = At(tile.Low, u) - low[u];
                var y = At(tile.Low, v) - low[v];
                var right = At(tile.High, u) - low[u];
                var bottom = At(tile.High, v) - low[v];
                var span = right - x;
                var rows = bottom - y;
                var any = false;
                for (var row = y; row < bottom && !any; row++) {
                    any = mask.AsSpan(x + width * row, span).Contains((byte)1);
                }
                if (!any) { continue; }

                var rim = Math.Max(span, rows) / 2;
                var buried = span <= stepU && rows <= stepV &&
                    x >= rim && y >= rim && right + rim <= width && bottom + rim <= height;
                for (var row = y - rim; buried && row < bottom + rim; row++) {
                    buried = !mask.AsSpan(x - rim + width * row, span + 2 * rim).Contains((byte)0);
                }
                if (buried && final.Sampled!.TryCloseFace(tile.Low, tile.High, axis, positive)) { continue; }
                var halves = tile.Halves();
                pending.Push(halves.High);
                pending.Push(halves.Low);
            }
        }
    }

    private static SdfBakeBoxSign SignOf(FixedInterval bounds, float margin) {
        if (bounds.IsUnbounded) { return SdfBakeBoxSign.Unknown; }
        if ((double)bounds.Lower > margin) { return SdfBakeBoxSign.Empty; }
        return (double)bounds.Upper < -margin ? SdfBakeBoxSign.Solid : SdfBakeBoxSign.MixedOrUndecided;
    }

    // Past the float arithmetic of the kernel's positions and the fixed-point conversion of the interval endpoints.
    private static Vector3 BoundsPad(in SdfMeshBakeRequest lattice, float cellReach) => new(
        value: ((1.0e-5f * (lattice.Origin.Length() + (cellReach * Math.Max(lattice.Dims.X, Math.Max(lattice.Dims.Y, lattice.Dims.Z))))) + (2f / 65536f)));

    private static float BoundBand(in SdfMeshBakeRequest lattice) => (BoundBandDiagonals * lattice.Cell.Length());

    // The lattice's blocks, each sampled or skipped with its fill. A box asks the interval reading first, and the affine
    // reading (SdfBoundsReading.Affine) only where the interval leaves it unsettled and is wider than the box's diagonal:
    // a field no steeper than a distance varies by at most that diagonal over the box, so a wider interval is the
    // interval's own looseness (a rotated box's hull, a blend's operands read apart), which the affine reading's shared
    // symbols take back, and a narrower one straddles the band because the surface is near. An affine walk costs several
    // interval walks, so a group asks it only while it pays (AffinePays): past AffineTrialWalks, while one affine walk in
    // AffineWalksPerSettle settles a box the interval left, the group's walks counted across its lattices (the trial
    // passed in). Both readings are certified, so the choice moves only the work, never which blocks may skip.
    //
    // The walks themselves are priced the same way, in counted work: past BoundTrialWalks, a lattice goes on walking only
    // while the samples its walks have skipped would have cost the GPU (`sampleWork` units each) at least the instructions
    // the walks visited cost (WalkWork units each), and every box not yet settled when they stop paying is sampled. A
    // field whose interval walk costs thousands of samples' GPU work (a large tree's excerpt) skips too few samples a
    // walk to pay. Counts only, so the same lattice walks the same way on any load. Sampling a block is always correct
    // (the invariant above), so stopping moves only the work, never the mesh.
    //
    // The descent runs level by level (breadth first), every box of a run of a level walked in parallel: a box's walk
    // reads only the evaluator and the box, so the boxes of one level are independent. What may walk is decided between
    // runs, from the totals of the runs before, and the boxes split and settle in level order, so the blocks, the walks
    // and the decisions are a function of the lattice and the trial alone, whatever the threads' schedule. Pays is asked
    // before each run, and a priced run takes no more boxes than the trial has left or than would still pay were none to
    // skip a sample (RunOf), so a lattice walks at most one box past the point where its walks stop paying; AffineBudget admits only the affine walks that keep AffinePays true were every one to settle nothing, so
    // the affine reading never overspends what the serial rule allows.
    //
    // The descent is resumable work (IResumableWork): its state is the level, the next level, the run's place in the
    // level and the totals. A walk can stop within a tape. Decisions between runs use the completed totals
    // alone, so a descent cut by any budgets classifies the blocks, and counts the walks, as one run to its end does.
    private sealed class BoundsDescent : IResumableWork {
        private readonly SdfFieldEvaluator.DistanceWalk m_walk;
        private readonly (long Walks, long Settled) m_trial;
        private readonly long m_sampleWork;
        private readonly Func<bool>? m_helpersIdle;
        private readonly LatticeBlocks m_blocks;
        private readonly Vector3 m_origin;
        private readonly Vector3 m_cell;
        private readonly float m_band;
        private readonly Vector3 m_pad;
        private readonly Vector3 m_size;
        private readonly Vector3 m_reach;
        private long m_count;
        private long m_affineCount;
        private long m_affineWins;
        private long m_skipped;
        private bool m_stopped;
        private long m_walked;
        private List<BoundBox> m_level;
        private List<BoundBox> m_next = [];
        // Where the next run starts in the level.
        private int m_first;
        // One run's answers, indexed by the box's place in the run: its fill (NaN while it may hold the surface), whether
        // its interval was looser than its diagonal, and the instructions its walks visited.
        private readonly float[] m_fills = new float[DescentRun];
        private readonly bool[] m_loose = new bool[DescentRun];
        private readonly long[] m_visits = new long[DescentRun];
        private readonly List<int> m_affine = [];

        public BoundsDescent(SdfFieldEvaluator evaluator, in SdfMeshBakeRequest lattice, (long Walks, long Settled) trial, long sampleWork, Func<bool>? helpersIdle) {
            m_walk = new(evaluator);
            m_trial = trial;
            m_sampleWork = sampleWork;
            m_helpersIdle = helpersIdle;
            m_blocks = new LatticeBlocks(dims: lattice.Dims);
            (m_origin, m_cell) = (lattice.Origin, lattice.Cell);
            m_band = BoundBand(lattice);
            // Past every float position the kernel computes for a sample in the box (origin + index · cell, two roundings).
            m_pad = BoundsPad(lattice, m_cell.Length());
            m_reach = IncidentReach((float)(double)evaluator.StepScale);
            m_size = new Vector3(m_blocks.Size.X - 1, m_blocks.Size.Y - 1, m_blocks.Size.Z - 1) + m_reach;
            m_level = [new(Low: (0, 0, 0), High: m_blocks.Count)];
        }

        // The lattice's blocks, each sampled or skipped with its fill, once the descent has ended.
        public LatticeBlocks Blocks => m_blocks;
        // The boxes walked in the interval reading, the instructions every walk visited, the affine walks and the boxes
        // they settled, and whether the walks stopped for not paying.
        public long Walks => m_count;
        public long Instructions => m_walked;
        public long AffineWalks => m_affineCount;
        public long AffineSettled => m_affineWins;
        public bool PricedOut => m_stopped;

        // The region cursor and the outer trial share the unit's deadline.
        private WorkBudget m_budget;
        private IEnumerator<bool>? m_steps;

        public bool Advance(WorkBudget budget) {
            m_budget = budget;
            m_steps ??= Descend().GetEnumerator();
            while (m_steps.MoveNext()) {
                if (budget.Spent) { return false; }
            }
            m_steps.Dispose();
            return true;
        }

        private IEnumerable<bool> Descend() {
            while (!m_stopped && m_level.Count != 0) {
                if (m_first >= m_level.Count) {
                    (m_level, m_next) = (m_next, m_level);
                    m_next.Clear();
                    m_first = 0;
                    continue;
                }
                var level = m_level;
                var first = m_first;
                // A run no other thread would help with walks one box, so the descent reads its budget between boxes, as a
                // serial walk would decide (a walk of a large field runs to a millisecond); one forked across idle threads
                // walks a whole run.
                var run = RunOf(left: (level.Count - first));

                if ((run > 1) && !(m_helpersIdle ?? PoolFork.Idle)()) { run = 1; }

                m_stopped |= !Pays();
                // A run earlier in this level may already have queued children.
                // Both those children and the untouched tail still need samples.
                // Leaving either at the array's default would assert a zero field.
                if (m_stopped) {
                    var count = level.Count + m_next.Count;
                    for (var at = first; at < count; at++) {
                        var box = at < level.Count ? level[at] : m_next[at - level.Count];
                        Settle(box, float.NaN);
                        if ((at & 127) == 0) { yield return false; }
                    }
                    yield break;
                }
                m_count += run;
                // Keep the decision and pricing for the entire admitted run.
                // Only the independent walks are interrupted. The affine trial
                // sees exactly the same candidates in the same order.
                for (var at = 0; at < run; at++) {
                    BeginWalk(level[first + at], SdfBoundsReading.Interval);
                    while (!m_walk.Advance(m_budget)) { yield return false; }
                    m_fills[at] = Result(out m_loose[at], out m_visits[at]);
                    yield return false;
                }
                for (var at = 0; (at < run); at++) { m_walked += m_visits[at]; }

                // The boxes the interval left unsettled and wider than their diagonal, in level order, as many as the affine
                // budget admits.
                var budget = AffineBudget(settled: (m_trial.Settled + m_affineWins), walks: (m_trial.Walks + m_affineCount));
                var affine = m_affine;

                affine.Clear();
                for (var at = 0; ((at < run) && (affine.Count < budget)); at++) {
                    if (float.IsNaN(f: m_fills[at]) && m_loose[at]) { affine.Add(item: at); }
                }
                if (affine.Count > 0) {
                    m_affineCount += affine.Count;
                    foreach (var at in affine) {
                        BeginWalk(level[first + at], SdfBoundsReading.Affine);
                        while (!m_walk.Advance(m_budget)) { yield return false; }
                        m_fills[at] = Result(out _, out m_visits[at]);
                        yield return false;
                    }
                    foreach (var at in affine) {
                        m_walked += m_visits[at];
                        m_affineWins += (float.IsNaN(f: m_fills[at]) ? 0L : 1L);
                    }
                }
                for (var at = 0; (at < run); at++) {
                    var box = level[(first + at)];

                    if (float.IsNaN(f: m_fills[at]) && !box.Single) {
                        var (low, high) = box.Halves();

                        m_next.Add(item: low);
                        m_next.Add(item: high);
                    } else {
                        Settle(box: box, fill: m_fills[at]);
                    }
                }
                m_first = (first + run);
            }
        }

        private bool Pays() => ((m_sampleWork == 0L) || (m_count < BoundTrialWalks) || ((m_skipped * m_sampleWork) >= (m_walked * WalkWork)));
        // The boxes the next run walks of the `left` its level holds: no more than the trial has left, and past the trial
        // no more than would still pay were none of them to skip a sample, at the walks' mean cost so far, and at least
        // one; so a priced lattice walks at most one box past the point where its walks stop paying, as a serial walk
        // would. A bake that samples on the CPU prices nothing and takes whole runs.
        private int RunOf(int left) {
            var run = Math.Min(val1: DescentRun, val2: left);

            if (m_sampleWork == 0L) { return run; }
            if (m_count < BoundTrialWalks) { return (int)Math.Min(val1: run, val2: (BoundTrialWalks - m_count)); }

            var mean = (Math.Max(val1: 1L, val2: (m_walked / Math.Max(val1: 1L, val2: m_count))) * WalkWork);
            var slack = Math.Max(val1: 0L, val2: ((m_skipped * m_sampleWork) - (m_walked * WalkWork)));

            return (int)Math.Min(val1: run, val2: ((slack / mean) + 1L));
        }

        // The nearer end of an enclosure that clears the band, or NaN where it may hold the surface.
        private float FillOf(FixedInterval bounds) {
            if (bounds.IsUnbounded) { return float.NaN; }

            var lower = ((float)((double)bounds.Lower));
            var upper = ((float)((double)bounds.Upper));

            return ((lower > m_band) ? lower : ((upper < -m_band) ? upper : float.NaN));
        }
        // Include the neighbouring cells where the field scale requires them.
        private (Vector3 Low, Vector3 High) Extent(BoundBox box) => (
            ((m_origin + ((m_blocks.CornerOf(x: box.Low.X, y: box.Low.Y, z: box.Low.Z) - m_reach) * m_cell)) - m_pad),
            ((m_origin + ((m_blocks.CornerOf(x: (box.High.X - 1), y: (box.High.Y - 1), z: (box.High.Z - 1)) + m_size) * m_cell)) + m_pad)
        );
        // One walk over a box in a reading: its fill, or NaN where the walk refused it, and whether the enclosure is
        // looser than the box's diagonal. Reads only the evaluator and the box, so any thread may take it.
        private float m_diagonal;

        private void BeginWalk(BoundBox box, SdfBoundsReading reading) {
            var (low, high) = Extent(box: box);
            m_diagonal = (high - low).Length();
            m_walk.Begin(SdfMeshAudit.Fixed(low), SdfMeshAudit.Fixed(high), reading);
        }

        private float Result(out bool wide, out long visited) {
            var bounds = m_walk.Distance;
            visited = Math.Max(1, m_walk.InstructionsWalked);
            wide = m_walk.Answered && (bounds.IsUnbounded || (((double)bounds.Upper - (double)bounds.Lower) > m_diagonal));
            return m_walk.Answered ? FillOf(bounds) : float.NaN;
        }

        private void Settle(BoundBox box, float fill) {
            for (var z = box.Low.Z; (z < box.High.Z); z++) {
                for (var y = box.Low.Y; (y < box.High.Y); y++) {
                    for (var x = box.Low.X; (x < box.High.X); x++) {
                        m_blocks.Fill[m_blocks.Index(x: x, y: y, z: z)] = fill;
                    }
                }
            }
            if (float.IsNaN(f: fill)) { m_blocks.Sampled += box.Blocks; } else { m_skipped += ((long)box.Blocks * m_blocks.PerBlock); }
        }
        // One run of the level from where the last ended: the decision whether the walks still pay, then the run's
        // interval walks, the affine walks the budget admits, and each box split or settled, in level order.
    }
    // The largest batch sharing a cost and affine-trial decision. A walk can yield independently of its batch.
    private const int DescentRun = 64;
    private static bool AffinePays(long walks, long settled) => ((walks < AffineTrialWalks) || ((settled * AffineWalksPerSettle) >= walks));
    // The affine walks a run may take that keep AffinePays true before each of them were none of them to settle a box:
    // what the serial rule would have taken at most from the same totals.
    private static long AffineBudget(long walks, long settled) => Math.Max(val1: 0L, val2: Math.Max(val1: (AffineTrialWalks - walks), val2: (((settled * AffineWalksPerSettle) - walks) + 1L)));


    // The next slab of a bounded final lattice: whole layers of blocks from the plane its last slab ended at, the sampled
    // blocks of as many layers as LatticeTaps takes (at least one sampled block), and every later layer when none of them
    // samples a block.
    private static SdfMeshBakeRequest BlockSlabOf(FinalLattice final, LatticeBlocks blocks) {
        var first = (final.Planes / BoundBlock);
        var end = first;
        var sampled = 0;

        while (end < blocks.Count.Z) {
            var layer = blocks.SampledIn(layer: end);

            if ((sampled > 0) && (((long)(sampled + layer) * blocks.PerBlock) > LatticeTaps)) { break; }
            sampled += layer;
            end++;
        }

        var rest = end;

        while ((rest < blocks.Count.Z) && (blocks.SampledIn(layer: rest) == 0)) { rest++; }
        if (rest == blocks.Count.Z) { end = rest; }

        return blocks.Request(end: end, first: first, lattice: final.Lattice) with {
            Slab = (first * BoundBlock),
            BlockPlanes = (Math.Min(val1: (end * BoundBlock), val2: blocks.Dims.Z) - (first * BoundBlock)),
        };
    }

    // Copies a block slab's answer into its final lattice's band.
    private IEnumerable<bool> RefineBlocks(Group group, SdfMeshBakeRequest request, Answer answer) {
        var blocks = request.BlockFill!;
        var whole = request with { Dims = blocks.Dims, Blocks = default, BlockFill = null };
        var values = ArrayPool<float>.Shared.Rent(whole.Samples);
        try {
            blocks.ExpandWhole(end: blocks.Count.Z, first: 0, request: in request, values: values, words: answer.Words);
            yield return false;
            foreach (var _ in Refine(group, whole, answer, request.Samples, values)) { yield return false; }
        } finally {
            ArrayPool<float>.Shared.Return(values);
        }
    }

    private FinalLattice? EndEmptyFinal(Group group) {
        var emptied = group.Final;

        group.ReleaseProjectedField();
        group.Final = null;
        CompleteDraw(group, SdfProductOutcome.Empty, reason: "no crossed cell in the final lattice");
        return emptied;
    }
}
