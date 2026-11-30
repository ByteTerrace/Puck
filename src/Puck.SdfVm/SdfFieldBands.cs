using System.Buffers.Binary;
using Puck.Abstractions.Gpu;
using Puck.Shaders;

namespace Puck.SdfVm;

// One view's field pass, dispatched a band of tiles a frame (SdfFieldView.EvaluationBudget). The field pass walks the
// interpreter at every render pixel over every field entry that may answer it, and in a world of many entries one frame
// of it can hold the GPU for seconds: long enough for a driver to reset the ring (amdgpu's lockup timeout). The field
// colours are retained (SdfWorldPackage.WithField takes the visibility's declaration), so a band leaves every other tile
// as the band that last wrote it: the view degrades in latency, never in a reset.
//
// A band is a run of tiles in row-major order, a group each. It is sized from what the kernel counts: every group adds
// its field evaluations (mapCore walks) to the count past the colours, which the emission clears before the band and the
// node copies back after it. Each tile keeps the evaluations its latest band measured, split evenly among the band's
// tiles; a tile costs at once more when a measurement is higher and falls toward a lower one by SdfGpuWorkRate.Fall a
// measurement, so a band entering a costly part of the view is not sized by the sky it left. A tile never measured is
// priced at the costliest tile measured, and before any measurement a band is one tile.
//
// The pass stands only once every tile has been written since its signature last changed (Signature): a still view
// sweeps once and then costs nothing, a moving one keeps sweeping. The colours start cleared to nothing, so a tile not
// yet swept shows no plane rather than what the storage last held.
//
// Threads: Decide, Signature, Recorded, Submitted, Completed and Abandoned run on the frame thread; the emission reads
// only Band.
internal sealed class SdfFieldBands : IDisposable {
    // The evaluation count past the field colours (SdfWorldPackage.FieldCounterWords), read as one little-endian 64-bit
    // word from the colours' last words.
    private const int CounterBytes = (int)(SdfWorldPackage.FieldCounterWords * sizeof(uint));
    // The most groups one dimension of a dispatch may hold on every backend.
    private const int MostTiles = 65535;

    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly SdfFieldView m_view;
    private readonly Slot[] m_slots;
    private readonly RenderGraphSlotResults<Slot> m_results;
    private readonly byte[] m_bytes = new byte[CounterBytes];
    private double[] m_tileCost = [];
    private double m_costliest;
    private int m_cursor;
    private int m_cleanTiles;
    private ulong? m_signature;
    private bool m_cleared;
    private bool m_disposed;

    public SdfFieldBands(RenderGraphPackageRecorderContext context, SdfFieldView view) {
        m_context = context;
        m_view = view;
        m_slots = new Slot[context.InFlightFrames];
        for (var index = 0; (index < m_slots.Length); index++) { m_slots[index] = new Slot(); }
        m_results = new RenderGraphSlotResults<Slot>(slots: m_slots.Length, complete: Measure);
    }

    // The band the latest decision chose: its first tile, its tiles, and whether the emission clears the colours first.
    public (uint First, uint Tiles, bool Clear) Band { get; private set; }

    public ulong ReadbackBytes => m_slots.Aggregate(0UL, static (bytes, slot) => checked((bytes + (slot.Buffer?.SizeBytes ?? 0UL))));

    // The signature the pass stands by: none while a tile has not been written since the view's signature changed.
    public ulong? Signature(ulong? signature) {
        if (signature != m_signature) {
            m_signature = signature;
            m_cleanTiles = 0;
        }
        return ((m_cleared && (m_tileCost.Length > 0) && (m_cleanTiles >= m_tileCost.Length)) ? signature : null);
    }

