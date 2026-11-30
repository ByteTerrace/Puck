using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>
/// A frame's spatial light directory (<c>sdfLightGrid</c> in <c>frame/sdf-lights.hlsli</c>), built once per frame on the
/// host as <see cref="SdfLights"/> is staged and read by every view's opaque and glass tiles. Unbounded lights
/// (directionals, rim lights, infinite-reach portal openings), dynamic-slot lights whose world transform lives on the GPU,
/// and wide lights overlapping more than half the grid's cells form an ascending global prefix; finite-range static-place
/// lights are binned into a bounded 3D uniform grid (<see cref="MaxDimX"/> by <see cref="MaxDimY"/> by
/// <see cref="MaxDimZ"/>) whose CSR cell offsets come from <see cref="PrefixSum.Exclusive"/> and whose entries carry the
/// light's minimum overlapped cell (<see cref="BoxCells3.IsFirstVisit"/>) so a tile query visits each multi-cell light at
/// most once without a bitset.
/// </summary>
/// <remarks>
/// Buffer layout in <c>uint</c> words (KEEP IN SYNC with <c>frame/sdf-lights.hlsli</c>):
/// <list type="bullet">
/// <item><description><c>0</c>: <c>globalCount</c>.</description></item>
/// <item><description><c>1</c>: <c>dimX | (dimY &lt;&lt; 8) | (dimZ &lt;&lt; 16)</c>.</description></item>
/// <item><description><c>2..4</c>: <c>origin.XYZ</c> float bits.</description></item>
/// <item><description><c>5..7</c>: <c>invCellSize.XYZ</c> float bits (<c>0</c> on a single-cell axis).</description></item>
/// <item><description><c>8 .. 8 + globalCount - 1</c>: ascending 32-bit global light indices.</description></item>
/// <item><description><c>cellsBase .. cellsBase + cells</c>: <c>cells + 1</c> exclusive prefix-sum offsets into the entry
/// array, where <c>cells = dimX * dimY * dimZ</c>.</description></item>
/// <item><description><c>entriesBase .. end</c>: packed cell entries, each holding an 18-bit light index in bits
/// <c>0..17</c>, <c>itemLow.X</c> in bits <c>18..22</c>, <c>itemLow.Y</c> in bits <c>23..26</c>, and <c>itemLow.Z</c> in
/// bits <c>27..31</c>.</description></item>
/// </list>
/// </remarks>
public sealed class SdfLightGrid {
    /// <summary>The header words preceding the global light indices.</summary>
    public const int HeaderWords = 8;
    /// <summary>The maximum grid cells along X (<c>5</c> bits for <c>itemLow.X</c>).</summary>
    public const int MaxDimX = 32;
    /// <summary>The maximum grid cells along Y (<c>4</c> bits for <c>itemLow.Y</c>).</summary>
    public const int MaxDimY = 16;
    /// <summary>The maximum grid cells along Z (<c>5</c> bits for <c>itemLow.Z</c>).</summary>
    public const int MaxDimZ = 32;
    /// <summary>The maximum cell count (<c>32 * 16 * 32 = 16,384</c>).</summary>
    public const int MaxCells = ((MaxDimX * MaxDimY) * MaxDimZ);
    /// <summary>The bit width of the light index in a packed cell entry; indices at or above <see cref="MaxCellLightIndex"/>
    /// join the 32-bit global prefix.</summary>
    public const int CellLightIndexBits = 18;
    /// <summary>The exclusive upper bound on light indices stored in packed cell entries (<c>262,144</c>).</summary>
    public const int MaxCellLightIndex = (1 << CellLightIndexBits);
    /// <summary>The finest cell edge length along any axis, in world metres.</summary>
    public const float MinCellSize = 2f;

    private readonly record struct RangedItem(int LightIndex, Vector3 BoxLow, Vector3 BoxHigh);
    private readonly record struct PlacedItem(int LightIndex, (int X, int Y, int Z) Low, (int X, int Y, int Z) High);

