using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.State;

namespace Puck.Physics.Fields;

/// <summary>A box of a <see cref="FieldLattice"/>'s cells, inclusive on every axis (<see cref="FieldLattice.TryCellRange"/>).</summary>
/// <param name="X0">The first x index.</param>
/// <param name="X1">The last x index.</param>
/// <param name="Y0">The first layer index.</param>
/// <param name="Y1">The last layer index.</param>
/// <param name="Z0">The first depth index.</param>
/// <param name="Z1">The last depth index.</param>
public readonly record struct FieldCellRange(int X0, int X1, int Y0, int Y1, int Z0, int Z1);

/// <summary>The body-position and state-row seam a <see cref="FieldLattice.Step"/> reaches through — implemented
/// once by the owning host so a step reaches body state through a plain interface call rather than allocating fresh
/// delegates every tick. Every method receives the stepping tick explicitly since the interface itself carries none.</summary>
public interface IFieldLatticeHost {
    /// <summary>Resolves an active body's position, or <see langword="null"/> for an inactive slot.</summary>
    /// <param name="body">The body index.</param>
    FixedVector3? BodyPosition(int body);
    /// <summary>Reads a typed keyed int state row's cell for a body index (0 when absent).</summary>
    /// <param name="row">The compiled state row handle.</param>
    /// <param name="body">The body index used as the cell's key.</param>
    /// <param name="tick">The stepping tick.</param>
    long ReadTag(StateHandle row, int body, ulong tick);
    /// <summary>Writes a typed keyed int state row's cell for a body index.</summary>
    /// <param name="row">The compiled state row handle.</param>
    /// <param name="body">The body index used as the cell's key.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="tick">The stepping tick.</param>
    [Replaces(root: typeof(StateArena))]
    void WriteTag(StateHandle row, int body, long value, ulong tick);
    /// <summary>Reads a scalar fixed-kind state row's slot cell for a row-referenced reaction scalar (0 when absent
    /// or unwritten).</summary>
    /// <param name="row">The compiled state row handle.</param>
    /// <param name="tick">The stepping tick.</param>
    FixedQ4816 ReadScalar(StateHandle row, ulong tick);
    /// <summary>Adds to a scalar fixed-kind state row's slot cell, clamped to the row's declared envelope (a
    /// <see cref="FieldReactionInput.Flow"/> spill accumulator) — the host resolves and applies the clamp itself, so
    /// the caller debits only the accepted amount returned here.</summary>
    /// <param name="row">The compiled state row handle.</param>
    /// <param name="amount">The raw amount to add.</param>
    /// <param name="tick">The stepping tick.</param>
    /// <returns>The accepted amount, between zero and the non-negative offered amount.</returns>
    [Replaces(root: typeof(StateArena))]
    FixedQ4816 AddScalar(StateHandle row, FixedQ4816 amount, ulong tick);
}
/// <summary>A field lattice's own free surface at one column — a point on it and the lattice's own frame normal
/// (always world +Y: the lattice carries no rotation of its own). A medium hold's law projects displacement along
/// the body's own resolved gravity-up rather than this normal, so a medium inside a tilted gravity area still
/// measures depth along the axis that governs it; the lattice's own normal stays world +Y either way, so a curved
/// (planetoid) surface is not expressible this way, only a uniform tilted one.</summary>
/// <param name="Point">A point on the surface, over the sampled position's own column.</param>
/// <param name="Normal">The lattice's own frame normal.</param>
public readonly record struct FixedFieldSurface(FixedVector3 Point, FixedVector3 Normal);
/// <summary>
/// The live cell values of a world's field lattice and the reactions that evolve them — simulation state beside the
/// population: stepped on the lattice's own cadence, checkpointed, and delivered to clients as cell deltas. Values
/// are <see cref="FixedQ4816"/>; every reaction is integer arithmetic in a fixed cell order, so the same input
/// reproduces the same fields bit for bit. The kernel parses no document: it is built and reinstalled from a plain
/// <see cref="FieldLatticeInput"/> the host compiles once from its own document.
/// </summary>
public sealed class FieldLattice {
    private static readonly WorkKind Steps = new("physics.fields.steps", "count", WorkClass.Deterministic);
    private static readonly WorkKind CellVisits = new("physics.fields.cell-visits", "count", WorkClass.Deterministic);
    private static readonly WorkKind BodyVisits = new("physics.fields.body-visits", "count", WorkClass.Deterministic);
    private static readonly WorkKind PaintWork = new("physics.fields.paint-work", "count", WorkClass.Deterministic);

    /// <summary>Executed lattice steps, kernel visits and paint work, outside simulation state and checkpoints. Readers take
    /// differences of these process totals for a work window; skipped cadence ticks spend no lattice step.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(kinds: [Steps, CellVisits, BodyVisits, PaintWork], name: "physics.fields");

    private readonly FixedQ4816 m_bodyCouplingCeiling;
    private readonly FixedQ4816 m_cellSize;
    // Each field's cells written since the last take, one bit a cell, and how many are set: a take reads them in
    // ascending cell order a word at a time, so its cost follows the changed cells and the field's words, never a sort.
    private readonly ulong[][] m_changed;
    private readonly int[] m_changedCounts;
    private readonly int m_depth;
    private readonly Int128[] m_flowDelta;
    private (Int128[] X, Int128[] Z)? m_flowFlux;
    private readonly int m_flowDirections;
    private readonly FixedQ4816[] m_flowHeights;
    private readonly FixedQ4816[] m_heightScale;
    private readonly bool[] m_isMedium;
    private readonly int m_layers;
    private readonly FixedQ4816[] m_max;
    private readonly FixedQ4816[] m_min;
    private readonly string[] m_names;
    private readonly FixedVector3 m_origin;
    private readonly FixedAabb m_readBox;
    private readonly FixedQ4816[] m_scratch;
    private readonly int m_stepEveryTicks;
    private readonly ulong[] m_valueRevisions;
    private readonly FixedQ4816[][] m_values;
    private readonly int m_width;

    private int m_bodyPassCount;
    private int m_cellNodeCount;
    private int m_cellPassCount;
    private bool m_fullResync = true;
    private FieldLatticeInput m_input;
    private ReactionSets[] m_reactionSets;
    private int m_revision;
    private FixedQ4816[] m_transformWhen = [];
    private FixedQ4816[] m_transformThen = [];
    private FixedQ4816[] m_transformRetain = [];

    /// <summary>One captured lattice: raw Q48.16 cell values per field, field-major.</summary>
    /// <param name="Raw">The raw values, one array per declared field.</param>
    public sealed record Checkpoint(IReadOnlyList<long[]> Raw);

    // The canonical field/state read and write sets one compiled reaction carries — computed once per install, from
    // the plain reaction records, the same shape the document-side compiler derives for its own dependency plan.
    private readonly record struct ReactionSets(bool IsCellWork, int[] FieldReads, int[] FieldWrites, StateHandle[] StateReads, StateHandle[] StateWrites);

    /// <summary>Creates the live lattice from its complete input. The constructor recomputes nothing the host has
    /// already resolved.</summary>
    /// <param name="input">The complete field-lattice input.</param>
    /// <param name="worldSeed">The deterministic paint seed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is null.</exception>
    public FieldLattice(FieldLatticeInput input, ulong worldSeed = 0UL) {
        ArgumentNullException.ThrowIfNull(argument: input);

        m_input = input;
        m_width = input.Lattice.Width;
        m_depth = input.Lattice.Depth;
        m_layers = input.Lattice.Layers;
        m_cellSize = input.Lattice.CellSize;
        m_origin = input.Lattice.Origin;
        m_stepEveryTicks = input.Lattice.StepEveryTicks;

        var fields = input.Fields;

        m_names = new string[fields.Count];
        m_min = new FixedQ4816[fields.Count];
        m_max = new FixedQ4816[fields.Count];
        m_heightScale = new FixedQ4816[fields.Count];
        m_isMedium = new bool[fields.Count];
        m_values = new FixedQ4816[fields.Count][];
        m_valueRevisions = new ulong[fields.Count];
        m_changed = new ulong[fields.Count][];
        m_changedCounts = new int[fields.Count];
        m_scratch = new FixedQ4816[CellCount];
        m_flowDelta = new Int128[CellCount];
        m_flowHeights = new FixedQ4816[CellCount];
        // Every cell donates an equal share to each of the lattice's active-axis directions -- an axis with a
        // single cell (Layers = 1 on a ground lattice) has no directions at all, never a "missing neighbour".
        m_flowDirections = (
            (((m_width > 1)
            ? 2
            : 0) +
            ((m_depth > 1)
            ? 2
            : 0)) +
            ((m_layers > 1)
            ? 2
            : 0)
        );

        for (var field = 0; (field < fields.Count); field++) {
            var row = fields[field];

            m_names[field] = row.Name;
            m_min[field] = row.Minimum;
            m_max[field] = row.Maximum;
            m_heightScale[field] = row.HeightScale;
            m_isMedium[field] = (row.IsMedium && !row.SimulationOnly);
            m_values[field] = new FixedQ4816[CellCount];
            m_changed[field] = new ulong[BitWords.WordsFor(members: CellCount)];

            // DERIVED, never authored: the tallest surface any height-bearing field can raise. A body standing ON
            // that surface still sits above the top voxel row, so the Emit/Expose body coupling must reach it —
            // see TryBodyCellOf.
            var surfaceReach = (m_heightScale[field] * m_max[field]);

            if (surfaceReach > m_bodyCouplingCeiling) {
                m_bodyCouplingCeiling = surfaceReach;
            }
        }

        m_bodyCouplingCeiling += (m_cellSize * FixedQ4816.FromInteger(value: m_layers));

        var reach = (m_cellSize * FixedQ4816.FromInteger(value: FieldLatticeSolid.ReachCells));

        m_readBox = new FixedAabb(
            Maximum: new FixedVector3(
                X: ((m_origin.X + (m_cellSize * FixedQ4816.FromInteger(value: m_width))) + reach),
                Y: ((m_origin.Y + m_bodyCouplingCeiling) + reach),
                Z: ((m_origin.Z + (m_cellSize * FixedQ4816.FromInteger(value: m_depth))) + reach)
            ),
            Minimum: new FixedVector3(X: (m_origin.X - reach), Y: ((m_origin.Y - m_cellSize) - reach), Z: (m_origin.Z - reach))
        );

        m_reactionSets = CompileReactionSets(reactions: input.Reactions);
        RecomputePassCounts();

        Reseed(worldSeed: worldSeed);
    }

    /// <summary>Restarts cells from the installed initial values and authored paints. The host reapplies draw fills
    /// afterwards. Live program edits and checkpoint restoration do not call this whole-world restart operation.</summary>
    /// <param name="worldSeed">The deterministic paint seed.</param>
    /// <param name="coverQuery">The authority's solid query, when available to geometry-dependent paints.</param>
    public void Reseed(ulong worldSeed, IWorldQuery? coverQuery = null) {
        for (var field = 0; (field < m_values.Length); field++) {
            Array.Fill(array: m_values[field], value: m_input.Fields[field].Initial);
            m_valueRevisions[field]++;
        }
        foreach (var fill in m_input.Paint) {
            // Draw overwrites earlier paints and reapplies later ones. Leave column searches on a drawn row to
            // that pass so a reseed casts only once for each cover fill that can affect the result.
            if ((fill is FieldFillInput.DrawMarker) ||
                ((fill is FieldFillInput.Cover) && m_input.Paint.Any(predicate: other =>
                    (other is FieldFillInput.DrawMarker) && (other.Field == fill.Field)))) {
                continue;
            }
            ApplyPaintFill(
                field: fill.Field,
                fill: fill,
                trackDeltas: false,
                worldSeed: worldSeed,
                coverQuery: coverQuery
            );
        }
        ClearDeltas();
        m_fullResync = true;
        m_revision++;
    }

