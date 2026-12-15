using System.Numerics;
using Puck.Abstractions.Memory;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Counting;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// THE REGION INDEX of a regional evaluator: for each cube of the world a point query has touched, its tape, the ranges
// of the stream a walk at any point of the cube has to read. A point walk reads its region's tape in place of the whole
// stream and answers the same distance and material, to the bit.
//
// A tape is the record of one regional box walk over the region's box (WalkBounds with a record): every range of the
// stream that walk neither jumped over nor found inert. The walk holds the interval that encloses, at each place in the
// stream, the accumulator a point walk holds there at every point of the box (the interval interpreter's inclusion,
// SdfFieldEvaluator.Bounds.cs). Against that interval it drops three things, each of which leaves every such point
// walk's distance and material as they were:
//
// - An instance or a chain a point certificate clears at every point of the box (Reach.RegionClears): the point walk's
//   own skip (SdfFieldEvaluator.Cull.cs), asked at the box's nearest point to the certificate's centre against the
//   interval's upper end, which is at least any point's accumulator. The primer's clearance is held one raw past the
//   primer's upper end, since an instance it skips may stand before the primer in the stream, where an equal candidate
//   would keep its own material.
// - An inert join (RegionJoinClears): the join's candidate, enclosed over the box by the interval rules, stands past the
//   accumulator's upper end by the blend's identity margin, so the join leaves every point's distance and material as
//   they were. This needs no certificate, so it reaches the shapes and folds that have none. A chain whose every join
//   is inert is dropped whole, its point ops with it; in a chain that goes on to a join that is not, the inert joins
//   before that one are dropped singly and the chain's point ops stay.
// - Everything before a chain whose first join that is not inert takes the root accumulator over (RegionJoinClears, the
//   other way): the candidate stands below the accumulator's lower end, and below the far seed a walk starts from, by
//   the same margin. A walk that enters the stream at that chain's ResetPoint reaches the join holding the far seed,
//   since the chain's earlier joins are dropped, and leaves it holding the candidate and its material, as the whole
//   stream's walk does. The rule holds only for that first join, at the root's depth: a chain that has joined by
//   another blend, edited the field or crossed a scope holds what a walk from its ResetPoint does not. The first two
//   drops are skips at a chain's own place in the stream, which keep every chain that stands before the nearest
//   geometry in stream order; this is the one that drops those, as a program emitted in rows needs.
//
// A jump lands on a chain's or an instance's first instruction, and a chain keeps its ResetPoint and point ops unless
// it is dropped whole, so a point walk's root frame finds its prefix on whichever chain it reads first. A point walk
// over a tape still makes its own skips at its own point.
//
// Regions are cubes of a power-of-two edge, each recorded over its cube and RegionPad either side, which is the box its
// tape answers. A root region is recorded over the whole stream. A child, half its parent's
// edge, is recorded over its parent's tape: what the parent dropped is dropped for every point of the child. A region
// divides until its tape is short or its edge is the least. A region is recorded by the second walk that reaches it;
// the first marks it and reads the region around it, so scattered points record nothing. A region is immutable once
// published and is published by compare and exchange, so walks on any thread share the index; two threads may record
// one region twice, to the same tape. The index holds at most RegionLimit marks and regions and drops them all on
// reaching it.
public sealed partial class SdfFieldEvaluator {
    // A root region's edge, 2⁴ units, and the ordinary leaf edge, 2¹ units, as shifts of a raw coordinate. A root is recorded
    // over the whole stream, so its edge sets what a first touch costs: at this edge the walk visits what stands within
    // a few tens of units of the box.
    private const int RegionRootShift = (FixedQ4816.FractionBitCount + 4);
    private const int RegionLeafShift = (FixedQ4816.FractionBitCount + 1);
    // A region whose tape holds no more instructions than this does not divide.
    private const int RegionShortTape = 32;
    private const int RegionLimit = (1 << 14);
    // How far past its cube a region's tape is recorded: 2⁻⁵ units in raws. A tape answers every point within the pad
    // of its cube, which is what lets one walk read the taps of a gradient around a point of the cube.
    private const long RegionPad = (1L << (FixedQ4816.FractionBitCount - 5));

    // Mesh preparation and the audit can ask millions of neighbouring points of one dense
    // field. A two-metre leaf can still contain hundreds of distinct chains. Keep subdividing
    // such hot leaves down to four times the padding. Box proofs and deterministic walks keep
    // their original partition, and sparse visits still only mark a child on the first query.
    private int PointLeafShift => m_marksRegions && m_reading == SdfFieldReading.Render
        ? FixedQ4816.FractionBitCount - 3 : RegionLeafShift;

    private static bool Divides(RegionNode node, int edge, int least) =>
        edge > least && node.Instructions > (edge <= RegionLeafShift ? 4 * RegionShortTape : RegionShortTape);

    // A tape that holds nothing: one empty range, since a walk reads an empty span as the whole stream.
    private static readonly int[] EmptyTape = [0, 0];

    [ThreadStatic]
    private static OwnedBuffer<(int First, int End)>? RegionRecord;
    [ThreadStatic]
    private static OwnedBuffer<int>? RegionTape;
    [ThreadStatic]
    private static OwnedBuffer<int>? OtherTape;
    [ThreadStatic]
    private static OwnedBuffer<int>? RegionBounds;

    private readonly RegionIndex? m_regions;
    // Whether a point walk marks a region no walk has reached before a later one records it; a walk of an evaluator
    // that does not records every region on its way, as a box walk always does.
    private readonly bool m_marksRegions;

