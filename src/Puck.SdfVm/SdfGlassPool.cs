using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// The glass pool's capacity for one view: the slots of every storage the pool holds a tile's run in
/// (<see cref="SdfWorldPackage.WithGlass"/>, counted by <see cref="ShaderPipelineCountBasis.GlassTiles"/>), one a tile of the
/// render grid the view's glass writes in. Each prepared render decides the parts of the image the frame's glass draws can
/// cover (<see cref="SdfWorldTables.GlassBounds"/>), and the bound is the union of those parts' tiles at the grid the view
/// last recorded at, which every tile the raster can write in lies inside. The capacity is fitted to twice the bound in
/// steps of a <see cref="SdfWorldPackage.GlassPoolFloorDivisor"/>th of the grid's tiles, one step at the least and every
/// tile at the most: grown once the bound passes half of it, so the raster's claim walks a table at most half full, whose
/// longest runs (about the natural log of the slots over 0.19 at half load) stay well inside its bounded walk; and shrunk
/// once the bound has stood below a quarter of it for <see cref="ShrinkRenders"/> decisions in a row. Each move is a new
/// preferred revision, which rebuilds the
/// view's graph beside the installed one while the installed one renders
/// (<see cref="IShaderPipelineStorageCounter.PreferredRevision"/>), carrying the view's history and every other storage of
/// unchanged size. The first graph of a view is fitted to the latest decision when one exists as it is counted, and is
/// one step otherwise; nothing hands a view every tile it has no glass in.
/// <para>
/// Invariant: a tile the raster writes in holds a slot of the installed pool, or it shows no glass this frame and the glass
/// tiles pass counts it (<c>tiles-unslotted</c>). Enforced on the GPU at one door, the raster's claim
/// (<c>sdfGlassClaimTile</c> in <c>frame/sdf-glass.hlsli</c>), which every sums write passes through and which refuses a
/// tile it finds no slot for within its walk. Below every tile the pool holds at least twice the bound, so a frame refuses
/// a tile only while its glass has grown past half the installed pool before the grown graph installs: a local miss of a
/// frame or two, never a held view. At every tile a tile's slot is its own number and nothing is refused.
/// </para>
/// Presentation only: nothing here reaches simulation state.
/// </summary>
internal sealed class SdfGlassPool {
    /// <summary>The render pixels each part of the image is widened by on every side before it is counted in tiles: the
    /// raster's temporal jitter (under a pixel) and its coverage of pixel centers along a part's edge.</summary>
    internal const double BoundPadPixels = 2.0;
    /// <summary>The decisions in a row a bound must stand below a quarter of the capacity before the pool shrinks to fit it:
    /// about a second at the frame bar's sixty frames, so glass that leaves the view for a moment keeps its pool.</summary>
    internal const int ShrinkRenders = 60;

    private readonly Lock m_gate = new();
    // The latest decision: the parts of the image the kept glass draws can cover, in normalized device coordinates (the
    // lower corner in X and Y, the upper in Z and W), or every tile where a kept draw has no box.
    private readonly List<Vector4> m_bounds = [];
    private bool m_whole;
    private long m_decision;
    // The latest union counted, at the grid and decision it was counted for, and the rows of tiles it was counted in.
    private (long Decision, uint Width, uint Height, ulong Tiles) m_counted = (-1L, 0u, 0u, 0UL);
    private ulong[] m_bits = [];
    // The capacity the pool is held at, in tiles, before the floor and the grid clamp it; zero before it is first fitted.
    private ulong m_desired;
    private int m_lowRenders;
    private long m_preferredRevision;

    /// <summary>Gets the revision of the capacity <see cref="CapacityAt"/> holds: it moves each time the pool grows or
    /// shrinks.</summary>
    public long PreferredRevision => Interlocked.Read(location: ref m_preferredRevision);

