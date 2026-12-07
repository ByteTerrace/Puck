using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Memory;
using Puck.Maths;

using Puck.Abstractions.Compilation;

namespace Puck.SignedDistance;

/// <summary>What an emitter hands the field graph (<see cref="SdfFieldGraph.Admit"/>): its instruction stream, the
/// instances owning ranges of it, the side tables its instructions name by index, and what the packing reserves. Every
/// index names a row of <see cref="Instructions"/> as emitted.</summary>
/// <param name="Instructions">The instruction stream, as emitted.</param>
public sealed record SdfFieldEmission(IReadOnlyList<SdfInstruction> Instructions) {
    /// <summary>Gets the instances, in emission order; empty for a program of world rows alone.</summary>
    public IReadOnlyList<SdfInstanceRange> Instances { get; init; } = [];
    /// <summary>Gets each convex-polygon shape's vertices, by the instruction that owns them.</summary>
    public IReadOnlyList<(int InstructionIndex, Vector2[] Vertices)> ConvexPolygonProfiles { get; init; } = [];
    /// <summary>Gets each sweep's curve, by the instruction that owns it.</summary>
    public IReadOnlyList<SdfSweepCurve> SweepCurves { get; init; } = [];
    /// <summary>Gets each path shape's edges, by the instruction that owns them.</summary>
    public IReadOnlyList<SdfCompiledPath> Paths { get; init; } = [];
    /// <summary>Gets each sampled instruction's field, by the instruction that reads it.</summary>
    public IReadOnlyList<SdfSampledBinding> SampledBindings { get; init; } = [];
    /// <summary>Gets the path words the packing reserves beyond the paths declared.</summary>
    public int ReservedPathWords { get; init; }
    /// <summary>Gets the content hash of the glyph atlas the glyph shapes sample; zero for none.</summary>
    public ulong GlyphAtlas { get; init; }
    /// <summary>Gets the thinnest glyph stroke, in world units; zero for no glyph.</summary>
    public float GlyphStroke { get; init; }
}
/// <summary>What admitting an emission did (<see cref="SdfFieldGraph.Counts"/>): load-independent counts of the graph's
/// rows and nodes and of each canonical rewrite.</summary>
/// <param name="Rows">The instruction rows the schedule holds.</param>
/// <param name="Nodes">The distinct segment and instance nodes the graph interned.</param>
/// <param name="Shared">The segment and instance nodes that named a node the graph already held.</param>
/// <param name="Hardened">The blends whose zero radius admitted them as their hard operator.</param>
/// <param name="Elided">The rows elided as exact identities: zero-amplitude reliefs with their mask rows, and zero
/// dilations.</param>
/// <param name="SegmentsMoved">The segments the canonical order of a hard union moved.</param>
/// <param name="InstancesMoved">The instances a bake union's gathering and canonical order moved.</param>
public readonly record struct SdfFieldGraphCounts(int Rows, int Nodes, int Shared, int Hardened, int Elided, int SegmentsMoved, int InstancesMoved);
/// <summary>
/// The one door a field passes into a program: a typed, hash-consed graph of an emission, from which the program's
/// schedule (its instruction rows, instances and side tables) is generated rather than stamped. Every
/// <see cref="SdfProgram"/> is built from one (<see cref="SdfProgram.Of"/>), so every program's schedule is the canonical
/// projection of its meaning.
/// <para>Admission rewrites the emission to its canonical form, each rewrite changing no output a reader observes (a
/// distance, a material, a pick owner, a gradient, a skin member):</para>
/// <list type="bullet">
/// <item>a blend with a zero radius (a smooth, cubic, chamfer, groove or pipe union, intersection or subtraction, at a
/// shape or a scope's pop) is its hard operator, with the hard operator's material and distance rules;</item>
/// <item>an exact identity is elided: a zero dilation, and a relief of zero amplitude with the mask rows only it reads;</item>
/// <item>the segments of a hard union are ordered by key where they commute: each a reset point, point ops and union
/// shapes of one material, reading no slot, lane, sampled handle or recolouring fold, so no tie between them can be
/// observed;</item>
/// <item>a bake union (<see cref="SdfProgramBuilder.BeginBakeUnion"/>) is gathered: an instance standing apart among its
/// members moves past the later members it commutes with, so the members it stood between bake as one group; one that
/// does not commute stays, and the union splits there;</item>
/// <item>the members of a bake union are ordered by key where they commute.</item>
/// </list>
/// Two instances commute (<c>Commute</c>) when each composes into the running field as a hard union, both hold
/// one material, the same, and neither reads a binding: then every point reads the same distance and material whichever
/// stands first. Instances of different materials never commute, wherever they stand, since a later edit of the running
/// field (a dilation) can move a tie between them onto the surface. A moved instance keeps its union and takes the
/// place's object join and part key.
/// <para>Every order is a function of content alone: the keys it sorts by (a row's <c>Order</c>) leave out a shape's
/// material id, which commuting rows share and which each copy of a creation numbers by its own palette, so copies of
/// one creation that differ only in palette or emission order schedule alike. Equivalent spellings therefore admit one
/// schedule, and every key derived from the schedule (<see cref="Root"/>, a bake group's geometry, its sample and
/// checkpoint keys) is one key.</para>
/// </summary>
public sealed class SdfFieldGraph {
    private const uint InstanceKind = 3u;
    private const uint PlacementKind = 4u;
    private const uint RootKind = 5u;
    private const uint RowKind = 1u;
    private const uint SegmentKind = 2u;
    // The most members a bake union orders: its order compares every pair.
    private const int MostOrderedMembers = 256;
    // What a row may read and still commute with a row of its material: no slot, lane or sampled handle, each of which
    // names a skin member or a field by place.
    private const SdfFieldResource Bindings = SdfFieldResource.DynamicSlot | SdfFieldResource.SlotLanes | SdfFieldResource.SampledHandle;

    // What the interner holds for each distinct segment and instance key: the graph counts its nodes and keeps none.
    private static readonly object SegmentNode = new();
    private static readonly object InstanceNode = new();

