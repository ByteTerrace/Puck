using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// The glass pool's capacity for one view: the slots of the glass sums and the glass image
/// (<see cref="SdfWorldPackage.WithGlass"/>, counted by <see cref="ShaderPipelineCountBasis.GlassTiles"/>), one a tile of the
/// render grid the view's glass writes in. Each prepared render decides the parts of the image the frame's glass draws can
/// cover (<see cref="SdfWorldTables.GlassBounds"/>), and the bound is the union of those parts' tiles at a grid
/// (<see cref="TilesAt"/>), which every tile the raster can write in lies inside. The capacity is held at twice the bound,
/// grown once the bound passes three quarters of it, and shrunk to fit a bound below a quarter of it only while the
/// device's pool stands past its limit (<see cref="SdfResidencySelector.Excess"/>), as a view's allocation ceiling is: a
/// larger pool costs nothing until the device needs its bytes, and a shrink is a rebuild. It is never below
/// <see cref="SdfWorldPackage.GlassPoolFloorDivisor"/>'s share of the grid's tiles nor above all of them; each move is a
/// new preferred revision, which rebuilds the view's graph beside the installed one
/// (<see cref="IShaderPipelineStorageCounter.PreferredRevision"/>).
/// <para>
/// Invariant: no frame rasterizes glass into a pool with fewer slots than the tiles it can write in. Enforced at one door,
/// <see cref="Holds"/>, which the view's node asks before every frame it records (<c>ShaderPipelineRenderNode.CountsChanged</c>):
/// a frame whose bound exceeds the installed pool holds the view's last image until a pool that holds it installs, and
/// the door grows the pool's capacity to that bound when it is short of it, so no tile goes without a slot, no glass is
/// missing, and a hold lasts only until the grown pool's graph installs. The raster's claim spends a slot only on the
/// tile that owns it (<c>frame/sdf-glass.hlsli</c>), so a pool of at least the bound never refuses one. The guarantee stops at the frame's
/// decision: a render the frame's preparation did not reach decides late, after the node chose to render, and is held to
/// the previous decision's bound. The pool starts at every tile, so the first graph of a view, which no preparation
/// reaches, holds every tile the glass can write in; a refused claim is counted on the GPU (<c>tiles-unslotted</c>).
/// </para>
/// Presentation only: nothing here reaches simulation state.
/// </summary>
internal sealed class SdfGlassPool {
    /// <summary>The render pixels each part of the image is widened by on every side before it is counted in tiles: the
    /// raster's temporal jitter (under a pixel) and its coverage of pixel centers along a part's edge.</summary>
    internal const double BoundPadPixels = 2.0;
    // The share of the grid's tiles one step of a fitted capacity is, so a bound that moves a little fits the same size.
    private const ulong CapacityGranules = 64UL;

    private readonly Lock m_gate = new();
    // The latest decision: the parts of the image the kept glass draws can cover, in normalized device coordinates (the
    // lower corner in X and Y, the upper in Z and W), or every tile where a kept draw has no box.
    private readonly List<Vector4> m_bounds = [];
    private bool m_whole;
    private long m_decision;
    // The latest union counted, at the grid and decision it was counted for, and the rows of tiles it was counted in.
    private (long Decision, uint Width, uint Height, ulong Tiles) m_counted = (-1L, 0u, 0u, 0UL);
    private ulong[] m_bits = [];
    // The capacity the pool is held at, in tiles, before the floor and the grid clamp it: every tile until a decision
    // fits it.
    private ulong m_desired = ulong.MaxValue;
    private long m_preferredRevision;
    private long m_heldDecision = -1L;

    /// <summary>Gets the revision of the capacity <see cref="CapacityAt"/> holds: it moves each time the pool grows or
    /// shrinks.</summary>
    public long PreferredRevision => Interlocked.Read(location: ref m_preferredRevision);

