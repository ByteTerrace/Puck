using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;

using Puck.Assets;
using Puck.Maths;
using Puck.SignedDistance.Queries;

namespace Puck.World.Client;

/// <summary>A lattice of ground columns over the world's X–Z plane: the west and north edges of its first column, the
/// edge of one column and how many columns it spans east and south, and the heights a column is searched between, all
/// in metres. Column (c, r) stands at (<paramref name="MinX"/> + (c + ½)·<paramref name="Cell"/>,
/// <paramref name="MinZ"/> + (r + ½)·<paramref name="Cell"/>).</summary>
/// <param name="MinX">The west edge.</param>
/// <param name="MinZ">The north edge.</param>
/// <param name="Cell">The edge of one column, in metres, above zero.</param>
/// <param name="Width">The columns east, at least one.</param>
/// <param name="Height">The columns south, at least one.</param>
/// <param name="Top">The height a column's search starts from.</param>
/// <param name="Bottom">The height a column's search gives up at, below <paramref name="Top"/>.</param>
public readonly record struct WorldGroundGrid(float MinX, float MinZ, float Cell, int Width, int Height, float Top, float Bottom);
/// <summary>
/// The ground's height at every column of a lattice (<see cref="WorldGroundGrid"/>): the highest surface any of a set
/// of ground queries answers below the grid's top, or NaN where none answers. The one ground product a map, a minimap
/// and any other reader of the world from above share.
/// <para>It is derived in square tiles of <see cref="TileColumns"/> columns, nearest a focus point first when one is
/// given, so a reader that shows tiles as they land (the minimap) shows the ground round its body first. A tile proves
/// the air over its columns empty before probing any of them, with the field's box bounds
/// (<see cref="IFieldBounds.TryDistanceBounds"/>): slab by slab down from the height it was handed, then halving the
/// first slab that may hold a surface, then again over each quarter of the tile from the height the tile proved, down
/// to blocks of <see cref="LeafColumns"/> columns. Each column's probe then starts just above its own ground rather
/// than at the grid's top, and every probe of a tile reads the same few regions of the field's index.</para>
/// <para>A derived product, never the truth: when every query names its field (<see cref="SdfFieldEvaluator.FieldKey"/>)
/// the whole lattice is cached across processes under those keys and the grid, so a world whose solid field has not
/// changed reads its ground back at once. Every height is a pure function of the fields and the grid, whatever order the
/// tiles land in.</para>
/// </summary>
public sealed class WorldGroundHeights {
    /// <summary>The columns along a tile's side.</summary>
    public const int TileColumns = 32;
    /// <summary>The columns along the side of the smallest block a tile proves its own air over.</summary>
    public const int LeafColumns = 4;

    // Across processes the lattice is a derived product named by its fields' keys, the grid, and the code below.
    private static readonly Lazy<DerivedBytes?> Cache = new(valueFactory: static () => (OperatingSystem.IsBrowser() ? null : new DerivedBytes(
        name: "world-ground",
        roots: [(typeof(WorldGroundHeights).Assembly.GetName().Name!, typeof(WorldGroundHeights).FullName!, nameof(DeriveTile))]
    )));

    private readonly IWorldQuery[] m_ground;
    private readonly float[] m_heights;
    private readonly FixedQ4816[] m_x;
    private readonly FixedQ4816[] m_z;
    private readonly FixedQ4816 m_bottom;
    private readonly FixedQ4816 m_cell;
    private readonly int m_tilesX;

    private int m_tilesDone;
    private long m_boxBounds;

    private WorldGroundHeights(IWorldQuery[] ground, WorldGroundGrid grid) {
        Grid = grid;
        m_ground = ground;
        m_heights = new float[checked((grid.Width * grid.Height))];
        Array.Fill(array: m_heights, value: float.NaN);
        m_x = new FixedQ4816[grid.Width];
        m_z = new FixedQ4816[grid.Height];
        for (var column = 0; (column < grid.Width); column++) { m_x[column] = FixedQ4816.FromDouble(value: (grid.MinX + ((column + 0.5) * grid.Cell))); }
        for (var row = 0; (row < grid.Height); row++) { m_z[row] = FixedQ4816.FromDouble(value: (grid.MinZ + ((row + 0.5) * grid.Cell))); }
        m_bottom = FixedQ4816.FromDouble(value: grid.Bottom);
        m_cell = FixedQ4816.FromDouble(value: grid.Cell);
        m_tilesX = (((grid.Width + TileColumns) - 1) / TileColumns);
        TileCount = (m_tilesX * (((grid.Height + TileColumns) - 1) / TileColumns));
    }

