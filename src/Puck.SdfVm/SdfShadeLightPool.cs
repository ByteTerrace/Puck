using System.Buffers.Binary;
using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// The light-index pool of one view's shade bins (<see cref="SdfWorldPackage.WithBins"/>, counted by
/// <see cref="ShaderPipelineCountBasis.ShadeLightPool"/>): the words the views filter pass gives each 8 by 8 tile's two
/// depth-cluster light lists (<c>sdfViewsTileLights</c> in <c>passes/sdf-views-lights.hlsli</c>). The pass's cursor
/// (<see cref="SdfWorldPackage.ShadeLightPoolCursorWord"/>) ends each frame at the words every tile asked for, the words it
/// found no room for included, and the filter's recorder reads it back (<see cref="Demand"/>). The capacity is fitted to
/// twice that demand, in steps of <see cref="StepWordsPerTile"/> words a tile of the extent, between one step and
/// <see cref="MostWordsPerTile"/>: grown once a demand passes three quarters of it (half again the demand it was fitted
/// to), and shrunk once demands have stood below a quarter of it for <see cref="ShrinkMeasurements"/> readings in a
/// row. Each move is a new preferred revision,
/// which rebuilds the view's graph beside the installed one while the installed one renders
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

    private const ulong InitialSteps = (InitialWordsPerTile / StepWordsPerTile);
    private const ulong MostSteps = (MostWordsPerTile / StepWordsPerTile);

    private readonly Lock m_gate = new();
    // The capacity in steps of a tile, zero before the first demand moved it.
    private ulong m_steps;
    private int m_lowMeasurements;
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
            var fitted = held;

            if (((demand * 4UL) > (capacity * 3UL)) && (held < MostSteps)) {
                fitted = Fit(demand: demand, tiles: tiles);
                m_lowMeasurements = 0;
            } else if (((demand * 4UL) < capacity) && (held > 1UL)) {
                if (++m_lowMeasurements >= ShrinkMeasurements) {
                    fitted = Fit(demand: demand, tiles: tiles);
                    m_lowMeasurements = 0;
                }
            } else {
                m_lowMeasurements = 0;
            }
            if (fitted != held) {
                m_steps = fitted;
                _ = Interlocked.Increment(location: ref m_preferredRevision);
            }
        }
    }

    private ulong Held => ((m_steps == 0UL) ? InitialSteps : m_steps);

    private static ulong TilesOf(uint width, uint height) => Math.Max(val1: 1UL, val2: ShaderPipelineStorageCounts.Tiles(width: width, height: height));
    private static ulong WordsOf(ulong steps, ulong tiles) => checked(steps * StepWordsPerTile * tiles);
    // The steps that hold twice a demand, within one step and the most a tile can ask for.
    private static ulong Fit(ulong demand, ulong tiles) =>
        Math.Clamp(value: checked(2UL * demand).CeilingDivide(divisor: checked(StepWordsPerTile * tiles)), min: 1UL, max: MostSteps);

    /// <summary>
    /// The readback of one filter pass's cursor into its pool: a word a frame slot, copied after the pass from the shade
    /// bins it wrote and read once the node proves the slot complete (<see cref="RenderGraphSlotResults{T}"/>), which
    /// precedes the next copy into that slot's buffer.
    /// </summary>
    internal sealed class Demand : IDisposable {
        private const ulong CursorBytes = sizeof(uint);
        private const ulong CursorOffset = (SdfWorldPackage.ShadeLightPoolCursorWord * sizeof(uint));

        private readonly SdfShadeLightPool m_pool;
        private readonly RenderGraphPackageRecorderContext m_context;
        private readonly Slot[] m_slots;
        private readonly RenderGraphSlotResults<Slot> m_results;
        private readonly byte[] m_bytes = new byte[CursorBytes];
        private bool m_disposed;

        /// <summary>Initializes a new instance of the <see cref="Demand"/> class.</summary>
        /// <param name="pool">The pool the demands move.</param>
        /// <param name="context">The filter pass's recorder context, whose frames in flight size the ring.</param>
        public Demand(SdfShadeLightPool pool, RenderGraphPackageRecorderContext context) {
            m_pool = pool;
            m_context = context;
            m_slots = new Slot[context.InFlightFrames];
            for (var index = 0; (index < m_slots.Length); index++) { m_slots[index] = new Slot(); }
            m_results = new RenderGraphSlotResults<Slot>(slots: m_slots.Length, complete: Read);
        }

        /// <summary>Gets the bytes of the ring's readback buffers.</summary>
        public ulong ReadbackBytes => m_slots.Aggregate(0UL, static (bytes, slot) => checked((bytes + (slot.Buffer?.SizeBytes ?? 0UL))));

        /// <summary>Prepares a frame's copy of the cursor of the view's shade bins.</summary>
        /// <param name="slot">The frame slot recorded into.</param>
        /// <param name="bins">The version of the shade bins the filter pass writes.</param>
        /// <param name="width">The pixels across the render extent the frame records at.</param>
        /// <param name="height">The pixels down the render extent the frame records at.</param>
        public void Prepare(int slot, string bins, uint width, uint height) {
            var target = m_slots[slot];

            target.Buffer ??= m_context.Services.BufferFactory.CreateReadback(sizeBytes: CursorBytes,
                name: new GpuObjectName(owner: m_context.Instance, part: m_context.Pass, detail: "light-pool-demand", index: slot));
            target.Bins = bins;
            target.Width = width;
            target.Height = height;
            target.Prepared = true;
        }
        /// <summary>Takes the slot's prepared copy.</summary>
        /// <param name="slot">The frame slot recorded into.</param>
        /// <param name="readback">The copy, when one was prepared.</param>
        /// <returns>Whether a copy was prepared.</returns>
        public bool Take(int slot, out RenderGraphBufferReadback readback) {
            var target = m_slots[slot];

            if (!target.Prepared) {
                readback = default;
                return false;
            }
            target.Prepared = false;
            m_results.Record(result: target, slot: slot);
            readback = new RenderGraphBufferReadback(Version: target.Bins!, SourceOffsetBytes: CursorOffset, SizeBytes: CursorBytes, Destination: target.Buffer!);
            return true;
        }
        /// <summary>Reports the slot's recording submitted.</summary>
        /// <param name="slot">The submitted frame slot.</param>
        public void Submitted(int slot) => m_results.Submitted(slot: slot);
        /// <summary>Reports the slot's previous submission complete, which reads its copy.</summary>
        /// <param name="slot">The completed frame slot.</param>
        public void Completed(int slot) => m_results.Completed(slot: slot);
        /// <summary>Reports the slot's previous submission abandoned, which drops its copy unread.</summary>
        /// <param name="slot">The abandoned frame slot.</param>
        public void Abandoned(int slot) => m_results.Abandoned(slot: slot);

        /// <inheritdoc/>
        public void Dispose() {
            if (m_disposed) { return; }
            m_disposed = true;
            foreach (var slot in m_slots) { slot.Buffer?.Dispose(); }
        }

        private void Read(Slot slot) {
            slot.Buffer!.Read(destination: m_bytes);
            m_pool.Measure(demand: BinaryPrimitives.ReadUInt32LittleEndian(source: m_bytes), height: slot.Height, width: slot.Width);
        }

        private sealed class Slot {
            public IGpuReadbackBuffer? Buffer;
            public string? Bins;
            public uint Width;
            public uint Height;
            public bool Prepared;
        }
    }
}