    // A row: its instruction, its source index, its key (every lane with the side-table values it reads), and the key its
    // orders sort by, which is its key with a shape's material id left out. Rows that commute hold one material, so the
    // order key ranks them as the key would, but alike in every copy, whatever ids its palette took.
    private record struct Row(SdfInstruction Instruction, int Source, UInt128 Key, UInt128 Order);
    // What an instance is for the bake-union orders: whether it may move at all (static, active, undisplaced, with no
    // operand), whether it composes as a hard union, its one material (-1 for several or none), whether a row reads a
    // binding or recolours, and whether its shapes all cast no shadow.
    private readonly record struct Member(bool Movable, bool Composes, int Material, bool Bound, bool Shadowless);

    private readonly UInt128[] m_instanceKeys;

    private SdfFieldGraph(SdfInstruction[] instructions, SdfInstanceRange[] instances, UInt128[] instanceKeys, UInt128[] partKeys, SdfFieldEmission emission, (int InstructionIndex, Vector2[] Vertices)[] polygons, SdfSweepCurve[] curves, SdfCompiledPath[] paths, SdfSampledBinding[] sampled, SdfAppearance appearance, UInt128 root, SdfFieldGraphCounts counts) {
        Instructions = instructions;
        Instances = instances;
        m_instanceKeys = instanceKeys;
        PartKeys = partKeys;
        ConvexPolygonProfiles = polygons;
        SweepCurves = curves;
        Paths = paths;
        SampledBindings = sampled;
        ReservedPathWords = emission.ReservedPathWords;
        GlyphAtlas = emission.GlyphAtlas;
        GlyphStroke = emission.GlyphStroke;
        Appearance = appearance;
        Root = root;
        Counts = counts;
    }

    /// <summary>Gets the key of the whole field: every row with the side-table values it reads, every instance with its
    /// place, and what the packing reserves. Two graphs of one key schedule the same field, up to the sampled fields and
    /// displacements their rows and instances hold, which a key names by place rather than content.</summary>
    public UInt128 Root { get; }
    /// <summary>Gets the keys of the field's parts: each instruction row's (its every lane with the side-table values it
    /// reads), by row, then each instance's content (every fact of its range but where it stands in the stream), by
    /// instance. A product derived from part of the field is named by the keys of the rows and instances that part reads
    /// (<see cref="Queries.SdfFieldEvaluator.TryRestrictOver"/>), so an edit that moves an instance's place in the
    /// stream and nothing else renames none.</summary>
    public IReadOnlyList<UInt128> PartKeys { get; }
    /// <summary>Gets what admission did.</summary>
    public SdfFieldGraphCounts Counts { get; }
    /// <summary>Gets the appearance the field is drawn with, its emitter faces naming the scheduled instances.</summary>
    public SdfAppearance Appearance { get; }
    /// <summary>Gets the instruction rows, in schedule order.</summary>
    public IReadOnlyList<SdfInstruction> Instructions { get; }
    /// <summary>Gets the instances, in schedule order.</summary>
    public IReadOnlyList<SdfInstanceRange> Instances { get; }
    /// <summary>Gets each convex-polygon shape's vertices, by its scheduled instruction.</summary>
    public IReadOnlyList<(int InstructionIndex, Vector2[] Vertices)> ConvexPolygonProfiles { get; }
    /// <summary>Gets each sweep's curve, by its scheduled instruction.</summary>
    public IReadOnlyList<SdfSweepCurve> SweepCurves { get; }
    /// <summary>Gets each path shape's edges, by its scheduled instruction.</summary>
    public IReadOnlyList<SdfCompiledPath> Paths { get; }
    /// <summary>Gets each sampled instruction's field, by its scheduled instruction.</summary>
    public IReadOnlyList<SdfSampledBinding> SampledBindings { get; }
    /// <summary>Gets the path words the packing reserves beyond the paths declared.</summary>
    public int ReservedPathWords { get; }
    /// <summary>Gets the content hash of the glyph atlas the glyph shapes sample; zero for none.</summary>
    public ulong GlyphAtlas { get; }
    /// <summary>Gets the thinnest glyph stroke, in world units; zero for no glyph.</summary>
    public float GlyphStroke { get; }