    /// <summary>Records a prepared render's decision and moves the capacity by it: the parts of the image the frame's kept
    /// glass draws can cover, measured against the grid the glass pass last recorded at.</summary>
    /// <param name="bounds">The parts, as <see cref="SdfWorldTables.GlassBounds"/> writes them.</param>
    /// <param name="whole">Whether a kept draw can cover every tile.</param>
    /// <param name="width">The pixels across the grid the glass pass last recorded at, zero before it has.</param>
    /// <param name="height">The pixels down that grid, zero before it has.</param>
    /// <param name="pressed">Whether the device's pool stands past its limit this frame, which alone lets the pool
    /// shrink.</param>
    public void Decide(List<Vector4> bounds, bool whole, uint width, uint height, bool pressed) {
        lock (m_gate) {
            m_bounds.Clear();
            m_bounds.AddRange(collection: bounds);
            m_whole = (whole || ((width == 0u) || (height == 0u)));
            m_decision++;
            if ((width == 0u) || (height == 0u)) { return; }

            var tiles = ShaderPipelineStorageCounts.Tiles(width: width, height: height);
            var bound = CountAt(width: width, height: height);
            var floor = FloorOf(tiles: tiles);
            var held = Math.Clamp(value: Math.Max(val1: m_desired, val2: floor), min: 1UL, max: tiles);
            var grows = ((bound > (held - (held / 4UL))) && (held < tiles));
            var shrinks = (pressed && (bound < (held / 4UL)) && (held > floor));
            var fitted = ((grows || shrinks) ? Fit(bound: bound, floor: floor, tiles: tiles) : held);

            SdfGlassWork.ProcessWork.Count(kind: SdfGlassWork.Decisions);
            SdfGlassWork.ProcessWork.Add(amount: (long)bound, kind: SdfGlassWork.Bound);
            SdfGlassWork.ProcessWork.Add(amount: (long)fitted, kind: SdfGlassWork.Capacity);
            if (fitted != held) {
                SdfGlassWork.ProcessWork.Count(kind: ((fitted > held) ? SdfGlassWork.Grows : SdfGlassWork.Shrinks));
                m_desired = fitted;
                _ = Interlocked.Increment(location: ref m_preferredRevision);
            }
        }
    }
    /// <summary>Returns the slots the pool holds for a graph allocated at a render extent: the fitted capacity, at least
    /// the floor's share of the extent's tiles and at most all of them.</summary>
    /// <param name="width">The pixels across the allocated render extent.</param>
    /// <param name="height">The pixels down the allocated render extent.</param>
    /// <returns>The slots, at least one.</returns>
    public ulong CapacityAt(uint width, uint height) {
        var tiles = Math.Max(val1: 1UL, val2: ShaderPipelineStorageCounts.Tiles(width: width, height: height));

        lock (m_gate) {
            return Math.Clamp(value: Math.Max(val1: m_desired, val2: FloorOf(tiles: tiles)), min: 1UL, max: tiles);
        }
    }
    /// <summary>Returns whether a pool of <paramref name="installed"/> slots holds every tile the latest decision's glass
    /// can write in at the grid a frame records at; a frame it does not hold is counted once a decision
    /// (<see cref="SdfGlassWork.Holds"/>), and grows the pool to fit the bound at that grid when its capacity is short of
    /// it. A decision measures against the grid the glass pass last recorded at, and a held frame records nothing, so a
    /// grid that grew under the glass would otherwise hold every frame after it.</summary>
    /// <param name="installed">The slots the installed graph's pool holds.</param>
    /// <param name="width">The pixels across the grid the frame records at.</param>
    /// <param name="height">The pixels down the grid the frame records at.</param>
    /// <returns>Whether the pool holds the frame's glass.</returns>
    public bool Holds(ulong installed, uint width, uint height) {
        lock (m_gate) {
            var bound = CountAt(width: width, height: height);

            if (installed >= bound) { return true; }
            if (m_heldDecision != m_decision) {
                m_heldDecision = m_decision;
                SdfGlassWork.ProcessWork.Count(kind: SdfGlassWork.Holds);
            }

            var tiles = ShaderPipelineStorageCounts.Tiles(width: width, height: height);
            var floor = FloorOf(tiles: tiles);

            if (Math.Max(val1: m_desired, val2: floor) < bound) {
                m_desired = Fit(bound: bound, floor: floor, tiles: tiles);
                SdfGlassWork.ProcessWork.Count(kind: SdfGlassWork.Grows);
                _ = Interlocked.Increment(location: ref m_preferredRevision);
            }
            return false;
        }
    }
    /// <summary>Returns the tiles of a grid the latest decision's glass can write in: the union of its parts' tiles,
    /// each part widened by <see cref="BoundPadPixels"/>, or every tile where a kept draw can cover them all.</summary>
    /// <param name="width">The pixels across the grid.</param>
    /// <param name="height">The pixels down the grid.</param>
    /// <returns>The tiles.</returns>
    public ulong TilesAt(uint width, uint height) {
        lock (m_gate) {
            return CountAt(width: width, height: height);
        }
    }

    // The union at a grid, counted once a decision and grid (the node asks before every frame it records).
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
    private static ulong FloorOf(ulong tiles) =>
        Math.Max(val1: 1UL, val2: tiles.CeilingDivide(divisor: SdfWorldPackage.GlassPoolFloorDivisor));
    // The capacity fitted to a bound: twice it, in steps of a share of the grid's tiles, within the floor and the grid.
    private static ulong Fit(ulong bound, ulong floor, ulong tiles) => Math.Max(
        val1: floor,
        val2: (ulong)GpuCapacity.Headroom(ceiling: (long)tiles, divisor: 1L, granule: (long)Math.Max(val1: 1UL, val2: (tiles / CapacityGranules)), required: (long)Math.Min(val1: bound, val2: tiles))
    );
}