    /// <summary>Gets the lattice the heights stand on.</summary>
    public WorldGroundGrid Grid { get; }
    /// <summary>Gets the heights, row by row from the north edge: NaN where no ground answers or its tile has not landed
    /// yet. A reader on another thread while tiles land reads whole tiles and NaN.</summary>
    public ReadOnlySpan<float> Heights => m_heights;
    /// <summary>Gets how many tiles the lattice is derived in.</summary>
    public int TileCount { get; }
    /// <summary>Gets how many tiles have landed.</summary>
    public int TilesDone => Volatile.Read(location: ref m_tilesDone);
    /// <summary>Gets a value indicating whether every tile has landed.</summary>
    public bool Complete => (TilesDone == TileCount);
    /// <summary>Gets a value indicating whether the lattice was read back from the derived cache rather than derived.</summary>
    public bool FromCache { get; private set; }
    /// <summary>Gets how many box bounds the derivation asked of the queries to prove air empty.</summary>
    public long BoxBounds => Interlocked.Read(location: ref m_boxBounds);

    /// <summary>Derives the ground's heights over a lattice, or reads them back from the derived cache.</summary>
    /// <param name="ground">The ground queries; a column's height is the highest any answers.</param>
    /// <param name="grid">The lattice.</param>
    /// <param name="workers">The most threads that derive tiles at once, at least one.</param>
    /// <param name="focus">The X–Z point whose tiles land first, or <see langword="null"/> for row order.</param>
    /// <param name="landed">Called after each tile lands, on the thread that derived it, with the heights so far.</param>
    /// <param name="cancel">Stops the derivation between tiles.</param>
    /// <returns>The complete heights.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The grid has no columns, a column edge that is not positive, or a top at or
    /// below its bottom.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workers"/> is below one.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was cancelled before the last tile
    /// landed.</exception>
    public static WorldGroundHeights Derive(IReadOnlyList<IWorldQuery> ground, WorldGroundGrid grid, int workers, Vector2? focus = null, Action<WorldGroundHeights>? landed = null, CancellationToken cancel = default) {
        ArgumentNullException.ThrowIfNull(argument: ground);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: workers, other: 1);
        if ((grid.Width < 1) || (grid.Height < 1) || !(grid.Cell > 0f) || !(grid.Top > grid.Bottom)) {
            throw new ArgumentException(message: "A ground lattice needs columns, a positive column edge and a top above its bottom.", paramName: nameof(grid));
        }

        // A field with no shape answers no ground, and no box over it can be proved empty.
        var heights = new WorldGroundHeights(grid: grid, ground: [.. ground.Where(predicate: static query => (query is not SdfFieldEvaluator { HasShape: false }))]);
        var inputs = InputsOf(grid: grid, ground: heights.m_ground);

        if ((inputs is not null) && (Cache.Value is { } cache) && cache.TryRead(bytes: out var bytes, inputs: inputs) && (bytes.Length == (heights.m_heights.Length * sizeof(float)))) {
            for (var index = 0; (index < heights.m_heights.Length); index++) { heights.m_heights[index] = BinaryPrimitives.ReadSingleLittleEndian(source: bytes.AsSpan(start: (index * sizeof(float)))); }
            heights.FromCache = true;
            heights.m_tilesDone = heights.TileCount;
            landed?.Invoke(obj: heights);

            return heights;
        }

        var started = Stopwatch.GetTimestamp();

