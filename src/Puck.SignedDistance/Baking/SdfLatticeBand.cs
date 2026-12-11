using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SignedDistance.Baking;

/// <summary>
/// The blocks of a sampled lattice that lie near its surface: a narrow-band sparse volume. The lattice is cut into aligned
/// blocks <see cref="Edge"/> samples a side (the last along an axis holds what is left), and the same blocks cut its cells,
/// a cell belonging to the block of its lowest corner. A bound may prove a block's field farther from the surface than the
/// lattice's band (<see cref="Skipped"/>); such a block keeps one value, its enclosure's nearer end, which every one of its
/// samples reads (<see cref="Fill"/>), and only the other blocks hold samples (<see cref="Stored"/>). The cells the
/// lattice keeps state for (<see cref="CellIndex"/>) are those of the blocks not skipped and of every block beside one, so
/// storage and every walk follow the band, not the volume.
/// <para>Invariant (the bounds' own, SdfMeshPathBake's <c>Classify</c>): no cell with a corner in a skipped block holds a
/// zero, and every sample of a skipped block reads at least the band from zero with its true sign; so a cell whose lowest
/// corner lies in a skipped block is never crossed, measured or refined by what its own samples show, and a walk for the
/// surface passes such a cell by. Every state a walk keeps about a cell lies within <see cref="CellReach"/> cells of a
/// sample of a block not skipped (a crossed cell's corners, the cells about a thin edge, the ring about a measured cell
/// and the holders of a fine sample on its faces), which the one block beside each such block covers, so every cell a
/// walk asks about has an index. Enforced by the classification that skips a block and by this type, the one door that
/// numbers cells: a cell outside the kept blocks has no index (-1), and a read of state through -1 fails loudly.</para>
/// </summary>
public sealed class SdfLatticeBand {
    /// <summary>The samples, and cells, along each axis of a block.</summary>
    public const int Edge = 4;
    /// <summary>The samples, and cells, a block holds: its place's index (<see cref="Local"/>) runs below this.</summary>
    public const int BlockSamples = (Edge * Edge * Edge);
    /// <summary>The farthest, in cells along each axis, a kept cell lies from a sample of a block not skipped: the one
    /// block kept beside each such block reaches this far.</summary>
    public const int CellReach = Edge;
    private const int Shift = 2;
    private const int Mask = (Edge - 1);

    // Per block: NaN where the block was not skipped, else the value every sample of a block that stores none reads.
    private readonly float[] m_fill;
    // Per block: its samples' slot in a sample store, or -1 where it stores none.
    private readonly int[] m_sampleSlots;
    // Per block: its cells' slot in a cell store, or -1 where none is kept; and per cell slot, its block.
    private readonly int[] m_cellSlots;
    private readonly int[] m_cellBlocks;

    /// <summary>Initializes a band from each block's verdict.</summary>
    /// <param name="samples">The lattice's samples along each axis, each at least two.</param>
    /// <param name="fill">Per block (<see cref="Block"/>'s order), NaN for a block a bound did not skip, else the value its
    /// samples read where it stores none.</param>
    /// <param name="stored">Per block, whether it stores its samples: every block not skipped does, and a skipped block may
    /// (one whose samples a neighbouring block's answer overlaps).</param>
    /// <exception cref="ArgumentException">An axis has fewer than two samples, a span's length is not the block count, or a
    /// block not skipped stores no samples.</exception>
    public SdfLatticeBand((int X, int Y, int Z) samples, ReadOnlySpan<float> fill, ReadOnlySpan<bool> stored) {
        if ((samples.X < 2) || (samples.Y < 2) || (samples.Z < 2)) { throw new ArgumentException(message: "A lattice holds at least two samples along each axis.", paramName: nameof(samples)); }

        Samples = samples;
        Blocks = (BlocksAlong(samples: samples.X), BlocksAlong(samples: samples.Y), BlocksAlong(samples: samples.Z));

        var count = ((Blocks.X * Blocks.Y) * Blocks.Z);

        if ((fill.Length != count) || (stored.Length != count)) { throw new ArgumentException(message: $"A band of {count} blocks takes a verdict per block."); }

        m_fill = fill.ToArray();
        m_sampleSlots = new int[count];
        m_cellSlots = new int[count];

        var slots = 0;
        var kept = 0;

        for (var block = 0; (block < count); block++) {
            if (float.IsNaN(f: fill[block]) && !stored[block]) { throw new ArgumentException(message: "A block a bound did not skip stores its samples.", paramName: nameof(stored)); }
            m_sampleSlots[block] = (stored[block] ? slots++ : -1);
        }
        StoredBlocks = slots;
        // A block's cells are kept where it or a block beside it, across a face, an edge or a corner, was not skipped.
        for (var bz = 0; (bz < Blocks.Z); bz++) {
            for (var by = 0; (by < Blocks.Y); by++) {
                for (var bx = 0; (bx < Blocks.X); bx++) {
                    var block = Block(bx: bx, by: by, bz: bz);

                    m_cellSlots[block] = (NearBlock(bx: bx, by: by, bz: bz) ? kept++ : -1);
                }
            }
        }
        CellBlocks = kept;
        m_cellBlocks = new int[kept];
        for (var block = 0; (block < count); block++) {
            if (m_cellSlots[block] >= 0) { m_cellBlocks[m_cellSlots[block]] = block; }
        }
    }