    private uint[] m_words = EmptyWords();
    private int[] m_globals = [];
    private RangedItem[] m_ranged = [];
    private PlacedItem[] m_placed = [];
    private readonly int[] m_counts = new int[MaxCells];
    private readonly int[] m_offsets = new int[(MaxCells + 1)];
    private readonly int[] m_cursors = new int[MaxCells];

    /// <summary>Gets the active word count written by the most recent <see cref="Build"/>.</summary>
    public int WordCount { get; private set; } = (HeaderWords + 2);
    /// <summary>Gets the grid dimensions chosen by the most recent <see cref="Build"/>.</summary>
    public (int X, int Y, int Z) Dimensions { get; private set; } = (1, 1, 1);
    /// <summary>Gets the global light count written by the most recent <see cref="Build"/>.</summary>
    public int GlobalCount { get; private set; }
    /// <summary>Gets the total cell-entry count written by the most recent <see cref="Build"/>.</summary>
    public int EntryCount { get; private set; }
    /// <summary>Gets the packed GPU words from index zero through <see cref="WordCount"/>.</summary>
    public ReadOnlySpan<uint> Words => m_words.AsSpan(start: 0, length: WordCount);

    /// <summary>Stages <paramref name="lights"/> into the packed grid words.</summary>
    /// <param name="lights">The frame's active lights (including resident screen and emitter face lights).</param>
    /// <returns>The packed GPU words.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lights"/> is <see langword="null"/>.</exception>
    public ReadOnlySpan<uint> Build(SdfLights lights) {
        ArgumentNullException.ThrowIfNull(argument: lights);

        var lightCount = lights.Count;

        _ = ArrayCapacity.EnsureScratch(array: ref m_globals, required: lightCount);
        _ = ArrayCapacity.EnsureScratch(array: ref m_ranged, required: lightCount);

        var globalCount = 0;
        var rangedCount = 0;
        var anchorLow = new Vector3(value: float.PositiveInfinity);
        var anchorHigh = new Vector3(value: float.NegativeInfinity);

        for (var index = 0; (index < lightCount); index++) {
            var light = lights[index];

            if (!(light.Weight > 0f)) {
                continue;
            }

            var reach = (SdfLightSelection.ReachOf(light: in light) * (1f + SdfLightSelection.CutoffMargin));

            if (!light.IsRanged || light.RidesSlot || !float.IsFinite(f: reach) || (index >= MaxCellLightIndex)) {
                m_globals[globalCount++] = index;
                continue;
            }
            if (!(reach > 0f)) {
                continue;
            }

            var halfSegment = ((light.Kind == SdfLightKind.Line) ? Vector3.Abs(value: light.SpotAxis) : Vector3.Zero);
            var segLow = (light.Direction - halfSegment);
            var segHigh = (light.Direction + halfSegment);

            anchorLow = Vector3.Min(value1: anchorLow, value2: segLow);
            anchorHigh = Vector3.Max(value1: anchorHigh, value2: segHigh);

            var reachVec = new Vector3(value: reach);

            m_ranged[rangedCount++] = new RangedItem(
                LightIndex: index,
                BoxLow: (segLow - reachVec),
                BoxHigh: (segHigh + reachVec)
            );
        }

        if (rangedCount == 0) {
            return PackEmptyCells(globalCount: globalCount);
        }

        // Pad the anchor envelope by half a minimum cell so lights along one line or plane still center inside cells.
        var pad = new Vector3(value: (0.5f * MinCellSize));
        var origin = (anchorLow - pad);
        var span = Vector3.Max(value1: ((anchorHigh + pad) - origin), value2: new Vector3(value: MinCellSize));
        var dims = (
            X: Math.Clamp(value: (int)MathF.Ceiling(x: (span.X / MinCellSize)), min: 1, max: MaxDimX),
            Y: Math.Clamp(value: (int)MathF.Ceiling(x: (span.Y / MinCellSize)), min: 1, max: MaxDimY),
            Z: Math.Clamp(value: (int)MathF.Ceiling(x: (span.Z / MinCellSize)), min: 1, max: MaxDimZ)
        );
        var invCellSize = new Vector3(
            x: ((dims.X > 1) ? (dims.X / span.X) : 0f),
            y: ((dims.Y > 1) ? (dims.Y / span.Y) : 0f),
            z: ((dims.Z > 1) ? (dims.Z / span.Z) : 0f)
        );
        var cellCount = ((dims.X * dims.Y) * dims.Z);
        var counts = m_counts.AsSpan(start: 0, length: cellCount);

        counts.Clear();
        _ = ArrayCapacity.EnsureScratch(array: ref m_placed, required: rangedCount);

        var placedCount = 0;
        var wideThreshold = ((cellCount >= 16) ? (cellCount / 2) : int.MaxValue);

        for (var i = 0; (i < rangedCount); i++) {
            var item = m_ranged[i];
            var low = QuantizeCell(point: item.BoxLow, origin: origin, invCellSize: invCellSize, dims: dims);
            var high = QuantizeCell(point: item.BoxHigh, origin: origin, invCellSize: invCellSize, dims: dims);
            var covered = ((((high.X - low.X) + 1) * ((high.Y - low.Y) + 1)) * ((high.Z - low.Z) + 1));

            // A city-wide fill light that touches over half the grid stays in the global prefix instead of replicating
            // into thousands of cells.
            if (covered > wideThreshold) {
                m_globals[globalCount++] = item.LightIndex;
                continue;
            }

            m_placed[placedCount++] = new PlacedItem(LightIndex: item.LightIndex, Low: low, High: high);
            for (var z = low.Z; (z <= high.Z); z++) {
                for (var y = low.Y; (y <= high.Y); y++) {
                    var row = (((z * dims.Y) + y) * dims.X);

                    for (var x = low.X; (x <= high.X); x++) {
                        counts[row + x]++;
                    }
                }
            }
        }

        if (globalCount > 1) {
            m_globals.AsSpan(start: 0, length: globalCount).Sort();
        }
        if (placedCount == 0) {
            return PackEmptyCells(globalCount: globalCount);
        }

        var offsets = m_offsets.AsSpan(start: 0, length: (cellCount + 1));
        var entryCount = PrefixSum.Exclusive(counts: counts, offsets: offsets);
        var totalWords = checked(((HeaderWords + globalCount) + (cellCount + 1)) + entryCount);

        _ = ArrayCapacity.EnsureScratch(array: ref m_words, required: totalWords);

        WriteHeader(words: m_words, globalCount: globalCount, dims: dims, origin: origin, invCellSize: invCellSize);
        for (var i = 0; (i < globalCount); i++) {
            m_words[HeaderWords + i] = (uint)m_globals[i];
        }

        var cellsBase = (HeaderWords + globalCount);
        var entriesBase = (cellsBase + (cellCount + 1));

        MemoryMarshal.Cast<int, uint>(span: offsets).CopyTo(destination: m_words.AsSpan(start: cellsBase, length: (cellCount + 1)));

        var cursors = m_cursors.AsSpan(start: 0, length: cellCount);

        offsets[..cellCount].CopyTo(destination: cursors);

        // Iterating placed items in ascending LightIndex order writes each cell's entries in ascending LightIndex order.
        for (var i = 0; (i < placedCount); i++) {
            var item = m_placed[i];
            var packed = PackEntry(lightIndex: item.LightIndex, itemLow: item.Low);

            for (var z = item.Low.Z; (z <= item.High.Z); z++) {
                for (var y = item.Low.Y; (y <= item.High.Y); y++) {
                    var row = (((z * dims.Y) + y) * dims.X);

                    for (var x = item.Low.X; (x <= item.High.X); x++) {
                        var cell = (row + x);

                        m_words[entriesBase + cursors[cell]++] = packed;
                    }
                }
            }
        }

        Dimensions = dims;
        GlobalCount = globalCount;
        EntryCount = entryCount;
        WordCount = totalWords;
        return Words;
    }