    /// <summary>Gets the kind counting regions recorded, a region recorded twice by a race counted twice.</summary>
    public static WorkKind RegionsBuilt { get; } = new(name: "sdf.regions.built", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the instructions the box walks visited to record regions.</summary>
    public static WorkKind RegionBuildInstructions { get; } = new(name: "sdf.regions.build-instructions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the instructions the recorded regions' tapes hold.</summary>
    public static WorkKind RegionTapeInstructions { get; } = new(name: "sdf.regions.tape-instructions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the times an index reached its limit and dropped its regions.</summary>
    public static WorkKind RegionResets { get; } = new(name: "sdf.regions.resets", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the point samples a march's cursor answered from the region it held, with no
    /// lookup (<see cref="RegionCursor"/>).</summary>
    public static WorkKind RegionCursorKept { get; } = new(name: "sdf.regions.cursor-kept", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the process-wide work of every regional evaluator's index. A monotonic total; a reader takes a
    /// window by reading twice. The point walks over the tapes count in <see cref="PointWork"/>. Every point walk over a
    /// tape counts here, from whichever thread reads the field, so the counts are sharded per thread.</summary>
    public static ShardedWorkCounterSet RegionWork { get; } = new(name: "sdf.regions", kinds: [RegionsBuilt, RegionBuildInstructions, RegionTapeInstructions, RegionResets, RegionCursorKept]);

    /// <summary>Gets whether the evaluator indexes its program by region: a point query walks the chains that can
    /// change the field in the region its point lies in, in place of the whole program, to the same answer, and a box
    /// query walks them over each region the box meets, to an enclosure of every point answer in the box.</summary>
    public bool IndexesRegions => (m_regions is not null);

    // Whether a walk has an instruction to read: inside the range it stands in, or in a later range of its tape, entered
    // no earlier than a skip has already carried the walk. A walk with no tape ends with its one range.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NextLive(ref int index, ref int end, ReadOnlySpan<int> tape, ref int at) {
        while (index >= end) {
            if (at >= tape.Length) {
                return false;
            }

            index = Math.Max(val1: index, val2: tape[at]);
            end = tape[(at + 1)];
            at += 2;
        }

        return true;
    }
    // The tape of the smallest recorded region a point of the frame lies in, or none when no walk has read the point's
    // root region before. A region is recorded on the second point walk that reaches it and only marked on the first,
    // which reads the region around it (the whole stream, for a root): a point no later walk comes near costs one walk,
    // and an index that drops its regions loses only those walks came back to.
    private bool TryRegionTape(FixedVector3 point, out RegionNode tape) {
        var region = RegionAt(least: PointLeafShift, record: !m_marksRegions, x: point.X.Value, y: point.Y.Value, z: point.Z.Value, edge: out _, settled: out _);

        tape = region!;

        return (region is not null);
    }
    // TryRegionTape through a cursor: a point inside the cube of the settled region the cursor holds reads that region's
    // tape with no lookup; any other point looks its region up and leaves the cursor on it when it is settled.
    private bool TryRegionTape(FixedVector3 point, ref RegionCursor cursor, out RegionNode tape) {
        var (x, y, z) = (point.X.Value, point.Y.Value, point.Z.Value);

        if (cursor.TryHeld(index: m_regions!, x: x, y: y, z: z, node: out var held)) {
            RegionWork.Count(kind: RegionCursorKept);
            tape = held;

            return true;
        }

        var region = RegionAt(least: PointLeafShift, record: !m_marksRegions, x: x, y: y, z: z, edge: out var edge, settled: out var settled);

        cursor = (((region is not null) && settled) ? new RegionCursor(index: m_regions!, node: region, edge: edge, x: x, y: y, z: z) : default);
        tape = region!;

        return (region is not null);
    }
    /// <summary>A march's memory of the region its latest sample read (<see cref="TryDistance(FixedPosition, ref RegionCursor, out FixedQ4816, out int)"/>):
    /// consecutive samples of one march mostly stand in one region, and a sample inside the cube of the region the cursor
    /// holds reads that region's tape without looking it up again. The answer is the one a lookup gives, to the bit:
    /// the invariant is the region index's own, that at every point of a region's cube a point walk over the region's
    /// tape answers what a walk over the whole stream answers. A region is immutable once published, and one the index
    /// has since dropped still answers its cube, so a held region never goes stale. The cursor holds only a settled region
    /// (one that does not divide further at the least edge a point asks for), so it never keeps a sample from a smaller
    /// region a later walk records. The default cursor holds nothing. One cursor serves one evaluator; it is refused by any
    /// other.</summary>
    public readonly struct RegionCursor {
        private readonly RegionIndex? m_index;
        private readonly RegionNode? m_node;
        private readonly int m_edge;
        private readonly long m_x;
        private readonly long m_y;
        private readonly long m_z;

        internal RegionCursor(RegionIndex index, RegionNode node, int edge, long x, long y, long z) {
            m_index = index;
            m_node = node;
            m_edge = edge;
            m_x = (x >> edge);
            m_y = (y >> edge);
            m_z = (z >> edge);
        }

        // Whether a raw point lies in the cube of the region held for the index asked for, and that region.
        internal bool TryHeld(RegionIndex index, long x, long y, long z, out RegionNode node) {
            node = m_node!;

            return (ReferenceEquals(objA: m_index, objB: index) && ((x >> m_edge) == m_x) && ((y >> m_edge) == m_y) && ((z >> m_edge) == m_z));
        }
    }
    // The region a raw point of the frame lies in whose edge is no less than the least asked for: the smallest such
    // region that does not divide further. A walk that does not record marks a region no walk has reached and stops
    // there, at the region around it, or at none when that is the root; it records a region an earlier walk marked. A
    // walk that records does so for every region on its way and never stops at a mark. A box query records and a point
    // query does not: a point answer is the same over any tape, but a box's interval is the tape's own, so the region a
    // box reads has to be a function of the program and the point alone, whatever walks came before and whenever the
    // index last dropped its regions. The edge is the found region's, as a shift of a raw coordinate, and it is settled when
    // it divides no further at the least edge asked for: neither a walk that records nor one that marks would stop
    // anywhere else for a point of its cube.
    private RegionNode? RegionAt(long x, long y, long z, int least, bool record, out int edge, out bool settled) {
        var regions = m_regions!;
        var shift = RegionRootShift;
        var key = new RegionKey(X: (x >> shift), Y: (y >> shift), Z: (z >> shift));

        edge = shift;
        settled = false;

        // A walk that loses a race, or finds the index dropped, reads the region it recorded itself: the same tape.
        if (!regions.Roots.TryGetValue(key: key, value: out var node)) {
            node = (record ? RecordRegion(parent: null, shift: shift, x: key.X, y: key.Y, z: key.Z) : RegionNode.Reached);

            if (regions.Roots.TryAdd(key: key, value: node)) {
                regions.Admit();
            }

            if (!record) {
                return null;
            }
        } else if (ReferenceEquals(objA: node, objB: RegionNode.Reached)) {
            node = RecordRegion(parent: null, shift: shift, x: key.X, y: key.Y, z: key.Z);
            _ = regions.Roots.TryUpdate(comparisonValue: RegionNode.Reached, key: key, newValue: node);
        }

        while (Divides(node, shift, least)) {
            shift--;

            var children = (node.Children ?? (Interlocked.CompareExchange(comparand: null, location1: ref node.Children, value: new RegionNode?[8]) ?? node.Children!));
            var slot = ((int)((((x >> shift) & 1L) | (((y >> shift) & 1L) << 1)) | (((z >> shift) & 1L) << 2)));
            var child = Volatile.Read(location: ref children[slot]);

            if ((child is null) && !record) {
                child = Interlocked.CompareExchange(comparand: null, location1: ref children[slot], value: RegionNode.Reached);

                if (child is null) {
                    break;
                }
            }

            if ((child is null) || ReferenceEquals(objA: child, objB: RegionNode.Reached)) {
                var recorded = RecordRegion(parent: node, shift: shift, x: (x >> shift), y: (y >> shift), z: (z >> shift));
                var held = Interlocked.CompareExchange(comparand: child, location1: ref children[slot], value: recorded);

                child = (((held is null) || ReferenceEquals(objA: held, objB: RegionNode.Reached)) ? recorded : held);
                regions.Admit();
            }

            node = child;
            edge = shift;
        }

        settled = !Divides(node, edge, least);

        return node;
    }
    // The bounds over a box of a regional evaluator: the box is cut along the faces of the regions it meets, each part is
    // walked over its own region's tape, and the answer is the hull of the parts' intervals.
    //
    // The invariant this rests on is the region index's own: at every point of a region's cube, a point walk over the
    // region's tape answers what a walk over the whole stream answers. A part lies inside its region's cube, so the
    // interval walk over the tape (the walk that records a child region over its parent's tape, here without a record,
    // making the box skips of any culling box walk) encloses every answer the whole stream gives at a point of the part.
    // The parts cover every raw point of the box, so their hull encloses the box. The interval is a function of the
    // program and the box alone, since RegionAt's region is: it is not the interval the whole stream's walk answers,
    // because each part is walked on its own over a shorter stream, and a walk over a smaller box answers tighter.
    //
    // The parts are taken at the least region edge that is at least twice the box's widest side, so a box meets at most
    // two regions an axis and seldom more than one; a box wider than half a root region is walked over the whole stream.
    private FixedInterval BoundsOverRegions(IntervalVector3 world, out int instructionsWalked, out int rotationsExpanded, ref RegionProgress progress, Puck.Abstractions.Jobs.WorkBudget budget) {
        var widest = Math.Max(val1: Side(side: world.X), val2: Math.Max(val1: Side(side: world.Y), val2: Side(side: world.Z)));

        if (widest > (1UL << (RegionRootShift - 1))) {
            return BoundsOver(cursor: progress.Cursor, instructionsWalked: out instructionsWalked, rotationsExpanded: out rotationsExpanded, world: world);
        }

        var shift = RegionLeafShift;

        while ((1UL << (shift - 1)) < widest) {
            shift++;
        }

        var result = progress.Hull;
        var walked = progress.Walked;
        var expanded = progress.Expanded;
        var first = progress.Parts == 0;
        var ordinal = 0;
        progress.Pending = false;

        for (var x = (world.X.Lower.Value >> shift); (x <= (world.X.Upper.Value >> shift)); x++) {
            for (var y = (world.Y.Lower.Value >> shift); (y <= (world.Y.Upper.Value >> shift)); y++) {
                for (var z = (world.Z.Lower.Value >> shift); (z <= (world.Z.Upper.Value >> shift)); z++) {
                    if (ordinal++ < progress.Parts) { continue; }
                    if (ordinal > progress.Parts + 1 && budget.Spent) {
                        progress.Parts = ordinal - 1;
                        progress.Hull = result;
                        instructionsWalked = progress.Walked = walked;
                        rotationsExpanded = progress.Expanded = expanded;
                        progress.Pending = true;
                        return result;
                    }
                    var part = new IntervalVector3(
                        X: CellSide(cell: x, least: world.X.Lower.Value, most: world.X.Upper.Value, pad: 0L, shift: shift),
                        Y: CellSide(cell: y, least: world.Y.Lower.Value, most: world.Y.Upper.Value, pad: 0L, shift: shift),
                        Z: CellSide(cell: z, least: world.Z.Lower.Value, most: world.Z.Upper.Value, pad: 0L, shift: shift)
                    );
                    var region = RegionAt(least: shift, record: true, x: part.X.Lower.Value, y: part.Y.Lower.Value, z: part.Z.Lower.Value, edge: out _, settled: out _)!;
                    var query = new BoxQuery(box: part);
                    var primer = BoxPrimer.None;
                    // Only a region whose tape is long keeps the instances it holds; a short tape's walk tests none.
                    var reaches = ((region.Instructions > RegionShortTape) ? BoxReaches().AsSpan(start: 0, length: m_cullBounds.Length) : []);

                    if (!reaches.IsEmpty) {
                        SdfBoundsCache.ProcessWork.Add(amount: region.Bounds.Length, kind: SdfBoundsCache.PrepassBounds);

                        foreach (var bound in region.Bounds.Span) {
                            RankBoxReach(bound: bound, primer: ref primer, query: in query, reaches: BoxReaches());
                        }
                    }

                    var bounds = WalkBounds(
                        cursor: progress.Cursor,
                        cull: true,
                        end: m_instructions.Length,
                        first: 0,
                        primer: ref primer,
                        query: in query,
                        reaches: reaches,
                        rotationsExpanded: ref expanded,
                        tape: region.Tape.Span,
                        walked: ref walked,
                        world: part
                    );

                    GC.KeepAlive(region);
                    if (progress.Cursor is { Paused: true }) {
                        progress.Parts = ordinal - 1;
                        progress.Hull = result;
                        instructionsWalked = progress.Walked = walked;
                        rotationsExpanded = progress.Expanded = expanded;
                        progress.Pending = true;
                        return result;
                    }
                    result = (first ? bounds : FixedInterval.Union(first: result, second: bounds));
                    first = false;
                }
            }
        }

        instructionsWalked = walked;
        rotationsExpanded = expanded;

        return result;
    }

    /// <summary>Returns the one material every point of a box reads, where the walk a region's tape is recorded by keeps,
    /// over the box, only shapes of that material and no render warp that adds a cell's stride to the materials after
    /// it: a point walk reads only what that walk keeps and answers the material the whole stream's walk does
    /// (the region index's drop rules), so every point of the box reads the one material the kept shapes carry.</summary>
    /// <param name="lower">The box's least corner.</param>
    /// <param name="upper">The box's greatest corner, at or above <paramref name="lower"/> on every axis.</param>
    /// <param name="material">The material on success; zero on failure.</param>
    /// <returns><see langword="false"/> when the walk keeps shapes of more than one material, a warp that textures them
    /// or no shape at all, or a corner leaves the evaluator's frame.</returns>
    /// <exception cref="ArgumentException"><paramref name="lower"/> exceeds <paramref name="upper"/> on an
    /// axis.</exception>
    public bool TryUniformMaterial(FixedPosition lower, FixedPosition upper, out int material) {
        material = 0;

        if (!m_hasShape ||
            !lower.TryDelta(delta: out var lowerPoint, origin: FixedPosition.Zero) ||
            !upper.TryDelta(delta: out var upperPoint, origin: FixedPosition.Zero)) {
            return false;
        }
        if ((lowerPoint.X > upperPoint.X) || (lowerPoint.Y > upperPoint.Y) || (lowerPoint.Z > upperPoint.Z)) {
            throw new ArgumentException(message: $"The box's lower corner {lowerPoint} exceeds its upper corner {upperPoint}.", paramName: nameof(lower));
        }
        if (!IsInFrame(point: lowerPoint) || !IsInFrame(point: upperPoint)) { return false; }

        var record = RecordWalk(parent: null, query: new BoxQuery(box: new IntervalVector3(
            X: new FixedInterval(lower: lowerPoint.X, upper: upperPoint.X),
            Y: new FixedInterval(lower: lowerPoint.Y, upper: upperPoint.Y),
            Z: new FixedInterval(lower: lowerPoint.Z, upper: upperPoint.Z)
        )), walked: out var walked);

        RegionWork.Add(amount: walked, kind: RegionBuildInstructions);

        var found = false;

        foreach (var (first, end) in record) {
            for (var index = first; (index < end); index++) {
                ref readonly var instruction = ref m_instructions[index];

                if (SdfFieldOps.StridesMaterials(op: instruction.Op) && (instruction.Material != 0)) { return false; }
                if (instruction.Op != SdfOp.ShapeBlend) { continue; }
                if (found && (instruction.Material != material)) { material = 0; return false; }
                (material, found) = (instruction.Material, true);
            }
        }
        if (!found) { material = 0; }

        return found;
    }
    /// <summary>Returns the part of the field that can hold a surface in a box, as an evaluator of that part alone, and
    /// its key. The part is the instructions outside every instance and each instance whose solid can reach the box, so a
    /// product read off the box's surface (a map tile's ground) is derived from what its key names and nothing else.
    /// Where every compose outside a scope is a hard union, the field's solid is the union of its instances' solids, so an
    /// instance whose solid cannot reach the box adds no surface there and the part's surface in the box is the field's:
    /// its certificate proves its field positive throughout the box, or its packed bound sphere
    /// (<see cref="SdfProgram.InstanceBoundRadius"/>), which holds its solid, misses the box. Where a compose outside a
    /// scope is not a hard union, the part is the whole field. The key names the part's instructions' keys and its
    /// instances' contents (<see cref="SdfProgram.PartKeys"/>) in stream order, with the evaluator's step scale and
    /// reading, so an edit to an instance that cannot reach the box, or one that only moves where an instance stands in
    /// the stream, leaves it. Parts of one key share one evaluator, which indexes its own regions.</summary>
    /// <param name="lower">The box's least corner.</param>
    /// <param name="upper">The box's greatest corner, at or above <paramref name="lower"/> on every axis.</param>
    /// <param name="part">The part's evaluator on success, or <see langword="null"/> when no part of the field can reach
    /// the box or on failure.</param>
    /// <param name="key">The key on success; zero on failure.</param>
    /// <returns><see langword="false"/> when the evaluator keeps no parts (it was not built to) or reads its program for
    /// render, the part holds an instruction that reads a sampled field, whose values its key names by place, or a corner
    /// leaves the evaluator's frame.</returns>
    /// <exception cref="ArgumentException"><paramref name="lower"/> exceeds <paramref name="upper"/> on an
    /// axis.</exception>
    public bool TryRestrictOver(FixedPosition lower, FixedPosition upper, out SdfFieldEvaluator? part, out UInt128 key) {
        part = null;
        key = default;

        if ((m_parts is not { } tables) || (m_reading != SdfFieldReading.Contact) ||
            !lower.TryDelta(delta: out var lowerPoint, origin: FixedPosition.Zero) ||
            !upper.TryDelta(delta: out var upperPoint, origin: FixedPosition.Zero)) {
            return false;
        }
        if ((lowerPoint.X > upperPoint.X) || (lowerPoint.Y > upperPoint.Y) || (lowerPoint.Z > upperPoint.Z)) {
            throw new ArgumentException(message: $"The box's lower corner {lowerPoint} exceeds its upper corner {upperPoint}.", paramName: nameof(lower));
        }
        if (!IsInFrame(point: lowerPoint) || !IsInFrame(point: upperPoint) || tables.RootSampled) { return false; }

        var query = new BoxQuery(box: new IntervalVector3(
            X: new FixedInterval(lower: lowerPoint.X, upper: upperPoint.X),
            Y: new FixedInterval(lower: lowerPoint.Y, upper: upperPoint.Y),
            Z: new FixedInterval(lower: lowerPoint.Z, upper: upperPoint.Z)
        ));
        Span<uint> words = [unchecked((uint)m_stepScale.Value), unchecked((uint)(m_stepScale.Value >> 32)), (m_primeable ? 1u : 0u)];
        using var operands = Puck.Abstractions.Memory.ScratchContext.OfThread.List<UInt128>(capacity: 64);
        using var included = OwnedBuffer<bool>.OfLength(null, tables.Ranges.Count, clear: true);
        var any = (tables.RootRows > 0);

        operands.Add(item: m_readingKey);
        operands.Add(item: tables.RootKey);
        for (var instance = 0; (instance < tables.Ranges.Count); instance++) {
            if (Clears(instance: instance, query: in query, tables: tables)) { continue; }
            if (tables.Sampled[instance]) { return false; }
            included[instance] = true;
            any = true;
            operands.Add(item: tables.Keys[(m_instructions.Length + instance)]);
        }

        key = Puck.Abstractions.Compilation.StructuralKey.Of(immediate: 0u, kind: BoxKeyKind, operands: operands.Span, type: 0u, words: words);
        if (any) {
            part = tables.Restricted.GetValue(derive: static (_, state) => Restricted(included: state.Included, tables: state.Tables), key: key, state: (Tables: tables, Included: included));
        }

        return true;
    }

    /// <summary>Names the instance whose own field is least at a point: each instance that can change the field there
    /// is walked alone from the far seed, and the one answering the least distance is returned with that distance. The
    /// instances asked are those the point's region keeps (its tape), or, before a walk has recorded the region, every
    /// instance whose packed bound sphere reaches the point. Where the field is a hard union of its instances the
    /// answer is the instance whose solid holds or lies nearest the point, so a reader that met a surface learns which
    /// instance the surface is (<see cref="SdfInstanceRange.Part"/> names it across programs). The instructions outside
    /// every instance are never named: a caller that needs to know the surface is an instance's compares the distance
    /// with the field's own (<see cref="TryDistance(FixedPosition, out FixedQ4816, out int)"/>).</summary>
    /// <param name="position">The world-space point.</param>
    /// <param name="instance">The instance on success; default on failure.</param>
    /// <param name="distance">The instance's own signed distance at the point on success; zero on failure.</param>
    /// <returns><see langword="false"/> when the evaluator keeps no parts (it was not built to), the point leaves its
    /// frame, or no instance can change the field at the point.</returns>
    public bool TryNearestInstance(FixedPosition position, out SdfInstanceRange instance, out FixedQ4816 distance) {
        instance = default;
        distance = FixedQ4816.Zero;

        if ((m_parts is not { } tables) || !TryWorldPoint(position: position, worldPosition: out var point)) {
            return false;
        }

        var ranges = tables.Ranges;
        var powerWork = new PowerWork();
        var walked = 0L;
        var found = -1;

        if ((m_regions is not null) && TryRegionTape(point: point, tape: out var node)) {
            var tape = node.Tape.Span;
            // The instances a row of the tape belongs to, each asked once: a tape's ranges stand in stream order, so the
            // rows of one instance are met together.
            var asked = -1;

            for (var at = 0; (at < tape.Length); at += 2) {
                for (var row = tape[at]; (row < tape[(at + 1)]);) {
                    var index = tables.InstanceOfRow[row];

                    if (index < 0) {
                        row++;
                        continue;
                    }
                    if (index != asked) {
                        asked = index;
                        Ask(index: index, distance: ref distance);
                    }
                    row = Math.Max(val1: (row + 1), val2: ranges[index].End);
                }
            }
            GC.KeepAlive(node);
        } else {
            for (var index = 0; (index < ranges.Count); index++) {
                if ((ranges[index].End > ranges[index].First) && !SphereMisses(instance: ranges[index], point: point, radius: tables.Radii[index])) {
                    Ask(index: index, distance: ref distance);
                }
            }
        }

        void Ask(int index, ref FixedQ4816 distance) {
            var primer = PointPrimer.None;
            var (own, _) = WalkPoints(end: ranges[index].End, first: ranges[index].First, powerWork: ref powerWork, primer: ref primer, reaches: [], walked: ref walked, worldPosition: point);

            if ((found < 0) || (own < distance)) {
                found = index;
                distance = own;
            }
        }

        PointWork.Add(amount: walked, kind: (m_marksRegions ? PointMarkedInstructions : PointInstructions));
        powerWork.Publish();
        if (found < 0) {
            distance = FixedQ4816.Zero;
            return false;
        }

        instance = ranges[found];
        return true;
    }
    // Whether a static, live instance's packed bound sphere lies wholly clear of a point, widened as SphereMisses over a
    // box is; an unmaskable or dynamic instance proves nothing.
    private static bool SphereMisses(SdfInstanceRange instance, float radius, FixedVector3 point) {
        if (instance.IsDynamic || !(radius >= 0f) || (radius >= SdfProgram.UnmaskableBoundRadius)) { return false; }

        var (x, y, z) = ((((double)point.X) - instance.Center.X), (((double)point.Y) - instance.Center.Y), (((double)point.Z) - instance.Center.Z));
        var magnitude = (Math.Max(val1: Math.Abs(value: instance.Center.X), val2: Math.Max(val1: Math.Abs(value: instance.Center.Y), val2: Math.Abs(value: instance.Center.Z))) + radius);
        var reach = ((radius + 0.001) + (magnitude * 1e-6));

        return ((((x * x) + (y * y)) + (z * z)) > (reach * reach));
    }

    // An evaluator of the instructions outside every instance and the included instances, which keep their ranges so it
    // culls them by certificate as this evaluator does, regional as the presentation field is.
    private static SdfFieldEvaluator Restricted(PartTables tables, OwnedBuffer<bool> included) {
        using var instances = new OwnedBuffer<int>(null, capacity: included.Length);

        for (var instance = 0; (instance < included.Length); instance++) {
            if (included[instance]) { instances.Add(item: instance); }
        }

        return new SdfFieldEvaluator(projection: tables.Whole.ProjectInstances(new MemoryList<int>(instances.Memory)), reading: SdfFieldReading.Contact, regional: true);
    }
    // Whether an instance's solid provably cannot reach a box: only where every compose outside a scope is a hard union,
    // by its certificate (its field at least a raw throughout the box) or by its packed bound sphere missing the box.
    private bool Clears(PartTables tables, int instance, in BoxQuery query) => (m_primeable &&
        ((((tables.BoundOf[instance] is var bound) && (bound >= 0)) && m_cullBounds[bound].Reach.RegionClears(query: in query, threshold: Int128.One)) ||
            SphereMisses(box: in query, instance: tables.Ranges[instance], radius: tables.Radii[instance])));
    // Whether a static, live instance's packed bound sphere, which holds its solid (its geometry, soft-blend halo and
    // scoped fields' outward reach, float-safety padded: the bake masks instances by it), lies wholly outside a box. An
    // unmaskable instance (a plane, an unbounded fold) and a parked one, which the CPU walk still reads, prove nothing,
    // nor does a dynamic one, whose centre is an offset from its slot. Widened against the centre's and radius's float
    // rounding at their magnitude.
    private static bool SphereMisses(in BoxQuery box, SdfInstanceRange instance, float radius) {
        if (instance.IsDynamic || !(radius >= 0f) || (radius >= SdfProgram.UnmaskableBoundRadius)) { return false; }

        static double Gap(FixedInterval side, float centre) => Math.Max(val1: 0.0, val2: Math.Max(val1: (((double)side.Lower) - centre), val2: (centre - ((double)side.Upper))));

        var (x, y, z) = (Gap(centre: instance.Center.X, side: box.Box.X), Gap(centre: instance.Center.Y, side: box.Box.Y), Gap(centre: instance.Center.Z, side: box.Box.Z));
        var magnitude = (Math.Max(val1: Math.Abs(value: instance.Center.X), val2: Math.Max(val1: Math.Abs(value: instance.Center.Y), val2: Math.Abs(value: instance.Center.Z))) + radius);
        var reach = ((radius + 0.001) + (magnitude * 1e-6));

        return ((((x * x) + (y * y)) + (z * z)) > (reach * reach));
    }

    // What TryRestrictOver reads, kept only by an evaluator built to keep its parts: the program's part keys, the instance
    // each instruction belongs to or -1, each instance's range (its sphere's centre, whether it is dynamic) and packed
    // bound radius, its cull bound (the one whose range is the instance's own) or -1, whether each instance holds an
    // instruction that reads a sampled field, how many instructions stand outside every instance, whether one of them
    // reads a sampled field, the key of those instructions in stream order, the whole program's projection the parts are
    // projected from, and the part evaluators by key.
    // Query projections need only the instance interval, sphere and identity. Renderer-only lists,
    // displacements and glyph runs must not keep the original program alive.
    private readonly record struct Instance(int First, int End, bool Dynamic, Vector3 Center, float Radius, int Slot, ulong Part);

    private sealed class InstanceTable(OwnedBuffer<Instance> rows) : IReadOnlyList<SdfInstanceRange> {
        public int Count => rows.Length;
        public SdfInstanceRange this[int index] {
            get {
                ref readonly var row = ref rows[index];
                return new(row.First, row.End, row.Dynamic, row.Center, row.Radius, row.Slot) { Part = row.Part };
            }
        }
        public IEnumerator<SdfInstanceRange> GetEnumerator() {
            for (var i = 0; i < Count; i++) { yield return this[i]; }
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed record PartTables(OwnedBuffer<UInt128> Keys, OwnedBuffer<int> InstanceOfRow, InstanceTable Ranges, OwnedBuffer<float> Radii, OwnedBuffer<int> BoundOf, OwnedBuffer<bool> Sampled, int RootRows, bool RootSampled, UInt128 RootKey, SdfFieldProjection Whole) {
        // At most this many at once, built once a key and dropped whole past it, as the region index is.
        public Puck.Abstractions.CodeDerivedMemo<UInt128, SdfFieldEvaluator> Restricted { get; } = new(bound: 256);
    }

    // The part tables of a program built from a field graph, once its instructions are compiled and its cull bounds built;
    // null for a program with no part keys.
    private PartTables? PartTablesOf(SdfProgram program) {
        var parts = program.PartKeys;
        var ranges = program.Instances;

        if (parts.Count != (m_instructions.Length + ranges.Count)) {
            return null;
        }

        using var scratch = new NativeStorage();
        var keys = m_storage.Buffer<UInt128>(parts.Count);
        for (var index = 0; index < parts.Count; index++) { keys[index] = parts[index]; }
        var rows = m_storage.Buffer<Instance>(ranges.Count);
        var saved = new InstanceTable(rows);
        var instanceOfRow = m_storage.Buffer<int>(m_instructions.Length);
        var radii = m_storage.Buffer<float>(ranges.Count);

        instanceOfRow.GetSpan().Fill(-1);
        for (var index = 0; (index < ranges.Count); index++) {
            for (var row = ranges[index].First; (row < ranges[index].End); row++) { instanceOfRow[row] = index; }
            var range = ranges[index];
            rows[index] = new(range.First, range.End, range.IsDynamic, range.Center, range.Radius, range.Slot, range.Part);
            radii[index] = program.InstanceBoundRadius(index: index);
        }

        var instances = ranges.Count;
        var boundOf = m_storage.Buffer<int>(instances);
        var sampled = m_storage.Buffer<bool>(instances);
        var rootSampled = false;
        var first = scratch.Buffer<int>(instances);
        var end = scratch.Buffer<int>(instances);
        var roots = scratch.Buffer<UInt128>(0);

        boundOf.GetSpan().Fill(-1);
        first.GetSpan().Fill(int.MaxValue);
        for (var row = 0; (row < instanceOfRow.Length); row++) {
            var instance = instanceOfRow[row];
            var reads = (m_instructions[row].SampledRegion != 0);

            if (instance < 0) {
                roots.Add(item: parts[row]);
                rootSampled |= reads;
            } else {
                sampled[instance] |= reads;
                first[instance] = Math.Min(val1: first[instance], val2: row);
                end[instance] = Math.Max(val1: end[instance], val2: (row + 1));
            }
        }
        for (var bound = 0; (bound < m_cullBounds.Length); bound++) {
            var held = m_cullBounds[bound];

            if ((held.First < instanceOfRow.Length) && (instanceOfRow[held.First] is var instance and >= 0) && (held.First == first[instance]) && (held.End == end[instance])) {
                boundOf[instance] = bound;
            }
        }

        return new PartTables(
            BoundOf: boundOf,
            InstanceOfRow: instanceOfRow,
            Keys: keys,
            Radii: radii,
            Ranges: saved,
            RootKey: Puck.Abstractions.Compilation.StructuralKey.Of(immediate: 0u, kind: BoxKeyKind, operands: roots.GetSpan(), type: 0u, words: []),
            RootRows: roots.Length,
            RootSampled: rootSampled,
            Sampled: sampled,
            Whole: SdfFieldProjection.ProjectFrom(program, null, SdfFieldRootMode.None, null, null, null, saved, m_storage)
        );
    }
    // A side's width in raws: its ends lie inside the frame, so their difference fits unsigned.
    private static ulong Side(FixedInterval side) => unchecked((ulong)(side.Upper.Value - side.Lower.Value));
    // Records one region: the culling box walk over its box, over the whole stream for a root and over the parent's tape
    // for a child, with the primer chosen among the instances that walk can meet. Its box is its cube and the pad either
    // side, less what lies outside the frame, whose points no walk reads.
    private RegionNode RecordRegion(RegionNode? parent, int shift, long x, long y, long z) {
        var record = RecordWalk(parent: parent, query: new BoxQuery(box: new IntervalVector3(
            X: CellSide(cell: x, least: -m_frameRaw, most: m_frameRaw, pad: RegionPad, shift: shift),
            Y: CellSide(cell: y, least: -m_frameRaw, most: m_frameRaw, pad: RegionPad, shift: shift),
            Z: CellSide(cell: z, least: -m_frameRaw, most: m_frameRaw, pad: RegionPad, shift: shift)
        )), walked: out var walked);
        var tape = TapeOf(RegionTape ??= Scratch.Buffer<int>(0), instructions: out var instructions, length: m_instructions.Length, record: record, within: parent?.Tape);

        RegionWork.Count(kind: RegionsBuilt);
        RegionWork.Add(amount: walked, kind: RegionBuildInstructions);
        RegionWork.Add(amount: instructions, kind: RegionTapeInstructions);

        // Only a region whose tape is long hands its instances on: to a child's record when it divides, and to a box
        // query's walk over it (BoundsOverRegions) at any edge.
        var bounds = instructions > RegionShortTape ? BoundsIn(tape, parent?.Bounds) : default;
        GC.KeepAlive(parent);
        return m_regions!.Save(tape, bounds, instructions);
    }
    // The regional box walk over a box (the walk a region's tape is recorded by), over the whole stream or a parent's tape,
    // with the primer chosen among the instances that walk can meet; the ranges it kept, in this thread's record list, which
    // the next recording walk on the thread reuses.
    /// <summary>Proves equality of the point walks throughout a box, including
    /// ties, material and free-space distance. The regional culler drops only
    /// instructions that cannot win anywhere in the box. A surface-only proof
    /// would be insufficient for exact corner samples and sphere marching.</summary>
    public bool SameDistancesOver(SdfFieldEvaluator other, in FixedAabb box) {
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(this, other)) { return true; }
        if (box.IsEmpty || m_reading != SdfFieldReading.Contact || other.m_reading != m_reading ||
            m_stepScale != other.m_stepScale || m_hasShape != other.m_hasShape ||
            !IsInFrame(box.Minimum) || !IsInFrame(box.Maximum) ||
            !other.IsInFrame(box.Minimum) || !other.IsInFrame(box.Maximum)) { return false; }
        var query = new BoxQuery(new IntervalVector3(
            new FixedInterval(box.Minimum.X, box.Maximum.X),
            new FixedInterval(box.Minimum.Y, box.Maximum.Y),
            new FixedInterval(box.Minimum.Z, box.Maximum.Z)));
        var left = Tape(this, in query, RegionTape ??= Scratch.Buffer<int>(0));
        var right = Tape(other, in query, OtherTape ??= Scratch.Buffer<int>(0));
        int a = 0, b = 0, i = 0, j = 0;
        while (true) {
            var x = Next(left, ref a, ref i);
            var y = Next(right, ref b, ref j);
            if (x < 0 || y < 0) { return x == y; }
            if (m_instructions[x].HasSideData || m_instructions[x] != other.m_instructions[y] ||
                (!m_rootFrames.IsEmpty ? m_rootFrames.Span[x] : default) !=
                (!other.m_rootFrames.IsEmpty ? other.m_rootFrames.Span[y] : default)) { return false; }
        }

        static ReadOnlySpan<int> Tape(SdfFieldEvaluator field, in BoxQuery query, OwnedBuffer<int> rows) => TapeOf(rows,
            record: field.RecordWalk(in query, null, out _), within: null, length: field.m_instructions.Length, instructions: out _);

        static int Next(ReadOnlySpan<int> tape, ref int range, ref int index) {
            while (range < tape.Length) {
                index = Math.Max(index, tape[range]);
                if (index < tape[range + 1]) { return index++; }
                range += 2;
            }
            return -1;
        }
    }

    private OwnedBuffer<(int First, int End)> RecordWalk(in BoxQuery query, RegionNode? parent, out int walked) {
        var cullBounds = m_cullBounds;
        var reaches = BoxReaches();
        var primer = BoxPrimer.None;
        var record = (RegionRecord ??= Scratch.Buffer<(int First, int End)>(0));
        var expanded = 0;

        walked = 0;
        record.Clear();
        if (parent is null) {
            for (var bound = 0; (bound < cullBounds.Length); bound++) {
                RankBoxReach(bound: bound, primer: ref primer, query: in query, reaches: reaches, regional: true);
            }
        } else {
            foreach (var bound in parent.Bounds.Span) {
                RankBoxReach(bound: bound, primer: ref primer, query: in query, reaches: reaches, regional: true);
            }
        }
        _ = WalkBounds(
            cull: true,
            end: m_instructions.Length,
            first: 0,
            primer: ref primer,
            query: in query,
            reaches: reaches.AsSpan(start: 0, length: cullBounds.Length),
            record: record,
            rotationsExpanded: ref expanded,
            tape: ((parent is null) ? default : parent.Tape.Span),
            walked: ref walked,
            world: query.Box
        );

        GC.KeepAlive(parent);
        return record;
    }
    // One side of a region cell on an axis: the cell's raws and a pad either side, held between two raws.
    private static FixedInterval CellSide(long cell, int shift, long pad, long least, long most) {
        var lower = (cell << shift);

        return new FixedInterval(
            lower: FixedQ4816.FromRawBits(value: Math.Max(val1: (lower - pad), val2: least)),
            upper: FixedQ4816.FromRawBits(value: Math.Min(val1: ((lower + ((1L << shift) - 1L)) + pad), val2: most))
        );
    }
    // A walk's record as a tape: its ranges in stream order, joined where they meet or overlap (the primer's own walk
    // records its instance ahead of its place), held inside the stream and, for a child, inside its parent's tape.
    private static ReadOnlySpan<int> TapeOf(OwnedBuffer<int> tape, OwnedBuffer<(int First, int End)> record, ReadOnlyMemory<int>? within, int length, out int instructions) {
        record.GetSpan().Sort(comparison: static (left, right) => left.First.CompareTo(value: right.First));

        var joined = 0;

        for (var read = 0; (read < record.Length); read++) {
            var (first, end) = record[read];
            var last = Math.Min(val1: end, val2: length);

            if (last <= first) {
                continue;
            }

            if ((joined > 0) && (first <= record[(joined - 1)].End)) {
                record[(joined - 1)] = (record[(joined - 1)].First, Math.Max(val1: record[(joined - 1)].End, val2: last));
            } else {
                record[joined++] = (first, last);
            }
        }

        tape.Clear();
        tape.Reserve(checked(2 * joined));
        var parent = within.GetValueOrDefault().Span;
        var at = 0;

        instructions = 0;

        for (var index = 0; (index < joined); index++) {
            var (first, end) = record[index];

            if (within is null) {
                tape.Add(item: first);
                tape.Add(item: end);
                instructions += (end - first);

                continue;
            }

            while ((at < parent.Length) && (parent[(at + 1)] <= first)) {
                at += 2;
            }

            for (var held = at; ((held < parent.Length) && (parent[held] < end)); held += 2) {
                var from = Math.Max(val1: first, val2: parent[held]);
                var to = Math.Min(val1: end, val2: parent[(held + 1)]);

                if (from < to) {
                    tape.Add(item: from);
                    tape.Add(item: to);
                    instructions += (to - from);
                }
            }
        }

        return tape.Length == 0 ? EmptyTape : tape.GetSpan();
    }
    // The cullable instances whose first instruction a tape holds, of a parent's or of them all, in First order: the
    // instances a walk over the tape can test.
    private ReadOnlySpan<int> BoundsIn(ReadOnlySpan<int> tape, ReadOnlyMemory<int>? candidates) {
        var cullBounds = m_cullBounds;
        var held = RegionBounds ??= Scratch.Buffer<int>(0);
        held.Clear();
        var at = 0;

        for (var index = 0; (index < (candidates?.Length ?? cullBounds.Length)); index++) {
            var bound = ((candidates is null) ? index : candidates.Value.Span[index]);
            var first = cullBounds[bound].First;

            while ((at < tape.Length) && (tape[(at + 1)] <= first)) {
                at += 2;
            }

            if ((at < tape.Length) && (tape[at] <= first)) {
                held.Add(item: bound);
            }
        }

        return held.GetSpan();
    }

    // The regions a regional evaluator has recorded: its root regions by cell, each the head of its own octree.
    internal sealed class RegionIndex {
        public readonly ConcurrentDictionary<RegionKey, RegionNode> Roots = new();

        private int m_count;
        private readonly Lock m_pages = new();
        private Memory<int> m_free;

        // Immutable slices share a page. When the index resets, outstanding cursors and in-flight
        // walks keep their pages alive without retaining the entire previous index.
        public RegionNode Save(ReadOnlySpan<int> tape, ReadOnlySpan<int> bounds, int instructions) {
            var length = checked(tape.Length + bounds.Length);
            Memory<int> rows;
            lock (m_pages) {
                if (m_free.Length < length) { m_free = OwnedBuffer<int>.Detached(Math.Max(4096, length)); }
                rows = m_free[..length];
                m_free = m_free[length..];
            }
            tape.CopyTo(rows.Span);
            bounds.CopyTo(rows.Span[tape.Length..]);
            return new RegionNode(rows[..tape.Length], rows[tape.Length..], instructions);
        }

        // Counts one region marked or recorded, and drops every region when the index has reached its limit. The walk
        // that takes the count from the limit's far side back to zero is the one that drops them, so a count another
        // walk adds meanwhile is kept. A walk that holds a dropped region reads it to its end.
        public void Admit() {
            var count = Interlocked.Increment(location: ref m_count);

            if ((count > RegionLimit) && (Interlocked.CompareExchange(comparand: count, location1: ref m_count, value: 0) == count)) {
                Roots.Clear();
                RegionWork.Count(kind: RegionResets);
            }
        }
    }
    // One region: its tape as pairs of a range's first instruction and the one after its last, the cullable instances
    // the tape holds (of a region whose tape is long), the instructions it holds, and its eight children by the low bit of
    // each axis's cell, each null until a walk reaches it and Reached until a second walk records it.
    internal sealed class RegionNode(ReadOnlyMemory<int> tape, ReadOnlyMemory<int> bounds, int instructions) {
        // The mark of a region one walk has reached and none has recorded.
        public static readonly RegionNode Reached = new(bounds: default, instructions: 0, tape: EmptyTape);

        public readonly ReadOnlyMemory<int> Bounds = bounds;
        public readonly int Instructions = instructions;
        public readonly ReadOnlyMemory<int> Tape = tape;

        public RegionNode?[]? Children;
    }
    // A root region's cell on each axis: the raw coordinate shifted down by RegionRootShift.
    internal readonly record struct RegionKey(long X, long Y, long Z);
}