    /// <summary>Returns the key of a scheduled instance's content: its rows with the side-table values they read and every
    /// fact of its range but its place (its object and bake joins and its part key), so one content keys alike wherever it
    /// is scheduled.</summary>
    /// <param name="instance">The scheduled instance's index.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="instance"/> names no scheduled instance.</exception>
    public UInt128 InstanceKey(int instance) => m_instanceKeys[instance];
    /// <summary>Admits an emission: rewrites it to its canonical form and generates its schedule.</summary>
    /// <param name="emission">The emission.</param>
    /// <param name="appearance">The appearance the field is drawn with; its emitter faces name the emission's instances.</param>
    /// <returns>The graph.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="emission"/> or <paramref name="appearance"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An instance range of <paramref name="emission"/> lies outside its
    /// instruction stream.</exception>
    public static SdfFieldGraph Admit(SdfFieldEmission emission, SdfAppearance appearance) {
        ArgumentNullException.ThrowIfNull(argument: emission);
        ArgumentNullException.ThrowIfNull(argument: appearance);

        // Every working table lives in the calling thread's scratch and dies with this call; what the graph keeps (its
        // instructions, instances, instance keys and side tables) is copied out into arrays it owns.
        var scratch = ScratchContext.OfThread;
        var source = emission.Instructions;
        var count = source.Count;
        using var owners = scratch.Rent<int>(length: (4 * count));
        var tables = new SideTables(emission: emission, owners: owners.Span);
        using var instanceList = scratch.List<SdfInstanceRange>(capacity: emission.Instances.Count);

        // A range outside the stream is refused here, since every instance's rows are keyed below; one out of order or
        // overlapping another is scheduled as emitted, so the constructor refuses it with its own words.
        foreach (var instance in emission.Instances) {
            SdfProgram.RequireInstanceInStream(count: count, instance: instance, paramName: nameof(emission));
            instanceList.Add(item: instance);
        }

        var instances = instanceList.Span;
        var canonical = RangesAreInOrder(instances: instances);
        using var rowList = scratch.List<Row>(capacity: count);
        var hardened = 0;
        var elided = 0;

        for (var index = 0; (index < count); index++) {
            var instruction = source[index];

            if (canonical && Elides(instruction: instruction, at: index, rows: rowList.Span, source: source, rowsElided: out var masks)) {
                rowList.Truncate(count: (rowList.Count - masks));
                elided += (1 + masks);
                continue;
            }
            if (canonical && (Hardened(instruction: instruction) is { } hard)) {
                instruction = hard;
                hardened++;
            }
            rowList.Add(item: new Row(Instruction: instruction, Key: default, Order: default, Source: index));
        }

        // The rows are complete: nothing grows the list from here on, so one span serves every pass.
        var rows = rowList.Span;

        if (elided > 0) {
            using var keptLease = scratch.Rent<int>(length: (count + 1));
            var kept = keptLease.Span;
            var at = 0;

            for (var index = 0; (index <= count); index++) {
                while ((at < rows.Length) && (rows[at].Source < index)) { at++; }
                kept[index] = at;
            }
            for (var index = 0; (index < instances.Length); index++) {
                instances[index] = (instances[index] with { First = kept[instances[index].First], End = kept[instances[index].End] });
            }
        }

        using var words = scratch.List<uint>();

        for (var index = 0; (index < rows.Length); index++) {
            var (key, order) = tables.KeyOf(row: rows[index], words: words);

            rows[index] = (rows[index] with { Key = key, Order = order });
        }

        var nodes = new StructuralInterner<object>();
        var segmentsMoved = 0;
        var instancesMoved = 0;
        // The emission index of each scheduled instance, which the reorders permute with the instances.
        using var sourceOfLease = scratch.Rent<int>(length: instances.Length);
        var sourceOf = sourceOfLease.Span;

        for (var index = 0; (index < sourceOf.Length); index++) { sourceOf[index] = index; }
        if (canonical) {
            var regionStart = 0;

            for (var index = 0; (index <= instances.Length); index++) {
                var gapEnd = ((index < instances.Length) ? instances[index].First : rows.Length);

                segmentsMoved += OrderSegments(end: gapEnd, first: regionStart, nodes: nodes, rows: rows);
                if (index < instances.Length) {
                    segmentsMoved += OrderSegments(end: instances[index].End, first: instances[index].First, nodes: nodes, rows: rows);
                    regionStart = instances[index].End;
                }
            }
            instancesMoved += GatherUnions(appearance: appearance, instances: instances, rows: rows, sourceOf: sourceOf);
        }

        var instanceKeys = new UInt128[instances.Length];

        for (var index = 0; (index < instances.Length); index++) {
            instanceKeys[index] = InstanceKeyOf(instance: instances[index], order: false, rows: rows, words: words);
            _ = nodes.Intern(key: instanceKeys[index], make: static (_, _) => InstanceNode, state: 0);
        }
        if (canonical) {
            for (var first = 0; (first < instances.Length);) {
                var end = (first + 1);

                while ((end < instances.Length) && JoinsPrevious(at: end, instances: instances)) { end++; }
                instancesMoved += OrderMembers(appearance: appearance, end: end, first: first, instanceKeys: instanceKeys, instances: instances, rows: rows, sourceOf: sourceOf, words: words);
                first = end;
            }
        }

        using var instanceMapLease = scratch.Rent<int>(length: instances.Length);
        var instanceMap = instanceMapLease.Span;

        for (var index = 0; (index < sourceOf.Length); index++) { instanceMap[sourceOf[index]] = index; }

        using var finalOfLease = scratch.Rent<int>(length: count);
        using var rowKeysLease = scratch.Rent<UInt128>(length: (rows.Length + instances.Length));
        var finalOf = finalOfLease.Span;
        var rowKeys = rowKeysLease.Span;
        var instructions = new SdfInstruction[rows.Length];

        finalOf.Fill(value: -1);
        for (var index = 0; (index < rows.Length); index++) {
            instructions[index] = rows[index].Instruction;
            rowKeys[index] = rows[index].Key;
            finalOf[rows[index].Source] = index;
        }
        for (var index = 0; (index < instances.Length); index++) {
            rowKeys[(rows.Length + index)] = PlacementKey(content: instanceKeys[index], instance: instances[index], joinsPrevious: JoinsPrevious(at: index, instances: instances), words: words);
        }

        words.Clear();
        words.Add(item: ((uint)rows.Length));
        words.Add(item: ((uint)instances.Length));
        words.Add(item: ((uint)emission.ReservedPathWords));
        words.Add(item: ((uint)emission.GlyphAtlas));
        words.Add(item: ((uint)(emission.GlyphAtlas >> 32)));
        words.Add(item: BitConverter.SingleToUInt32Bits(value: emission.GlyphStroke));

        var root = StructuralKey.Of(immediate: 0u, kind: RootKind, operands: rowKeys, type: 0u, words: words.Span);

        return new SdfFieldGraph(
            appearance: Remapped(appearance: appearance, instanceMap: instanceMap),
            counts: new SdfFieldGraphCounts(Elided: elided, Hardened: hardened, InstancesMoved: instancesMoved, Nodes: nodes.Count, Rows: rows.Length, SegmentsMoved: segmentsMoved, Shared: nodes.Shared),
            curves: tables.Curves(finalOf: finalOf),
            emission: emission,
            instanceKeys: instanceKeys,
            partKeys: [.. rowKeys[..rows.Length], .. instanceKeys],
            instances: instances.ToArray(),
            instructions: instructions,
            paths: tables.Paths(finalOf: finalOf),
            polygons: tables.Polygons(finalOf: finalOf),
            root: root,
            sampled: tables.Sampled(finalOf: finalOf)
        );
    }