    /// <summary>Returns the band of a lattice no bound skipped: every block stores its samples and keeps its cells.</summary>
    /// <param name="samples">The lattice's samples along each axis, each at least two.</param>
    /// <returns>The band.</returns>
    public static SdfLatticeBand Whole((int X, int Y, int Z) samples) {
        var count = (BlocksAlong(samples: samples.X) * BlocksAlong(samples: samples.Y) * BlocksAlong(samples: samples.Z));
        var fill = new float[count];
        var stored = new bool[count];

        Array.Fill(array: fill, value: float.NaN);
        Array.Fill(array: stored, value: true);
        return new SdfLatticeBand(fill: fill, samples: samples, stored: stored);
    }

    /// <summary>Gets the lattice's samples along each axis.</summary>
    public (int X, int Y, int Z) Samples { get; }
    /// <summary>Gets the blocks along each axis.</summary>
    public (int X, int Y, int Z) Blocks { get; }
    /// <summary>Gets the blocks that store their samples.</summary>
    public int StoredBlocks { get; }
    /// <summary>Gets the blocks whose cells are kept.</summary>
    public int CellBlocks { get; }
    /// <summary>Gets the indices a cell store spans: <see cref="BlockSamples"/> a kept block, the places past the
    /// lattice's last cell along an axis among them.</summary>
    public int CellCapacity => (CellBlocks * BlockSamples);
    /// <summary>Gets the samples a sample store holds: <see cref="BlockSamples"/> a block that stores its samples.</summary>
    public int StoredSamples => (StoredBlocks * BlockSamples);
    /// <summary>Gets whether no block was skipped.</summary>
    public bool IsWhole => (StoredBlocks == m_fill.Length) && (CellBlocks == m_fill.Length);

    /// <summary>Returns the blocks along an axis of a given number of samples.</summary>
    /// <param name="samples">The samples along the axis.</param>
    /// <returns>The blocks.</returns>
    public static int BlocksAlong(int samples) => ((samples + Mask) >> Shift);

    /// <summary>Returns the index of the block at block coordinates (bx, by, bz).</summary>
    public int Block(int bx, int by, int bz) => BoxCells3.Flatten(x: bx, y: by, z: bz, width: Blocks.X, height: Blocks.Y);
    /// <summary>Returns the index of the block holding the sample, or the cell, at (x, y, z).</summary>
    public int BlockOf(int x, int y, int z) => Block(bx: (x >> Shift), by: (y >> Shift), bz: (z >> Shift));
    /// <summary>Returns the place of sample or cell (x, y, z) within its block, x fastest.</summary>
    public static int Local(int x, int y, int z) => ((x & Mask) | ((y & Mask) << Shift) | ((z & Mask) << (2 * Shift)));
    /// <summary>Returns a block's coordinates.</summary>
    public (int X, int Y, int Z) BlockCoordinates(int block) {
        var row = (block / Blocks.X);

        return ((block - (row * Blocks.X)), (row % Blocks.Y), (row / Blocks.Y));
    }

