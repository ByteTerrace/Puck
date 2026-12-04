using System.Buffers.Binary;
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
internal sealed class SdfFieldBands : IRenderGraphSlotObserver, IDisposable {
    // The evaluation count past the field colours (SdfWorldPackage.FieldCounterWords), read as one little-endian 64-bit
    // word from the colours' last words.
    private const int CounterBytes = (int)(SdfWorldPackage.FieldCounterWords * sizeof(uint));
    // The most groups one dimension of a dispatch may hold on every backend.
    private const int MostTiles = 65535;

    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly SdfFieldView m_view;
    // Each frame's count, read against the band the frame wrote.
    private readonly RenderGraphSlotReadback<(int First, int Tiles)> m_counts;
    private double[] m_tileCost = [];
    private double m_costliest;
    private int m_cursor;
    private int m_cleanTiles;
    private ulong? m_signature;
    private bool m_cleared;

    public SdfFieldBands(RenderGraphPackageRecorderContext context, SdfFieldView view) {
        m_context = context;
        m_view = view;
        m_counts = new RenderGraphSlotReadback<(int First, int Tiles)>(complete: Measure, context: context, detail: "field-evaluations", sizeBytes: CounterBytes);
    }

    // The band the latest decision chose: its first tile, its tiles, and whether the emission clears the colours first.
    public (uint First, uint Tiles, bool Clear) Band { get; private set; }

    public ulong ReadbackBytes => m_counts.ReadbackBytes;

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

        m_counts.Prepare(slot: slot, sourceOffsetBytes: (colourBytes - CounterBytes), state: (first, (last - first)), version: colours);
        Band = ((uint)first, (uint)(last - first), !m_cleared);
        m_cursor = ((last >= m_tileCost.Length) ? 0 : last);
    }

    // The frame's recording reached the queue: its band is written.
    public void Recorded() {
        if (Band.Tiles == 0) { return; }
        m_cleared = true;
        m_cleanTiles = Math.Min(m_tileCost.Length, (m_cleanTiles + (int)Band.Tiles));
    }

    // Decide prepares a band of at least one tile whenever the grid holds one, so every prepared copy is a band's.
    public bool TakeReadback(int slot, out RenderGraphBufferReadback readback) => m_counts.Take(readback: out readback, slot: slot);
    public void Submitted(int slot) => m_counts.Submitted(slot: slot);
    public void Completed(int slot) => m_counts.Completed(slot: slot);
    public void Abandoned(int slot) => m_counts.Abandoned(slot: slot);

    public void Dispose() => m_counts.Dispose();

    // A band's evaluations, read back: each of its tiles takes its share, at once when higher and by SdfGpuWorkRate.Fall
    // of the gap when lower.
    private void Measure(ReadOnlySpan<byte> count, (int First, int Tiles) band) {
        if ((band.Tiles <= 0) || ((band.First + band.Tiles) > m_tileCost.Length)) { return; }

        var evaluations = BinaryPrimitives.ReadUInt64LittleEndian(source: count);
        var share = Math.Max(1.0, ((double)evaluations / band.Tiles));

        for (var tile = band.First; (tile < (band.First + band.Tiles)); tile++) {
            var old = m_tileCost[tile];

            m_tileCost[tile] = (((old <= 0.0) || (share >= old)) ? share : (old + ((share - old) * SdfGpuWorkRate.Fall)));
        }
        m_costliest = 0.0;
        foreach (var cost in m_tileCost) { m_costliest = Math.Max(m_costliest, cost); }
        m_view.Report(report: new SdfFieldBandReport(Instance: m_context.Instance, Tiles: m_tileCost.Length, BandFirst: band.First, BandTiles: band.Tiles,
            Evaluations: evaluations, CostliestTile: m_costliest, Budget: m_view.EvaluationBudget));
    }
}