    /// <summary>Records a prepared render's decision and moves the capacity by it: the parts of the image the frame's kept
    /// glass draws can cover, counted at the grid the view last recorded at.</summary>
    /// <param name="bounds">The parts, as <see cref="SdfWorldTables.GlassBounds"/> writes them.</param>
    /// <param name="whole">Whether a kept draw can cover every tile.</param>
    /// <param name="width">The pixels across the grid the view last recorded at, zero before it has, when the capacity
    /// waits for the graph that counts it (<see cref="CapacityAt"/>).</param>
    /// <param name="height">The pixels down that grid, zero before it has.</param>
    public void Decide(List<Vector4> bounds, bool whole, uint width, uint height) {
        lock (m_gate) {
            m_bounds.Clear();
            m_bounds.AddRange(collection: bounds);
            m_whole = whole;
            m_decision++;
            if ((width == 0u) || (height == 0u)) { return; }

            var tiles = ShaderPipelineStorageCounts.Tiles(width: width, height: height);
            var bound = CountAt(width: width, height: height);
            var floor = StepOf(tiles: tiles);
            var held = Math.Clamp(value: Math.Max(val1: m_desired, val2: floor), min: 1UL, max: tiles);
            var fitted = held;

            if ((bound > (held / 2UL)) && (held < tiles)) {
                fitted = Fit(bound: bound, tiles: tiles);
                m_lowRenders = 0;
            } else if ((bound < (held / 4UL)) && (held > floor)) {
                if (++m_lowRenders >= ShrinkRenders) {
                    fitted = Fit(bound: bound, tiles: tiles);
                    m_lowRenders = 0;
                }
            } else {
                m_lowRenders = 0;
            }
            SdfGlassWork.ProcessWork.Count(kind: SdfGlassWork.Decisions);
            SdfGlassWork.ProcessWork.Add(amount: (long)bound, kind: SdfGlassWork.Bound);
            SdfGlassWork.ProcessWork.Add(amount: (long)fitted, kind: SdfGlassWork.Capacity);
            if (m_desired == 0UL) {
                // Nothing has counted the pool yet, so no graph holds another capacity to rebuild from.
                m_desired = fitted;
            } else if (fitted != held) {
                SdfGlassWork.ProcessWork.Count(kind: ((fitted > held) ? SdfGlassWork.Grows : SdfGlassWork.Shrinks));
                m_desired = fitted;
                _ = Interlocked.Increment(location: ref m_preferredRevision);
            }
        }
    }
    /// <summary>Forgets the decisions, for an instance whose program holds no glass: a view that gains glass again fits its
    /// pool afresh rather than to a bound its glass left.</summary>
    public void Forget() {
        lock (m_gate) {
            m_bounds.Clear();
            m_whole = false;
            m_decision++;
            m_desired = 0UL;
            m_lowRenders = 0;
        }
    }
    /// <summary>Returns the slots the pool holds for a graph allocated at a render extent: the fitted capacity, at least one
    /// step of the extent's tiles and at most all of them. A pool not yet fitted is fitted here, to the latest decision
    /// counted at this extent, or to one step where no decision has been made.</summary>
    /// <param name="width">The pixels across the allocated render extent.</param>
    /// <param name="height">The pixels down the allocated render extent.</param>
    /// <returns>The slots, at least one.</returns>
    public ulong CapacityAt(uint width, uint height) {
        var tiles = Math.Max(val1: 1UL, val2: ShaderPipelineStorageCounts.Tiles(width: width, height: height));

        lock (m_gate) {
            var floor = StepOf(tiles: tiles);

            if (m_desired == 0UL) {
                m_desired = ((m_decision > 0L) ? Fit(bound: CountAt(width: width, height: height), tiles: tiles) : floor);
            }
            return Math.Clamp(value: Math.Max(val1: m_desired, val2: floor), min: 1UL, max: tiles);
        }
    }

    // The union at a grid, counted once a decision and grid.
    private ulong CountAt(uint width, uint height) {
        if ((m_counted.Decision == m_decision) && (m_counted.Width == width) && (m_counted.Height == height)) {
            return m_counted.Tiles;
        }

        var tiles = Union(width: width, height: height);

        m_counted = (m_decision, width, height, tiles);
        return tiles;
    }
    private ulong Union(uint width, uint height) {
        if (m_whole) { return ShaderPipelineStorageCounts.Tiles(width: width, height: height); }
        if (m_bounds.Count == 0) { return 0UL; }

        var across = (int)((ulong)width).CeilingDivide(divisor: ShaderPipelineStorageCounts.TileEdge);
        var down = (int)((ulong)height).CeilingDivide(divisor: ShaderPipelineStorageCounts.TileEdge);
        var row = BitWords.WordsFor(members: across);
        var words = (row * down);

        if (m_bits.Length < words) { m_bits = new ulong[words]; }

        var bits = m_bits.AsSpan(start: 0, length: words);

        bits.Clear();
        foreach (var part in m_bounds) {
            // Image rows run down from the top, where normalized coordinates run up.
            var left = ((((part.X * 0.5) + 0.5) * width) - BoundPadPixels);
            var right = ((((part.Z * 0.5) + 0.5) * width) + BoundPadPixels);
            var top = (((0.5 - (part.W * 0.5)) * height) - BoundPadPixels);
            var bottom = (((0.5 - (part.Y * 0.5)) * height) + BoundPadPixels);

            if (!(double.IsFinite(d: left) && double.IsFinite(d: right) && double.IsFinite(d: top) && double.IsFinite(d: bottom))) {
                return ShaderPipelineStorageCounts.Tiles(width: width, height: height);
            }
            if ((right < 0.0) || (left >= width) || (bottom < 0.0) || (top >= height)) { continue; }

            var first = TileOf(pixel: left, tiles: across);
            var last = TileOf(pixel: right, tiles: across);

            for (var tileRow = TileOf(pixel: top, tiles: down); (tileRow <= TileOf(pixel: bottom, tiles: down)); tileRow++) {
                BitWords.AddRun(count: ((last - first) + 1), start: first, words: bits.Slice(start: (tileRow * row), length: row));
            }
        }
        return (ulong)BitWords.Count(words: bits);
    }
    // The tile a pixel coordinate lies in, held to the grid's tiles.
    private static int TileOf(double pixel, int tiles) =>
        (int)Math.Clamp(value: Math.Floor(d: (pixel / ShaderPipelineStorageCounts.TileEdge)), min: 0.0, max: (tiles - 1));
    // One step of a fitted capacity, which is also its least: a share of the grid's tiles, so a bound that moves a little
    // fits the same size.
    private static ulong StepOf(ulong tiles) =>
        Math.Max(val1: 1UL, val2: tiles.CeilingDivide(divisor: SdfWorldPackage.GlassPoolFloorDivisor));
    // The capacity fitted to a bound: twice it, in whole steps, within one step and the grid.
    private static ulong Fit(ulong bound, ulong tiles) => Math.Max(
        val1: StepOf(tiles: tiles),
        val2: (ulong)GpuCapacity.Headroom(ceiling: (long)tiles, divisor: 1L, granule: (long)StepOf(tiles: tiles), required: (long)Math.Min(val1: bound, val2: tiles))
    );
}