    /// <summary>Returns whether a bound proved a block's field off the band: no cell with a corner in it holds a zero.</summary>
    public bool Skipped(int block) => !float.IsNaN(f: m_fill[block]);
    /// <summary>Returns whether the sample, or the cell, at (x, y, z) lies in a skipped block.</summary>
    public bool SkippedAt(int x, int y, int z) => Skipped(block: BlockOf(x: x, y: y, z: z));
    /// <summary>Returns a skipped block's value; NaN for a block not skipped.</summary>
    public float Fill(int block) => m_fill[block];
    /// <summary>Returns whether a block stores its samples.</summary>
    public bool Stored(int block) => (m_sampleSlots[block] >= 0);
    /// <summary>Returns a block's slot in a sample store, or -1 where it stores none.</summary>
    public int SampleSlot(int block) => m_sampleSlots[block];

    /// <summary>Returns the index of cell (x, y, z) in a cell store, or -1 where its block's cells are not kept.</summary>
    public int CellIndex(int x, int y, int z) {
        var slot = m_cellSlots[BlockOf(x: x, y: y, z: z)];

        return ((slot < 0) ? -1 : ((slot << (3 * Shift)) | Local(x: x, y: y, z: z)));
    }
    /// <summary>Returns the cell an index of a cell store names.</summary>
    public (int X, int Y, int Z) CellOf(int index) {
        var (bx, by, bz) = BlockCoordinates(block: m_cellBlocks[index >> (3 * Shift)]);
        var local = (index & (BlockSamples - 1));

        return (((bx << Shift) | (local & Mask)), ((by << Shift) | ((local >> Shift) & Mask)), ((bz << Shift) | (local >> (2 * Shift))));
    }
    /// <summary>Returns whether the block at block coordinates (bx, by, bz) keeps its cells.</summary>
    public bool KeepsCells(int bx, int by, int bz) => (m_cellSlots[Block(bx: bx, by: by, bz: bz)] >= 0);
    /// <summary>Returns a kept block's cell slot, the index of its first cell over <see cref="BlockSamples"/>, or -1.</summary>
    public int CellSlot(int block) => m_cellSlots[block];

    /// <summary>Lists the kept cells of the lattice in index order of the whole lattice (x fastest, then y, then z), each
    /// with its cell store index: the order a walk over every cell meets them in.</summary>
    /// <returns>The cells.</returns>
    public KeptCells Cells() => new(band: this);

    /// <summary>The kept cells of a band, in the whole lattice's index order (<see cref="Cells"/>).</summary>
    /// <param name="band">The band.</param>
    public ref struct KeptCells(SdfLatticeBand band) {
        private readonly int m_cellsX = (band.Samples.X - 1);
        private readonly int m_cellsY = (band.Samples.Y - 1);
        private readonly int m_cellsZ = (band.Samples.Z - 1);
        private int m_x = -1;
        private int m_y;
        private int m_z;
        private int m_base = -1;

        /// <summary>Gets the current cell: its store index and coordinates.</summary>
        public readonly (int Index, int X, int Y, int Z) Current => ((m_base | (m_x & Mask)), m_x, m_y, m_z);

        /// <summary>Returns this enumerator.</summary>
        public readonly KeptCells GetEnumerator() => this;

        /// <summary>Moves to the next kept cell.</summary>
        public bool MoveNext() {
            m_x++;
            while (m_z < m_cellsZ) {
                if (((m_x & Mask) != 0) && (m_x < m_cellsX)) { return true; }
                // A block's first column: find the next kept block along the row.
                while (m_x < m_cellsX) {
                    var slot = band.CellSlot(block: band.BlockOf(x: m_x, y: m_y, z: m_z));

                    if (slot >= 0) {
                        m_base = ((slot << (3 * Shift)) | ((m_y & Mask) << Shift) | ((m_z & Mask) << (2 * Shift)));
                        return true;
                    }
                    m_x += Edge;
                }
                m_x = 0;
                if (++m_y == m_cellsY) {
                    m_y = 0;
                    m_z++;
                }
            }
            return false;
        }
    }

    // Whether a block or one beside it was not skipped.
    private bool NearBlock(int bx, int by, int bz) {
        for (var dz = Math.Max(val1: 0, val2: (bz - 1)); (dz <= Math.Min(val1: (Blocks.Z - 1), val2: (bz + 1))); dz++) {
            for (var dy = Math.Max(val1: 0, val2: (by - 1)); (dy <= Math.Min(val1: (Blocks.Y - 1), val2: (by + 1))); dy++) {
                for (var dx = Math.Max(val1: 0, val2: (bx - 1)); (dx <= Math.Min(val1: (Blocks.X - 1), val2: (bx + 1))); dx++) {
                    if (!Skipped(block: Block(bx: dx, by: dy, bz: dz))) { return true; }
                }
            }
        }
        return false;
    }
}