    // Whether the instance ranges (each already in the stream) stand in order and without overlap, as the canonical
    // rewrites assume.
    private static bool RangesAreInOrder(ReadOnlySpan<SdfInstanceRange> instances) {
        var previousEnd = 0;

        foreach (var instance in instances) {
            if (instance.First < previousEnd) { return false; }
            previousEnd = instance.End;
        }
        return true;
    }
    // Whether a row is an exact identity the schedule leaves out: a zero dilation, or a relief of zero amplitude, each of
    // which adds exactly zero to the running distance. A relief's mask rows stand directly before it and are read by it
    // alone, so they go with it; a relief whose rows are not all there stays for the constructor to refuse.
    private static bool Elides(SdfInstruction instruction, int at, ReadOnlySpan<Row> rows, IReadOnlyList<SdfInstruction> source, out int rowsElided) {
        rowsElided = 0;
        switch (instruction.Op) {
            case SdfOp.Dilate: return (instruction.Data0.X == 0f);
            case SdfOp.Displace: return (instruction.Data0.W == 0f);
            case SdfOp.CellDisplace: return (instruction.Data0.Y == 0f);
            case SdfOp.NoiseDisplace: {
                    if (instruction.Data0.Y != 0f) { return false; }
                    var masks = ((int)Math.Min(val1: instruction.Material, val2: ((uint)rows.Length)));

                    if (masks != instruction.Material) { return false; }
                    for (var row = 1; (row <= masks); row++) {
                        if ((rows[^row].Source != (at - row)) || (source[(at - row)].Op != SdfOp.ReliefRow)) { return false; }
                    }
                    rowsElided = masks;
                    return true;
                }
            default: return false;
        }
    }
    // A shape's or a scope pop's blend with a zero radius as its hard operator, with the radius lane cleared; null for a
    // row that keeps its blend.
    private static SdfInstruction? Hardened(SdfInstruction instruction) {
        if (instruction.Op is not (SdfOp.ShapeBlend or SdfOp.PopField)) { return null; }

        var blend = ((SdfBlendOp)instruction.Blend);

        if (!SdfFieldBlends.Contains(value: blend) || (instruction.Data1.X > 0f)) { return null; }

        var hard = SdfFieldBlends.ZeroRadiusFormOf(value: blend);

        return ((hard == blend) ? null : (instruction with { Blend = ((uint)hard), Data1 = (instruction.Data1 with { X = 0f }) }));
    }
    // Orders the segments of a stretch's hard unions by key: every depth-zero reset point opens a segment, and a run of
    // consecutive segments each composing as a hard union of one material, the same for every segment of the run, is
    // sorted. Such segments commute: the distance is their minimum, and no point can tie two of them to a material, a
    // slot or a field that differs. The stretch's rows before its first reset point stay first.
    private static int OrderSegments(Span<Row> rows, int first, int end, StructuralInterner<object> nodes) {
        var scratch = ScratchContext.OfThread;
        var length = (end - first);

        if (length < 2) { return 0; }

        using var startsLease = scratch.Rent<int>(length: length);
        var starts = startsLease.Span;
        var startCount = 0;
        var depth = 0;

        for (var at = first; (at < end); at++) {
            switch (rows[at].Instruction.Op) {
                case SdfOp.PushField: depth++; break;
                case SdfOp.PopField: depth--; break;
                case SdfOp.ResetPoint when (depth == 0): starts[startCount++] = at; break;
            }
        }
        if (startCount < 2) { return 0; }

        using var segmentsLease = scratch.Rent<(int First, int End, int Material, UInt128 Order)>(length: startCount);
        using var keysLease = scratch.Rent<UInt128>(length: length);
        var segments = segmentsLease.Span;
        var keys = keysLease.Span;

        for (var index = 0; (index < segments.Length); index++) {
            var segmentStart = starts[index];
            var segmentEnd = (((index + 1) < startCount) ? starts[(index + 1)] : end);
            var segmentKeys = keys[..(segmentEnd - segmentStart)];
            var material = UnionMaterial(end: segmentEnd, first: segmentStart, rows: rows);

            for (var at = segmentStart; (at < segmentEnd); at++) { segmentKeys[(at - segmentStart)] = rows[at].Key; }
            _ = nodes.Intern(key: StructuralKey.Of(immediate: 0u, kind: SegmentKind, operands: segmentKeys, type: 0u, words: []), make: static (_, _) => SegmentNode, state: 0);
            // Only a segment that may move sorts, by its rows' order keys.
            if (material >= 0) {
                for (var at = segmentStart; (at < segmentEnd); at++) { segmentKeys[(at - segmentStart)] = rows[at].Order; }
            }
            segments[index] = (segmentStart, segmentEnd, material, ((material >= 0) ? StructuralKey.Of(immediate: 0u, kind: SegmentKind, operands: segmentKeys, type: 0u, words: []) : default));
        }

        var moved = 0;
        using var orderLease = scratch.Rent<(UInt128 Item, int Index)>(length: segments.Length);
        using var heldLease = scratch.Rent<Row>(length: length);

        for (var run = 0; (run < segments.Length);) {
            var runEnd = (run + 1);

            if (segments[run].Material >= 0) {
                while ((runEnd < segments.Length) && (segments[runEnd].Material == segments[run].Material)) { runEnd++; }
            }
            if ((runEnd - run) > 1) {
                var order = orderLease.Span[..(runEnd - run)];
                var held = heldLease.Span;
                var heldCount = 0;

                for (var index = 0; (index < order.Length); index++) { order[index] = (segments[(run + index)].Order, (run + index)); }
                order.Sort(comparer: default(ItemThenIndexOrder<UInt128>));
                for (var index = 0; (index < order.Length); index++) {
                    var segment = segments[order[index].Index];

                    if (order[index].Index != (run + index)) { moved++; }
                    rows[segment.First..segment.End].CopyTo(destination: held[heldCount..]);
                    heldCount += (segment.End - segment.First);
                }
                held[..heldCount].CopyTo(destination: rows[segments[run].First..]);
            }
            run = runEnd;
        }
        return moved;
    }
    // The one material of a segment that composes as a hard union and reads no binding: a reset point, then point ops
    // that recolour nothing and union shapes all of that material. -1 for any other segment.
    private static int UnionMaterial(ReadOnlySpan<Row> rows, int first, int end) {
        var material = -1;

        for (var at = first; (at < end); at++) {
            var instruction = rows[at].Instruction;

            if (at == first) {
                if (instruction.Op != SdfOp.ResetPoint) { return -1; }
                continue;
            }
            if (!SdfFieldOps.Contains(value: instruction.Op) || ((SdfFieldOps.ResourcesOf(instruction: instruction) & Bindings) != 0)) { return -1; }
            if (instruction.Op == SdfOp.ShapeBlend) {
                if ((((SdfBlendOp)instruction.Blend) != SdfBlendOp.Union) || ((material >= 0) && (instruction.Material != material))) { return -1; }
                material = ((int)instruction.Material);
                continue;
            }
            if ((SdfOpRoles.Of(op: instruction.Op) is not (SdfOpRole.Point or SdfOpRole.Lattice)) || SdfFieldOps.TexturesMaterials(instruction: instruction)) { return -1; }
        }
        return material;
    }
    // Whether the instance at a scheduled index bakes with the one before it: both are members of one bake union.
    private static bool JoinsPrevious(ReadOnlySpan<SdfInstanceRange> instances, int at) =>
        ((at > 0) && (instances[at].BakeUnion >= 0) && !instances[at].IsDynamic && (instances[at].BakeUnion == instances[(at - 1)].BakeUnion));
    // Whether two instances commute in the running field (the type's summary): each may move and composes as a hard union,
    // and both hold one material, the same, reading no binding. The one test every bake-union order asks.
    private static bool Commute(in Member left, in Member right) =>
        (left.Movable && right.Movable && left.Composes && right.Composes && (left.Material >= 0) && (left.Material == right.Material) && !left.Bound && !right.Bound);
    // Gathers each bake union whose members stand around instances of no union (SdfProgramBuilder.BeginInstance's apart):
    // walking the apart instances from the last, each moves past the later members it commutes with, one at a time, and
    // stops at a member it does not commute with, at another apart instance or past the union's last member. The members
    // it passed then stand beside the earlier ones and bake with them; one it could not pass stays split from them. The
    // relative order of the apart instances never changes, and no instance passes one it does not commute with. Returns
    // how many apart instances moved.
    private static int GatherUnions(Span<Row> rows, Span<SdfInstanceRange> instances, Span<int> sourceOf, SdfAppearance appearance) {
        var moved = 0;
        var scratch = ScratchContext.OfThread;

        for (var first = 0; (first < instances.Length);) {
            var union = instances[first].BakeUnion;

            if ((union < 0) || instances[first].IsDynamic) {
                first++;
                continue;
            }

            // The span: from the union's first member through its last, over instances of the union or of none whose rows
            // stand edge to edge, as the builder emits them.
            var last = first;
            var apart = false;

            for (var at = (first + 1); ((at < instances.Length) && (instances[at].First == instances[(at - 1)].End) && ((instances[at].BakeUnion == union) || (instances[at].BakeUnion < 0))); at++) {
                if (instances[at].BakeUnion == union) {
                    last = at;
                } else {
                    apart = true;
                }
            }

            var count = ((last - first) + 1);

            if (apart && (count > 2)) {
                using var membersLease = scratch.Rent<Member>(length: count);
                using var orderLease = scratch.Rent<int>(length: count);
                var members = membersLease.Span;
                var order = orderLease.Span;
                var gathered = 0;

                for (var index = 0; (index < count); index++) {
                    members[index] = MemberOf(appearance: appearance, instance: instances[(first + index)], rows: rows);
                    order[index] = index;
                }
                for (var place = (count - 1); (place >= 0); place--) {
                    var held = order[place];

                    if (instances[(first + held)].BakeUnion >= 0) { continue; }

                    var at = place;

                    while (((at + 1) < count) && (instances[(first + order[(at + 1)])].BakeUnion == union) && Commute(left: members[held], right: members[order[(at + 1)]])) {
                        order[at] = order[(at + 1)];
                        at++;
                    }
                    order[at] = held;
                    if (at != place) { gathered++; }
                }
                if (gathered > 0) {
                    Permute(first: first, instanceKeys: [], instances: instances, order: order, rows: rows, sourceOf: sourceOf);
                    moved += gathered;
                }
            }
            first = (last + 1);
        }
        return moved;
    }
    // Orders a bake union's members by key where they commute (the type's summary), keeping each place's own facts at the
    // place. A union of one member, or one whose members do not all compose as hard unions or differ in casting a
    // shadow, which the bake's grouping reads, keeps its order.
    private static int OrderMembers(Span<Row> rows, Span<SdfInstanceRange> instances, Span<UInt128> instanceKeys, Span<int> sourceOf, int first, int end, SdfAppearance appearance, ScratchList<uint> words) {
        var count = (end - first);

        if ((count < 2) || (count > MostOrderedMembers)) { return 0; }

        var scratch = ScratchContext.OfThread;
        using var membersLease = scratch.Rent<Member>(length: count);
        using var orderKeysLease = scratch.Rent<UInt128>(length: count);
        var members = membersLease.Span;
        var orderKeys = orderKeysLease.Span;

        for (var index = 0; (index < count); index++) {
            var instance = instances[(first + index)];

            if ((index > 0) && (instances[((first + index) - 1)].End != instance.First)) { return 0; }
            members[index] = MemberOf(appearance: appearance, instance: instance, rows: rows);
            if (!members[index].Movable || !members[index].Composes || (members[index].Shadowless != members[0].Shadowless)) { return 0; }
        }
        for (var index = 0; (index < count); index++) {
            orderKeys[index] = InstanceKeyOf(instance: instances[(first + index)], order: true, rows: rows, words: words);
        }

        // Row m of `before` holds the earlier members m does not commute with, and row m of `after` the later ones: the
        // order those pairs fix, one bit a pair.
        var bits = BitWords.WordsFor(members: count);
        using var beforeLease = scratch.Rent<ulong>(length: (count * bits));
        using var afterLease = scratch.Rent<ulong>(length: (count * bits));
        var before = beforeLease.Span;
        var after = afterLease.Span;

        for (var left = 0; (left < count); left++) {
            for (var right = (left + 1); (right < count); right++) {
                if (Commute(left: members[left], right: members[right])) { continue; }
                BitWords.Add(index: left, words: before.Slice(length: bits, start: (right * bits)));
                BitWords.Add(index: right, words: after.Slice(length: bits, start: (left * bits)));
            }
        }

        // The least linearization, by order key, of the order the members' non-commuting pairs fix: each step places the
        // least ready member, one not yet placed that no unplaced earlier member blocks. Placing a member can ready only the
        // later members it blocked, so the ready set is kept by mask rather than recounted. Two ready members commute, so
        // they hold one material, and their order keys rank them alike in every copy.
        using var unplacedLease = scratch.Rent<ulong>(length: bits);
        using var readyLease = scratch.Rent<ulong>(length: bits);
        using var orderLease = scratch.Rent<int>(length: count);
        var unplaced = unplacedLease.Span;
        var ready = readyLease.Span;
        var order = orderLease.Span;

        BitWords.AddRun(count: count, start: 0, words: unplaced);
        for (var member = 0; (member < count); member++) {
            if (!BitWords.Intersects(left: before.Slice(length: bits, start: (member * bits)), right: unplaced)) { BitWords.Add(index: member, words: ready); }
        }
        for (var step = 0; (step < count); step++) {
            var best = -1;

            foreach (var candidate in BitWords.Members(words: ready)) {
                if ((best < 0) || (orderKeys[candidate] < orderKeys[best])) { best = candidate; }
            }
            order[step] = best;
            BitWords.Remove(index: best, words: unplaced);
            BitWords.Remove(index: best, words: ready);
            foreach (var later in BitWords.Members(words: after.Slice(length: bits, start: (best * bits)))) {
                if (BitWords.Contains(index: later, words: unplaced) && !BitWords.Intersects(left: before.Slice(length: bits, start: (later * bits)), right: unplaced)) {
                    BitWords.Add(index: later, words: ready);
                }
            }
        }

        var moved = 0;

        for (var index = 0; (index < count); index++) {
            if (order[index] != index) { moved++; }
        }
        if (moved > 0) { Permute(first: first, instanceKeys: instanceKeys, instances: instances, order: order, rows: rows, sourceOf: sourceOf); }
        return moved;
    }
    // Reorders the edge-to-edge instances from `first` on: place p takes the instance order[p] held, with its rows, its
    // union, its content key (when `instanceKeys` is not empty) and its emission index (`sourceOf`), and keeps the place's
    // own facts, its object join and its part key, which name places rather than contents.
    private static void Permute(Span<Row> rows, Span<SdfInstanceRange> instances, Span<UInt128> instanceKeys, Span<int> sourceOf, int first, ReadOnlySpan<int> order) {
        var scratch = ScratchContext.OfThread;
        var count = order.Length;
        var start = instances[first].First;
        using var blockLease = scratch.Rent<Row>(length: (instances[((first + count) - 1)].End - start));
        using var rangesLease = scratch.Rent<SdfInstanceRange>(length: count);
        using var keysLease = scratch.Rent<UInt128>(length: count);
        using var sourcesLease = scratch.Rent<int>(length: count);
        var block = blockLease.Span;
        var ranges = rangesLease.Span;
        var keys = keysLease.Span;
        var sources = sourcesLease.Span;
        var filled = 0;

        for (var place = 0; (place < count); place++) {
            var held = instances[(first + order[place])];
            var at = instances[(first + place)];
            var length = (held.End - held.First);

            ranges[place] = (held with { End = ((start + filled) + length), First = (start + filled), JoinsPreviousObject = at.JoinsPreviousObject, Part = at.Part });
            if (!instanceKeys.IsEmpty) { keys[place] = instanceKeys[(first + order[place])]; }
            sources[place] = sourceOf[(first + order[place])];
            rows[held.First..held.End].CopyTo(destination: block[filled..]);
            filled += length;
        }
        block[..filled].CopyTo(destination: rows[start..]);
        ranges.CopyTo(destination: instances[first..]);
        sources.CopyTo(destination: sourceOf[first..]);
        if (!instanceKeys.IsEmpty) { keys.CopyTo(destination: instanceKeys[first..]); }
    }
    // What a bake-union member is for its order. It composes as a hard union when it opens with a reset point and every
    // depth-zero row is a point op, a union shape or a scope that pops as a union: then it adds min(running, its field) to
    // the field, whatever stands before it. A row inside a scope composes only into the scope.
    private static Member MemberOf(ReadOnlySpan<Row> rows, SdfInstanceRange instance, SdfAppearance appearance) {
        var material = -2;
        var bound = false;
        var shadowless = true;
        var depth = 0;

        for (var at = instance.First; (at < instance.End); at++) {
            var instruction = rows[at].Instruction;

            if (!SdfFieldOps.Contains(value: instruction.Op)) { return default; }
            bound |= (((SdfFieldOps.ResourcesOf(instruction: instruction) & Bindings) != 0) || SdfFieldOps.TexturesMaterials(instruction: instruction));
            switch (instruction.Op) {
                case SdfOp.PushField:
                    depth++;
                    continue;
                case SdfOp.PopField:
                    depth--;
                    if ((depth == 0) && (((SdfBlendOp)instruction.Blend) != SdfBlendOp.Union)) { return default; }
                    continue;
                case SdfOp.ResetPoint:
                    continue;
                case SdfOp.ShapeBlend: {
                        if ((depth == 0) && (((SdfBlendOp)instruction.Blend) != SdfBlendOp.Union)) { return default; }

                        var id = ((int)instruction.Material);

                        if ((id >= appearance.Materials.Count) || appearance.Materials[id].IsGlass) { return default; }
                        shadowless &= appearance.Materials[id].CastsNoShadow;
                        material = ((material == -2) ? id : ((material == id) ? material : -1));
                        continue;
                    }
            }
            if ((at == instance.First) || ((depth == 0) && (SdfOpRoles.Of(op: instruction.Op) is not (SdfOpRole.Point or SdfOpRole.Lattice)))) { return default; }
        }
        if ((instance.First == instance.End) || (rows[instance.First].Instruction.Op != SdfOp.ResetPoint) || (material == -2)) { return default; }
        return new Member(
            Bound: bound,
            Composes: true,
            Material: material,
            Movable: (!instance.IsDynamic && instance.Active && (instance.Displacement is null) && (instance.Operands.Count == 0)),
            Shadowless: shadowless
        );
    }
    // The key of an instance's content: every fact of its range but its place, and its rows' keys, or with `order` their
    // order keys (Row.Order), which the bake-union order sorts by.
    private static UInt128 InstanceKeyOf(SdfInstanceRange instance, ReadOnlySpan<Row> rows, ScratchList<uint> words, bool order) {
        words.Clear();
        words.Add(item: (instance.IsDynamic ? 1u : 0u) | (instance.Active ? 2u : 0u) | (instance.BakesSeparately ? 4u : 0u) | (instance.BoundInSlotFrame ? 8u : 0u) |
            (instance.RestPoseSkin ? 16u : 0u) | (instance.Fitted ? 32u : 0u) | ((instance.Displacement is not null) ? 64u : 0u) | ((instance.Box is not null) ? 128u : 0u) |
            ((instance.Glyphs is not null) ? 256u : 0u));
        words.Add(item: unchecked((uint)instance.Slot));
        StructuralKey.AddBits(value: instance.Center, words: words);
        words.Add(item: BitConverter.SingleToUInt32Bits(value: instance.Radius));
        words.Add(item: BitConverter.SingleToUInt32Bits(value: instance.Detail));
        if (instance.Box is { } box) {
            StructuralKey.AddBits(value: box.Low, words: words);
            StructuralKey.AddBits(value: box.High, words: words);
        }
        if (instance.Glyphs is { } glyphs) {
            StructuralKey.AddBits(value: glyphs.Low, words: words);
            StructuralKey.AddBits(value: glyphs.High, words: words);
            words.Add(item: BitConverter.SingleToUInt32Bits(value: glyphs.Detail));
        }
        ReadOnlySpan<IReadOnlyList<SdfInstancePart>> lists = [instance.Parts, instance.Operands];

        foreach (var list in lists) {
            words.Add(item: ((uint)list.Count));
            foreach (var part in list) {
                words.Add(item: unchecked((uint)part.Slot));
                StructuralKey.AddBits(value: part.Low, words: words);
                StructuralKey.AddBits(value: part.High, words: words);
                words.Add(item: BitConverter.SingleToUInt32Bits(value: part.Detail));
            }
        }

        // A range outside the stream reaches here only on the way to the constructor's refusal (Admit schedules it as
        // emitted), so its key reads the rows it overlaps.
        var first = Math.Clamp(value: instance.First, min: 0, max: rows.Length);
        using var keysLease = ScratchContext.OfThread.Rent<UInt128>(length: (Math.Clamp(value: instance.End, min: first, max: rows.Length) - first));
        var keys = keysLease.Span;

        for (var index = 0; (index < keys.Length); index++) { keys[index] = (order ? rows[(first + index)].Order : rows[(first + index)].Key); }

        return StructuralKey.Of(immediate: 0u, kind: InstanceKind, operands: keys, type: 0u, words: words.Span);
    }
    // The key of an instance at its place: its content's key with its range and its place-keyed facts, its union named
    // only by whether it bakes with the instance before it, since a union's ordinal is its emitter's numbering.
    private static UInt128 PlacementKey(UInt128 content, SdfInstanceRange instance, bool joinsPrevious, ScratchList<uint> words) {
        words.Clear();
        words.Add(item: ((uint)instance.First));
        words.Add(item: ((uint)instance.End));
        words.Add(item: (joinsPrevious ? 1u : 0u) | (instance.JoinsPreviousObject ? 2u : 0u));
        words.Add(item: ((uint)instance.Part));
        words.Add(item: ((uint)(instance.Part >> 32)));
        return StructuralKey.Of(immediate: 0u, kind: PlacementKind, operands: [content], type: 0u, words: words.Span);
    }
    // The appearance with each emitter face naming its instance's scheduled index; the appearance itself when no
    // instance moved.
    private static SdfAppearance Remapped(SdfAppearance appearance, ReadOnlySpan<int> instanceMap) {
        var moved = false;

        foreach (var face in appearance.EmitterFaces) {
            if ((((uint)face.Instance) < ((uint)instanceMap.Length)) && (instanceMap[face.Instance] != face.Instance)) {
                moved = true;
                break;
            }
        }
        if (!moved) { return appearance; }

        var faces = new SdfScreenSurface[appearance.EmitterFaces.Count];

        for (var index = 0; (index < faces.Length); index++) {
            var face = appearance.EmitterFaces[index];

            faces[index] = ((((uint)face.Instance) < ((uint)instanceMap.Length)) ? (face with { Instance = instanceMap[face.Instance] }) : face);
        }
        return new SdfAppearance(emitterFaces: faces, materials: appearance.Materials, screenSurfaces: appearance.ScreenSurfaces);
    }