    /// <summary>Packs one cell entry (18-bit light index + 5/4/5-bit <paramref name="itemLow"/>).</summary>
    public static uint PackEntry(int lightIndex, (int X, int Y, int Z) itemLow) =>
        (((uint)lightIndex & (MaxCellLightIndex - 1u))
        | (((uint)itemLow.X & 31u) << 18)
        | (((uint)itemLow.Y & 15u) << 23)
        | (((uint)itemLow.Z & 31u) << 27));

    /// <summary>Unpacks a cell entry written by <see cref="PackEntry"/>.</summary>
    public static (int LightIndex, (int X, int Y, int Z) ItemLow) UnpackEntry(uint entry) => (
        LightIndex: (int)(entry & (MaxCellLightIndex - 1u)),
        ItemLow: (
            X: (int)((entry >> 18) & 31u),
            Y: (int)((entry >> 23) & 15u),
            Z: (int)((entry >> 27) & 31u)
        )
    );

    /// <summary>Quantizes a world-space point into the grid's clamped cell range, matching <c>sdfLightGridCellOf</c> in HLSL.</summary>
    public static (int X, int Y, int Z) QuantizeCell(Vector3 point, Vector3 origin, Vector3 invCellSize, (int X, int Y, int Z) dims) {
        var scaled = ((point - origin) * invCellSize);

        return BoxCells3.Clamp(
            dims: dims,
            cell: (
                X: FloorClamp(value: scaled.X, max: (dims.X - 1)),
                Y: FloorClamp(value: scaled.Y, max: (dims.Y - 1)),
                Z: FloorClamp(value: scaled.Z, max: (dims.Z - 1))
            )
        );
    }

