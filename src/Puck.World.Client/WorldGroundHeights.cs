using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;

using Puck.Abstractions;
using Puck.Abstractions.Compilation;
using Puck.Abstractions.Jobs;
using Puck.Assets;
using Puck.Maths;
using Puck.SignedDistance.Queries;

namespace Puck.World.Client;

/// <summary>A window of the world's ground lattice: the west and north edges of its first column, the edge of one column,
/// how many columns it spans east and south, and the heights a column is searched between, all in metres. The lattice is
/// the world's own, anchored at its origin: column (c, r) of the window stands at (<paramref name="MinX"/> + (c + ½)·
/// <paramref name="Cell"/>, <paramref name="MinZ"/> + (r + ½)·<paramref name="Cell"/>), and the edges are whole columns
/// from the origin (<see cref="Aligned"/>), so windows of one cell share the lattice's tiles.</summary>
/// <param name="MinX">The west edge, a whole number of columns from the origin.</param>
/// <param name="MinZ">The north edge, a whole number of columns from the origin.</param>
/// <param name="Cell">The edge of one column, in metres, above zero.</param>
/// <param name="Width">The columns east, at least one.</param>
/// <param name="Height">The columns south, at least one.</param>
/// <param name="Top">The height a column's search starts from.</param>
/// <param name="Bottom">The height a column's search gives up at, below <paramref name="Top"/>.</param>
public readonly record struct WorldGroundGrid(float MinX, float MinZ, float Cell, int Width, int Height, float Top, float Bottom) {
    /// <summary>Returns the window of the lattice of one cell that covers a rectangle: its edges moved out to whole columns
    /// from the origin.</summary>
    /// <param name="minX">The rectangle's west edge, in metres.</param>
    /// <param name="minZ">The rectangle's north edge.</param>
    /// <param name="maxX">The rectangle's east edge.</param>
    /// <param name="maxZ">The rectangle's south edge.</param>
    /// <param name="cell">The edge of one column, above zero.</param>
    /// <param name="top">The height a column's search starts from.</param>
    /// <param name="bottom">The height a column's search gives up at.</param>
    /// <returns>The window.</returns>
    public static WorldGroundGrid Aligned(double minX, double minZ, double maxX, double maxZ, float cell, float top, float bottom) {
        var (column0, row0) = (((long)Math.Floor(d: (minX / cell))), ((long)Math.Floor(d: (minZ / cell))));
        var (column1, row1) = (((long)Math.Ceiling(a: (maxX / cell))), ((long)Math.Ceiling(a: (maxZ / cell))));

        return new WorldGroundGrid(
            Bottom: bottom,
            Cell: cell,
            Height: ((int)Math.Max(val1: 1L, val2: (row1 - row0))),
            MinX: ((float)(column0 * ((double)cell))),
            MinZ: ((float)(row0 * ((double)cell))),
            Top: top,
            Width: ((int)Math.Max(val1: 1L, val2: (column1 - column0)))
        );
    }

    /// <summary>Gets the lattice index of the window's first column, counted from the origin.</summary>
    public long FirstColumn => ((long)Math.Round(a: (MinX / ((double)Cell))));
    /// <summary>Gets the lattice index of the window's first row.</summary>
    public long FirstRow => ((long)Math.Round(a: (MinZ / ((double)Cell))));
}
/// <summary>
/// The ground's height at every column of a window of the world's ground lattice (<see cref="WorldGroundGrid"/>): the
/// highest surface any of a set of ground queries answers below the window's top, or NaN where none answers. The one
/// ground product a map, a minimap and any other reader of the world from above share.
/// <para>The lattice is derived, cached and shipped in square tiles of <see cref="TileColumns"/> columns, anchored at the
/// world's origin, nearest a focus point first when one is given, so a reader that shows tiles as they land (the
/// minimap) shows the ground round its body first, and windows of one cell share their tiles. A tile proves the air over
/// its columns empty before probing any of them, with the field's box bounds (<see cref="IFieldBounds.TryDistanceBounds"/>):
/// slab by slab down from the top, then halving the first slab that may hold a surface, then again over each quarter of
/// the tile from the height the tile proved, down to blocks of <see cref="LeafColumns"/> columns. Each column's probe then
/// starts just above its own ground, and every probe of a tile reads the same few regions of the field's index.</para>
/// <para>A derived product, never the truth. Each tile is derived from, and named by, the part of the field that can hold
/// a surface in its columns (<see cref="SdfFieldEvaluator.TryRestrictOver"/>): the instances whose solid reaches its
/// column box, evaluated alone. So a tile's heights are a function of its key (that part, its place, the column edge and
/// the search's heights) and of the deriving code, whatever order the tiles land in. An edit re-derives only the tiles
/// whose part it changed, a responding solid's move only the tiles round it, and a world whose field has not changed
/// reads every tile back: from the process's own tiles, from a player's prewarmed package (<see cref="Ship"/>), or from
/// the local derived cache. A tile whose part reads a sampled field, or of a query that keeps no parts, has no key; it is
/// derived from the whole query every time.</para>
/// </summary>
public sealed class WorldGroundHeights {
    /// <summary>The columns along a tile's side.</summary>
    public const int TileColumns = 32;
    /// <summary>The columns along the side of the smallest block a tile proves its own air over.</summary>
    public const int LeafColumns = 2;

