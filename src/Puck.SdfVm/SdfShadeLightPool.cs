using System.Buffers.Binary;
using Puck.Abstractions.Gpu;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// The light-index pool of one view's shade bins (<see cref="SdfWorldPackage.WithBins"/>, counted by
/// <see cref="ShaderPipelineCountBasis.ShadeLightPool"/>): the words the views filter pass gives each 8 by 8 tile's two
/// depth-cluster light lists (<c>sdfViewsTileLights</c> in <c>passes/sdf-views-lights.hlsli</c>), a light both lists keep
/// stored once. The pass's cursor
/// (<see cref="SdfWorldPackage.ShadeLightPoolCursorWord"/>) ends each frame at the words every tile asked for, the words it
/// found no room for included, and the filter's recorder reads it back (<see cref="DemandReadback"/>). The capacity is
/// fitted to twice that demand, in steps of <see cref="StepWordsPerTile"/> words a tile of the extent, between one step and
/// <see cref="MostWordsPerTile"/>: grown once a demand passes three quarters of it (half again the demand it was fitted
/// to), and shrunk once demands have stood below a quarter of it for <see cref="ShrinkMeasurements"/> readings in a row
/// (<see cref="GpuCapacityHysteresis"/>). Each move is a new preferred revision, which rebuilds the view's graph beside
/// the installed one while the installed one renders
/// (<see cref="IShaderPipelineStorageCounter.PreferredRevision"/>). A pool not yet measured holds
/// <see cref="InitialWordsPerTile"/> words a tile.
/// <para>
/// Invariant: every light a tile's lists keep reaches the walks of its pixels. Enforced on the GPU at one door, the filter
/// pass's allocation in <c>sdfViewsTileLights</c>, which stores both of a tile's lists or neither, and marks a tile it
/// stores none for (<c>SdfShadeTileUnpooled</c>) so its binned pixels walk the view's whole light table. The fit decides
/// only how many tiles take that longer walk: none once the grown graph installs, and every tile past the pool in the
/// frames before it does, which the filter pass counts (<c>tiles-unpooled</c>).
/// </para>
/// Presentation only: nothing here reaches simulation state.
/// </summary>
internal sealed class SdfShadeLightPool {
    /// <summary>The words a tile of the extent one step of the capacity holds, and the least a pool holds.</summary>
    internal const ulong StepWordsPerTile = 8;
    /// <summary>The words a tile a pool holds before any demand has been read back.</summary>
    internal const ulong InitialWordsPerTile = 32;
    /// <summary>The most words a tile can ask for: both of its clusters' lists full.</summary>
    internal const ulong MostWordsPerTile = (2UL * SdfWorldPackage.ClusterLights);
    /// <summary>The readings in a row a demand must stand below a quarter of the capacity before the pool shrinks to fit
    /// it: about a second at the frame bar's sixty frames, so a view that turns away from its lights for a moment keeps its
    /// pool.</summary>
    internal const int ShrinkMeasurements = 60;
    /// <summary>The byte of the shade bins the demand is read from: view zero's cursor, at the buffer's start (the residency
    /// counts one viewport a view, <see cref="SdfWorldResidency.CountsFor"/>).</summary>
    internal const ulong CursorOffsetBytes = (SdfWorldPackage.ShadeLightPoolCursorWord * sizeof(uint));

    private const ulong InitialSteps = (InitialWordsPerTile / StepWordsPerTile);
    private const ulong MostSteps = (MostWordsPerTile / StepWordsPerTile);

    private readonly Lock m_gate = new();
    // The capacity in steps of a tile, zero before the first demand moved it.
    private ulong m_steps;
    private GpuCapacityHysteresis m_moves;
    private long m_preferredRevision;

    /// <summary>Gets the revision of the capacity <see cref="CapacityAt"/> holds: it moves each time the pool grows or
    /// shrinks.</summary>
    public long PreferredRevision => Interlocked.Read(location: ref m_preferredRevision);

    /// <summary>Returns the words a view's pool holds in a graph allocated at a render extent.</summary>
    /// <param name="width">The pixels across the allocated render extent.</param>
    /// <param name="height">The pixels down the allocated render extent.</param>
    /// <returns>The words, at least one step of the extent's tiles.</returns>
    public ulong CapacityAt(uint width, uint height) {
        lock (m_gate) {
            return WordsOf(steps: Held, tiles: TilesOf(width: width, height: height));
        }
    }
    /// <summary>Moves the capacity by a demand the filter pass's cursor read back.</summary>
    /// <param name="demand">The words every tile of the frame asked the pool for.</param>
    /// <param name="width">The pixels across the render extent the frame recorded at.</param>
    /// <param name="height">The pixels down the render extent the frame recorded at.</param>
    public void Measure(ulong demand, uint width, uint height) {
        var tiles = TilesOf(width: width, height: height);

        lock (m_gate) {
            var held = Held;
            var capacity = WordsOf(steps: held, tiles: tiles);
            var fitted = (m_moves.Moves(after: ShrinkMeasurements, grows: (((demand * 4UL) > (capacity * 3UL)) && (held < MostSteps)), shrinks: (((demand * 4UL) < capacity) && (held > 1UL)))
                ? Fit(demand: demand, tiles: tiles)
                : held);

            if (fitted != held) {
                m_steps = fitted;
                _ = Interlocked.Increment(location: ref m_preferredRevision);
            }
        }
    }
    /// <summary>Returns a views filter pass's readback of its cursor, a word a frame slot, whose every completed reading
    /// moves this pool (<see cref="Measure"/>) against the render extent its frame was prepared at.</summary>
    /// <param name="context">The filter pass's recorder context.</param>
    /// <returns>The readback, which the recorder owns and disposes.</returns>
    public RenderGraphSlotReadback<(uint Width, uint Height)> DemandReadback(RenderGraphPackageRecorderContext context) => new(
        complete: (cursor, extent) => Measure(demand: BinaryPrimitives.ReadUInt32LittleEndian(source: cursor), height: extent.Height, width: extent.Width),
        context: context,
        detail: "light-pool-demand",
        sizeBytes: sizeof(uint)
    );

    private ulong Held => ((m_steps == 0UL) ? InitialSteps : m_steps);

    private static ulong TilesOf(uint width, uint height) => Math.Max(val1: 1UL, val2: ShaderPipelineStorageCounts.Tiles(width: width, height: height));
    private static ulong WordsOf(ulong steps, ulong tiles) => checked(steps * StepWordsPerTile * tiles);
    // The steps that hold twice a demand (a headroom of the demand itself), within one step and the most a tile can ask for.
    private static ulong Fit(ulong demand, ulong tiles) {
        var step = checked((long)(StepWordsPerTile * tiles));
        var most = checked((long)MostSteps * step);
        var fitted = GpuCapacity.Headroom(ceiling: most, divisor: 1L, granule: step, required: (long)Math.Min(val1: demand, val2: (ulong)most));

        return Math.Max(val1: 1UL, val2: ((ulong)fitted / (ulong)step));
    }
}