/// <summary>A band's samples (<see cref="SdfLatticeBand"/>): a value and a material for each sample of each block that
/// stores its samples, <see cref="SdfLatticeBand.BlockSamples"/> a block in place order (<see cref="SdfLatticeBand.Local"/>),
/// and for every other block its fill and material zero. The storage is allocated once, at its full size, when made.</summary>
public sealed unsafe class SdfLatticeSamples : IDisposable {
    private readonly OwnedBuffer<float> m_values;
    private readonly OwnedBuffer<int> m_materials;
    // The storage's own addresses, fixed for its life (allocated once, at its full size, and never moved): a read at a
    // stored block's slot times BlockSamples plus a place below BlockSamples lies within it by construction.
    private readonly float* m_valueAt;
    private readonly int* m_materialAt;

    /// <summary>Initializes the storage of a band's samples, its values and materials unspecified until written.</summary>
    /// <param name="band">The band.</param>
    /// <param name="allocator">The native allocator, or null for the process's.</param>
    /// <param name="observer">The owning job's byte account, or null for unmetered storage.</param>
    /// <exception cref="ArgumentNullException"><paramref name="band"/> is <see langword="null"/>.</exception>
    public SdfLatticeSamples(SdfLatticeBand band, IAllocator? allocator = null, IAllocationObserver? observer = null) {
        ArgumentNullException.ThrowIfNull(argument: band);

        Band = band;
        m_values = OwnedBuffer<float>.OfLength(allocator: allocator, clear: false, length: band.StoredSamples, observer: observer);
        m_materials = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: band.StoredSamples, observer: observer);
        m_valueAt = (float*)m_values.Pin().Pointer;
        m_materialAt = (int*)m_materials.Pin().Pointer;
    }

    /// <summary>Copies a whole lattice's samples, x fastest, into the storage of a band no bound skipped.</summary>
    /// <param name="samples">The lattice's samples along each axis.</param>
    /// <param name="values">One value per sample.</param>
    /// <param name="materials">One material per sample.</param>
    /// <param name="allocator">The native allocator, or null for the process's.</param>
    /// <param name="observer">The owning job's byte account, or null for unmetered storage.</param>
    /// <returns>The storage, which the caller disposes.</returns>
    /// <exception cref="ArgumentException">A span's length is not the lattice's sample count.</exception>
    public static SdfLatticeSamples FromWhole((int X, int Y, int Z) samples, ReadOnlySpan<float> values, ReadOnlySpan<int> materials, IAllocator? allocator = null, IAllocationObserver? observer = null) {
        var count = (((long)samples.X * samples.Y) * samples.Z);

        if ((values.Length != count) || (materials.Length != count)) { throw new ArgumentException(message: $"A lattice of {count} samples holds one value and material per sample."); }

        var stored = new SdfLatticeSamples(allocator: allocator, band: SdfLatticeBand.Whole(samples: samples), observer: observer);
        var band = stored.Band;

        for (var z = 0; (z < samples.Z); z++) {
            for (var y = 0; (y < samples.Y); y++) {
                var row = (samples.X * (y + (samples.Y * z)));

                for (var x = 0; (x < samples.X); x++) {
                    var at = stored.StoreIndex(block: band.BlockOf(x: x, y: y, z: z), local: SdfLatticeBand.Local(x: x, y: y, z: z));

                    stored.m_values[at] = values[(row + x)];
                    stored.m_materials[at] = materials[(row + x)];
                }
            }
        }
        return stored;
    }

    /// <summary>Gets the band the samples follow.</summary>
    public SdfLatticeBand Band { get; }
    /// <summary>Gets the bytes the storage holds.</summary>
    public long Bytes => BytesOf(band: Band);

    /// <summary>Returns the bytes a band's sample storage holds: a value and a material a stored sample.</summary>
    /// <param name="band">The band.</param>
    /// <returns>The bytes.</returns>
    public static long BytesOf(SdfLatticeBand band) => (((long)band.StoredSamples) * (sizeof(float) + sizeof(int)));

    /// <summary>Returns the value of the sample at (x, y, z).</summary>
    public float Value(int x, int y, int z) {
        var block = Band.BlockOf(x: x, y: y, z: z);
        var slot = Band.SampleSlot(block: block);

        return ((slot < 0) ? Band.Fill(block: block) : m_valueAt[((slot * SdfLatticeBand.BlockSamples) + SdfLatticeBand.Local(x: x, y: y, z: z))]);
    }
    /// <summary>Returns the material of the sample at (x, y, z): zero in a block that stores none.</summary>
    public int Material(int x, int y, int z) {
        var slot = Band.SampleSlot(block: Band.BlockOf(x: x, y: y, z: z));

        return ((slot < 0) ? 0 : m_materialAt[((slot * SdfLatticeBand.BlockSamples) + SdfLatticeBand.Local(x: x, y: y, z: z))]);
    }
    /// <summary>Returns a stored block's values, <see cref="SdfLatticeBand.BlockSamples"/> in place order.</summary>
    /// <param name="block">A block that stores its samples.</param>
    public Span<float> BlockValues(int block) => m_values.AsSpan(length: SdfLatticeBand.BlockSamples, start: StoreIndex(block: block, local: 0));
    /// <summary>Returns a stored block's materials, <see cref="SdfLatticeBand.BlockSamples"/> in place order.</summary>
    /// <param name="block">A block that stores its samples.</param>
    public Span<int> BlockMaterials(int block) => m_materials.AsSpan(length: SdfLatticeBand.BlockSamples, start: StoreIndex(block: block, local: 0));
    /// <summary>Writes the sample at (x, y, z), which lies in a block that stores its samples.</summary>
    public void Write(int x, int y, int z, float value, int material) {
        var at = StoreIndex(block: Band.BlockOf(x: x, y: y, z: z), local: SdfLatticeBand.Local(x: x, y: y, z: z));

        m_values[at] = value;
        m_materials[at] = material;
    }

    /// <summary>Returns whether some sample reads below zero and some does not, and whether every value is finite, over every
    /// sample of the lattice: a stored block's samples within the lattice and a skipped block's fill.</summary>
    /// <returns>Whether a sample lies inside, whether one lies outside, and whether all are finite.</returns>
    public (bool Inside, bool Outside, bool Finite) Signs() {
        var (inside, outside, finite) = (false, false, true);
        var (blocksX, blocksY, blocksZ) = Band.Blocks;
        var samples = Band.Samples;

        for (var bz = 0; (bz < blocksZ); bz++) {
            for (var by = 0; (by < blocksY); by++) {
                for (var bx = 0; (bx < blocksX); bx++) {
                    var block = Band.Block(bx: bx, by: by, bz: bz);

                    if (!Band.Stored(block: block)) {
                        var fill = Band.Fill(block: block);

                        inside |= (fill < 0f);
                        outside |= (fill >= 0f);
                        finite &= float.IsFinite(f: fill);
                        continue;
                    }

                    var values = BlockValues(block: block);
                    var (sx, sy, sz) = (Math.Min(val1: SdfLatticeBand.Edge, val2: (samples.X - (bx * SdfLatticeBand.Edge))), Math.Min(val1: SdfLatticeBand.Edge, val2: (samples.Y - (by * SdfLatticeBand.Edge))), Math.Min(val1: SdfLatticeBand.Edge, val2: (samples.Z - (bz * SdfLatticeBand.Edge))));

                    for (var z = 0; (z < sz); z++) {
                        for (var y = 0; (y < sy); y++) {
                            for (var x = 0; (x < sx); x++) {
                                var value = values[SdfLatticeBand.Local(x: x, y: y, z: z)];

                                inside |= (value < 0f);
                                outside |= (value >= 0f);
                                finite &= float.IsFinite(f: value);
                            }
                        }
                    }
                }
            }
        }
        return (inside, outside, finite);
    }

    /// <summary>Copies the samples into a whole lattice's values, x fastest: a diagnostic's or an offline reader's view.</summary>
    /// <returns>The values.</returns>
    public float[] ToWholeValues() {
        var (sx, sy, sz) = Band.Samples;
        var values = new float[(sx * sy) * sz];

        for (var z = 0; (z < sz); z++) {
            for (var y = 0; (y < sy); y++) {
                for (var x = 0; (x < sx); x++) { values[(x + (sx * (y + (sy * z))))] = Value(x: x, y: y, z: z); }
            }
        }
        return values;
    }

    /// <summary>Releases the storage.</summary>
    public void Dispose() {
        m_values.Dispose();
        m_materials.Dispose();
    }

    private int StoreIndex(int block, int local) => ((Band.SampleSlot(block: block) * SdfLatticeBand.BlockSamples) + local);
}