    private const int TileArea = (TileColumns * TileColumns);
    private const uint TileKeyKind = 0x47544B59u;

    // The tiles this process derived or read, by key, so a field rebuilt for an edit or a responding solid finds every
    // tile it left alone without a read; dropped whole past its bound, as the field's own region index is.
    private static readonly CodeDerivedMemo<UInt128, float[]> Memo = new(bound: 8192);
    // Across processes a tile is a derived product named by its key and the code that derives it, in a store of its own: a
    // world of a few hundred metres is a few hundred tiles, which would crowd every other product out of the shared store.
    // The code is this type's tile derivation and the field evaluation it calls through interfaces (the evaluator, its
    // march and the projection its parts are built from), which a closure from DeriveTile alone would not reach.
    private static readonly Lazy<DerivedBytes?> Cache = new(valueFactory: static () => (OperatingSystem.IsBrowser() ? null : new DerivedBytes(
        bound: new CacheBound(MaxBytes: (512L << 20), MaxEntries: 131072),
        name: "world-ground",
        roots: [
            (typeof(WorldGroundHeights).Assembly.GetName().Name!, typeof(WorldGroundHeights).FullName!, nameof(DeriveTile)),
            (typeof(SdfFieldEvaluator).Assembly.GetName().Name!, typeof(SdfFieldEvaluator).FullName!, null),
            (typeof(SdfFieldEvaluator).Assembly.GetName().Name!, "Puck.SignedDistance.Queries.SdfFieldMarch", null),
            (typeof(SdfFieldEvaluator).Assembly.GetName().Name!, typeof(Puck.SignedDistance.SdfFieldProjection).FullName!, null),
        ]
    )));

    private readonly IWorldQuery[] m_ground;
    private readonly float[] m_heights;
    private readonly FixedQ4816 m_top;
    private readonly FixedQ4816 m_bottom;
    private readonly FixedQ4816 m_cell;
    // The clearance a column's march accepts as its surface: a sixty-fourth of a column, a millimetre at the finest, a
    // small share of what one column of the map shows.
    private readonly FixedQ4816 m_precision;
    private readonly long m_tileColumn0;
    private readonly long m_tileRow0;
    private readonly int m_tilesX;
    private readonly UInt128?[] m_keys;
    private readonly float[]?[] m_tiles;

    private int m_tilesDone;
    private int m_tilesRead;
    private long m_boxBounds;
    private long m_probes;
    private long m_samples;
    // The tiles in the order they land (TileOrder), the next a batch takes, and the batch's partitions: one tile each,
    // from the batch's first in that order.
    private int[] m_order = [];
    private int m_taken;
    private TileBatch? m_batch;