        // One tile at a time from an ordered list, so the nearest tiles are the first taken.
        _ = Parallel.ForEach(
            body: tile => {
                heights.DeriveTile(tile: tile);
                _ = Interlocked.Increment(location: ref heights.m_tilesDone);
                landed?.Invoke(obj: heights);
            },
            parallelOptions: new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = workers },
            source: Partitioner.Create(source: heights.TileOrder(focus: focus), partitionerOptions: EnumerablePartitionerOptions.NoBuffering)
        );

        if ((inputs is not null) && (Cache.Value is { } store)) {
            store.Write(bytes: heights.Bytes(), derivedIn: Stopwatch.GetElapsedTime(startingTimestamp: started), inputs: inputs);
        }

        return heights;
    }
    /// <summary>Writes the complete heights into a player package's shipping cache, where a player built from the same
    /// code reads them before deriving (<see cref="DerivedBytes.TryRead"/>), so its first boot derives no ground.</summary>
    /// <param name="packageDirectory">The shipping cache: the <see cref="DerivedBytes.ShippingDirectoryName"/> directory
    /// beside the player's executable.</param>
    /// <returns><see langword="true"/> when written; <see langword="false"/> when a query names no field
    /// (<see cref="SdfFieldEvaluator.FieldKey"/>), so no key covers the heights, or the browser engine, which has no
    /// derived store.</returns>
    /// <exception cref="InvalidOperationException">A tile has not landed.</exception>
    /// <exception cref="IOException">The cache cannot be written.</exception>
    public bool Ship(string packageDirectory) {
        if (!Complete) {
            throw new InvalidOperationException(message: "Only complete ground heights ship.");
        }
        if ((InputsOf(ground: m_ground, grid: Grid) is not { } inputs) || (Cache.Value is not { } cache)) {
            return false;
        }

        cache.Ship(bytes: Bytes(), inputs: inputs, packageDirectory: packageDirectory);

        return true;
    }

    // The heights as the cache holds them: each float little-endian, row by row.
    private byte[] Bytes() {
        var bytes = new byte[(m_heights.Length * sizeof(float))];

        for (var index = 0; (index < m_heights.Length); index++) { BinaryPrimitives.WriteSingleLittleEndian(destination: bytes.AsSpan(start: (index * sizeof(float))), value: m_heights[index]); }

        return bytes;
    }
    // What names the lattice across processes: every query's field key and the grid, or null when a query names no
    // field, whose answers no key covers.
    private static string? InputsOf(IWorldQuery[] ground, WorldGroundGrid grid) {
        var keys = new string[ground.Length];

        for (var index = 0; (index < ground.Length); index++) {
            if (ground[index] is not SdfFieldEvaluator { FieldKey: { } key }) { return null; }
            keys[index] = key.ToString(format: "x32", provider: CultureInfo.InvariantCulture);
        }

        return string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"{string.Join(separator: ',', value: keys)};{grid.MinX:R},{grid.MinZ:R},{grid.Cell:R},{grid.Width},{grid.Height},{grid.Top:R},{grid.Bottom:R}");
    }
    // The tiles in the order they are derived: nearest the focus first (ties by index), or row order.
    private int[] TileOrder(Vector2? focus) {
        var order = Enumerable.Range(start: 0, count: TileCount).ToArray();

        if (focus is { } point) {
            var span = (TileColumns * Grid.Cell);
            var distances = order.Select(selector: tile => Vector2.DistanceSquared(
                value1: point,
                value2: new Vector2(x: (Grid.MinX + (((tile % m_tilesX) + 0.5f) * span)), y: (Grid.MinZ + (((tile / m_tilesX) + 0.5f) * span)))
            )).ToArray();

            Array.Sort(items: order, keys: distances);
        }

        return order;
    }
    // One tile: its own block, from the grid's top.
    private void DeriveTile(int tile) {
        var (column, row) = (((tile % m_tilesX) * TileColumns), ((tile / m_tilesX) * TileColumns));

        Block(
            above: FixedQ4816.FromDouble(value: Grid.Top),
            column0: column,
            column1: Math.Min(val1: (column + TileColumns), val2: Grid.Width),
            row0: row,
            row1: Math.Min(val1: (row + TileColumns), val2: Grid.Height)
        );
    }
    // A block of columns, [column0, column1) by [row0, row1): proves the air over it empty down to its ceiling, then
    // probes its columns from there, or hands the ceiling to each of its quarters to prove their own.
    private void Block(int column0, int column1, int row0, int row1, FixedQ4816 above) {
        var ceiling = Ceiling(above: above, column0: column0, column1: column1, row0: row0, row1: row1);

        if (ceiling <= m_bottom) { return; }

        var columnSplit = (((column1 - column0) > LeafColumns) ? ((column0 + column1) / 2) : column1);
        var rowSplit = (((row1 - row0) > LeafColumns) ? ((row0 + row1) / 2) : row1);

        if ((columnSplit == column1) && (rowSplit == row1)) {
            Probe(ceiling: ceiling, column0: column0, column1: column1, row0: row0, row1: row1);

            return;
        }

        Block(above: ceiling, column0: column0, column1: columnSplit, row0: row0, row1: rowSplit);
        if (columnSplit < column1) { Block(above: ceiling, column0: columnSplit, column1: column1, row0: row0, row1: rowSplit); }
        if (rowSplit < row1) { Block(above: ceiling, column0: column0, column1: columnSplit, row0: rowSplit, row1: row1); }
        if ((columnSplit < column1) && (rowSplit < row1)) { Block(above: ceiling, column0: columnSplit, column1: column1, row0: rowSplit, row1: row1); }
    }
    // The lowest height the air over a block's columns is proved empty down to, from a height already proved so: box
    // bounds over slabs as tall as the block is wide, down to the first slab that may hold a surface, then halving that
    // slab to within a column's edge. A query that cannot bound the box proves nothing, so the height stays where it was.
    private FixedQ4816 Ceiling(int column0, int column1, int row0, int row1, FixedQ4816 above) {
        var (x0, x1, z0, z1) = (m_x[column0], m_x[(column1 - 1)], m_z[row0], m_z[(row1 - 1)]);
        var slab = FixedQ4816.Max(x: FixedQ4816.Max(x: (x1 - x0), y: (z1 - z0)), y: m_cell);
        var high = above;

        while (high > m_bottom) {
            var low = FixedQ4816.Max(x: (high - slab), y: m_bottom);

            if (!Empty(high: high, low: low, x0: x0, x1: x1, z0: z0, z1: z1)) {
                while ((high - low) > m_cell) {
                    var middle = FixedQ4816.FromRawBits(value: (low.Value + ((high.Value - low.Value) / 2)));

                    if (Empty(high: high, low: middle, x0: x0, x1: x1, z0: z0, z1: z1)) { high = middle; } else { low = middle; }
                }

                return high;
            }
            high = low;
        }

        return high;
    }
    // Whether every query proves the box holds no solid: its field is positive at every point of it.
    private bool Empty(FixedQ4816 x0, FixedQ4816 x1, FixedQ4816 z0, FixedQ4816 z1, FixedQ4816 low, FixedQ4816 high) {
        var lower = FixedPosition.FromLocal(local: new FixedVector3(X: x0, Y: low, Z: z0));
        var upper = FixedPosition.FromLocal(local: new FixedVector3(X: x1, Y: high, Z: z1));

        _ = Interlocked.Increment(location: ref m_boxBounds);
        foreach (var query in m_ground) {
            if ((query is not IFieldBounds bounds) || !bounds.TryDistanceBounds(distance: out var distance, lower: lower, upper: upper) || (distance.Lower <= FixedQ4816.Zero)) {
                return false;
            }
        }

        return true;
    }
    // Each column of a block, probed down from the block's ceiling to the grid's bottom: the highest answer stands.
    private void Probe(int column0, int column1, int row0, int row1, FixedQ4816 ceiling) {
        var probeDown = (FixedQ4816.Zero - m_bottom);

        for (var row = row0; (row < row1); row++) {
            for (var column = column0; (column < column1); column++) {
                var origin = FixedPosition.FromLocal(local: new FixedVector3(X: m_x[column], Y: FixedQ4816.Zero, Z: m_z[row]));
                var best = float.NaN;

                foreach (var query in m_ground) {
                    if (query.TryGroundHeight(groundY: out var groundY, position: origin, probeDown: probeDown, probeUp: ceiling) && !(((float)groundY) <= best)) { best = ((float)groundY); }
                }
                m_heights[((row * Grid.Width) + column)] = best;
            }
        }
    }
}