    /// <summary>Gets the lattice's cell count (width × layers × depth).</summary>
    public int CellCount => ((m_width * m_layers) * m_depth);
    /// <summary>Gets the declared cubic cell edge.</summary>
    public FixedQ4816 CellSize => m_cellSize;
    /// <summary>Gets the lattice's depth in cells.</summary>
    public int Depth => m_depth;
    /// <summary>Gets the number of declared fields.</summary>
    public int FieldCount => m_values.Length;
    /// <summary>Gets the installed input.</summary>
    public FieldLatticeInput Input => m_input;
    /// <summary>Gets the lattice's layer count.</summary>
    public int Layers => m_layers;
    /// <summary>Gets the lattice's minimum corner.</summary>
    public FixedVector3 Origin => m_origin;
    /// <summary>Gets the declared reaction count.</summary>
    public int ReactionCount => m_input.Reactions.Count;
    /// <summary>Gets a counter that moves on every cell write.</summary>
    public int Revision => m_revision;
    /// <summary>Gets the declared step cadence in simulation ticks.</summary>
    public int StepEveryTicks => m_stepEveryTicks;
    /// <summary>Gets the lattice's width in cells.</summary>
    public int Width => m_width;

    private FixedQ4816 AddClamped(int field, FixedQ4816 x, FixedQ4816 y) {
        var raw = (((Int128)x.Value) + y.Value);

        if (raw <= m_min[field].Value) {
            return m_min[field];
        }

        if (raw >= m_max[field].Value) {
            return m_max[field];
        }

        return FixedQ4816.FromRawBits(value: ((long)raw));
    }
    private long ApplyNoiseFill(int field, FieldFillInput.Noise fill, bool trackDeltas, ulong worldSeed) {
        var value = Clamp(
            field: field,
            value: fill.Value
        );
        var one = FixedQ4816.One;
        var span = (one - fill.Threshold);
        var seed = fill.Seed ^ PackedIntPair.FoldXor(value: worldSeed);

        for (var z = 0; (z < m_depth); z++) {
            for (var x = 0; (x < m_width); x++) {
                var n = Pcg3dLatticeNoise.Fbm01(
                    cellX: x,
                    cellZ: z,
                    frequency: fill.Frequency,
                    octaves: fill.Octaves,
                    seed: seed
                );

                if (n < fill.Threshold) {
                    continue;
                }

                var scaled = ((span.Value > 0)
                    ? (value * ((n - fill.Threshold) / span))
                    : value
                );

                for (var y = 0; (y < m_layers); y++) {
                    SetPaintValue(
                        cell: CellIndex(
                            x: x,
                            y: y,
                            z: z
                        ),
                        field: field,
                        trackDeltas: trackDeltas,
                        value: Clamp(
                            field: field,
                            value: scaled
                        )
                    );
                }
            }
        }
        return ((((long)m_width) * m_depth) * fill.Octaves);
    }
    private void ApplyPaintFill(int field, FieldFillInput fill, bool trackDeltas, ulong worldSeed, IWorldQuery? coverQuery) {
        var work = fill switch {
            FieldFillInput.Cover cover when coverQuery is not null => ApplyCoverFill(field: field, fill: cover, trackDeltas: trackDeltas, query: coverQuery),
            FieldFillInput.Noise noise => ApplyNoiseFill(field: field, fill: noise, trackDeltas: trackDeltas, worldSeed: worldSeed),
            FieldFillInput.Scatter scatter => ApplyScatterFill(field: field, fill: scatter, trackDeltas: trackDeltas, worldSeed: worldSeed),
            FieldFillInput.Rect rect => ApplyRectFill(field: field, fill: rect, trackDeltas: trackDeltas),
            FieldFillInput.Stroke stroke => ApplyStrokeFill(field: field, fill: stroke, trackDeltas: trackDeltas),
            _ => 0L,
        };

        ProcessWork.Add(amount: work, kind: PaintWork);
    }
    private long ApplyCoverFill(int field, FieldFillInput.Cover fill, bool trackDeltas, IWorldQuery query) {
        var reach = (fill.Top - m_origin.Y);
        var half = (m_cellSize / FixedQ4816.FromInteger(value: 2));

        for (var z = 0; z < m_depth; z++) {
            var centreZ = (m_origin.Z + (m_cellSize * FixedQ4816.FromInteger(value: z)) + half);

            for (var x = 0; x < m_width; x++) {
                var centreX = (m_origin.X + (m_cellSize * FixedQ4816.FromInteger(value: x)) + half);
                var start = FixedPosition.FromLocal(local: new FixedVector3(centreX, m_origin.Y, centreZ));
                var height = (query.Raycast(origin: start, dir: FixedVector3.UnitY, maxDist: reach, hit: out var hit) &&
                    (hit.Confidence == WorldQueryConfidence.Exact))
                    ? FixedQ4816.Max(x: hit.Distance, y: FixedQ4816.Epsilon)
                    : FixedQ4816.Zero;

                for (var y = 0; y < m_layers; y++) {
                    SetPaintValue(cell: CellIndex(x: x, y: y, z: z), field: field, trackDeltas: trackDeltas,
                        value: Clamp(field: field, value: height));
                }
            }
        }
        return ((long)m_width * m_depth);
    }
    // Each cell centre's distance to the polyline is its least over the segments, exact in Q48.16: the projection's
    // parameter (FixedVector2.SegmentParameter) with one rounding, then the length of what is left. Only the cells in the
    // stroke's box, widened by its reach, are visited.
    private long ApplyStrokeFill(int field, FieldFillInput.Stroke fill, bool trackDeltas) {
        var constant = Clamp(
            field: field,
            value: fill.Value
        );
        var reach = (fill.HalfWidth + fill.Falloff);
        var half = (m_cellSize / FixedQ4816.FromInteger(value: 2));

        var (minX, minZ, maxX, maxZ) = (fill.Points[0].X, fill.Points[0].Y, fill.Points[0].X, fill.Points[0].Y);
        var columns = 0;

        foreach (var point in fill.Points) {
            minX = FixedQ4816.Min(x: minX, y: point.X);
            minZ = FixedQ4816.Min(x: minZ, y: point.Y);
            maxX = FixedQ4816.Max(x: maxX, y: point.X);
            maxZ = FixedQ4816.Max(x: maxZ, y: point.Y);
        }
        for (var z = 0; (z < m_depth); z++) {
            var centreZ = ((m_origin.Z + (m_cellSize * FixedQ4816.FromInteger(value: z))) + half);

            if ((centreZ < (minZ - reach)) || (centreZ > (maxZ + reach))) {
                continue;
            }
            for (var x = 0; (x < m_width); x++) {
                var centreX = ((m_origin.X + (m_cellSize * FixedQ4816.FromInteger(value: x))) + half);

                if ((centreX < (minX - reach)) || (centreX > (maxX + reach))) {
                    continue;
                }
                var centre = new FixedVector2(X: centreX, Y: centreZ);
                var distance = FixedQ4816.MaxValue;
                var closestSegment = 1;
                var closestAmount = FixedQ4816.Zero;

                columns++;

                for (var segment = 1; (segment < fill.Points.Length); segment++) {
                    var start = fill.Points[(segment - 1)];
                    var along = (fill.Points[segment] - start);
                    var amount = FixedVector2.SegmentParameter(point: (centre - start), segment: along);
                    var nearest = FixedVector2.Lerp(amount: amount, from: start, to: fill.Points[segment]);
                    var candidate = (centre - nearest).Length;

                    if (candidate < distance) {
                        distance = candidate;
                        closestSegment = segment;
                        closestAmount = amount;
                    }
                }
                if (distance > reach) {
                    continue;
                }
                // The share of the falloff the cell lies inside: one in the core, falling to zero at the reach.
                var share = ((distance <= fill.HalfWidth)
                    ? FixedQ4816.One
                    : (FixedQ4816.One - ((distance - fill.HalfWidth) / fill.Falloff)));
                var value = ((fill.Values is { } values)
                    ? Clamp(field: field, value: FixedQ4816.Lerp(amount: closestAmount, from: values[(closestSegment - 1)], to: values[closestSegment]))
                    : constant);

                for (var y = 0; (y < m_layers); y++) {
                    var cell = CellIndex(
                        x: x,
                        y: y,
                        z: z
                    );

                    SetPaintValue(
                        cell: cell,
                        field: field,
                        trackDeltas: trackDeltas,
                        value: FixedQ4816.Lerp(amount: share, from: m_values[field][cell], to: value)
                    );
                }
            }
        }
        return (((long)columns) * (fill.Points.Length - 1));
    }
    private long ApplyRectFill(int field, FieldFillInput.Rect fill, bool trackDeltas) {
        var value = Clamp(
            field: field,
            value: fill.Value
        );
        var half = (m_cellSize / FixedQ4816.FromInteger(value: 2));
        var columns = 0;

        for (var z = 0; (z < m_depth); z++) {
            var centreZ = ((m_origin.Z + (m_cellSize * FixedQ4816.FromInteger(value: z))) + half);

            if (
                (centreZ < fill.MinZ) ||
                (centreZ > fill.MaxZ)
            ) {
                continue;
            }

            for (var x = 0; (x < m_width); x++) {
                var centreX = ((m_origin.X + (m_cellSize * FixedQ4816.FromInteger(value: x))) + half);

                if (
                    (centreX < fill.MinX) ||
                    (centreX > fill.MaxX)
                ) {
                    continue;
                }

                columns++;
                for (var y = 0; (y < m_layers); y++) {
                    SetPaintValue(
                        cell: CellIndex(
                            x: x,
                            y: y,
                            z: z
                        ),
                        field: field,
                        trackDeltas: trackDeltas,
                        value: value
                    );
                }
            }
        }
        return columns;
    }
    private long ApplyScatterFill(int field, FieldFillInput.Scatter fill, bool trackDeltas, ulong worldSeed) {
        var value = Clamp(
            field: field,
            value: fill.Value
        );
        var seed = fill.Seed ^ PackedIntPair.FoldXor(value: worldSeed);
        var spacing = System.Math.Max(
            val1: 2,
            val2: fill.Spacing
        );
        var radius = System.Math.Max(
            val1: 1,
            val2: fill.Radius
        );
        var radiusSquared = (radius * radius);
        var queries = 0L;

        for (var z = 0; (z < m_depth); z++) {
            for (var x = 0; (x < m_width); x++) {
                // The cell tests its own block and the 8 neighbours — a jittered point near a block edge reaches
                // across it, and 3×3 covers every reachable point while radius stays within one block.
                var blockX = (x / spacing);
                var blockZ = (z / spacing);
                var hit = false;

                for (var dz = -1; (!hit && (dz <= 1)); dz++) {
                    for (var dx = -1; (!hit && (dx <= 1)); dx++) {
                        queries++;
                        var (px, pz) = Pcg3dLatticeNoise.ScatterPoint(
                            blockX: (blockX + dx),
                            blockZ: (blockZ + dz),
                            radius: radius,
                            seed: seed,
                            spacing: spacing
                        );
                        var ddx = (x - px);
                        var ddz = (z - pz);

                        hit = (((ddx * ddx) + (ddz * ddz)) <= radiusSquared);
                    }
                }

                if (!hit) {
                    continue;
                }

                for (var y = 0; (y < m_layers); y++) {
                    SetPaintValue(
                        cell: CellIndex(
                            x: x,
                            y: y,
                            z: z
                        ),
                        field: field,
                        trackDeltas: trackDeltas,
                        value: value
                    );
                }
            }
        }
        return queries;
    }
    private static int[] CanonicalFields(IEnumerable<int> fields) => [.. fields.Distinct().OrderBy(keySelector: static field => field)];
    private static StateHandle[] CanonicalStates(IEnumerable<FieldScalarInput> inputs) => [.. inputs
        .Where(predicate: static input => input.IsState)
        .Select(selector: static input => input.State)
        .Distinct()
        .OrderBy(keySelector: static handle => handle.Ordinal)];
    private int CellIndex(int x, int y, int z) => ((((z * m_layers) + y) * m_width) + x);
    private FixedQ4816 Clamp(int field, FixedQ4816 value) => FixedQ4816.Clamp(
        maximum: m_max[field],
        minimum: m_min[field],
        value: value
    );
    private static FixedQ4816 ClampRate(FixedQ4816 rate) =>
        FixedQ4816.Clamp(value: rate, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One);
    private void ClearDeltas() {
        for (var field = 0; (field < m_changed.Length); field++) {
            if (m_changedCounts[field] == 0) { continue; }
            Array.Clear(array: m_changed[field]);
            m_changedCounts[field] = 0;
        }
    }
    // Notes one written cell for the next take.
    private void NoteChanged(int field, int cell) {
        ref var word = ref m_changed[field][cell >> 6];
        var bit = (1UL << (cell & 63));

        if ((word & bit) != 0UL) { return; }
        word |= bit;
        m_changedCounts[field]++;
    }
    private static ReactionSets CompileFlowSets(FieldReactionInput.Flow flow) {
        var stateInputs = new List<FieldScalarInput> { flow.Rate };

        if (flow.SpillRow.IsValid) {
            stateInputs.Add(item: new FieldScalarInput(
                Literal: default,
                State: flow.SpillRow
            ));
        }

        return new ReactionSets(
            true,
            CanonicalFields(fields: flow.Over.Append(element: flow.Field)),
            (flow.Flux is { } flux ? CanonicalFields(fields: [flow.Field, flux.X, flux.Z]) : [flow.Field]),
            CanonicalStates(inputs: stateInputs),
            (flow.SpillRow.IsValid
            ? [flow.SpillRow]
            : [])
        );
    }
    // Mirrors the document-side compiler's canonical read/write set derivation over the plain reaction records, so
    // the dependency plan a read-back reports never depends on which layer compiled the reactions.
    private static ReactionSets[] CompileReactionSets(IReadOnlyList<FieldReactionInput> reactions) {
        var sets = new ReactionSets[reactions.Count];

        for (var index = 0; (index < reactions.Count); index++) {
            sets[index] = reactions[index] switch {
                FieldReactionInput.Diffuse diffuse => new ReactionSets(
                true,
                [diffuse.Field],
                [diffuse.Field],
                StateReads(input: diffuse.Rate),
                []
            ),
                FieldReactionInput.Decay decay => new ReactionSets(
                true,
                [decay.Field],
                [decay.Field],
                StateReads(input: decay.Rate),
                []
            ),
                FieldReactionInput.Transform transform => CompileTransformSets(transform: transform),
                FieldReactionInput.Emit emit => new ReactionSets(
                false,
                [emit.Field],
                [emit.Field],
                CanonicalStates(inputs: [new FieldScalarInput(
                        Literal: default,
                        State: emit.Tag
                    ), emit.Amount]),
                []
            ),
                FieldReactionInput.Expose expose => new ReactionSets(
                false,
                [expose.Field],
                [],
                StateReads(input: expose.Value),
                [expose.Row]
            ),
                FieldReactionInput.Flow flow => CompileFlowSets(flow: flow),
                _ => throw new InvalidOperationException(message: "unknown field reaction kind."),
            };
        }

        return sets;
    }
    private static ReactionSets CompileTransformSets(FieldReactionInput.Transform transform) {
        foreach (var write in transform.Then) {
            if (write.Retain.HasValue && !write.TakeFrom.HasValue) {
                throw new ArgumentException(message: "A retained donor floor requires a transfer.", paramName: nameof(transform));
            }
            if ((write.TakeFrom is { } source) && ((write.Op != FieldWriteOp.Add) || (source == write.Field))) {
                throw new ArgumentException(message: "A transfer requires Add and a distinct donor field.", paramName: nameof(transform));
            }
        }
        var donors = transform.Then.Where(predicate: static write => write.TakeFrom.HasValue).Select(selector: static write => write.TakeFrom!.Value);
        var fieldReads = transform.When
            .Select(selector: static condition => condition.Field)
            .Concat(second: transform.Then
                .Where(predicate: static write => (write.Op == FieldWriteOp.Add))
                .Select(selector: static write => write.Field)).Concat(second: donors);
        var stateReads = transform.When.Select(selector: static condition => condition.Value)
            .Concat(second: transform.Then.Select(selector: static write => write.Value))
            .Concat(second: transform.Then.Where(predicate: static write => write.Retain.HasValue).Select(selector: static write => write.Retain!.Value));

        return new ReactionSets(
            true,
            CanonicalFields(fields: fieldReads),
            CanonicalFields(fields: transform.Then.Select(selector: static write => write.Field).Concat(second: donors)),
            CanonicalStates(inputs: stateReads),
            []
        );
    }
    private static bool Conflicts(ReactionSets earlier, ReactionSets later) => ReadWriteHazard.Conflicts(
        earlierFieldReads: earlier.FieldReads,
        earlierFieldWrites: earlier.FieldWrites,
        earlierStateReads: earlier.StateReads,
        earlierStateWrites: earlier.StateWrites,
        laterFieldReads: later.FieldReads,
        laterFieldWrites: later.FieldWrites,
        laterStateReads: later.StateReads,
        laterStateWrites: later.StateWrites
    );
    // The exact wide division every reaction that must round a sum without a second rounding pass shares:
    // round-half-to-even on the remainder, computed in UInt128 magnitude then resigned. divisor is always positive.
    private static Int128 DivideRoundHalfEven(Int128 numerator, Int128 divisor) {
        var negative = (numerator < Int128.Zero);
        var magnitude = ((UInt128)(negative
            ? -numerator
            : numerator));
        var divisorMagnitude = ((UInt128)divisor);
        var quotient = (magnitude / divisorMagnitude);
        var remainder = (magnitude % divisorMagnitude);

        quotient = FixedPointRounding.RoundToNearestTiesToEven(
            distanceToNext: (divisorMagnitude - remainder),
            distanceToTruncated: remainder,
            truncated: quotient
        );

        return (negative
            ? -((Int128)quotient)
            : ((Int128)quotient)
        );
    }
    // A field's free surface (value * heightScale over the origin) is unbounded by its own topology's layer count
    // — the same reach TryBodyCellOf already admits for reaction coupling — so the coupled cell is resolved through
    // it (clamped onto the top layer) rather than through a bare TryCellOf, which would refuse any column whose
    // surface rises past one voxel.
    private bool IsInsideMediumPoint(int field, in FixedVector3 position) {
        if (
            (((uint)field) >= ((uint)m_isMedium.Length)) ||
            !m_isMedium[field] ||
            !TryBodyCellOf(
            cell: out var cell,
            position: in position
        )
        ) {
            return false;
        }
        var value = m_values[field][cell];

        return (
            (value > FixedQ4816.Zero) &&
            (position.Y <= (m_origin.Y + (value * m_heightScale[field])))
        );
    }
    // Every voxel layer the box actually spans is checked on its own value: a dry cap between wet layers must
    // still refuse. Only the TOP visited layer is special: a field's free surface (value * heightScale over the
    // origin) is unbounded by its own topology's layer count — the same reach TryBodyCellOf admits for reaction
    // coupling — so a box whose top rises past the voxel grid (up to the body-coupling ceiling) checks that
    // layer's value against the box's true top rather than the layer's own slab top; every layer below it must
    // be wet clear to ITS own slab top, since the box continues past it regardless of what lies above.
    private bool IsMediumBox(int field, Int128 minX, Int128 minY, Int128 minZ, Int128 maxX, Int128 maxY, Int128 maxZ) {
        if (
            (((uint)field) >= ((uint)m_isMedium.Length)) ||
            !m_isMedium[field]
        ) { return false; }
        minX -= m_origin.X.Value; maxX -= m_origin.X.Value;
        minY -= m_origin.Y.Value; maxY -= m_origin.Y.Value;
        minZ -= m_origin.Z.Value; maxZ -= m_origin.Z.Value;
        var size = m_cellSize.Value;

        if (
            (minX < 0) ||
            (minY < 0) ||
            (minZ < 0) ||
            (maxX >= (((Int128)size) * m_width)) ||
            (maxY > m_bodyCouplingCeiling.Value) ||
            (maxZ >= (((Int128)size) * m_depth))
        ) { return false; }
        var x0 = ((int)(minX / size)); var x1 = ((int)(maxX / size));
        var z0 = ((int)(minZ / size)); var z1 = ((int)(maxZ / size));
        var y0 = ((int)Int128.Min(
            x: (minY / size),
            y: (m_layers - 1)
        ));
        var y1 = ((int)Int128.Min(
            x: (maxY / size),
            y: (m_layers - 1)
        ));

        for (var z = z0; (z <= z1); z++) {
            for (var y = y0; (y <= y1); y++) {
                var requiredHeight = ((y == (m_layers - 1))
                    ? maxY
                    : Int128.Min(
                        x: maxY,
                        y: (((Int128)(y + 1)) * size)
                    )
                );

                for (var x = x0; (x <= x1); x++) {
                    var value = m_values[field][CellIndex(
                        x: x,
                        y: y,
                        z: z
                    )];

                    if (
                        (value <= FixedQ4816.Zero) ||
                        (requiredHeight > (value * m_heightScale[field]).Value)
                    ) { return false; }
                }
            }
        }
        return true;
    }
    private static FixedQ4816 Mean(Int128 rawSum, int count) => FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: DivideRoundHalfEven(
        divisor: count,
        numerator: rawSum
    )));
    private void RecomputePassCounts() {
        if (m_input.Reactions.Any(predicate: static reaction => reaction is FieldReactionInput.Flow { Flux: not null })) {
            m_flowFlux ??= (new Int128[CellCount], new Int128[CellCount]);
        }
        m_cellNodeCount = m_reactionSets.Count(predicate: static sets => sets.IsCellWork);
        m_cellPassCount = 0;

        for (var index = 0; (index < m_input.Reactions.Count); index++) {
            if (m_input.Reactions[index] is FieldReactionInput.Transform transform) {
                ArrayCapacity.EnsureScratch(ref m_transformWhen, transform.When.Count);
                ArrayCapacity.EnsureScratch(ref m_transformThen, transform.Then.Count);
                ArrayCapacity.EnsureScratch(ref m_transformRetain, transform.Then.Count);
            }
            m_cellPassCount += m_input.Reactions[index] switch {
                FieldReactionInput.Diffuse => 2,
                FieldReactionInput.Flow => 2,
                _ when m_reactionSets[index].IsCellWork => 1,
                _ => 0,
            };
        }

        m_bodyPassCount = (m_reactionSets.Length - m_cellNodeCount);
    }
    private static FixedQ4816 Resolve(IFieldLatticeHost host, FieldScalarInput input, ulong tick) => (input.IsState
        ? host.ReadScalar(
            row: input.State,
            tick: tick
        )
        : input.Literal
    );
    private static void SegmentAxisBounds(long from, long to, int piece, int count, long clearance, out Int128 minimum, out Int128 maximum) {
        // Keep the segment parameter rational until the final outward round. Multiplication is at most 96 bits.
        var delta = (((Int128)to) - from);
        var first = ((((Int128)from) * count) + (delta * piece));
        var second = (first + delta);
        var low = Int128.Min(
            x: first,
            y: second
        );
        var high = Int128.Max(
            x: first,
            y: second
        );

        minimum = (((low / count) - (((low % count) < 0)
            ? 1
            : 0)) - clearance);
        maximum = (((high / count) + (((high % count) > 0)
            ? 1
            : 0)) + clearance);
    }
    private void SetPaintValue(int field, int cell, FixedQ4816 value, bool trackDeltas) {
        if (trackDeltas) {
            Write(
                cell: cell,
                field: field,
                value: value
            );
        } else {
            m_values[field][cell] = value;
            m_valueRevisions[field]++;
        }
    }
    private static StateHandle[] StateReads(FieldScalarInput input) => (input.IsState
        ? [input.State]
        : []
    );
    private void StepDecay(int field, FixedQ4816 rate) {
        ProcessWork.Add(CellVisits, CellCount);
        var values = m_values[field];

        for (var cell = 0; (cell < values.Length); cell++) {
            var current = values[cell];

            if (current == FixedQ4816.Zero) {
                continue;
            }

            Write(
                cell: cell,
                field: field,
                value: (current - (current * rate))
            );
        }
    }
    private void StepDiffuse(int field, FixedQ4816 rate) {
        ProcessWork.Add(CellVisits, CellCount);
        var values = m_values[field];

        Array.Copy(
            sourceArray: values,
            destinationArray: m_scratch,
            length: values.Length
        );

        for (var z = 0; (z < m_depth); z++) {
            for (var y = 0; (y < m_layers); y++) {
                for (var x = 0; (x < m_width); x++) {
                    var cell = CellIndex(
                        x: x,
                        y: y,
                        z: z
                    );
                    Int128 rawSum = 0;
                    var count = 0;

                    if (x > 0) {
                        rawSum += m_scratch[CellIndex(
                        x: (x - 1),
                        y: y,
                        z: z
                    )].Value; count++;
                    }
                    if (x < (m_width - 1)) {
                        rawSum += m_scratch[CellIndex(
                        x: (x + 1),
                        y: y,
                        z: z
                    )].Value; count++;
                    }
                    if (z > 0) {
                        rawSum += m_scratch[CellIndex(
                        x: x,
                        y: y,
                        z: (z - 1)
                    )].Value; count++;
                    }
                    if (z < (m_depth - 1)) {
                        rawSum += m_scratch[CellIndex(
                        x: x,
                        y: y,
                        z: (z + 1)
                    )].Value; count++;
                    }
                    if (y > 0) {
                        rawSum += m_scratch[CellIndex(
                        x: x,
                        y: (y - 1),
                        z: z
                    )].Value; count++;
                    }
                    if (y < (m_layers - 1)) {
                        rawSum += m_scratch[CellIndex(
                        x: x,
                        y: (y + 1),
                        z: z
                    )].Value; count++;
                    }

                    if (count == 0) {
                        continue;
                    }

                    var mean = Mean(
                        count: count,
                        rawSum: rawSum
                    );
                    var current = m_scratch[cell];

                    Write(
                        cell: cell,
                        field: field,
                        value: (current + ((mean - current) * rate))
                    );
                }
            }
        }
    }
    // Mass-conserving directional transport. h_i (m_flowHeights) is snapshotted once per step: this field's own
    // previous value (Jacobi, like StepDiffuse) plus each 'over' field's value before this pass writes any rows.
    //
    // A donor's fair share toward one direction is rate * (its previous-step value / m_flowDirections) -- because
    // rate <= 1, the sum of every direction's share never exceeds a donor's own previous-step value, so a donor can
    // never be driven negative by this reaction alone. A boundary direction (spills into SpillRow when declared,
    // else the edge is a wall and the share stays put) always moves exactly this fair share.
    //
    // A paired direction (a real downhill neighbour) additionally caps the fair share at HALF the pair's own height
    // gap -- at rate 1 an isolated pair moves exactly to a shared height, never past it -- whenever the field's own
    // value feeds back into height (HeightScale > 0): without that cap, a cell donating its full fair share to
    // several downhill neighbours at once can overshoot past their shared level and rebound next step, since the
    // very act of moving mass changes the height ordering that decided it. A field with HeightScale 0 never
    // contributes to its own height (Flow transports it, but only an 'over' field's static terrain decides
    // direction), so that feedback cannot occur and the half-gap cap is skipped.
    //
    // Shares round down in raw units. Each pair is capped by the remaining donor budget and receiver capacity,
    // so the final writes cannot clamp away a transfer, even at the authored envelope edges.
    private void StepFlow(FieldReactionInput.Flow reaction, FixedQ4816 rate, IFieldLatticeHost host, ulong tick) {
        if ((m_flowDirections == 0) && (reaction.Flux is null)) {
            return;
        }

        var field = reaction.Field;
        var values = m_values[field];

        ProcessWork.Add(CellVisits, (3L * CellCount));

        Array.Copy(
            sourceArray: values,
            destinationArray: m_scratch,
            length: values.Length
        );

        // Indexed, not enumerated: the fields a flow rides over are an interface list, whose enumerator would box per cell.
        var overs = reaction.Over;
        var overCount = overs.Count;

        for (var cell = 0; (cell < CellCount); cell++) {
            var height = (m_scratch[cell] * m_heightScale[field]);

            for (var index = 0; (index < overCount); index++) {
                var over = overs[index];

                height += (m_values[over][cell] * m_heightScale[over]);
            }

            m_flowHeights[cell] = height;
        }

        Array.Clear(array: m_flowDelta);
        var fluxes = reaction.Flux.HasValue ? m_flowFlux : null;

        if (fluxes is { } buffers) {
            Array.Clear(array: buffers.X);
            Array.Clear(array: buffers.Z);
        }

        var ownHeightScale = m_heightScale[field];
        var hasSpill = reaction.SpillRow.IsValid;

        FixedQ4816 FairShare(int donorCell) => FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(
            value: ((((Int128)m_scratch[donorCell].Value) - m_min[field].Value) / m_flowDirections)));

        void Pair(int a, int b, Int128[]? axisFlux = null) {
            if (m_flowHeights[a] == m_flowHeights[b]) {
                return;
            }

            var aIsDonor = (m_flowHeights[a] > m_flowHeights[b]);
            var donor = (aIsDonor
                ? a
                : b
            );
            var receiver = (aIsDonor
                ? b
                : a
            );
            var capped = FairShare(donorCell: donor);

            if (ownHeightScale > FixedQ4816.Zero) {
                var gap = FixedQ4816.Abs(value: (m_flowHeights[donor] - m_flowHeights[receiver]));
                var halfGapShare = (gap / (ownHeightScale + ownHeightScale));

                capped = FixedQ4816.Min(
                    x: capped,
                    y: halfGapShare
                );
            }

            var available = ((((Int128)m_scratch[donor].Value) + m_flowDelta[donor]) - m_min[field].Value);
            var capacity = ((((Int128)m_max[field].Value) - m_scratch[receiver].Value) - m_flowDelta[receiver]);
            var flux = Int128.Max(x: 0, y: Int128.Min(x: (capped * rate).Value, y: Int128.Min(x: available, y: capacity)));

            m_flowDelta[donor] -= flux;
            m_flowDelta[receiver] += flux;
            if (axisFlux is not null) {
                // Both cells see the same oriented transfer across their shared face.
                var signed = (aIsDonor ? flux : -flux);
                axisFlux[a] += signed;
                axisFlux[b] += signed;
            }
        }

        void Spill(int cell) {
            var available = Int128.Max(x: 0, y: ((((Int128)m_scratch[cell].Value) + m_flowDelta[cell]) - m_min[field].Value));
            var offered = FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: Int128.Min(x: available, y: (FairShare(donorCell: cell) * rate).Value)));

            if (offered == FixedQ4816.Zero) { return; }
            // The bounded destination commits first and returns its actual credit. Refused supply stays here.
            var accepted = host.AddScalar(reaction.SpillRow, offered, tick);

            if ((accepted < FixedQ4816.Zero) || (accepted > offered)) {
                throw new InvalidOperationException(message: "A scalar spill store accepted an amount outside its offer.");
            }
            m_flowDelta[cell] -= accepted.Value;
        }

        for (var z = 0; (z < m_depth); z++) {
            for (var y = 0; (y < m_layers); y++) {
                for (var x = 0; (x < m_width); x++) {
                    var cell = CellIndex(
                        x: x,
                        y: y,
                        z: z
                    );

                    if (m_width > 1) {
                        if (x < (m_width - 1)) {
                            Pair(
                                a: cell,
                                b: CellIndex(
                                    x: (x + 1),
                                    y: y,
                                    z: z
                                ),
                                axisFlux: fluxes?.X
                            );
                        } else if (hasSpill) {
                            Spill(cell: cell);
                        }

                        if (
                            (x == 0) &&
                            hasSpill
                        ) {
                            Spill(cell: cell);
                        }
                    }

                    if (m_depth > 1) {
                        if (z < (m_depth - 1)) {
                            Pair(
                                a: cell,
                                b: CellIndex(
                                    x: x,
                                    y: y,
                                    z: (z + 1)
                                ),
                                axisFlux: fluxes?.Z
                            );
                        } else if (hasSpill) {
                            Spill(cell: cell);
                        }

                        if (
                            (z == 0) &&
                            hasSpill
                        ) {
                            Spill(cell: cell);
                        }
                    }

                    if (m_layers > 1) {
                        if (y < (m_layers - 1)) {
                            Pair(
                                a: cell,
                                b: CellIndex(
                                    x: x,
                                    y: (y + 1),
                                    z: z
                                )
                            );
                        } else if (hasSpill) {
                            Spill(cell: cell);
                        }

                        if (
                            (y == 0) &&
                            hasSpill
                        ) {
                            Spill(cell: cell);
                        }
                    }
                }
            }
        }

        for (var cell = 0; (cell < CellCount); cell++) {
            if (m_flowDelta[cell] != Int128.Zero) {
                Write(cell: cell, field: field,
                    value: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)m_scratch[cell].Value) + m_flowDelta[cell]))));
            }

            if ((reaction.Flux is { } output) && (fluxes is { } net)) {
                Write(cell: cell, field: output.X, value: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: net.X[cell])));
                Write(cell: cell, field: output.Z, value: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: net.Z[cell])));
            }
        }
    }
    private void StepTransform(FieldReactionInput.Transform reaction, IFieldLatticeHost host, ulong tick) {
        ProcessWork.Add(CellVisits, CellCount);
        // Row-referenced terms resolve ONCE per step, before the cell loop — a season row's value is a step-wide
        // constant, never a per-cell read.
        // Transform nodes execute serially; install-sized scratch serves every node without per-step arrays.
        var whenValues = m_transformWhen;
        var thenValues = m_transformThen;
        var retainedValues = m_transformRetain;

        for (var index = 0; (index < reaction.When.Count); index++) {
            whenValues[index] = Resolve(
                host: host,
                input: reaction.When[index].Value,
                tick: tick
            );
        }
        for (var index = 0; (index < reaction.Then.Count); index++) {
            retainedValues[index] = ((reaction.Then[index].Retain is { } retain)
                ? Resolve(host: host, input: retain, tick: tick)
                : FixedQ4816.MinValue);
            thenValues[index] = Resolve(
                host: host,
                input: reaction.Then[index].Value,
                tick: tick
            );
        }

        for (var cell = 0; (cell < CellCount); cell++) {
            var holds = true;

            for (var index = 0; (index < reaction.When.Count); index++) {
                var condition = reaction.When[index];

                if (!condition.Comparison.Holds(
                    expected: whenValues[index],
                    value: m_values[condition.Field][cell]
                )) {
                    holds = false;
                    break;
                }
            }

            if (!holds) {
                continue;
            }

            for (var index = 0; (index < reaction.Then.Count); index++) {
                var write = reaction.Then[index];

                if (write.TakeFrom is { } source) {
                    // One transfer door: both values remain inside their envelopes, and exactly the same raw
                    // quantity leaves the donor and enters the destination. No rounded product or clamped write
                    // can create or discard mass; a stale requested amount can only exhaust this finite store.
                    var floor = Math.Max(val1: m_min[source].Value, val2: retainedValues[index].Value);
                    var available = (((Int128)m_values[source][cell].Value) - floor);
                    var capacity = (((Int128)m_max[write.Field].Value) - m_values[write.Field][cell].Value);
                    var amount = Int128.Max(x: 0, y: Int128.Min(x: thenValues[index].Value, y: Int128.Min(x: available, y: capacity)));

                    if (amount == 0) { continue; }
                    Write(field: source, cell: cell,
                        value: FixedQ4816.FromRawBits(value: ((long)(((Int128)m_values[source][cell].Value) - amount))));
                    Write(field: write.Field, cell: cell,
                        value: FixedQ4816.FromRawBits(value: ((long)(((Int128)m_values[write.Field][cell].Value) + amount))));
                    continue;
                }

                Write(
                    cell: cell,
                    field: write.Field,
                    value: ((write.Op == FieldWriteOp.Add)
                    ? AddClamped(
                            field: write.Field,
                            x: m_values[write.Field][cell],
                            y: thenValues[index]
                        )
                    : thenValues[index])
                );
            }
        }
    }
    private void Write(int field, int cell, FixedQ4816 value) {
        var clamped = Clamp(
            field: field,
            value: value
        );

        if (m_values[field][cell] == clamped) {
            return;
        }

        m_values[field][cell] = clamped;
        m_valueRevisions[field]++;
        NoteChanged(field: field, cell: cell);
        m_revision++;
    }

    // The field portion of the host's authoritative state-hash boundary. Field-major/cell-major is the same
    // canonical order Capture and the checkpoint codec use, without allocating a checkpoint-shaped jagged array.
    /// <summary>Folds every field's declared name and cell value into a running hash, in field-major/cell-major
    /// order.</summary>
    /// <param name="hash">The running hash.</param>
    public void AppendStateHash(ref ProbeHash hash) {
        hash.Add(value: ((uint)FieldCount));
        hash.Add(value: ((uint)CellCount));

        for (var field = 0; (field < FieldCount); field++) {
            hash.Add(value: ProbeHash.Compute(values: m_names[field].AsSpan()));

            for (var cell = 0; (cell < CellCount); cell++) {
                hash.Add(value: m_values[field][cell].Value);
            }
        }
    }
    /// <summary>Checks whether a replacement input can be installed without reallocating or reseeding cell storage.
    /// Reaction-only, colour, and paint changes are compatible; topology, cadence, and field envelope changes
    /// require a host restart.</summary>
    /// <param name="input">The candidate input.</param>
    /// <param name="reason">The named incompatibility on refusal; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the candidate can replace the live input without migrating cells.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is null.</exception>
    public bool CanInstallInput(FieldLatticeInput input, out string? reason) {
        ArgumentNullException.ThrowIfNull(argument: input);

        if (
            (input.Lattice != m_input.Lattice) ||
            (input.Fields.Count != m_input.Fields.Count)
        ) {
            reason = "the field lattice topology or cadence differs from the live allocation; restart the host to load it";

            return false;
        }

        for (var index = 0; (index < input.Fields.Count); index++) {
            var current = m_input.Fields[index];
            var candidate = input.Fields[index];

            if (
                !string.Equals(
                a: current.Name,
                b: candidate.Name,
                comparisonType: StringComparison.Ordinal
            ) ||
                (current.Initial != candidate.Initial) ||
                (current.Minimum != candidate.Minimum) ||
                (current.Maximum != candidate.Maximum) ||
                (current.HeightScale != candidate.HeightScale) ||
                (current.IsMedium != candidate.IsMedium) ||
                (current.SimulationOnly != candidate.SimulationOnly)
            ) {
                reason = $"field declaration {index} differs from the live allocation; restart the host to load it";

                return false;
            }
        }

        reason = null;

        return true;
    }
    /// <summary>Captures every cell.</summary>
    /// <returns>The checkpoint.</returns>
    public Checkpoint Capture() {
        var raw = new long[FieldCount][];

        for (var field = 0; (field < FieldCount); field++) {
            raw[field] = new long[CellCount];

            for (var cell = 0; (cell < CellCount); cell++) {
                raw[field][cell] = m_values[field][cell].Value;
            }
        }

        return new Checkpoint(Raw: raw);
    }
    /// <summary>Gets the solid surface height of a column — the greatest height any height field raises there,
    /// excluding media, which provide immersion rather than solid contact.</summary>
    /// <param name="x">The column's X cell index.</param>
    /// <param name="z">The column's Z cell index.</param>
    /// <returns>The surface height, world units; <see langword="null"/> when no height field is nonzero.</returns>
    public FixedQ4816? ColumnHeight(int x, int z) {
        FixedQ4816? best = null;

        for (var field = 0; (field < m_values.Length); field++) {
            if (!IsSolidField(field: field)) {
                continue;
            }

            // A ground lattice's column is its layer-0 cell; a volume's column height stacks every layer.
            var raised = FixedQ4816.Zero;

            for (var y = 0; (y < m_layers); y++) {
                raised += (m_values[field][CellIndex(
                    x: x,
                    y: y,
                    z: z
                )] * m_heightScale[field]);
            }

            if (raised <= FixedQ4816.Zero) {
                continue;
            }

            var top = (m_origin.Y + raised);

            if (
                (best is not { } current) ||
                (top > current)
            ) {
                best = top;
            }
        }

        return best;
    }

    // A field raises solid columns when it bears height and is no medium (a medium provides immersion, not contact).
    // ColumnHeight and BodyReadRevision read this one predicate, so contact and the stamp of what contact reads agree.
    private bool IsSolidField(int field) => (!m_input.Fields[field].SimulationOnly && !m_isMedium[field] && (m_heightScale[field] != FixedQ4816.Zero));

    /// <summary>Describes the lattice for a console read-back.</summary>
    /// <returns>One line.</returns>
    public string Describe() {
        var parts = new List<string>(capacity: FieldCount);

        for (var field = 0; (field < FieldCount); field++) {
            var sum = 0.0;
            Int128 totalRaw = 0;
            var nonzero = 0;

            foreach (var value in m_values[field]) {
                sum += ((double)value);
                totalRaw += value.Value;

                if (value != FixedQ4816.Zero) {
                    nonzero++;
                }
            }

            var color = (((m_heightScale[field] > FixedQ4816.Zero) && (m_input.Fields[field].Color is { } token))
                ? $" color={token}"
                : string.Empty
            );

            parts.Add(item: string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"{m_names[field]} nonzero={nonzero} mean={(sum / CellCount):0.###} total={sum:0.#####} totalRaw={totalRaw}{color}"
            ));
        }

        var plan = new StringBuilder();

        for (var index = 0; (index < m_input.Reactions.Count); index++) {
            if (index > 0) {
                plan.Append(value: ',');
            }

            plan.Append(value: index).Append(value: ':').Append(value: m_input.Reactions[index] switch {
                FieldReactionInput.Diffuse => "diffuse",
                FieldReactionInput.Decay => "decay",
                FieldReactionInput.Transform => "transform",
                FieldReactionInput.Emit => "emit",
                FieldReactionInput.Expose => "expose",
                FieldReactionInput.Flow => "flow",
                _ => "unknown",
            });
        }

        var dependencies = new StringBuilder();

        for (var after = 0; (after < m_reactionSets.Length); after++) {
            for (var before = 0; (before < after); before++) {
                if (Conflicts(
                    earlier: m_reactionSets[before],
                    later: m_reactionSets[after]
                )) {
                    if (dependencies.Length > 0) {
                        dependencies.Append(value: ',');
                    }

                    dependencies.Append(value: before).Append(value: '>').Append(value: after);
                }
            }
        }

        return $"lattice {m_width}x{m_layers}x{m_depth} @ {((double)m_cellSize)} every {m_stepEveryTicks} ticks: {string.Join(
            separator: " | ",
            values: parts
        )} | plan nodes={m_input.Reactions.Count} cellPasses={m_cellPassCount} bodyPasses={m_bodyPassCount} order=[{plan}] dependencies=[{dependencies}]";
    }
    /// <summary>Describes the exact structural field-program work performed on one cadence step.</summary>
    /// <param name="activeBodyCount">The number of active body slots.</param>
    /// <param name="bodyCapacity">The body-table capacity every body node scans.</param>
    /// <returns>The node, cadence, cell-visit, and body-slot-visit cost line.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The counts are negative or <paramref name="activeBodyCount"/>
    /// exceeds <paramref name="bodyCapacity"/>.</exception>
    public string DescribeCost(int activeBodyCount, int bodyCapacity) {
        if (
            (activeBodyCount < 0) ||
            (bodyCapacity < 0) ||
            (activeBodyCount > bodyCapacity)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(activeBodyCount),
                message: "Active body count must be within the body-table capacity."
            );
        }

        var cellVisits = checked((((long)CellCount) * m_cellPassCount));
        var bodySlotVisits = checked((((long)bodyCapacity) * m_bodyPassCount));

        return $"lattice {m_input.Reactions.Count} node(s) every {m_stepEveryTicks} tick(s): {CellCount} cell(s) x {m_cellPassCount} pass(es) = {cellVisits} cell visit(s); bodies {activeBodyCount}/{bodyCapacity} active/capacity x {m_bodyPassCount} pass(es) = {bodySlotVisits} slot visit(s)";
    }
    /// <summary>Writes one whole-field pass of drawn cell values — <paramref name="raw"/> holds one raw
    /// <see cref="FixedQ4816"/> value per cell in cell-index order — then reapplies every later authored paint for
    /// the same field, preserving document order. Every changed cell is marked for the next snapshot delta.</summary>
    /// <param name="field">The field index (see <see cref="TryFieldIndex"/>).</param>
    /// <param name="raw">The drawn raw values, exactly <see cref="CellCount"/> long.</param>
    /// <param name="worldSeed">The deterministic seed later noise/scatter fills use.</param>
    /// <param name="coverQuery">The authority's solid query for any later cover fill.</param>
    /// <exception cref="ArgumentException"><paramref name="raw"/> is not one value per cell.</exception>
    public void FillFromDraw(int field, ReadOnlySpan<long> raw, ulong worldSeed, IWorldQuery? coverQuery = null) {
        if (raw.Length != CellCount) {
            throw new ArgumentException(
                message: $"a draw fill supplies one value per cell ({CellCount}); received {raw.Length}",
                paramName: nameof(raw)
            );
        }

        for (var cell = 0; (cell < raw.Length); cell++) {
            Write(
                cell: cell,
                field: field,
                value: FixedQ4816.FromRawBits(value: raw[cell])
            );
        }
        ProcessWork.Add(amount: raw.Length, kind: PaintWork);

        var afterDraw = false;

        foreach (var fill in m_input.Paint) {
            if (fill.Field != field) {
                continue;
            }

            if (fill is FieldFillInput.DrawMarker) {
                afterDraw = true;

                continue;
            }

            if (afterDraw) {
                ApplyPaintFill(
                    field: field,
                    fill: fill,
                    trackDeltas: true,
                    worldSeed: worldSeed,
                    coverQuery: coverQuery
                );
            }
        }
    }
    /// <summary>Draws one whole-field pass into the lattice's own scratch and paints it: the buffer belongs to the
    /// lattice that owns the field, is cleared before <paramref name="draw"/> sees it, and is read by the paint only
    /// when <paramref name="draw"/> answers <see langword="true"/>, so no value of an earlier owner ever reaches a
    /// cell. The scratch is the one every step pass fills whole before reading (<c>StepDiffuse</c>, <c>StepFlow</c>);
    /// a paint runs between steps on the simulation thread and never touches it.</summary>
    /// <param name="field">The field index (see <see cref="TryFieldIndex"/>).</param>
    /// <param name="draw">Fills the span with one raw <see cref="FixedQ4816"/> value per cell in cell-index order and
    /// answers whether it did.</param>
    /// <param name="worldSeed">The deterministic seed later noise/scatter fills use.</param>
    /// <param name="coverQuery">The authority's solid query for any later cover fill.</param>
    /// <returns><see langword="true"/> when the pass drew and was painted; <see langword="false"/> when
    /// <paramref name="draw"/> refused, leaving every cell as it was.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draw"/> is null.</exception>
    public bool TryFillFromDraw(int field, FieldDrawPass draw, ulong worldSeed, IWorldQuery? coverQuery = null) {
        ArgumentNullException.ThrowIfNull(argument: draw);

        var raw = MemoryMarshal.Cast<FixedQ4816, long>(span: m_scratch.AsSpan());

        raw.Clear();

        if (!draw(raw: raw)) {
            return false;
        }

        FillFromDraw(
            field: field,
            raw: raw,
            worldSeed: worldSeed,
            coverQuery: coverQuery
        );

        return true;
    }
    /// <summary>Installs a compatible replacement input while retaining every live cell, pending delta, revision,
    /// and checkpoint shape.</summary>
    /// <param name="input">The replacement input.</param>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The input requires a live lattice allocation migration.</exception>
    public void InstallInput(FieldLatticeInput input) {
        if (!CanInstallInput(
            input: input,
            reason: out var reason
        )) {
            throw new InvalidOperationException(message: reason);
        }

        m_input = input;
        m_reactionSets = CompileReactionSets(reactions: input.Reactions);
        RecomputePassCounts();
    }
    /// <summary>Reports whether a point lies inside one named live medium field: the same authored-field identity
    /// and body-coupling ceiling <see cref="MediumSurface"/> resolves through, narrowed to one field rather than
    /// the tallest wet one; medium-constrained navigation uses it to keep swimmer routes in their fluid.</summary>
    public bool IsInsideMedium(string name, in FixedVector3 position) {
        return (
            TryFieldIndex(
            field: out var field,
            name: name
        ) &&
            IsInsideMedium(
            field: field,
            position: in position
        )
        );
    }
    /// <summary>Reports whether a point lies inside one compiled live medium-field ordinal. This is the hot-path
    /// counterpart of <see cref="IsInsideMedium(string, in FixedVector3)"/>: navigation resolves the authored name
    /// once when its domain is built, then avoids a name-table scan for every node an A* search examines.</summary>
    public bool IsInsideMedium(int field, in FixedVector3 position) {
        return IsInsideMediumPoint(
            field: field,
            position: in position
        );
    }
    /// <summary>Reports whether an axis-aligned clearance cube around a point remains inside a live medium. Clearance
    /// must be in [0, half a lattice cell]. Every intersected voxel and its local free surface are checked; wet corners
    /// alone cannot prove the interior wet. The cube conservatively encloses an agent sphere.</summary>
    public bool IsInsideMedium(int field, in FixedVector3 position, FixedQ4816 clearance) {
        if (
            (clearance < FixedQ4816.Zero) ||
            (clearance.Value > (m_cellSize.Value / 2))
        ) {
            return false;
        }
        return IsMediumBox(
            field,
            (((Int128)position.X.Value) - clearance.Value),
            (((Int128)position.Y.Value) - clearance.Value),
            (((Int128)position.Z.Value) - clearance.Value),
            (((Int128)position.X.Value) + clearance.Value),
            (((Int128)position.Y.Value) + clearance.Value),
            (((Int128)position.Z.Value) + clearance.Value)
        );
    }
    /// <summary>Conservatively proves an entire clearance-cube sweep inside one live medium's free surface. Each
    /// half-cell-or-shorter piece checks its swept bounding box against the coupled column's surface height, not
    /// just sample points. Clearance above half a cell, an invalid field, or a segment exceeding the caller's
    /// subdivision ceiling refuses. Outward-rounded endpoints cannot leave a sub-quantum gap in the proof.</summary>
    public bool IsSegmentInsideMedium(int field, in FixedVector3 from, in FixedVector3 to, FixedQ4816 clearance, int maximumSubdivisions) {
        if (
            (maximumSubdivisions <= 0) ||
            (clearance < FixedQ4816.Zero) ||
            (clearance.Value > (m_cellSize.Value / 2)) ||
            (((uint)field) >= ((uint)m_isMedium.Length)) ||
            !m_isMedium[field]
        ) {
            return false;
        }
        var maximum = Int128.Max(
            x: Int128.Abs(value: (((Int128)to.X.Value) - from.X.Value)),
            y: Int128.Max(
                x: Int128.Abs(value: (((Int128)to.Y.Value) - from.Y.Value)),
                y: Int128.Abs(value: (((Int128)to.Z.Value) - from.Z.Value))
            )
        );
        var interval = Math.Max(
            val1: 1,
            val2: (m_cellSize.Value / 2)
        );
        var subdivisions = ((maximum / interval) + (((maximum % interval) == 0)
            ? 0
            : 1));

        if (subdivisions > maximumSubdivisions) {
            return false;
        }
        var count = Math.Max(
            val1: 1,
            val2: checked((int)subdivisions)
        );

        for (var index = 0; (index < count); index++) {
            SegmentAxisBounds(
                from.X.Value,
                to.X.Value,
                index,
                count,
                clearance.Value,
                out var minX,
                out var maxX
            );
            SegmentAxisBounds(
                from.Y.Value,
                to.Y.Value,
                index,
                count,
                clearance.Value,
                out var minY,
                out var maxY
            );
            SegmentAxisBounds(
                from.Z.Value,
                to.Z.Value,
                index,
                count,
                clearance.Value,
                out var minZ,
                out var maxZ
            );
            if (!IsMediumBox(
                field: field,
                maxX: maxX,
                maxY: maxY,
                maxZ: maxZ,
                minX: minX,
                minY: minY,
                minZ: minZ
            )) {
                return false;
            }
        }
        return true;
    }
    /// <summary>Resolves the free surface a body at <paramref name="position"/> would float against: the highest
    /// medium field's value times its height scale, over the lattice origin, at the body's coupled cell (the same
    /// coupling <see cref="TryBodyCellOf"/> resolves for <see cref="FieldReactionInput.Emit"/>/<see cref="FieldReactionInput.Expose"/>).
    /// <see langword="null"/> when the body lies outside the lattice's coupling ceiling, or every medium field reads
    /// zero or less there. Returns a point over <paramref name="position"/>'s own column at that height, and the
    /// lattice's own frame normal — a caller measuring depth under a tilted gravity area projects along its OWN
    /// resolved up instead of this normal.</summary>
    /// <param name="position">The body's world position.</param>
    /// <returns>The surface, or <see langword="null"/> for no medium.</returns>
    public FixedFieldSurface? MediumSurface(in FixedVector3 position) {
        if (!TryBodyCellOf(
            cell: out var cell,
            position: in position
        )) {
            return null;
        }

        FixedQ4816? best = null;

        for (var field = 0; (field < m_values.Length); field++) {
            if (!m_isMedium[field]) {
                continue;
            }

            var value = m_values[field][cell];

            if (value <= FixedQ4816.Zero) {
                continue;
            }

            var surface = (m_origin.Y + (value * m_heightScale[field]));

            if (
                (best is not { } current) ||
                (surface > current)
            ) {
                best = surface;
            }
        }

        return ((best is { } height)
            ? new FixedFieldSurface(
                Normal: FixedVector3.UnitY,
                Point: new FixedVector3(
                    X: position.X,
                    Y: height,
                    Z: position.Z
                )
            )
            : null
        );
    }
    /// <summary>Sets or adds one bounded spherical neighborhood. Coordinates and radius are lattice-cell units;
    /// cells outside the topology are clipped and every written value is clamped to the field envelope.</summary>
    /// <param name="fieldName">The declared field row to paint.</param>
    /// <param name="centerX">The sphere center on the lattice X axis, in cells.</param>
    /// <param name="centerY">The sphere center on the lattice Y axis, in cells.</param>
    /// <param name="centerZ">The sphere center on the lattice Z axis, in cells.</param>
    /// <param name="radius">The non-negative sphere radius, in cells.</param>
    /// <param name="operation">The set or add operation.</param>
    /// <param name="value">The value to set or add before the field envelope is applied.</param>
    /// <returns>The number of cells whose value changed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> is negative or
    /// <paramref name="operation"/> is not defined.</exception>
    public int PaintSphere(string fieldName, int centerX, int centerY, int centerZ, int radius, FieldWriteOp operation, FixedQ4816 value) {
        if (!TryFieldIndex(
            field: out var field,
            name: fieldName
        )) {
            return 0;
        }
        ArgumentOutOfRangeException.ThrowIfNegative(value: radius);
        // Named rather than Enum.IsDefined, which reads a type cache the runtime holds only weakly and allocates it
        // again after every collection, on a check every paint firing makes.
        if (operation is not (FieldWriteOp.Set or FieldWriteOp.Add)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(operation),
                actualValue: operation,
                message: "The field write operation is not defined."
            );
        }

        var minimumX = Math.Max(
            val1: 0,
            val2: (centerX - radius)
        );
        var maximumX = Math.Min(
            val1: (m_width - 1),
            val2: (centerX + radius)
        );
        var minimumY = Math.Max(
            val1: 0,
            val2: (centerY - radius)
        );
        var maximumY = Math.Min(
            val1: (m_layers - 1),
            val2: (centerY + radius)
        );
        var minimumZ = Math.Max(
            val1: 0,
            val2: (centerZ - radius)
        );
        var maximumZ = Math.Min(
            val1: (m_depth - 1),
            val2: (centerZ + radius)
        );
        var radiusSquared = checked((radius * radius));
        var changed = 0;

        for (var z = minimumZ; (z <= maximumZ); z++) {
            var dz = (z - centerZ);

            for (var y = minimumY; (y <= maximumY); y++) {
                var dy = (y - centerY);

                for (var x = minimumX; (x <= maximumX); x++) {
                    var dx = (x - centerX);

                    if (checked((((dx * dx) + (dy * dy)) + (dz * dz))) > radiusSquared) {
                        continue;
                    }

                    var cell = CellIndex(
                        x: x,
                        y: y,
                        z: z
                    );
                    var before = m_values[field][cell];
                    var requested = ((operation == FieldWriteOp.Add)
                        ? AddClamped(
                            field: field,
                            x: before,
                            y: value
                        )
                        : value
                    );

                    Write(
                        cell: cell,
                        field: field,
                        value: requested
                    );
                    if (m_values[field][cell] != before) {
                        changed++;
                    }
                }
            }
        }

        return changed;
    }
    /// <summary>Restores every cell from a checkpoint whose shape and values match this lattice. Only a field whose
    /// values the checkpoint changes moves its <see cref="ValueRevision"/>, and a checkpoint equal to the lattice
    /// changes nothing at all, its pending deltas included.</summary>
    /// <param name="checkpoint">The checkpoint.</param>
    public void Restore(Checkpoint checkpoint) {
        ValidateCheckpoint(checkpoint: checkpoint);

        var changed = false;

        for (var field = 0; (field < FieldCount); field++) {
            var values = m_values[field];
            var raw = checkpoint.Raw[field];
            var fieldChanged = false;

            for (var cell = 0; (cell < CellCount); cell++) {
                var restored = FixedQ4816.FromRawBits(value: raw[cell]);

                if (values[cell] != restored) {
                    values[cell] = restored;
                    fieldChanged = true;
                }
            }
            if (fieldChanged) {
                m_valueRevisions[field]++;
                changed = true;
            }
        }
        if (!changed) {
            return;
        }
        ClearDeltas();
        m_fullResync = true;
        m_revision++;
    }
    /// <summary>Steps the reactions once when <paramref name="tick"/> falls on the cadence; a no-op otherwise. The
    /// host is invoked directly (no per-call delegate is allocated) so a lattice pays nothing beyond the cadence
    /// check on the ticks it does not react on.</summary>
    /// <param name="tick">The simulation tick.</param>
    /// <param name="bodyCount">The entity-table capacity; bodies are visited by index.</param>
    /// <param name="host">The body-position and state-row seam.</param>
    public void Step(ulong tick, int bodyCount, IFieldLatticeHost host) {
        if ((tick % ((ulong)m_stepEveryTicks)) != 0UL) {
            return;
        }

        ArgumentNullException.ThrowIfNull(argument: host);
        ProcessWork.Add(amount: 1, kind: Steps);

        for (var reactionIndex = 0; (reactionIndex < m_input.Reactions.Count); reactionIndex++) {
            var reaction = m_input.Reactions[reactionIndex];

            switch (reaction) {
                case FieldReactionInput.Diffuse diffuse:
                    StepDiffuse(
                        field: diffuse.Field,
                        rate: ClampRate(rate: Resolve(
                            host: host,
                            input: diffuse.Rate,
                            tick: tick
                        ))
                    );
                    break;
                case FieldReactionInput.Decay decay:
                    StepDecay(
                        field: decay.Field,
                        rate: ClampRate(rate: Resolve(
                            host: host,
                            input: decay.Rate,
                            tick: tick
                        ))
                    );
                    break;
                case FieldReactionInput.Transform transform:
                    StepTransform(
                        host: host,
                        reaction: transform,
                        tick: tick
                    );
                    break;
                case FieldReactionInput.Emit emit: {
                        ProcessWork.Add(amount: bodyCount, kind: BodyVisits);
                        // A body write moves field values, never a state row, so the amount holds for the whole pass.
                        var amount = Resolve(host: host, input: emit.Amount, tick: tick);

                        for (var body = 0; (body < bodyCount); body++) {
                            if (
                                (host.BodyPosition(body: body) is not { } position) ||
                                !TryBodyCellOf(cell: out var cell, position: in position) ||
                                (host.ReadTag(row: emit.Tag, body: body, tick: tick) == 0L)
                            ) {
                                continue;
                            }
                            Write(cell: cell, field: emit.Field, value: AddClamped(field: emit.Field, x: m_values[emit.Field][cell], y: amount));
                        }
                        break;
                    }
                case FieldReactionInput.Flow flow:
                    StepFlow(
                        reaction: flow,
                        rate: ClampRate(rate: Resolve(
                            host: host,
                            input: flow.Rate,
                            tick: tick
                        )),
                        host: host,
                        tick: tick
                    );
                    break;
                case FieldReactionInput.Expose expose: {
                        ProcessWork.Add(amount: bodyCount, kind: BodyVisits);
                        // The value reads a row's slot cell and the pass writes body-keyed cells, so it holds for the pass.
                        var expected = Resolve(host: host, input: expose.Value, tick: tick);

                        // A body outside this lattice is another region's to expose, or the host's to clear.
                        for (var body = 0; (body < bodyCount); body++) {
                            if ((host.BodyPosition(body: body) is not { } position) || !TryBodyCellOf(cell: out var cell, position: in position)) { continue; }
                            host.WriteTag(body: body, row: expose.Row, tick: tick, value: (expose.Comparison.Holds(expected: expected, value: m_values[expose.Field][cell]) ? 1L : 0L));
                        }
                        break;
                    }
            }
        }
    }
    /// <summary>Gets whether the next take owes every cell of every field rather than the cells written since the last
    /// one: after construction, a paint install, or a restore that changed a value.</summary>
    public bool OwesEveryCell => m_fullResync;
    /// <summary>Returns how many cells of a field were written since the last take.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <returns>The written cell count, each cell counted once however often it was written.</returns>
    public int ChangedCellCount(int field) => m_changedCounts[field];
    /// <summary>Copies the cells of one field written since the last take, in ascending cell order, with their current
    /// raw values. Reads a word of cells at a time, so the cost is the field's words plus its written cells.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <param name="cells">The destination of the cell indices, at least <see cref="ChangedCellCount"/> long.</param>
    /// <param name="raw">The destination of the cells' raw <see cref="FixedQ4816"/> bits, as long as
    /// <paramref name="cells"/>.</param>
    /// <returns>How many cells were copied, <see cref="ChangedCellCount"/>.</returns>
    public int CopyChangedCells(int field, Span<int> cells, Span<long> raw) {
        var values = m_values[field];
        var count = 0;

        foreach (var cell in BitWords.Members(words: m_changed[field])) {
            cells[count] = cell;
            raw[count++] = values[cell].Value;
        }
        return count;
    }
    /// <summary>Copies every cell's raw value of one field, in cell order.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <param name="raw">The destination, at least <see cref="CellCount"/> long.</param>
    public void CopyValues(int field, Span<long> raw) =>
        System.Runtime.InteropServices.MemoryMarshal.Cast<FixedQ4816, long>(span: m_values[field].AsSpan()).CopyTo(destination: raw);
    /// <summary>Ends a take that consumed the shared stream: forgets every written cell and the owed resync. A take
    /// made for one reader alone (a primer) reads the values and leaves both to the stream.</summary>
    public void SettleChanges() {
        ClearDeltas();
        m_fullResync = false;
    }
    /// <summary>Restores one contiguous run of a field's cells from raw values, as <see cref="Restore"/> does for the
    /// whole lattice: a written cell moves the field's <see cref="ValueRevision"/> and is owed to the next take, and a
    /// run equal to the cells it covers changes nothing.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <param name="start">The first cell of the run.</param>
    /// <param name="raw">The run's raw <see cref="FixedQ4816"/> bits, one a cell from <paramref name="start"/>.</param>
    /// <returns><see langword="true"/> when any cell changed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="field"/> is not a field ordinal, or the run reaches
    /// outside the lattice.</exception>
    public bool RestoreRun(int field, int start, ReadOnlySpan<long> raw) {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: (uint)field, other: (uint)FieldCount, paramName: nameof(field));
        if ((start < 0) || (raw.Length > (CellCount - start))) { throw new ArgumentOutOfRangeException(paramName: nameof(start)); }
        var values = System.Runtime.InteropServices.MemoryMarshal.Cast<FixedQ4816, long>(span: m_values[field].AsSpan(start: start, length: raw.Length));
        var changed = false;

        for (var index = 0; (index < raw.Length); index++) {
            if (values[index] == raw[index]) { continue; }
            values[index] = raw[index];
            NoteChanged(field: field, cell: (start + index));
            changed = true;
        }
        if (!changed) { return false; }
        m_valueRevisions[field]++;
        m_revision++;
        return true;
    }

    /// <summary>Resolves the cell a BODY couples to for the <see cref="FieldReactionInput.Emit"/>/
    /// <see cref="FieldReactionInput.Expose"/> reactions: the column under the body, with Y admitted up to the
    /// lattice's derived coupling ceiling (the volume's top plus the tallest surface any height-bearing field can
    /// raise) and clamped onto the top layer. A bare <see cref="TryCellOf"/> requires the position INSIDE the voxel
    /// volume, which no body standing ON a one-layer ground lattice ever is — its feet rest on the raised surface,
    /// above the half-unit slab — so body-coupled reactions would never fire on the documented ground-lattice
    /// shape.</summary>
    /// <param name="position">The body's world position.</param>
    /// <param name="cell">The cell index.</param>
    /// <returns><see langword="true"/> when the body stands over the lattice within the coupling ceiling.</returns>
    public bool TryBodyCellOf(in FixedVector3 position, out int cell) {
        cell = -1;

        var localX = (((Int128)position.X.Value) - m_origin.X.Value);
        var localY = (((Int128)position.Y.Value) - m_origin.Y.Value);
        var localZ = (((Int128)position.Z.Value) - m_origin.Z.Value);

        if (
            (localX < Int128.Zero) ||
            (localY < Int128.Zero) ||
            (localZ < Int128.Zero) ||
            (localY > m_bodyCouplingCeiling.Value)
        ) {
            return false;
        }

        var x = (localX / m_cellSize.Value);
        var z = (localZ / m_cellSize.Value);

        if (
            (x >= m_width) ||
            (z >= m_depth)
        ) {
            return false;
        }

        var y = (localY / m_cellSize.Value);

        if (y >= m_layers) {
            y = (m_layers - 1);
        }

        cell = CellIndex(
            x: ((int)x),
            y: ((int)y),
            z: ((int)z)
        );

        return true;
    }
    /// <summary>Resolves the cell a world position falls in, or <see langword="false"/> when it lies outside the
    /// lattice.</summary>
    /// <param name="position">The world position.</param>
    /// <param name="cell">The cell index.</param>
    /// <returns><see langword="true"/> when inside.</returns>
    public bool TryCellOf(in FixedVector3 position, out int cell) {
        cell = -1;

        var localX = (((Int128)position.X.Value) - m_origin.X.Value);
        var localY = (((Int128)position.Y.Value) - m_origin.Y.Value);
        var localZ = (((Int128)position.Z.Value) - m_origin.Z.Value);

        if (
            (localX < Int128.Zero) ||
            (localY < Int128.Zero) ||
            (localZ < Int128.Zero)
        ) {
            return false;
        }

        var x = (localX / m_cellSize.Value);
        var y = (localY / m_cellSize.Value);
        var z = (localZ / m_cellSize.Value);

        if (
            (x >= m_width) ||
            (y >= m_layers) ||
            (z >= m_depth)
        ) {
            return false;
        }

        cell = CellIndex(
            x: ((int)x),
            y: ((int)y),
            z: ((int)z)
        );

        return true;
    }
    /// <summary>Resolves a declared field's index by name.</summary>
    /// <param name="name">The field name.</param>
    /// <param name="field">The field index.</param>
    /// <returns><see langword="true"/> when <paramref name="name"/> names a declared field.</returns>
    public bool TryFieldIndex(string name, out int field) {
        field = Array.IndexOf(
            array: m_names,
            value: name
        );

        return (field >= 0);
    }
    /// <summary>Bilinearly samples a field column over X/Z cell centers at a fixed layer in pure Q48.16 fixed point.</summary>
    /// <param name="field">The declared field ordinal.</param>
    /// <param name="x">The world X coordinate.</param>
    /// <param name="z">The world Z coordinate.</param>
    /// <param name="value">The interpolated field scalar in Q48.16 units.</param>
    /// <param name="layer">The lattice layer ordinal (clamped to <c>[0, Layers - 1]</c>).</param>
    /// <returns><see langword="true"/> when <paramref name="field"/> is valid and <c>(x, z)</c> falls within the lattice footprint.</returns>
    public bool TrySampleBilinear(int field, FixedQ4816 x, FixedQ4816 z, out FixedQ4816 value, int layer = 0) {
        if (
            (((uint)field) >= ((uint)m_values.Length)) ||
            (m_width <= 0) ||
            (m_depth <= 0) ||
            (m_layers <= 0) ||
            (m_cellSize <= FixedQ4816.Zero)
        ) {
            value = FixedQ4816.Zero;
            return false;
        }

        var localX = (((Int128)x.Value) - m_origin.X.Value);
        var localZ = (((Int128)z.Value) - m_origin.Z.Value);
        var spanX = (((Int128)m_cellSize.Value) * m_width);
        var spanZ = (((Int128)m_cellSize.Value) * m_depth);

        if ((localX < Int128.Zero) || (localZ < Int128.Zero) || (localX > spanX) || (localZ > spanZ)) {
            value = FixedQ4816.Zero;
            return false;
        }

        var cellRaw = m_cellSize.Value;
        var uRaw = (((localX << FixedQ4816.FractionBitCount) / cellRaw) - 32768L);
        var vRaw = (((localZ << FixedQ4816.FractionBitCount) / cellRaw) - 32768L);
        var maxURaw = (((Int128)(m_width - 1)) << FixedQ4816.FractionBitCount);
        var maxVRaw = (((Int128)(m_depth - 1)) << FixedQ4816.FractionBitCount);
        var clampedURaw = ((long)Int128.Clamp(value: uRaw, min: Int128.Zero, max: maxURaw));
        var clampedVRaw = ((long)Int128.Clamp(value: vRaw, min: Int128.Zero, max: maxVRaw));
        var x0 = ((int)(clampedURaw >> FixedQ4816.FractionBitCount));
        var z0 = ((int)(clampedVRaw >> FixedQ4816.FractionBitCount));
        var x1 = Math.Min(val1: (m_width - 1), val2: (x0 + 1));
        var z1 = Math.Min(val1: (m_depth - 1), val2: (z0 + 1));
        var fx = FixedQ4816.FromRawBits(value: (clampedURaw - (((long)x0) << FixedQ4816.FractionBitCount)));
        var fz = FixedQ4816.FromRawBits(value: (clampedVRaw - (((long)z0) << FixedQ4816.FractionBitCount)));
        var clampedLayer = Math.Clamp(max: (m_layers - 1), min: 0, value: layer);
        var values = m_values[field];
        var c00 = values[CellIndex(x: x0, y: clampedLayer, z: z0)];
        var c10 = values[CellIndex(x: x1, y: clampedLayer, z: z0)];
        var c01 = values[CellIndex(x: x0, y: clampedLayer, z: z1)];
        var c11 = values[CellIndex(x: x1, y: clampedLayer, z: z1)];
        var row0 = (c00 + ((c10 - c00) * fx));
        var row1 = (c01 + ((c11 - c01) * fx));

        value = (row0 + ((row1 - row0) * fz));
        return true;
    }
    /// <summary>Bounds what <see cref="TrySampleBilinear(int, in FixedVector3, out FixedQ4816)"/> answers anywhere in a
    /// world box: the least and greatest value of every cell a bilinear sample in the box can weigh, since each sample is
    /// a convex combination of four of them, joined with zero where part of the box lies outside the footprint (a sample
    /// there answers zero).</summary>
    /// <param name="field">The declared field ordinal.</param>
    /// <param name="box">The world box.</param>
    /// <returns>An interval holding every sample in <paramref name="box"/>; the entire line for an empty box or an
    /// unknown field.</returns>
    public FixedInterval Bounds(int field, in FixedAabb box) {
        if ((((uint)field) >= ((uint)m_values.Length)) || box.IsEmpty || !HasCells) {
            return FixedInterval.Entire;
        }
        if (!TryCellRange(box: in box, outside: out var outside, range: out var range)) {
            return FixedInterval.FromPoint(value: FixedQ4816.Zero);
        }
        var values = m_values[field];
        var least = values[CellIndex(x: range.X0, y: range.Y0, z: range.Z0)];
        var most = least;

        for (var y = range.Y0; (y <= range.Y1); y++) {
            for (var z = range.Z0; (z <= range.Z1); z++) {
                for (var x = range.X0; (x <= range.X1); x++) {
                    var value = values[CellIndex(x: x, y: y, z: z)];

                    least = FixedQ4816.Min(x: least, y: value);
                    most = FixedQ4816.Max(x: most, y: value);
                }
            }
        }
        if (outside) {
            least = FixedQ4816.Min(x: least, y: FixedQ4816.Zero);
            most = FixedQ4816.Max(x: most, y: FixedQ4816.Zero);
        }
        return new FixedInterval(lower: least, upper: most);
    }
    /// <summary>Returns the cells a bilinear sample anywhere in a world box can weigh
    /// (<see cref="TrySampleBilinear(int, in FixedVector3, out FixedQ4816)"/>): every sample in the box reads only these
    /// cells, so two lattices of one layout whose values agree on them answer every such sample alike.</summary>
    /// <param name="box">The world box.</param>
    /// <param name="range">The cells, inclusive on every axis; meaningful only on success.</param>
    /// <param name="outside">Whether part of the box lies outside the footprint, where a sample answers zero.</param>
    /// <returns><see langword="false"/> when no sample in the box weighs a cell: the box is empty, misses the footprint,
    /// or the lattice holds no cell.</returns>
    public bool TryCellRange(in FixedAabb box, out FieldCellRange range, out bool outside) {
        range = default;
        outside = false;
        if (box.IsEmpty || !HasCells) {
            return false;
        }
        var cellRaw = m_cellSize.Value;
        var spanX = (((Int128)cellRaw) * m_width);
        var spanZ = (((Int128)cellRaw) * m_depth);
        var lowX = (((Int128)box.Minimum.X.Value) - m_origin.X.Value);
        var highX = (((Int128)box.Maximum.X.Value) - m_origin.X.Value);
        var lowZ = (((Int128)box.Minimum.Z.Value) - m_origin.Z.Value);
        var highZ = (((Int128)box.Maximum.Z.Value) - m_origin.Z.Value);
        outside = ((lowX < Int128.Zero) || (lowZ < Int128.Zero) || (highX > spanX) || (highZ > spanZ));

        if ((highX < Int128.Zero) || (highZ < Int128.Zero) || (lowX > spanX) || (lowZ > spanZ)) {
            return false;
        }
        // The cell a clamped coordinate's sample weighs first, as TrySampleBilinear computes it, and the one after it.
        int Cell(Int128 local, int count) {
            var inside = Int128.Clamp(value: local, min: Int128.Zero, max: (((Int128)cellRaw) * count));
            var u = Int128.Clamp(value: (((inside << FixedQ4816.FractionBitCount) / cellRaw) - 32768L), min: Int128.Zero, max: (((Int128)(count - 1)) << FixedQ4816.FractionBitCount));

            return (int)(u >> FixedQ4816.FractionBitCount);
        }
        int Layer(long y) {
            if ((m_layers <= 1) || (y <= m_origin.Y.Value)) { return 0; }
            return (int)Int128.Clamp(value: ((((Int128)y) - m_origin.Y.Value) / cellRaw), min: Int128.Zero, max: (m_layers - 1));
        }

        var x0 = Cell(local: lowX, count: m_width);
        var x1 = Math.Min(val1: (m_width - 1), val2: (Cell(local: highX, count: m_width) + 1));
        var z0 = Cell(local: lowZ, count: m_depth);
        var z1 = Math.Min(val1: (m_depth - 1), val2: (Cell(local: highZ, count: m_depth) + 1));
        var y0 = Layer(y: box.Minimum.Y.Value);
        var y1 = Layer(y: box.Maximum.Y.Value);

        range = new FieldCellRange(X0: x0, X1: x1, Y0: y0, Y1: y1, Z0: z0, Z1: z1);
        return true;
    }
    /// <summary>Returns one row of a field's values: the cells of one layer and depth index across the lattice's width,
    /// in x order, as <see cref="TryCellRange"/> numbers them.</summary>
    /// <param name="field">The declared field ordinal.</param>
    /// <param name="layer">The layer index.</param>
    /// <param name="z">The depth index.</param>
    /// <returns>The values, read-only and live: a later write shows through.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="field"/>, <paramref name="layer"/> or
    /// <paramref name="z"/> is outside the lattice.</exception>
    public ReadOnlySpan<FixedQ4816> Row(int field, int layer, int z) {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: (uint)field, other: (uint)m_values.Length, paramName: nameof(field));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: (uint)layer, other: (uint)m_layers, paramName: nameof(layer));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: (uint)z, other: (uint)m_depth, paramName: nameof(z));
        return m_values[field].AsSpan(start: CellIndex(x: 0, y: layer, z: z), length: m_width);
    }

    private bool HasCells => ((m_width > 0) && (m_depth > 0) && (m_layers > 0) && (m_cellSize > FixedQ4816.Zero));
    /// <summary>Bilinearly samples a field column in pure Q48.16 fixed point at <paramref name="worldPosition"/> (clamping Y onto declared layers).</summary>
    public bool TrySampleBilinear(int field, in FixedVector3 worldPosition, out FixedQ4816 value) {
        var layer = 0;

        if ((m_layers > 1) && (m_cellSize > FixedQ4816.Zero)) {
            var localY = (((Int128)worldPosition.Y.Value) - m_origin.Y.Value);

            if (localY > Int128.Zero) {
                layer = ((int)Math.Clamp(value: ((long)(localY / m_cellSize.Value)), min: 0L, max: ((long)(m_layers - 1))));
            }
        }
        return TrySampleBilinear(field: field, layer: layer, value: out value, x: worldPosition.X, z: worldPosition.Z);
    }
    /// <summary>Validates that a checkpoint has this lattice's shape and declared value ranges.</summary>
    /// <param name="checkpoint">The checkpoint.</param>
    public void ValidateCheckpoint(Checkpoint checkpoint) {
        ArgumentNullException.ThrowIfNull(argument: checkpoint);

        if (checkpoint.Raw.Count != FieldCount) {
            throw new InvalidOperationException(message: $"fields checkpoint carries {checkpoint.Raw.Count} fields; the lattice declares {FieldCount}.");
        }

        for (var field = 0; (field < FieldCount); field++) {
            if (checkpoint.Raw[field].Length != CellCount) {
                throw new InvalidOperationException(message: $"fields checkpoint field {field} carries {checkpoint.Raw[field].Length} cells; the lattice declares {CellCount}.");
            }

            for (var cell = 0; (cell < CellCount); cell++) {
                var value = FixedQ4816.FromRawBits(value: checkpoint.Raw[field][cell]);

                if (
                    (value < m_min[field]) ||
                    (value > m_max[field])
                ) {
                    throw new InvalidOperationException(message: $"fields checkpoint field {field} cell {cell} is outside the declared range.");
                }
            }
        }
    }
    /// <summary>Reads one cell.</summary>
    /// <param name="field">The field index.</param>
    /// <param name="cell">The cell index.</param>
    /// <returns>The value.</returns>
    public FixedQ4816 Value(int field, int cell) => m_values[field][cell];
    /// <summary>Gets a derived invalidation stamp for one field, not simulation truth — a caller compares it against
    /// a value it last observed rather than reading it as a value in its own right. Restore stamps it anew after
    /// installing the saved values.</summary>
    /// <param name="field">The field index.</param>
    public ulong ValueRevision(int field) => m_valueRevisions[field];
    /// <summary>Gets a derived invalidation stamp over the cells a body can read: every medium field, which
    /// <see cref="MediumSurface"/> floats a body against, and, when <paramref name="solids"/> holds, every solid field,
    /// which <see cref="ColumnHeight"/> raises into contact. A field neither reads (a store, a tag source) never moves
    /// it. It only increases, so equality with an earlier reading proves no such cell changed since.</summary>
    /// <param name="solids">Whether the caller's contact reads this lattice's solid columns.</param>
    /// <returns>The stamp; meaningful only compared with an earlier reading of the same lattice.</returns>
    public ulong BodyReadRevision(bool solids) {
        var revision = 0UL;

        for (var field = 0; (field < m_values.Length); field++) {
            if (m_isMedium[field] || (solids && IsSolidField(field: field))) { revision = unchecked((revision + m_valueRevisions[field])); }
        }
        return revision;
    }

    /// <summary>Gets the box outside which no body reads this lattice, in world units: the coupling volume
    /// <see cref="TryBodyCellOf"/> resolves a body in (so every position <see cref="MediumSurface"/> answers for), from
    /// the cell under the origin where a solid column's box starts up to the tallest surface a field can raise, grown on
    /// every side by the <see cref="FieldLatticeSolid.ReachCells"/> cells a solid's answer reads.</summary>
    public FixedAabb ReadBox => m_readBox;
}