    private WorldGroundHeights(IWorldQuery[] ground, WorldGroundGrid grid) {
        Grid = grid;
        m_ground = ground;
        m_heights = new float[checked((grid.Width * grid.Height))];
        Array.Fill(array: m_heights, value: float.NaN);
        m_top = FixedQ4816.FromDouble(value: grid.Top);
        m_bottom = FixedQ4816.FromDouble(value: grid.Bottom);
        m_cell = FixedQ4816.FromDouble(value: grid.Cell);
        m_precision = FixedQ4816.FromDouble(value: Math.Max(val1: 0.001, val2: (grid.Cell / 64.0)));
        m_tileColumn0 = FloorDivide(value: grid.FirstColumn);
        m_tileRow0 = FloorDivide(value: grid.FirstRow);
        m_tilesX = ((int)((FloorDivide(value: ((grid.FirstColumn + grid.Width) - 1)) - m_tileColumn0) + 1));
        TileCount = (m_tilesX * ((int)((FloorDivide(value: ((grid.FirstRow + grid.Height) - 1)) - m_tileRow0) + 1)));
        m_keys = new UInt128?[TileCount];
        m_tiles = new float[TileCount][];
    }

    /// <summary>Gets the window the heights stand on.</summary>
    public WorldGroundGrid Grid { get; }
    /// <summary>Gets the heights, row by row from the north edge: NaN where no ground answers or its tile has not landed
    /// yet. A reader on another thread while tiles land reads whole tiles and NaN.</summary>
    public ReadOnlySpan<float> Heights => m_heights;
    /// <summary>Gets how many tiles of the lattice the window touches.</summary>
    public int TileCount { get; }
    /// <summary>Gets how many tiles have landed.</summary>
    public int TilesDone => Volatile.Read(location: ref m_tilesDone);
    /// <summary>Gets how many landed tiles were read back (from this process's tiles, a prewarmed package or the derived
    /// cache) rather than derived.</summary>
    public int TilesRead => Volatile.Read(location: ref m_tilesRead);
    /// <summary>Gets a value indicating whether every tile has landed.</summary>
    public bool Complete => (TilesDone == TileCount);
    /// <summary>Gets a value indicating whether every tile was read back rather than derived.</summary>
    public bool FromCache => (TilesRead == TileCount);
    /// <summary>Gets how many box bounds the derivation asked of the queries to prove air empty.</summary>
    public long BoxBounds => Interlocked.Read(location: ref m_boxBounds);
    /// <summary>Gets how many column probes the derivation made, one a column a query.</summary>
    public long Probes => Interlocked.Read(location: ref m_probes);
    /// <summary>Gets how many field samples those probes took, not counting a column handed to a query's own ground
    /// probe.</summary>
    public long Samples => Interlocked.Read(location: ref m_samples);

