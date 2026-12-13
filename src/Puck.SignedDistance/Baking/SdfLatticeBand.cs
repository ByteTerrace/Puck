using Puck.Abstractions.Memory;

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
    // Log2 of Edge, and the place within a block along an axis.
    internal const int Shift = 2;
    internal const int Mask = (Edge - 1);

    // Per block: NaN where the block was not skipped, else the value every sample of a block that stores none reads.
    private readonly float[] m_fill;
    // Per block: its samples' slot in a sample store, or -1 where it stores none.
    private readonly int[] m_sampleSlots;
    // Per block: its cells' slot in a cell store, or -1 where none is kept; and per cell slot, its block.
    private readonly int[] m_cellSlots;
    private readonly int[] m_cellBlocks;
    // The blocks along X, and along X times Y: Block's strides.
    private readonly int m_blocksX;
    private readonly int m_blocksXY;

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
        m_blocksX = Blocks.X;
        m_blocksXY = (Blocks.X * Blocks.Y);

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
    /// <summary>Gets the band's blocks, skipped or not.</summary>
    public int BlockCount => m_fill.Length;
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
    public int Block(int bx, int by, int bz) => (bx + (m_blocksX * by) + (m_blocksXY * bz));
    /// <summary>Returns the index of the block holding the sample, or the cell, at (x, y, z).</summary>
    public int BlockOf(int x, int y, int z) => BlockAt(x: x, y: y, z: z, blocksX: m_blocksX, blocksXY: m_blocksXY);
    // The index of the block holding (x, y, z) in a band of `blocksX` blocks along X and `blocksXY` in a layer: BlockOf, for
    // a reader that holds the strides itself (SdfLatticeSamples.Reader).
    internal static int BlockAt(int x, int y, int z, int blocksX, int blocksXY) => ((x >> Shift) + (blocksX * (y >> Shift)) + (blocksXY * (z >> Shift)));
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
    public struct KeptCells(SdfLatticeBand band) {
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
/// <remarks>Every sample is read through one address a block (<see cref="Address"/>), with no branch on whether its block
/// stores samples: a stored block's address is its slot's first sample with every place below
/// <see cref="SdfLatticeBand.BlockSamples"/> admitted, and any other block's is its own cell past the stored samples, which
/// holds its fill and material zero, with no place admitted, so all its samples read that one cell.</remarks>
public sealed unsafe class SdfLatticeSamples : IDisposable {
    private readonly OwnedBuffer<float> m_values;
    private readonly OwnedBuffer<int> m_materials;
    // Per block, its address (Address). Invariant: an address names a stored block's slot times BlockSamples, admitting
    // places below BlockSamples, or the cell StoredSamples plus its block, admitting none, so every read through one lies
    // within the storage; a block outside the band has no address, and the array's bounds refuse a read of one. Enforced
    // by the constructor, the one writer of the addresses and of the fill cells.
    private readonly int[] m_addressAt;
    // The storage's own addresses, fixed for its life (allocated once, at its full size, and never moved).
    private readonly float* m_valueAt;
    private readonly int* m_materialAt;

    /// <summary>Initializes the storage of a band's samples, a stored block's values and materials unspecified until
    /// written and every other block's its fill and material zero.</summary>
    /// <param name="band">The band.</param>
    /// <param name="allocator">The native allocator, or null for the process's.</param>
    /// <param name="observer">The owning job's byte account, or null for unmetered storage.</param>
    /// <exception cref="ArgumentNullException"><paramref name="band"/> is <see langword="null"/>.</exception>
    public SdfLatticeSamples(SdfLatticeBand band, IAllocator? allocator = null, IAllocationObserver? observer = null) {
        ArgumentNullException.ThrowIfNull(argument: band);

        var blocks = band.BlockCount;
        var length = checked(band.StoredSamples + blocks);

        Band = band;
        m_values = OwnedBuffer<float>.OfLength(allocator: allocator, clear: false, length: length, observer: observer);
        m_materials = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: length, observer: observer);
        m_addressAt = new int[blocks];
        m_valueAt = (float*)m_values.Pin().Pointer;
        m_materialAt = (int*)m_materials.Pin().Pointer;
        for (var block = 0; (block < blocks); block++) {
            var slot = band.SampleSlot(block: block);
            var cell = (band.StoredSamples + block);

            m_valueAt[cell] = ((slot < 0) ? band.Fill(block: block) : 0f);
            m_materialAt[cell] = 0;
            m_addressAt[block] = ((slot < 0) ? (cell << 1) : (((slot * SdfLatticeBand.BlockSamples) << 1) | 1));
        }
        Reads = new Reader(addresses: m_addressAt, blocksX: band.Blocks.X, blocksXY: (band.Blocks.X * band.Blocks.Y), materials: m_materialAt, values: m_valueAt);
    }

    /// <summary>The samples' reads (<see cref="Value"/>, <see cref="Material"/>) as a value a hot reader keeps in its own
    /// fields, so a read touches the reader, the block's address and the sample. Valid while the storage stands.</summary>
    public readonly struct Reader {
        private readonly int[] m_addresses;
        private readonly float* m_values;
        private readonly int* m_materials;
        private readonly int m_blocksX;
        private readonly int m_blocksXY;

        internal Reader(int[] addresses, float* values, int* materials, int blocksX, int blocksXY) {
            m_addresses = addresses;
            m_values = values;
            m_materials = materials;
            m_blocksX = blocksX;
            m_blocksXY = blocksXY;
        }

        /// <summary>Returns the value of the sample at (x, y, z).</summary>
        public float Value(int x, int y, int z) => m_values[IndexOf(x: x, y: y, z: z)];
        /// <summary>Returns the material of the sample at (x, y, z): zero in a block that stores none.</summary>
        public int Material(int x, int y, int z) => m_materials[IndexOf(x: x, y: y, z: z)];

        // The storage index of the sample at (x, y, z), through its block's address.
        private int IndexOf(int x, int y, int z) => At(address: m_addresses[SdfLatticeBand.BlockAt(blocksX: m_blocksX, blocksXY: m_blocksXY, x: x, y: y, z: z)], local: SdfLatticeBand.Local(x: x, y: y, z: z));
    }

    /// <summary>Gets the samples' reads as a value (<see cref="Reader"/>).</summary>
    public Reader Reads { get; }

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

        for (var z = 0; (z < samples.Z); z++) {
            for (var y = 0; (y < samples.Y); y++) {
                var row = (samples.X * (y + (samples.Y * z)));

                stored.WriteRow(materials: materials.Slice(length: samples.X, start: row), values: values.Slice(length: samples.X, start: row), x: 0, y: y, z: z);
            }
        }
        return stored;
    }

    /// <summary>Gets the band the samples follow.</summary>
    public SdfLatticeBand Band { get; }
    /// <summary>Gets the bytes the storage holds.</summary>
    public long Bytes => BytesOf(band: Band);

    /// <summary>Returns the native bytes a band's sample storage holds: a value and a material a stored sample, and a block's
    /// fill cell (its fill and material zero).</summary>
    /// <param name="band">The band.</param>
    /// <returns>The bytes.</returns>
    public static long BytesOf(SdfLatticeBand band) => (((long)band.StoredSamples + band.BlockCount) * (sizeof(float) + sizeof(int)));

    /// <summary>Returns the index of the block holding the sample at (x, y, z): <see cref="SdfLatticeBand.BlockOf"/>.</summary>
    public int BlockOf(int x, int y, int z) => Band.BlockOf(x: x, y: y, z: z);
    /// <summary>Returns a block's address: the storage index of its first sample, doubled, plus one where its block stores
    /// its samples, so a place is read at <see cref="At"/>. A block that stores none has one cell, holding its fill and
    /// material zero, which every place reads.</summary>
    /// <param name="block">The block (<see cref="SdfLatticeBand.Block"/>).</param>
    public int Address(int block) => m_addressAt[block];
    /// <summary>Returns the storage index of place <paramref name="local"/> (<see cref="SdfLatticeBand.Local"/>) in the block
    /// at <paramref name="address"/> (<see cref="Address"/>).</summary>
    public static int At(int address, int local) => ((address >> 1) + (local & (-(address & 1))));
    /// <summary>Returns whether the sample at (x, y, z) lies in a block that stores its samples.</summary>
    public bool StoresAt(int x, int y, int z) => ((m_addressAt[BlockOf(x: x, y: y, z: z)] & 1) != 0);
    /// <summary>Returns the value at a storage index (<see cref="At"/>).</summary>
    public float ValueAtIndex(int index) => m_valueAt[index];
    /// <summary>Returns the value of the sample at (x, y, z).</summary>
    public float Value(int x, int y, int z) => Reads.Value(x: x, y: y, z: z);
    /// <summary>Returns the material of the sample at (x, y, z): zero in a block that stores none.</summary>
    public int Material(int x, int y, int z) => Reads.Material(x: x, y: y, z: z);
    /// <summary>Returns a stored block's values, <see cref="SdfLatticeBand.BlockSamples"/> in place order.</summary>
    /// <param name="block">A block that stores its samples.</param>
    public Span<float> BlockValues(int block) => m_values.AsSpan(length: SdfLatticeBand.BlockSamples, start: StoreIndex(block: block, local: 0));
    /// <summary>Returns a stored block's materials, <see cref="SdfLatticeBand.BlockSamples"/> in place order.</summary>
    /// <param name="block">A block that stores its samples.</param>
    public Span<int> BlockMaterials(int block) => m_materials.AsSpan(length: SdfLatticeBand.BlockSamples, start: StoreIndex(block: block, local: 0));
    /// <summary>Reads the values of the lattice's line along an axis through (x, y, z), its coordinate along that axis
    /// ignored, one block's address a run of the line within it, when a block along it stores samples.</summary>
    /// <param name="axis">The axis, from X (0) through Z (2).</param>
    /// <param name="x">The line's X, ignored along X.</param>
    /// <param name="y">The line's Y, ignored along Y.</param>
    /// <param name="z">The line's Z, ignored along Z.</param>
    /// <param name="values">Receives the line's values, one a sample along the axis; at least that long.</param>
    /// <returns>Whether a block along the line stores samples; where none does, nothing is read, and every sample of the
    /// line reads its block's fill.</returns>
    public bool TryReadLine(int axis, int x, int y, int z, Span<float> values) {
        var n = ((axis == 0) ? Band.Samples.X : ((axis == 1) ? Band.Samples.Y : Band.Samples.Z));
        // The first block along the line, the step between blocks along it, and the place step within a block.
        var first = BlockOf(x: ((axis == 0) ? 0 : x), y: ((axis == 1) ? 0 : y), z: ((axis == 2) ? 0 : z));
        var step = Band.Block(bx: ((axis == 0) ? 1 : 0), by: ((axis == 1) ? 1 : 0), bz: ((axis == 2) ? 1 : 0));
        var placeStep = (1 << (axis * SdfLatticeBand.Shift));
        var place = SdfLatticeBand.Local(x: ((axis == 0) ? 0 : x), y: ((axis == 1) ? 0 : y), z: ((axis == 2) ? 0 : z));
        var blocks = SdfLatticeBand.BlocksAlong(samples: n);
        var stored = 0;

        values = values[..n];
        for (var block = 0; (block < blocks); block++) { stored |= m_addressAt[(first + (block * step))]; }
        if ((stored & 1) == 0) { return false; }
        for (var block = 0; (block < blocks); block++) {
            var address = m_addressAt[(first + (block * step))];
            var start = (block << SdfLatticeBand.Shift);

            for (var i = start; (i < Math.Min(val1: n, val2: (start + SdfLatticeBand.Edge))); i++) {
                values[i] = m_valueAt[At(address: address, local: (place + ((i & SdfLatticeBand.Mask) * placeStep)))];
            }
        }
        return true;
    }
    /// <summary>Writes the sample at (x, y, z), which lies in a block that stores its samples.</summary>
    public void Write(int x, int y, int z, float value, int material) {
        var at = StoreIndex(block: BlockOf(x: x, y: y, z: z), local: SdfLatticeBand.Local(x: x, y: y, z: z));

        m_values[at] = value;
        m_materials[at] = material;
    }
    /// <summary>Writes a run of samples along X from (x, y, z), each of which lies in a block that stores its samples.</summary>
    /// <param name="x">The first sample's X.</param>
    /// <param name="y">The run's Y.</param>
    /// <param name="z">The run's Z.</param>
    /// <param name="values">The run's values.</param>
    /// <param name="materials">The run's materials, one per value.</param>
    public void WriteRow(int x, int y, int z, ReadOnlySpan<float> values, ReadOnlySpan<int> materials) {
        var end = (x + values.Length);
        var row = SdfLatticeBand.Local(x: 0, y: y, z: z);

        if (materials.Length != values.Length) { throw new ArgumentException(message: "A run holds one material per value.", paramName: nameof(materials)); }
        for (var at = 0; (x < end);) {
            var first = StoreIndex(block: BlockOf(x: x, y: y, z: z), local: row);

            // The run's samples in this block: to its last column or the run's end.
            for (var stop = Math.Min(val1: end, val2: ((x | SdfLatticeBand.Mask) + 1)); (x < stop); x++, at++) {
                m_valueAt[first + (x & SdfLatticeBand.Mask)] = values[at];
                m_materialAt[first + (x & SdfLatticeBand.Mask)] = materials[at];
            }
        }
    }

    /// <summary>Returns whether some sample reads below zero and some does not, and whether every value is finite, over every
    /// sample of the lattice: a stored block's samples within the lattice and a skipped block's fill.</summary>
    /// <returns>Whether a sample lies inside, whether one lies outside, and whether all are finite.</returns>
    public (bool Inside, bool Outside, bool Finite) Signs() {
        (bool, bool, bool) result = default;
        foreach (var _ in ScanSigns((inside, outside, finite) => result = (inside, outside, finite))) { }
        return result;
    }

    public SdfLatticeSteps BeginSigns(Action<bool, bool, bool> complete) => new(ScanSigns(complete));

    private IEnumerable<bool> ScanSigns(Action<bool, bool, bool> complete) {
        var (inside, outside, finite) = (false, false, true);
        var (blocksX, blocksY, blocksZ) = Band.Blocks;
        var samples = Band.Samples;

        var seen = 0;
        for (var bz = 0; (bz < blocksZ); bz++) {
            for (var by = 0; (by < blocksY); by++) {
                for (var bx = 0; (bx < blocksX); bx++) {
                    if ((++seen & 15) == 0) { yield return false; }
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
        complete(inside, outside, finite);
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

    // The storage index of a place in a block that stores its samples; a write to any other block is refused, since its
    // samples all read its one fill cell.
    private int StoreIndex(int block, int local) {
        var address = m_addressAt[block];

        if ((address & 1) == 0) { ThrowNotStored(); }
        return ((address >> 1) + local);
    }
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowNotStored() => throw new InvalidOperationException(message: "A write reaches a block that stores no samples.");
}