    // The emission's side tables by the row that owns each entry: what a row's key reads in place of the index its program
    // packs the entry at, and each table rebuilt over the scheduled rows in their order.
    // Each table's owners are an array by source row holding one more than the entry's index, zero for a row that owns
    // none; the first entry naming a row owns it.
    private ref struct SideTables {
        private readonly SdfFieldEmission m_emission;
        private readonly Span<int> m_polygons;
        private readonly Span<int> m_curves;
        private readonly Span<int> m_paths;
        private readonly Span<int> m_sampled;

        private Dictionary<SdfSampledField, int>? m_sampledOrdinals;

        // owners: four zeroed tables of one entry a source row, which the four side tables' owners are written into.
        public SideTables(SdfFieldEmission emission, Span<int> owners) {
            var rows = (owners.Length / 4);

            m_emission = emission;
            m_polygons = Owners(entries: emission.ConvexPolygonProfiles, owner: static entry => entry.InstructionIndex, table: owners[..rows]);
            m_curves = Owners(entries: emission.SweepCurves, owner: static entry => entry.InstructionIndex, table: owners.Slice(length: rows, start: rows));
            m_paths = Owners(entries: emission.Paths, owner: static entry => entry.InstructionIndex, table: owners.Slice(length: rows, start: (2 * rows)));
            m_sampled = Owners(entries: emission.SampledBindings, owner: static entry => entry.InstructionIndex, table: owners.Slice(length: rows, start: (3 * rows)));
        }

        // A row's key: its every lane with the side-table values it reads, and a sampled field by the order this
        // emission first names it in, which names it by place; and its order key (Row.Order), the same words with a
        // shape's material id cleared.
        public (UInt128 Key, UInt128 Order) KeyOf(Row row, ScratchList<uint> words) {
            var instruction = new SdfInstructionWords(instruction: row.Instruction);

            words.Clear();
            words.AddRange(items: MemoryMarshal.Cast<SdfInstructionWords, uint>(span: new ReadOnlySpan<SdfInstructionWords>(reference: in instruction)));
            if (m_polygons[row.Source] is var polygon and > 0) {
                foreach (var vertex in m_emission.ConvexPolygonProfiles[(polygon - 1)].Vertices) {
                    StructuralKey.AddBits(value: vertex, words: words);
                }
            }
            if (m_curves[row.Source] is var curve and > 0) {
                var held = m_emission.SweepCurves[(curve - 1)];

                StructuralKey.AddBits(value: held.A, words: words);
                StructuralKey.AddBits(value: held.B, words: words);
                StructuralKey.AddBits(value: held.C, words: words);
                words.Add(item: BitConverter.SingleToUInt32Bits(value: held.RadiusStart));
                words.Add(item: BitConverter.SingleToUInt32Bits(value: held.RadiusEnd));
                words.Add(item: BitConverter.SingleToUInt32Bits(value: held.Bulge));
            }
            if (m_paths[row.Source] is var path and > 0) {
                foreach (var edge in m_emission.Paths[(path - 1)].Edges) {
                    StructuralKey.AddBits(value: edge.A, words: words);
                    StructuralKey.AddBits(value: edge.B, words: words);
                    words.Add(item: BitConverter.SingleToUInt32Bits(value: edge.RadiusA));
                    words.Add(item: BitConverter.SingleToUInt32Bits(value: edge.RadiusB));
                }
            }
            if (m_sampled[row.Source] is var sampled and > 0) {
                var field = m_emission.SampledBindings[(sampled - 1)].Field;
                var ordinals = (m_sampledOrdinals ??= new Dictionary<SdfSampledField, int>(comparer: ReferenceEqualityComparer.Instance));

                if (!ordinals.TryGetValue(key: field, value: out var ordinal)) {
                    ordinal = ordinals.Count;
                    ordinals.Add(key: field, value: ordinal);
                }
                words.Add(item: ((uint)ordinal));
            }

            var key = StructuralKey.Of(immediate: 0u, kind: RowKind, operands: [], type: 0u, words: words.Span);

            if ((row.Instruction.Op != SdfOp.ShapeBlend) || (row.Instruction.Material == 0u)) { return (key, key); }
            // The instruction's words lead the key's words, so the cleared instruction overwrites them in place.
            var cleared = new SdfInstructionWords(instruction: (row.Instruction with { Material = 0u }));

            MemoryMarshal.Cast<SdfInstructionWords, uint>(span: new ReadOnlySpan<SdfInstructionWords>(reference: in cleared)).CopyTo(destination: words.Span);
            return (key, StructuralKey.Of(immediate: 0u, kind: RowKind, operands: [], type: 0u, words: words.Span));
        }
        public readonly (int InstructionIndex, Vector2[] Vertices)[] Polygons(ReadOnlySpan<int> finalOf) =>
            Scheduled(entries: m_emission.ConvexPolygonProfiles, finalOf: finalOf, owner: static entry => entry.InstructionIndex, rehome: static (entry, index) => (index, entry.Vertices));
        public readonly SdfSweepCurve[] Curves(ReadOnlySpan<int> finalOf) =>
            Scheduled(entries: m_emission.SweepCurves, finalOf: finalOf, owner: static entry => entry.InstructionIndex, rehome: static (entry, index) => (entry with { InstructionIndex = index }));
        public readonly SdfCompiledPath[] Paths(ReadOnlySpan<int> finalOf) =>
            Scheduled(entries: m_emission.Paths, finalOf: finalOf, owner: static entry => entry.InstructionIndex, rehome: static (entry, index) => (entry with { InstructionIndex = index }));
        public readonly SdfSampledBinding[] Sampled(ReadOnlySpan<int> finalOf) =>
            Scheduled(entries: m_emission.SampledBindings, finalOf: finalOf, owner: static entry => entry.InstructionIndex, rehome: static (entry, index) => (entry with { InstructionIndex = index }));

        private static Span<int> Owners<T>(IReadOnlyList<T> entries, Func<T, int> owner, Span<int> table) {
            for (var index = 0; (index < entries.Count); index++) {
                var row = owner(arg: entries[index]);

                if ((((uint)row) < ((uint)table.Length)) && (table[row] == 0)) { table[row] = (index + 1); }
            }
            return table;
        }
        // A table over the scheduled rows: each entry at its row's scheduled index, entries of one row in emission order.
        // An entry naming no row keeps its index, so the constructor refuses it with its own words.
        private static T[] Scheduled<T>(IReadOnlyList<T> entries, ReadOnlySpan<int> finalOf, Func<T, int> owner, Func<T, int, T> rehome) {
            if (entries.Count == 0) { return []; }

            using var orderLease = ScratchContext.OfThread.Rent<(int Item, int Index)>(length: entries.Count);
            var order = orderLease.Span;

            for (var index = 0; (index < order.Length); index++) {
                var at = owner(arg: entries[index]);

                order[index] = ((((((uint)at) < ((uint)finalOf.Length)) && (finalOf[at] >= 0)) ? finalOf[at] : at), index);
            }
            order.Sort(comparer: default(ItemThenIndexOrder<int>));

            var table = new T[order.Length];

            for (var index = 0; (index < table.Length); index++) {
                var (final, held) = order[index];
                var entry = entries[held];

                table[index] = ((final == owner(arg: entry)) ? entry : rehome(arg1: entry, arg2: final));
            }
            return table;
        }
    }
}