    // Chooses the frame's band over a grid of `tiles` tiles and prepares its count's copy into the slot's readback, from
    // the colours' version `colours` of `colourBytes` bytes.
    public void Decide(int slot, int tiles, string colours, ulong colourBytes) {
        if (tiles <= 0) {
            Band = (0u, 0u, false);
            return;
        }
        if (m_tileCost.Length != tiles) {
            m_tileCost = new double[tiles];
            m_costliest = 0.0;
            m_cursor = 0;
            m_cleanTiles = 0;
        }
        if (m_cursor >= m_tileCost.Length) { m_cursor = 0; }

        var budget = (double)m_view.EvaluationBudget;
        var first = m_cursor;
        var end = Math.Min(m_tileCost.Length, (first + MostTiles));
        var last = first;
        var spent = 0.0;

        do {
            var cost = ((m_tileCost[last] > 0.0) ? m_tileCost[last] : m_costliest);

            if ((last > first) && ((cost <= 0.0) || ((spent + cost) > budget))) { break; }
            spent += cost;
            last++;
        } while (last < end);

        var target = m_slots[slot];

        target.Buffer ??= m_context.Services.BufferFactory.CreateReadback(sizeBytes: CounterBytes,
            name: new GpuObjectName(owner: m_context.Instance, part: m_context.Pass, detail: "field-evaluations", index: slot));
        target.First = first;
        target.Tiles = (last - first);
        target.Colours = colours;
        target.Offset = (colourBytes - CounterBytes);
        target.Prepared = true;
        Band = ((uint)first, (uint)(last - first), !m_cleared);
        m_cursor = ((last >= m_tileCost.Length) ? 0 : last);
    }

    // The frame's recording reached the queue: its band is written.
    public void Recorded() {
        if (Band.Tiles == 0) { return; }
        m_cleared = true;
        m_cleanTiles = Math.Min(m_tileCost.Length, (m_cleanTiles + (int)Band.Tiles));
    }

    public bool TakeReadback(int slot, out RenderGraphBufferReadback readback) {
        var target = m_slots[slot];

        if (!target.Prepared || (target.Tiles == 0)) {
            readback = default;
            return false;
        }
        target.Prepared = false;
        m_results.Record(result: target, slot: slot);
        readback = new RenderGraphBufferReadback(Version: target.Colours!, SourceOffsetBytes: target.Offset, SizeBytes: CounterBytes, Destination: target.Buffer!);
        return true;
    }
    public void Submitted(int slot) => m_results.Submitted(slot: slot);
    public void Completed(int slot) => m_results.Completed(slot: slot);
    public void Abandoned(int slot) => m_results.Abandoned(slot: slot);

    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        foreach (var slot in m_slots) { slot.Buffer?.Dispose(); }
    }

    // A band's evaluations, read back: each of its tiles takes its share, at once when higher and by SdfGpuWorkRate.Fall
    // of the gap when lower.
    private void Measure(Slot slot) {
        if ((slot.Tiles <= 0) || ((slot.First + slot.Tiles) > m_tileCost.Length)) { return; }
        slot.Buffer!.Read(destination: m_bytes);

        var evaluations = BinaryPrimitives.ReadUInt64LittleEndian(source: m_bytes);
        var share = Math.Max(1.0, ((double)evaluations / slot.Tiles));

        for (var tile = slot.First; (tile < (slot.First + slot.Tiles)); tile++) {
            var old = m_tileCost[tile];

            m_tileCost[tile] = (((old <= 0.0) || (share >= old)) ? share : (old + ((share - old) * SdfGpuWorkRate.Fall)));
        }
        m_costliest = 0.0;
        foreach (var cost in m_tileCost) { m_costliest = Math.Max(m_costliest, cost); }
        m_view.Report(report: new SdfFieldBandReport(Instance: m_context.Instance, Tiles: m_tileCost.Length, BandFirst: slot.First, BandTiles: slot.Tiles,
            Evaluations: evaluations, CostliestTile: m_costliest, Budget: m_view.EvaluationBudget));
    }

    private sealed class Slot {
        public IGpuReadbackBuffer? Buffer;
        public int First;
        public int Tiles;
        public string? Colours;
        public ulong Offset;
        public bool Prepared;
    }
}