    private static int FloorClamp(float value, int max) {
        if (!(value > 0f)) {
            return 0;
        }
        if (value >= max) {
            return max;
        }

        return (int)MathF.Floor(x: value);
    }

    private ReadOnlySpan<uint> PackEmptyCells(int globalCount) {
        var dims = (X: 1, Y: 1, Z: 1);
        var totalWords = ((HeaderWords + globalCount) + 2);

        _ = ArrayCapacity.EnsureScratch(array: ref m_words, required: totalWords);
        WriteHeader(words: m_words, globalCount: globalCount, dims: dims, origin: Vector3.Zero, invCellSize: Vector3.Zero);
        for (var i = 0; (i < globalCount); i++) {
            m_words[HeaderWords + i] = (uint)m_globals[i];
        }
        m_words[HeaderWords + globalCount] = 0u;
        m_words[(HeaderWords + globalCount) + 1] = 0u;

        Dimensions = dims;
        GlobalCount = globalCount;
        EntryCount = 0;
        WordCount = totalWords;
        return Words;
    }

    private static void WriteHeader(Span<uint> words, int globalCount, (int X, int Y, int Z) dims, Vector3 origin, Vector3 invCellSize) {
        words[0] = (uint)globalCount;
        words[1] = (((uint)dims.X) | (((uint)dims.Y) << 8) | (((uint)dims.Z) << 16));
        words[2] = BitConverter.SingleToUInt32Bits(value: origin.X);
        words[3] = BitConverter.SingleToUInt32Bits(value: origin.Y);
        words[4] = BitConverter.SingleToUInt32Bits(value: origin.Z);
        words[5] = BitConverter.SingleToUInt32Bits(value: invCellSize.X);
        words[6] = BitConverter.SingleToUInt32Bits(value: invCellSize.Y);
        words[7] = BitConverter.SingleToUInt32Bits(value: invCellSize.Z);
    }

    private static uint[] EmptyWords() {
        var words = new uint[(HeaderWords + 2)];

        WriteHeader(words: words, globalCount: 0, dims: (1, 1, 1), origin: Vector3.Zero, invCellSize: Vector3.Zero);
        return words;
    }
}