    /// <summary>Derives the ground's heights over a window on the calling thread and its helpers, reading back every tile
    /// whose part of the field is one this process, a prewarmed package or the derived cache already holds: a tool's door,
    /// or a job's that derives a whole window in one go.</summary>
    /// <param name="ground">The ground queries; a column's height is the highest any answers.</param>
    /// <param name="grid">The window.</param>
    /// <param name="workers">The most threads that derive tiles at once off the job pool, at least one; on a pool's worker
    /// the pool's cap decides.</param>
    /// <param name="focus">The X–Z point whose tiles land first, or <see langword="null"/> for row order.</param>
    /// <param name="landed">Called after each tile lands, on the thread that landed it, with the heights so far.</param>
    /// <param name="cancel">Stops the derivation between tiles.</param>
    /// <returns>The complete heights.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The window has no columns, a column edge that is not positive, edges that are
    /// not whole columns from the origin, or a top at or below its bottom.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workers"/> is below one.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was cancelled before the last tile
    /// landed.</exception>
    public static WorldGroundHeights Derive(IReadOnlyList<IWorldQuery> ground, WorldGroundGrid grid, int workers, Vector2? focus = null, Action<WorldGroundHeights>? landed = null, CancellationToken cancel = default) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: workers, other: 1);

        var heights = Start(focus: focus, grid: grid, ground: ground);
        var order = heights.m_order;

        // One tile a partition, the partitions taken in landing order, so the nearest tiles are the first taken: on the
        // job pool whose worker asks, at that work's class, or across the runtime's pool for a tool's thread (PoolFork).
        PoolFork.Run(body: new DelegatedPartitions(body: partition => {
            if (cancel.IsCancellationRequested) { return; }
            heights.LandOne(tile: order[partition]);
            landed?.Invoke(obj: heights);
        }), helpers: (workers - 1), partitions: order.Length);
        if (!heights.Complete) { cancel.ThrowIfCancellationRequested(); }

        return heights;
    }
    /// <summary>Starts the ground's heights over a window, landing no tile yet: a reader lands them a batch at a time in
    /// landing order (<see cref="TakeTiles"/>), as a background job does.</summary>
    /// <param name="ground">The ground queries; a column's height is the highest any answers.</param>
    /// <param name="grid">The window.</param>
    /// <param name="focus">The X–Z point whose tiles land first, or <see langword="null"/> for row order.</param>
    /// <returns>The heights, every column NaN.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The window has no columns, a column edge that is not positive, edges that are
    /// not whole columns from the origin, or a top at or below its bottom.</exception>
    public static WorldGroundHeights Start(IReadOnlyList<IWorldQuery> ground, WorldGroundGrid grid, Vector2? focus = null) {
        ArgumentNullException.ThrowIfNull(argument: ground);
        if ((grid.Width < 1) || (grid.Height < 1) || !(grid.Cell > 0f) || !(grid.Top > grid.Bottom) ||
            (MathF.Abs(x: (grid.MinX - ((float)(grid.FirstColumn * ((double)grid.Cell))))) > (grid.Cell * 1e-3f)) ||
            (MathF.Abs(x: (grid.MinZ - ((float)(grid.FirstRow * ((double)grid.Cell))))) > (grid.Cell * 1e-3f))) {
            throw new ArgumentException(message: "A ground window needs columns, a positive column edge, edges that are whole columns from the origin and a top above its bottom.", paramName: nameof(grid));
        }

        // A field with no shape answers no ground, and no box over it can be proved empty.
        var heights = new WorldGroundHeights(grid: grid, ground: [.. ground.Where(predicate: static query => (query is not SdfFieldEvaluator { HasShape: false }))]);

        heights.m_order = heights.TileOrder(focus: focus);
        return heights;
    }
    /// <summary>Takes the next tiles in landing order, nearest the focus first, and answers the partitions that land them,
    /// one tile a partition: a fork's work (<see cref="IJobPartitions"/>), run by one reader at a time before it takes the
    /// next batch.</summary>
    /// <param name="count">The most tiles to take.</param>
    /// <param name="partitions">The tiles taken, the fork's partition count; zero once every tile has been taken.</param>
    /// <returns>The partitions.</returns>
    public IJobPartitions TakeTiles(int count, out int partitions) {
        var batch = (m_batch ??= new TileBatch(heights: this));

        partitions = Math.Clamp(value: (m_order.Length - m_taken), min: 0, max: Math.Max(val1: 0, val2: count));
        batch.First = m_taken;
        m_taken += partitions;
        return batch;
    }
    /// <summary>Writes every keyed tile into a player package's shipping cache, where a player built from the same code
    /// reads it before deriving (<see cref="DerivedBytes.TryRead"/>), so its first boot derives no ground.</summary>
    /// <param name="packageDirectory">The shipping cache: the <see cref="DerivedBytes.ShippingDirectoryName"/> directory
    /// beside the player's executable.</param>
    /// <returns>How many tiles were written; a tile whose part of the field reads a sampled field has no key and is not,
    /// nor is any on the browser engine, which has no derived store.</returns>
    /// <exception cref="InvalidOperationException">A tile has not landed.</exception>
    /// <exception cref="IOException">The cache cannot be written.</exception>
    public int Ship(string packageDirectory) {
        if (!Complete) {
            throw new InvalidOperationException(message: "Only complete ground heights ship.");
        }
        if (Cache.Value is not { } cache) {
            return 0;
        }

        var shipped = 0;

        for (var tile = 0; (tile < TileCount); tile++) {
            if ((m_keys[tile] is { } key) && (m_tiles[tile] is { } values)) {
                cache.Ship(bytes: BytesOf(values: values), inputs: InputsOf(key: key), packageDirectory: packageDirectory);
                shipped++;
            }
        }

        return shipped;
    }

    // The tile a lattice column or row index lies in.
    private static long FloorDivide(long value) => ((value >= 0L) ? (value / TileColumns) : (((value + 1L) / TileColumns) - 1L));
    // A lattice column's or row's centre, in fixed point.
    private FixedQ4816 CentreOf(long index) => FixedQ4816.FromDouble(value: ((index + 0.5) * Grid.Cell));
    private static string InputsOf(UInt128 key) => key.ToString(format: "x32", provider: CultureInfo.InvariantCulture);
    private static byte[] BytesOf(float[] values) {
        var bytes = new byte[(values.Length * sizeof(float))];

        for (var index = 0; (index < values.Length); index++) { BinaryPrimitives.WriteSingleLittleEndian(destination: bytes.AsSpan(start: (index * sizeof(float))), value: values[index]); }

        return bytes;
    }
    // The tiles in the order they land: nearest the focus first (ties by index), or row order.
    private int[] TileOrder(Vector2? focus) {
        var order = Enumerable.Range(start: 0, count: TileCount).ToArray();

        if (focus is { } point) {
            var span = (TileColumns * ((double)Grid.Cell));
            var distances = order.Select(selector: tile => Vector2.DistanceSquared(
                value1: point,
                value2: new Vector2(x: ((float)(((m_tileColumn0 + (tile % m_tilesX)) + 0.5) * span)), y: ((float)(((m_tileRow0 + (tile / m_tilesX)) + 0.5) * span)))
            )).ToArray();

            Array.Sort(items: order, keys: distances);
        }

        return order;
    }
    // Lands one tile and counts it landed.
    private void LandOne(int tile) {
        Land(tile: tile);
        _ = Interlocked.Increment(location: ref m_tilesDone);
    }
    // One batch of tiles a reader took (TakeTiles): partition p lands the batch's p-th tile in landing order. Each tile
    // writes only its own columns, so the batch lands the same heights however its partitions run.
    private sealed class TileBatch(WorldGroundHeights heights) : IJobPartitions {
        public int First;

        public void Run(int partition) => heights.LandOne(tile: heights.m_order[(First + partition)]);
    }
    // Lands one tile: read back when its key is held, derived otherwise, then copied into the window.
    private void Land(int tile) {
        var (tileColumn, tileRow) = ((m_tileColumn0 + (tile % m_tilesX)), (m_tileRow0 + (tile / m_tilesX)));
        var key = KeyOf(ground: out var ground, tileColumn: tileColumn, tileRow: tileRow);
        float[]? values = null;

        if (key is { } held) {
            if (Memo.TryGetValue(key: held, value: out values) || TryRead(key: held, values: out values)) {
                _ = Interlocked.Increment(location: ref m_tilesRead);
            }
        }
        if (values is null) {
            var started = Stopwatch.GetTimestamp();

            values = DeriveTile(ground: ground, tileColumn: tileColumn, tileRow: tileRow);
            if ((key is { } derived) && (Cache.Value is { } cache)) {
                cache.Write(bytes: BytesOf(values: values), derivedIn: Stopwatch.GetElapsedTime(startingTimestamp: started), inputs: InputsOf(key: derived));
            }
        }
        if (key is { } kept) { Memo.Set(key: kept, value: values); }

        m_keys[tile] = key;
        m_tiles[tile] = values;

        // The tile's columns that lie in the window.
        var (columnOffset, rowOffset) = (((tileColumn * TileColumns) - Grid.FirstColumn), ((tileRow * TileColumns) - Grid.FirstRow));

        for (var row = 0; (row < TileColumns); row++) {
            var windowRow = (rowOffset + row);

            if ((windowRow < 0) || (windowRow >= Grid.Height)) { continue; }
            for (var column = 0; (column < TileColumns); column++) {
                var windowColumn = (columnOffset + column);

                if ((windowColumn >= 0) && (windowColumn < Grid.Width)) {
                    m_heights[((windowRow * Grid.Width) + windowColumn)] = values[((row * TileColumns) + column)];
                }
            }
        }
    }
    private static bool TryRead(UInt128 key, out float[]? values) {
        if ((Cache.Value is not { } cache) || !cache.TryRead(bytes: out var bytes, inputs: InputsOf(key: key)) || (bytes.Length != (TileArea * sizeof(float)))) {
            values = null;

            return false;
        }

        values = new float[TileArea];
        for (var index = 0; (index < TileArea); index++) { values[index] = BinaryPrimitives.ReadSingleLittleEndian(source: bytes.AsSpan(start: (index * sizeof(float)))); }

        return true;
    }
    // A tile's key and the queries it is derived from: each query's part that can hold a surface in the tile's column box
    // (its columns' centres, from the window's bottom to its top), with the tile's place, the column edge and the search's
    // heights. Null, with every query whole, when a query keeps no parts or its part names no key.
    private UInt128? KeyOf(long tileColumn, long tileRow, out IWorldQuery[] ground) {
        var lower = FixedPosition.FromLocal(local: new FixedVector3(X: CentreOf(index: (tileColumn * TileColumns)), Y: m_bottom, Z: CentreOf(index: (tileRow * TileColumns))));
        var upper = FixedPosition.FromLocal(local: new FixedVector3(X: CentreOf(index: (((tileColumn + 1) * TileColumns) - 1)), Y: m_top, Z: CentreOf(index: (((tileRow + 1) * TileColumns) - 1))));
        Span<UInt128> parts = stackalloc UInt128[m_ground.Length];
        var restricted = new List<IWorldQuery>(capacity: m_ground.Length);

        for (var index = 0; (index < m_ground.Length); index++) {
            if ((m_ground[index] is not SdfFieldEvaluator evaluator) || !evaluator.TryRestrictOver(key: out parts[index], lower: lower, part: out var part, upper: upper)) {
                ground = m_ground;

                return null;
            }
            if (part is not null) { restricted.Add(item: part); }
        }
        ground = [.. restricted];

        Span<uint> words = [
            unchecked((uint)tileColumn), unchecked((uint)(tileColumn >> 32)), unchecked((uint)tileRow), unchecked((uint)(tileRow >> 32)),
            BitConverter.SingleToUInt32Bits(value: Grid.Cell), BitConverter.SingleToUInt32Bits(value: Grid.Top), BitConverter.SingleToUInt32Bits(value: Grid.Bottom), TileColumns, LeafColumns,
        ];

        return StructuralKey.Of(immediate: 0u, kind: TileKeyKind, operands: parts, type: 0u, words: words);
    }
    // Derives one tile of the lattice from its queries: its own block, from the window's top. A tile no query's part
    // reaches has no ground.
    private float[] DeriveTile(long tileColumn, long tileRow, IWorldQuery[] ground) {
        var work = new TileWork(Ground: ground, Values: new float[TileArea], X: new FixedQ4816[TileColumns], Z: new FixedQ4816[TileColumns]);

        Array.Fill(array: work.Values, value: float.NaN);
        if (ground.Length == 0) { return work.Values; }
        for (var index = 0; (index < TileColumns); index++) {
            work.X[index] = CentreOf(index: ((tileColumn * TileColumns) + index));
            work.Z[index] = CentreOf(index: ((tileRow * TileColumns) + index));
        }
        Block(above: m_top, column0: 0, column1: TileColumns, row0: 0, row1: TileColumns, work: work);

        return work.Values;
    }
    // A block of a tile's columns, [column0, column1) by [row0, row1): proves the air over it empty down to its ceiling,
    // then probes its columns from there, or hands the ceiling to each of its quarters to prove their own.
    private void Block(TileWork work, int column0, int column1, int row0, int row1, FixedQ4816 above) {
        var ceiling = Ceiling(above: above, column0: column0, column1: column1, row0: row0, row1: row1, work: work);

        if (ceiling <= m_bottom) { return; }

        var columnSplit = (((column1 - column0) > LeafColumns) ? ((column0 + column1) / 2) : column1);
        var rowSplit = (((row1 - row0) > LeafColumns) ? ((row0 + row1) / 2) : row1);

        if ((columnSplit == column1) && (rowSplit == row1)) {
            Probe(ceiling: ceiling, column0: column0, column1: column1, row0: row0, row1: row1, work: work);

            return;
        }

        Block(above: ceiling, column0: column0, column1: columnSplit, row0: row0, row1: rowSplit, work: work);
        if (columnSplit < column1) { Block(above: ceiling, column0: columnSplit, column1: column1, row0: row0, row1: rowSplit, work: work); }
        if (rowSplit < row1) { Block(above: ceiling, column0: column0, column1: columnSplit, row0: rowSplit, row1: row1, work: work); }
        if ((columnSplit < column1) && (rowSplit < row1)) { Block(above: ceiling, column0: columnSplit, column1: column1, row0: rowSplit, row1: row1, work: work); }
    }
    // The lowest height the air over a block's columns is proved empty down to, from a height already proved so: box
    // bounds over slabs as tall as the block is wide, down to the first slab that may hold a surface, then halving that
    // slab to within a column's edge. A query that cannot bound the box proves nothing, so the height stays where it was.
    private FixedQ4816 Ceiling(TileWork work, int column0, int column1, int row0, int row1, FixedQ4816 above) {
        var (x0, x1, z0, z1) = (work.X[column0], work.X[(column1 - 1)], work.Z[row0], work.Z[(row1 - 1)]);
        var slab = FixedQ4816.Max(x: FixedQ4816.Max(x: (x1 - x0), y: (z1 - z0)), y: m_cell);
        var high = above;

        while (high > m_bottom) {
            var low = FixedQ4816.Max(x: (high - slab), y: m_bottom);

            if (!Empty(ground: work.Ground, high: high, low: low, x0: x0, x1: x1, z0: z0, z1: z1)) {
                while ((high - low) > m_cell) {
                    var middle = FixedQ4816.FromRawBits(value: (low.Value + ((high.Value - low.Value) / 2)));

                    if (Empty(ground: work.Ground, high: high, low: middle, x0: x0, x1: x1, z0: z0, z1: z1)) { high = middle; } else { low = middle; }
                }

                return high;
            }
            high = low;
        }

        return high;
    }
    // Whether every query proves the box holds no solid: its field is positive at every point of it.
    private bool Empty(IWorldQuery[] ground, FixedQ4816 x0, FixedQ4816 x1, FixedQ4816 z0, FixedQ4816 z1, FixedQ4816 low, FixedQ4816 high) {
        var lower = FixedPosition.FromLocal(local: new FixedVector3(X: x0, Y: low, Z: z0));
        var upper = FixedPosition.FromLocal(local: new FixedVector3(X: x1, Y: high, Z: z1));

        _ = Interlocked.Increment(location: ref m_boxBounds);
        foreach (var query in ground) {
            if ((query is not IFieldBounds bounds) || !bounds.TryDistanceBounds(distance: out var distance, lower: lower, upper: upper) || (distance.Lower <= FixedQ4816.Zero)) {
                return false;
            }
        }

        return true;
    }
    // Each column of a block, probed down from the block's ceiling to the window's bottom: the highest answer stands.
    private void Probe(TileWork work, int column0, int column1, int row0, int row1, FixedQ4816 ceiling) {
        for (var row = row0; (row < row1); row++) {
            for (var column = column0; (column < column1); column++) {
                var best = float.NaN;

                foreach (var query in work.Ground) {
                    if (TryColumn(ceiling: ceiling, ground: out var groundY, query: query, x: work.X[column], z: work.Z[row]) && !(((float)groundY) <= best)) { best = ((float)groundY); }
                }
                work.Values[((row * TileColumns) + column)] = best;
            }
        }
        _ = Interlocked.Add(location1: ref m_probes, value: ((long)(((column1 - column0) * (row1 - row0)) * work.Ground.Length)));
    }

    // The precision a column's surface is found to, as the field's own ground probe finds it.
    private FixedQ4816 Precision => m_precision;

    // The sphere steps a column takes before it hands what is left to the query's own probe.
    private const int ColumnSteps = 48;

    // The widest a column stretches a step: twice a sphere step, the most two overlapping spheres can cover.
    private static readonly FixedQ4816 MostRelaxation = FixedQ4816.FromDouble(value: 1.9);

    // The highest surface one query has in a column, below a height the air is proved empty from, by over-relaxed sphere
    // steps (Keinert, Schäfer, Korndörfer, Ganse and Stamminger, "Enhanced Sphere Tracing", 2014). A sphere step goes
    // down by the field's proved clearance, but beside a slope that clearance is a share of the gap below (its cosine),
    // so plain steps close the gap by that share each step. Each step here is stretched by the factor that keeps the
    // sphere it lands in overlapping the sphere it left, estimated from how fast the field fell between the last two
    // samples: two overlapping spheres prove the air between them empty, as a plain step's one sphere does. A landing
    // whose sphere does not overlap is taken back and stepped plainly, so every height above the answer is proved empty
    // and the answer is the highest surface, to the precision a plain march accepts. A query that is no field evaluator,
    // or a column the steps do not settle, is probed by the query's own ground probe from the last proved height.
    private bool TryColumn(IWorldQuery query, FixedQ4816 x, FixedQ4816 z, FixedQ4816 ceiling, out FixedQ4816 ground) {
        var y = ceiling;

        if ((query is IFieldEvaluator field) && (query is IFieldBounds bounds) && (bounds.StepScale > FixedQ4816.Zero)) {
            var scale = bounds.StepScale;
            var samples = 1L;

            try {
                if (!field.TryDistance(distance: out var distance, material: out _, position: FixedPosition.FromLocal(local: new FixedVector3(X: x, Y: y, Z: z)))) {
                    return Handed(ground: out ground, query: query, x: x, y: y, z: z);
                }

                var relaxation = FixedQ4816.One;

                for (var step = 0; ((step < ColumnSteps) && (y > m_bottom)); step++) {
                    if (distance <= Precision) {
                        ground = y;

                        return true;
                    }

                    var clearance = FixedQ4816.Max(x: (distance * scale), y: FixedQ4816.Epsilon);
                    var stride = FixedQ4816.Max(x: (clearance * relaxation), y: FixedQ4816.Epsilon);
                    // No step leaves the window's bottom: the column's part was chosen for its box, which ends there.
                    var next = FixedQ4816.Max(x: (y - stride), y: m_bottom);

                    samples++;
                    if (!field.TryDistance(distance: out var nextDistance, material: out _, position: FixedPosition.FromLocal(local: new FixedVector3(X: x, Y: next, Z: z)))) { break; }
                    // The landing's sphere and the last one leave air between them unproved: step plainly instead.
                    if ((relaxation > FixedQ4816.One) && ((clearance + (nextDistance * scale)) < stride)) {
                        next = FixedQ4816.Max(x: (y - clearance), y: m_bottom);
                        samples++;
                        if (!field.TryDistance(distance: out nextDistance, material: out _, position: FixedPosition.FromLocal(local: new FixedVector3(X: x, Y: next, Z: z)))) { break; }
                    }

                    // The field's fall a metre down the column between the two samples, c: the stretch whose landing still
                    // overlaps is 2 / (1 + c), short of twice a step.
                    var fall = (distance - nextDistance);

                    relaxation = (((fall > FixedQ4816.Zero) && ((y - next) > FixedQ4816.Zero))
                        ? FixedQ4816.Clamp(maximum: MostRelaxation, minimum: FixedQ4816.One, value: ((FixedQ4816.One + FixedQ4816.One) / (FixedQ4816.One + (fall / (y - next)))))
                        : FixedQ4816.One);
                    (y, distance) = (next, nextDistance);
                }
            } finally {
                _ = Interlocked.Add(location1: ref m_samples, value: samples);
            }
        }

        return Handed(ground: out ground, query: query, x: x, y: y, z: z);
    }
    // A column handed to the query's own ground probe, from a height its air is proved empty above.
    private bool Handed(IWorldQuery query, FixedQ4816 x, FixedQ4816 y, FixedQ4816 z, out FixedQ4816 ground) =>
        query.TryGroundHeight(groundY: out ground, position: FixedPosition.FromLocal(local: new FixedVector3(X: x, Y: FixedQ4816.Zero, Z: z)), probeDown: (FixedQ4816.Zero - m_bottom), probeUp: y);

    // One tile's columns as it is derived: their centres and their heights.
    private sealed record TileWork(IWorldQuery[] Ground, float[] Values, FixedQ4816[] X, FixedQ4816[] Z);
}
