using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;
using Puck.Assets;
using Puck.Maths;
using Puck.Physics.Fields;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

namespace Puck.World;

/// <summary>One streaming cell of a scatter placement, in the placement's own frame: cells tile the placement's local
/// domain at <see cref="WorldPlacementScatter.CellSize"/>, so moving, turning or scaling the placement carries its cells
/// with it.</summary>
/// <param name="Placement">The placement's index in <see cref="WorldDefinition.Placements"/>.</param>
/// <param name="X">The cell's coordinate along the frame's +X.</param>
/// <param name="Y">The cell's coordinate along the frame's +Y; zero for a planar domain.</param>
/// <param name="Z">The cell's coordinate along the frame's +Z.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WorldScatterCellKey(int Placement, int X, int Y, int Z);
/// <summary>One generated scatter occurrence, in world fixed point.</summary>
/// <param name="Id">The 64-bit identity, independent of the cell size and of which cells are resident.</param>
/// <param name="Variant">The variant's index in the placement's variants, before any state override.</param>
/// <param name="Position">The world position.</param>
/// <param name="Rotation">The world orientation.</param>
/// <param name="Scale">The world uniform scale.</param>
/// <param name="MaterialOffset">The palette offset, never negative.</param>
/// <param name="ThinRank">What a view's thinning compares (<c>SdfMeshThin.Rank</c>), in <c>[0, 1)</c>: the sample's
/// progressive rank as a share of the density it was kept at, so thinning keeps a share of what the density kept and a
/// sparse region thins through the band as a dense one does.</param>
/// <param name="Bounds">A world box certified to hold every variant's drawn and contact shape at this transform.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WorldScatterInstance(ulong Id, int Variant, FixedVector3 Position, FixedQuaternion Rotation, FixedQ4816 Scale,
    int MaterialOffset, FixedQ4816 ThinRank, FixedAabb Bounds);
/// <summary>An immutable generated cell: its instances in thinning-rank order, each identified within the cell by its index, and
/// the union of their bounds.</summary>
public sealed class WorldScatterCell {
    /// <summary>Initializes a new instance of the <see cref="WorldScatterCell"/> class.</summary>
    /// <param name="key">The cell.</param>
    /// <param name="stamp">The input stamp it was generated against.</param>
    /// <param name="instances">The instances, which the cell keeps and never changes.</param>
    public WorldScatterCell(WorldScatterCellKey key, ulong stamp, WorldScatterInstance[] instances) {
        ArgumentNullException.ThrowIfNull(argument: instances);
        Key = key;
        Stamp = stamp;
        Instances = instances;
        var bounds = FixedAabb.Empty;

        foreach (ref readonly var instance in instances.AsSpan()) { bounds = bounds.Enclose(other: instance.Bounds); }
        Bounds = bounds;
    }

    /// <summary>Gets the cell.</summary>
    public WorldScatterCellKey Key { get; }
    /// <summary>Gets the input stamp the cell was generated against (<see cref="WorldScatterGenerator.Stamp"/>).</summary>
    public ulong Stamp { get; }
    /// <summary>Gets the instances, in thinning-rank order (<see cref="WorldScatterInstance.ThinRank"/>).</summary>
    public WorldScatterInstance[] Instances { get; }
    /// <summary>Gets the union of the instances' bounds; empty for an empty cell.</summary>
    public FixedAabb Bounds { get; }
    /// <summary>Gets the bytes the cell holds, the weight residency charges it.</summary>
    public long Bytes => (64L + (((long)Instances.Length) * System.Runtime.CompilerServices.Unsafe.SizeOf<WorldScatterInstance>()));
}
/// <summary>Reads the per-instance overrides a scatter placement's <see cref="WorldPlacementScatter.StateTable"/> holds:
/// <c>-1</c> removes an instance and a positive value picks variant <c>value - 1</c>.</summary>
public interface IWorldScatterState {
    /// <summary>Reads one instance's override, resolving the key among the keys the state already holds, so a read mints
    /// no key and allocates nothing.</summary>
    /// <param name="row">The keyed integer state row.</param>
    /// <param name="id">The instance's <see cref="WorldScatterInstance.Id"/>, whose invariant decimal spelling is the
    /// row's key.</param>
    /// <param name="value">The override, when the row holds one.</param>
    /// <returns><see langword="true"/> when the row holds an integer under the key.</returns>
    bool TryRead(string row, ulong id, out long value);
}
/// <summary>The field lattices a world's scatter programs read, by region: the authority's live lattices or a
/// presentation's published copy. Sampling reads the lattices; the owner keeps them unchanged while any generation reads
/// this instance, publishing a new instance when values move.</summary>
public sealed class WorldScatterFields {
    // The regions' stamps hashed at one set of value revisions, published whole so a reader never pairs a stamp with
    // other revisions than its own.
    private sealed record Stamped(ulong Revisions, ConcurrentDictionary<SdfSpatialRegion, ulong> Regions);
    private sealed class Binding((int Lattice, int Field)[][] rows, (string Name, FieldLattice Lattice)[] regions) : ISpatialFieldReader {
        public (int Lattice, int Field)[][] Rows { get; } = rows;
        public Stamped? Held;

        public bool TrySample(int field, in FixedVector3 position, out FixedQ4816 value) {
            foreach (var (lattice, row) in Rows[field]) {
                if (regions[lattice].Lattice.TrySampleBilinear(field: row, value: out value, worldPosition: in position)) { return true; }
            }
            value = FixedQ4816.Zero;
            return false;
        }
        public FixedInterval Bounds(int field, in FixedAabb region) {
            var bounds = FixedInterval.FromPoint(value: FixedQ4816.Zero);

            foreach (var (lattice, row) in Rows[field]) { bounds = FixedInterval.Union(first: bounds, second: regions[lattice].Lattice.Bounds(box: in region, field: row)); }
            return bounds;
        }
    }

    private readonly (string Name, FieldLattice Lattice)[] m_regions;
    private readonly ConcurrentDictionary<SdfSpatialProgram, Binding> m_bindings = new(comparer: ReferenceEqualityComparer.Instance);

    /// <summary>Initializes a new instance of the <see cref="WorldScatterFields"/> class over named lattices.</summary>
    /// <param name="regions">The lattices with their region names, which the instance reads and never changes.</param>
    public WorldScatterFields(IReadOnlyList<(string Name, FieldLattice Lattice)> regions) {
        ArgumentNullException.ThrowIfNull(argument: regions);
        m_regions = [.. regions];
    }

    /// <summary>Gets the instance with no lattices: every field reads zero.</summary>
    public static WorldScatterFields None { get; } = new(regions: []);

    /// <summary>Compiles every field lattice a definition declares at its authored seed.</summary>
    /// <param name="definition">The world definition.</param>
    /// <returns>The lattices at their initial values.</returns>
    public static WorldScatterFields Initial(WorldDefinition definition) => new(regions: Lattices(definition: definition));
    /// <summary>Compiles every field lattice a definition declares at its authored seed, in
    /// <see cref="WorldDefinition.FieldRegions"/> order, for an owner that restores delivered values into them.</summary>
    /// <param name="definition">The world definition.</param>
    /// <returns>The lattices with their region names.</returns>
    public static (string Name, FieldLattice Lattice)[] Lattices(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        var regions = new (string, FieldLattice)[definition.FieldRegions.Count];

        for (var index = 0; (index < regions.Length); index++) {
            var region = definition.FieldRegions[index];

            regions[index] = (region.Name, new FieldLattice(input: region.CompileLatticeInput(program: definition.FieldPrograms[index]), worldSeed: worldSeed));
        }
        return regions;
    }
    /// <summary>Returns a program's field reader over these lattices, its rows resolved once.</summary>
    /// <param name="program">The program.</param>
    /// <returns>The reader <see cref="SdfSpatialProgram.Evaluate"/> takes.</returns>
    public ISpatialFieldReader Bind(SdfSpatialProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);
        return m_bindings.GetOrAdd(key: program, valueFactory: static (program, regions) => {
            var rows = new (int, int)[program.Fields.Count][];

            for (var field = 0; (field < rows.Length); field++) {
                var (region, row) = SdfSpatialProgram.SplitField(field: program.Fields[field]);
                var found = new List<(int, int)>();

                for (var lattice = 0; (lattice < regions.Length); lattice++) {
                    if (((region is null) || (regions[lattice].Name == region)) && regions[lattice].Lattice.TryFieldIndex(field: out var index, name: row)) { found.Add(item: (lattice, index)); }
                }
                rows[field] = [.. found];
            }
            return new Binding(regions: regions, rows: rows);
        }, factoryArgument: m_regions);
    }
    /// <summary>Returns a content stamp of the field values a program's candidates in one region can sample: for every
    /// row it reads, the lattice cells a sample inside the row's footprint (<see cref="SdfSpatialProgram.FieldFootprints"/>)
    /// weighs (<see cref="FieldLattice.TryCellRange"/>), with where they sit. Equal stamps mean equal sampled inputs, so
    /// a cell is generated again only when a value it can read moved, and equal values give equal stamps in any instance
    /// over the same layout, so an authority and a presentation agree on a cell when they read the same values. A
    /// region's stamp is hashed again only after a row's <see cref="FieldLattice.ValueRevision"/> moved.</summary>
    /// <param name="program">The program.</param>
    /// <param name="region">The region of candidates, as <see cref="SdfSpatialProgram.DensityBounds"/> takes it.</param>
    /// <returns>The stamp; zero for a program that reads no field.</returns>
    public ulong Stamp(SdfSpatialProgram program, in SdfSpatialRegion region) {
        ArgumentNullException.ThrowIfNull(argument: program);
        if (program.Fields.Count == 0) { return 0UL; }
        var binding = (Binding)Bind(program: program);
        var revisions = ProbeHash.Create();

        foreach (var rows in binding.Rows) {
            foreach (var (lattice, field) in rows) {
                revisions.Add(value: (uint)lattice);
                revisions.Add(value: m_regions[lattice].Lattice.ValueRevision(field: field));
            }
        }
        if ((binding.Held is not { } held) || (held.Revisions != revisions.Value)) {
            held = new Stamped(Regions: new ConcurrentDictionary<SdfSpatialRegion, ulong>(), Revisions: revisions.Value);
            binding.Held = held;
        }
        if (held.Regions.TryGetValue(key: region, value: out var stamp)) { return stamp; }
        stamp = Hash(binding: binding, program: program, region: in region);
        if (held.Regions.Count >= MaxHeldRegions) { held.Regions.Clear(); }
        held.Regions[region] = stamp;
        return stamp;
    }

    /// <summary>Returns whether a marked cell lies in the cells a program's candidates in one region can sample, the
    /// cells <see cref="Stamp"/> hashes: when none does, the region's stamp is what it was before the marked cells
    /// moved, so a reader that marked every cell it changed keeps that stamp without hashing again.</summary>
    /// <param name="program">The program.</param>
    /// <param name="region">The region of candidates, as <see cref="Stamp"/> takes it.</param>
    /// <param name="marks">Each lattice's marks, in region order, or <see langword="null"/> for a lattice none of whose
    /// cells moved.</param>
    /// <returns><see langword="true"/> when the stamp may have moved; <see langword="false"/> for a program that reads
    /// no field.</returns>
    public bool Touches(SdfSpatialProgram program, in SdfSpatialRegion region, IReadOnlyList<FieldCellMarks?> marks) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: marks);
        var count = program.Fields.Count;

        if (count == 0) { return false; }
        var binding = (Binding)Bind(program: program);
        var boxes = ((count <= 16) ? stackalloc FixedAabb[count] : new FixedAabb[count]);
        var whole = ((count <= 16) ? stackalloc bool[count] : new bool[count]);

        program.FieldFootprints(boxes: boxes, region: in region, whole: whole);
        for (var field = 0; (field < count); field++) {
            foreach (var (lattice, row) in binding.Rows[field]) {
                if ((lattice >= marks.Count) || (marks[lattice] is not { } marked)) { continue; }
                if (m_regions[lattice].Lattice.TryCellRange(box: (whole[field] ? FixedAabb.Everywhere : boxes[field]), outside: out _, range: out var range) &&
                    marked.AnyIn(field: row, range: in range)) { return true; }
            }
        }
        return false;
    }

    // The most region stamps one set of revisions keeps before starting over, so fields that never move hold a bounded
    // table however many cells are visited.
    private const int MaxHeldRegions = 16_384;

    // Chains XxHash3 over each row's footprint: a header naming the row, the lattice and the cell range, then the range's
    // values a row of cells at a time, raw. A row whose footprint is unbounded is read over the whole lattice.
    private ulong Hash(Binding binding, SdfSpatialProgram program, in SdfSpatialRegion region) {
        var count = program.Fields.Count;
        var boxes = ((count <= 16) ? stackalloc FixedAabb[count] : new FixedAabb[count]);
        var whole = ((count <= 16) ? stackalloc bool[count] : new bool[count]);
        Span<int> header = stackalloc int[9];
        var hash = 0UL;

        program.FieldFootprints(boxes: boxes, region: in region, whole: whole);
        for (var field = 0; (field < count); field++) {
            foreach (var (lattice, row) in binding.Rows[field]) {
                var values = m_regions[lattice].Lattice;
                var read = values.TryCellRange(box: (whole[field] ? FixedAabb.Everywhere : boxes[field]), outside: out _, range: out var range);

                header[0] = field; header[1] = lattice; header[2] = (read ? 1 : 0);
                header[3] = range.X0; header[4] = range.X1; header[5] = range.Y0; header[6] = range.Y1; header[7] = range.Z0; header[8] = range.Z1;
                hash = System.IO.Hashing.XxHash3.HashToUInt64(seed: unchecked((long)hash), source: MemoryMarshal.AsBytes(span: header));
                if (!read) { continue; }
                WorldScatterWork.StampHashed(cells: ((range.X1 - range.X0 + 1) * (range.Y1 - range.Y0 + 1) * (range.Z1 - range.Z0 + 1)));
                for (var y = range.Y0; (y <= range.Y1); y++) {
                    for (var z = range.Z0; (z <= range.Z1); z++) {
                        var cells = values.Row(field: row, layer: y, z: z)[range.X0..(range.X1 + 1)];

                        hash = System.IO.Hashing.XxHash3.HashToUInt64(seed: unchecked((long)hash), source: MemoryMarshal.AsBytes(span: cells));
                    }
                }
            }
        }
        return hash;
    }
}
/// <summary>A world's scatter generator: each scatter placement compiled once, from which any cell is generated on
/// demand as a pure function of the definition, the cell and the field values, in Q48.16 with seeded integer hashes, so
/// the authority and every presentation generate the same instances. <see cref="Of"/> answers one generator for every
/// definition whose scatter placements compile from the same inputs at the same indices, so a document that changes
/// other rows (a deal, a response, a state edit) keeps its generator and the cells generated from it.</summary>
public sealed class WorldScatterGenerator {
    internal sealed class Entry {
        // What the entry was compiled from beside its row, which holds it (Entries): the world seed, the creations its
        // variants show, and the row's frame and ground below. An entry stands for a definition that gives all of them
        // again (StandsFor).
        public required ulong WorldSeed;
        public required WorldPrototype[] Creations;
        // The generator the entry was last compiled into, which answers for any definition that gives every one of its
        // entries again.
        public WorldScatterGenerator? Owner;
        public required WorldPlacement Placement;
        public required WorldPlacementScatter Scatter;
        public required CompiledPlacementFrame Frame;
        public required ulong Salt;
        public required uint Seed;
        public required SdfSpatialProgram? Program;
        public required WorldScatterPrototypeVariant[] Variants;
        public required FixedQ4816[] VariantRadii;
        public required FixedQ4816[] MinScales;
        public required FixedQ4816[] MaxScales;
        public required FixedQ4816[] Thresholds;
        public required FixedQ4816 CellSize;
        public required FixedQ4816 Spacing;
        public required FixedAabb Domain;
        public required FixedQ4816 Inner;
        public required FixedQ4816 Outer;
        public required FixedQ4816 Radius;
        public required FixedQ4816 Align;
        public required FixedQ4816 YawRange;
        public required FixedQ4816 MaxTilt;
        public required FixedQ4816 CurvatureStep;
        public required SdfFieldEvaluator? Ground;
        public required WorldSurfaceProjection? Projection;
        public required FixedQ4816 ScaleCap;
        public required FixedQ4816 OffsetCap;
        public required FixedQ4816 Reach;
        // How far a candidate can move from its sample before the program reads it (RegionOf).
        public required FixedQ4816 Travel;
        public required string? StateTable;
        public bool Planar => (Scatter.Domain == WorldScatterDomainKind.Planar);
        public bool Radial => (Scatter.Domain == WorldScatterDomainKind.Radial);

        // Whether compiling the entry's row in a definition would read what this entry was compiled from: the frame
        // by value, the creations and the ground by identity (a ground is one evaluator per set of target stamps,
        // WorldPlacementStamp.GroundOf). Everything else an entry holds comes from its row.
        public bool StandsFor(WorldDefinition definition, IReadOnlyDictionary<string, CompiledPlacementFrame> frames, ulong worldSeed) {
            if ((WorldSeed != worldSeed) || (FrameOf(definition: definition, frames: frames, placement: Placement) != Frame)) { return false; }
            for (var variant = 0; (variant < Variants.Length); variant++) {
                if (!ReferenceEquals(objA: WorldDefinitionRows.FindCreation(creations: definition.Creations, id: Variants[variant].PrototypeId), objB: Creations[variant])) { return false; }
            }
            return ReferenceEquals(objA: ((Placement.Surface is not null) ? WorldPlacementStamp.GroundOf(definition: definition, placement: Placement) : null), objB: Ground);
        }
    }

    private static CompiledPlacementFrame FrameOf(WorldDefinition definition, IReadOnlyDictionary<string, CompiledPlacementFrame> frames, WorldPlacement placement) =>
        (frames.TryGetValue(key: placement.Id, value: out var compiled) ? compiled : WorldPlacementStamp.ResolveFrame(definition: definition, row: placement));

    private static readonly WorldDocumentDerivedTable<WorldScatterGenerator> Generators = new();
    private static readonly FixedQ4816 RadiansToDegrees = FixedQ4816.FromDouble(value: (180.0 / Math.PI));
    private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.5);
    private static readonly FixedQ4816 MinimumScale = FixedQ4816.FromDouble(value: 0.01);
    private static readonly FixedQ4816 Ninety = FixedQ4816.FromInteger(value: 90L);
    // The certified caps a program's scale and offset are clamped to where their interval bounds are unbounded, so every
    // instance stays inside the placement's reach: a scale factor of sixteen, and one cell in each axis.
    private static readonly FixedQ4816 UnboundedScaleCap = FixedQ4816.FromInteger(value: 16L);

    // Each scatter row's compiled entry, held against the row for as long as the rest of what it was compiled from
    // stands (Entry.StandsFor): a placement row is replaced, never changed in place, so a document that shares the
    // row with another shares its entry.
    private static readonly CodeDerivedTable<WorldPlacement, Entry> Entries = new();

    // The entries by placement index, one past the last scatter placement long.
    private readonly Entry?[] m_entries;
    private readonly int[] m_placements;

    private WorldScatterGenerator(Entry?[] entries, int[] placements) {
        m_entries = entries;
        m_placements = placements;
    }

    // The generator of a definition's scatter rows: the one their entries already make up when every entry stands
    // and is its own at the same index, since a cell's key names its placement by index; otherwise a new one over the
    // entries that stand and the rows compiled now.
    private static WorldScatterGenerator Derive(WorldDefinition definition) {
        var placements = definition.Placements;
        var inputs = (Definition: definition, Frames: definition.PlacementFrames, WorldSeed: (definition.Generation?.WorldSeed ?? 0UL));
        var indices = new List<int>();
        var entries = new List<Entry>();

        for (var index = 0; (index < placements.Count); index++) {
            if (placements[index] is not { Scatter: not null } placement) { continue; }
            indices.Add(item: index);
            entries.Add(item: Entries.GetValue(key: placement, state: inputs,
                derive: static (row, inputs) => Compile(definition: inputs.Definition, frames: inputs.Frames, placement: row, worldSeed: inputs.WorldSeed),
                holds: static (held, row, inputs) => held.StandsFor(definition: inputs.Definition, frames: inputs.Frames, worldSeed: inputs.WorldSeed)));
        }
        if ((entries.Count > 0) && (Volatile.Read(location: ref entries[0].Owner) is { } owner) && owner.Holds(entries: entries, indices: indices)) { return owner; }
        var byIndex = new Entry?[((indices.Count == 0) ? 0 : (indices[^1] + 1))];

        for (var at = 0; (at < indices.Count); at++) { byIndex[indices[at]] = entries[at]; }
        var generator = new WorldScatterGenerator(entries: byIndex, placements: [.. indices]);

        foreach (var entry in entries) { Volatile.Write(location: ref entry.Owner, value: generator); }
        return generator;
    }
    private bool Holds(List<Entry> entries, List<int> indices) {
        if (m_placements.Length != indices.Count) { return false; }
        for (var at = 0; (at < m_placements.Length); at++) {
            if ((m_placements[at] != indices[at]) || !ReferenceEquals(objA: m_entries[indices[at]], objB: entries[at])) { return false; }
        }
        return true;
    }

    /// <summary>Returns a definition's generator: the one already made for any definition whose scatter rows, with
    /// their frames, creations, grounds and world seed, are the same at the same indices, otherwise one compiled from
    /// the definition.</summary>
    /// <param name="definition">The world definition.</param>
    /// <returns>The generator.</returns>
    public static WorldScatterGenerator Of(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        return Generators.GetValue(definition: definition, derive: static d => Derive(definition: d));
    }
    /// <summary>Returns whether a definition declares any scatter placement, without compiling a generator.</summary>
    /// <param name="definition">The world definition.</param>
    /// <param name="solidOnly">Whether only a scatter placement with a <see cref="WorldPlacement.Solid"/> counts.</param>
    /// <returns><see langword="true"/> when one does.</returns>
    public static bool Declares(WorldDefinition definition, bool solidOnly = false) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        foreach (var placement in definition.Placements) {
            if ((placement?.Scatter is not null) && (!solidOnly || (placement.Solid is not null))) { return true; }
        }
        return false;
    }

    /// <summary>Gets the indices in <see cref="WorldDefinition.Placements"/> of the scatter placements.</summary>
    public IReadOnlyList<int> Placements => m_placements;
    /// <summary>Returns a scatter placement's row.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <returns>The row.</returns>
    public WorldPlacement Placement(int placement) => EntryOf(placement: placement).Placement;
    /// <summary>Returns a scatter placement's variants, the primary prototype alone when it declares none.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <returns>The variants, indexed by <see cref="WorldScatterInstance.Variant"/>.</returns>
    public IReadOnlyList<WorldScatterPrototypeVariant> Variants(int placement) => EntryOf(placement: placement).Variants;
    /// <summary>Returns a scatter placement's override row, or <see langword="null"/>.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <returns>The row's name.</returns>
    public string? StateTable(int placement) => EntryOf(placement: placement).StateTable;
    /// <summary>Returns how far, in metres, any instance's bounds can reach beyond the world box of the cell that
    /// generated it: the variants' extent at the largest scale the program and frame allow, the program's offset and the
    /// surface projection's travel.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <returns>The reach.</returns>
    public FixedQ4816 Reach(int placement) => EntryOf(placement: placement).Reach;
    /// <summary>Returns a world box that holds every instance's bounds a placement can generate: its domain in the world,
    /// grown by <see cref="Reach"/>.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <returns>The box.</returns>
    public FixedAabb Extent(int placement) {
        var entry = EntryOf(placement: placement);

        return ToWorld(entry: entry, local: in entry.Domain).Grow(margin: entry.Reach);
    }
    /// <summary>Returns the input stamp a cell is generated against for some field values: a stamp of only the field
    /// values its candidates can sample (<see cref="WorldScatterFields.Stamp"/>), so a field edit moves the stamps of the
    /// cells that read it and no others.</summary>
    /// <param name="key">The cell.</param>
    /// <param name="fields">The field values.</param>
    /// <returns>The stamp; zero for a cell whose program reads no field, or a cell outside the domain.</returns>
    public ulong Stamp(WorldScatterCellKey key, WorldScatterFields fields) {
        ArgumentNullException.ThrowIfNull(argument: fields);
        var entry = EntryOf(placement: key.Placement);

        return (TryLocalCell(entry: entry, key: key, box: out var local) ? StampOf(entry: entry, fields: fields, local: in local) : 0UL);
    }
    /// <summary>Returns whether a marked field cell lies in the cells a cell's stamp reads
    /// (<see cref="WorldScatterFields.Touches"/>), so a cell none of whose read cells moved keeps its stamp.</summary>
    /// <param name="key">The cell.</param>
    /// <param name="fields">The field values.</param>
    /// <param name="marks">Each lattice's marks, in region order, or <see langword="null"/> for a lattice none of whose
    /// cells moved.</param>
    /// <returns><see langword="true"/> when the cell's stamp may have moved.</returns>
    public bool StampTouches(WorldScatterCellKey key, WorldScatterFields fields, IReadOnlyList<FieldCellMarks?> marks) {
        ArgumentNullException.ThrowIfNull(argument: fields);
        var entry = EntryOf(placement: key.Placement);

        return ((entry.Program is { Fields.Count: > 0 } program) && TryLocalCell(entry: entry, key: key, box: out var local) &&
            fields.Touches(marks: marks, program: program, region: RegionOf(entry: entry, local: in local)));
    }
    /// <summary>Returns whether a placement's program reads a field row.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <returns><see langword="true"/> when its cells change with field values.</returns>
    public bool ReadsFields(int placement) => (EntryOf(placement: placement).Program is { Fields.Count: > 0 });
    /// <summary>Returns the world box a cell samples in, before projection and the instances' own extent.</summary>
    /// <param name="key">The cell.</param>
    /// <returns>The box; empty for a cell outside the domain.</returns>
    public FixedAabb CellBox(WorldScatterCellKey key) {
        var entry = EntryOf(placement: key.Placement);

        return (TryLocalCell(entry: entry, key: key, box: out var local) ? ToWorld(entry: entry, local: in local) : FixedAabb.Empty);
    }
    /// <summary>Returns the cell of a placement's grid a world point lies in, inside the domain or not, and the world box
    /// of the whole cell: what a reader that streams around a point quantizes the point to, so it streams anew only when
    /// the point crosses into another cell.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <param name="point">The world point.</param>
    /// <param name="box">The world box holding the whole cell, unclipped by the domain.</param>
    /// <returns>The cell.</returns>
    public WorldScatterCellKey CellAt(int placement, in FixedVector3 point, out FixedAabb box) {
        var entry = EntryOf(placement: placement);
        var local = entry.Frame.ToLocal(point: point);
        var size = entry.CellSize.Value;
        var key = new WorldScatterCellKey(Placement: placement, X: (int)local.X.Value.FloorDivide(divisor: size),
            Y: (entry.Planar ? 0 : (int)local.Y.Value.FloorDivide(divisor: size)), Z: (int)local.Z.Value.FloorDivide(divisor: size));

        box = ToWorld(entry: entry, local: LocalCell(entry: entry, key: key));
        return key;
    }
    /// <summary>Returns every cell of a placement whose instances can reach a world box, in ascending y, then z, then x,
    /// enumerated without allocation.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <param name="box">The world box.</param>
    /// <returns>The cells.</returns>
    public TouchingCells CellsTouching(int placement, in FixedAabb box) {
        if (box.IsEmpty) { return default; }
        var entry = EntryOf(placement: placement);
        var local = ToLocal(entry: entry, world: box.Grow(margin: entry.Reach));
        var min = FixedVector3.Max(left: local.Minimum, right: entry.Domain.Minimum);
        var max = FixedVector3.Min(left: local.Maximum, right: entry.Domain.Maximum);

        if ((max.X < min.X) || (max.Y < min.Y) || (max.Z < min.Z)) { return default; }
        var size = entry.CellSize.Value;
        var (y0, y1) = (entry.Planar ? (0L, 0L) : (min.Y.Value.FloorDivide(divisor: size), max.Y.Value.FloorDivide(divisor: size)));

        return new TouchingCells(entry: entry, placement: placement, x0: min.X.Value.FloorDivide(divisor: size), x1: max.X.Value.FloorDivide(divisor: size),
            y0: y0, y1: y1, z0: min.Z.Value.FloorDivide(divisor: size), z1: max.Z.Value.FloorDivide(divisor: size));
    }

    /// <summary>The cells of one placement a box reaches (<see cref="CellsTouching"/>), walked as they are
    /// enumerated.</summary>
    public struct TouchingCells {
        private readonly Entry? m_entry;
        private readonly int m_placement;
        private readonly long m_x0;
        private readonly long m_x1;
        private readonly long m_y1;
        private readonly long m_z0;
        private readonly long m_z1;
        private long m_x;
        private long m_y;
        private long m_z;

        internal TouchingCells(Entry entry, int placement, long x0, long x1, long y0, long y1, long z0, long z1) {
            (m_entry, m_placement, m_x0, m_x1, m_y1, m_z0, m_z1) = (entry, placement, x0, x1, y1, z0, z1);
            (m_x, m_y, m_z) = ((x0 - 1L), y0, z0);
        }

        /// <summary>Gets the cell the enumeration stands on.</summary>
        public WorldScatterCellKey Current { readonly get; private set; }

        /// <summary>Returns this enumeration, so the cells are read with <see langword="foreach"/>.</summary>
        /// <returns>The enumeration.</returns>
        public readonly TouchingCells GetEnumerator() => this;
        /// <summary>Advances to the next cell the box reaches.</summary>
        /// <returns><see langword="true"/> when <see cref="Current"/> holds a cell; <see langword="false"/> past the last.</returns>
        public bool MoveNext() {
            if (m_entry is not { } entry) { return false; }
            while (true) {
                if (m_x < m_x1) {
                    m_x++;
                } else if (m_z < m_z1) {
                    (m_x, m_z) = (m_x0, (m_z + 1L));
                } else if (m_y < m_y1) {
                    (m_x, m_z, m_y) = (m_x0, m_z0, (m_y + 1L));
                } else {
                    return false;
                }

                var key = new WorldScatterCellKey(Placement: m_placement, X: (int)m_x, Y: (int)m_y, Z: (int)m_z);

                if (TryLocalCell(entry: entry, key: key, box: out _)) {
                    Current = key;
                    return true;
                }
            }
        }
    }
    /// <summary>Generates one cell: a pure function of the definition, the cell and the field values.</summary>
    /// <param name="key">The cell.</param>
    /// <param name="fields">The field values the program reads.</param>
    /// <returns>The cell, stamped with <see cref="Stamp"/> of <paramref name="fields"/>.</returns>
    public WorldScatterCell Generate(WorldScatterCellKey key, WorldScatterFields fields) {
        ArgumentNullException.ThrowIfNull(argument: fields);
        var entry = EntryOf(placement: key.Placement);

        if (!TryLocalCell(entry: entry, key: key, box: out var local)) { return new WorldScatterCell(instances: [], key: key, stamp: 0UL); }
        var stamp = StampOf(entry: entry, fields: fields, local: in local);
        var reader = ((entry.Program is { } program) ? fields.Bind(program: program) : null);
        var maxRank = FixedQ4816.One;

        // A cell whose density the program cannot raise above zero anywhere is skipped whole; elsewhere only the samples
        // ranked below the density's upper bound are drawn, since a candidate is kept only while its rank is below it.
        if (entry.Program is { HasDensity: true } densityProgram) {
            var density = densityProgram.DensityBounds(fields: reader, region: RegionOf(entry: entry, local: in local));

            if (density.Upper <= FixedQ4816.Zero) { return new WorldScatterCell(instances: [], key: key, stamp: stamp); }
            maxRank = density.Upper;
        }
        using var kept = ScratchContext.OfThread.List<WorldScatterInstance>();

        if (entry.Planar) {
            foreach (var sample in ProgressiveBlueNoise.Region2D(maxRank: maxRank, maxX: local.Maximum.X, maxZ: local.Maximum.Z, minX: local.Minimum.X,
                minZ: local.Minimum.Z, seed: entry.Seed, spacing: entry.Spacing)) {
                if (TryBuild(entry: entry, fields: reader, id: sample.CanonicalId, instance: out var built, local: new FixedVector3(X: sample.X, Y: FixedQ4816.Zero, Z: sample.Z), rank: sample.Rank)) { kept.Add(item: built); }
            }
        } else {
            foreach (var sample in ProgressiveBlueNoise.Region3D(max: local.Maximum, maxRank: maxRank, min: local.Minimum, seed: entry.Seed, spacing: entry.Spacing)) {
                var candidate = sample.Position;

                if (entry.Radial) {
                    var radius = candidate.Length;

                    if ((radius < entry.Inner) || (radius >= entry.Outer) || (radius == FixedQ4816.Zero)) { continue; }
                    // A shell thinner than the spacing is a surface: its band of samples is laid onto the sphere itself.
                    if ((entry.Outer - entry.Inner) <= entry.Spacing) { candidate = (candidate * (entry.Radius / radius)); }
                }
                if (TryBuild(entry: entry, fields: reader, id: sample.CanonicalId, instance: out var built, local: candidate, rank: sample.Rank)) { kept.Add(item: built); }
            }
        }
        kept.Span.Sort(comparer: default(RankThenId));

        var count = Math.Min(val1: kept.Count, val2: entry.Scatter.MaxPerCell);

        return new WorldScatterCell(instances: kept.Span[..count].ToArray(), key: key, stamp: stamp);
    }
    // Orders instances by thinning rank, ties by identity: a total order over distinct identities, so every run keeps the
    // same instances when a cell holds more than its cap, and the cap keeps those a view's thinning keeps longest.
    private readonly struct RankThenId : IComparer<WorldScatterInstance> {
        public int Compare(WorldScatterInstance x, WorldScatterInstance y) => ((x.ThinRank.CompareTo(other: y.ThinRank) is var rank and not 0) ? rank : x.Id.CompareTo(value: y.Id));
    }
    /// <summary>Applies a placement's state override to one instance.</summary>
    /// <param name="placement">The placement's index.</param>
    /// <param name="instance">The instance.</param>
    /// <param name="state">The override reader, or <see langword="null"/> to read none.</param>
    /// <param name="variant">The variant the instance shows.</param>
    /// <returns><see langword="false"/> when the override removes the instance.</returns>
    public bool TryOverride(int placement, in WorldScatterInstance instance, IWorldScatterState? state, out int variant) {
        var entry = EntryOf(placement: placement);

        variant = instance.Variant;
        if ((entry.StateTable is not { } row) || (state is null)) { return true; }
        if (!state.TryRead(id: instance.Id, row: row, value: out var value)) { return true; }
        if (value < 0L) { return false; }
        if (value > 0L) { variant = (int)((value - 1L) % entry.Variants.Length); }
        return true;
    }

    private Entry EntryOf(int placement) => ((((uint)placement) < ((uint)m_entries.Length)) && (m_entries[placement] is { } entry))
        ? entry
        : throw new ArgumentOutOfRangeException(paramName: nameof(placement), message: $"Placement {placement} declares no scatter.");
    private static FixedAabb ToWorld(Entry entry, in FixedAabb local) => FixedAabb.AboutOriented(
        center: entry.Frame.ToWorld(point: local.Center), halfExtent: (local.Extent * entry.Frame.FixedScale), rotation: entry.Frame.FixedRotation);
    private static FixedAabb ToLocal(Entry entry, in FixedAabb world) => FixedAabb.AboutOriented(
        center: entry.Frame.ToLocal(point: world.Center), halfExtent: (world.Extent / entry.Frame.FixedScale), rotation: entry.Frame.FixedRotation.Conjugate());
    // The cell's local sampling box clipped to the domain; false outside it, or for a radial cell the shell misses.
    private static bool TryLocalCell(Entry entry, WorldScatterCellKey key, out FixedAabb box) {
        var whole = LocalCell(entry: entry, key: key);

        box = new FixedAabb(Maximum: FixedVector3.Min(left: whole.Maximum, right: entry.Domain.Maximum), Minimum: FixedVector3.Max(left: whole.Minimum, right: entry.Domain.Minimum));
        if ((entry.Planar && (key.Y != 0)) || (box.Maximum.X <= box.Minimum.X) || (box.Maximum.Z <= box.Minimum.Z) || (!entry.Planar && (box.Maximum.Y <= box.Minimum.Y))) { return false; }
        if (!entry.Radial) { return true; }
        // The distances from the frame's origin the box spans, against the shell [inner, outer).
        var nearest = box.DistanceTo(point: FixedVector3.Zero);
        var farthest = FixedVector3.Max(left: FixedVector3.Abs(value: box.Minimum), right: FixedVector3.Abs(value: box.Maximum)).Length;

        return ((nearest < entry.Outer) && (farthest >= entry.Inner));
    }
    // A cell's whole local box, unclipped by the domain; a planar cell spans the domain's height.
    private static FixedAabb LocalCell(Entry entry, WorldScatterCellKey key) {
        var size = (Int128)entry.CellSize.Value;
        FixedQ4816 At(long cell) => FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (size * cell)));

        return new FixedAabb(
            Maximum: new FixedVector3(X: At(cell: (key.X + 1L)), Y: (entry.Planar ? entry.Domain.Maximum.Y : At(cell: (key.Y + 1L))), Z: At(cell: (key.Z + 1L))),
            Minimum: new FixedVector3(X: At(cell: key.X), Y: (entry.Planar ? entry.Domain.Minimum.Y : At(cell: key.Y)), Z: At(cell: key.Z))
        );
    }
    // The one stamp of a cell inside the domain, which Stamp and Generate both answer.
    private static ulong StampOf(Entry entry, WorldScatterFields fields, in FixedAabb local) =>
        ((entry.Program is { Fields.Count: > 0 } program) ? fields.Stamp(program: program, region: RegionOf(entry: entry, local: in local)) : 0UL);
    // The inputs every candidate of a cell is evaluated at: its sampling box grown by how far a candidate can move
    // before the program reads it, the projection's travel and, on a radial shell, the depth a candidate can be laid
    // or landed across.
    private static SdfSpatialRegion RegionOf(Entry entry, in FixedAabb local) {
        var world = ToWorld(entry: entry, local: in local);
        var projected = world.Grow(margin: entry.Travel);

        return new SdfSpatialRegion(
            Altitude: (entry.Radial ? FixedInterval.Entire : new FixedInterval(lower: projected.Minimum.Y, upper: projected.Maximum.Y)),
            Box: projected,
            LocalBox: ToLocal(entry: entry, world: in projected),
            Rank: new FixedInterval(lower: FixedQ4816.Zero, upper: FixedQ4816.One),
            Seed: entry.Seed,
            Slope: ((entry.Ground is null) ? FixedInterval.FromPoint(value: FixedQ4816.Zero) : new FixedInterval(lower: FixedQ4816.Zero, upper: Ninety))
        );
    }
    private static bool TryBuild(Entry entry, FixedVector3 local, ulong id, FixedQ4816 rank, ISpatialFieldReader? fields, out WorldScatterInstance instance) {
        instance = default;
        var frame = entry.Frame;
        var candidate = frame.ToWorld(point: local);
        var up = (entry.Radial ? frame.FixedRotation.Rotate(vector: local.Normalize()) : FixedVector3.UnitY);
        var position = candidate;
        var normal = up;
        var hasSurface = false;
        var curvature = FixedQ4816.Zero;
        var material = 0;
        var mixed = InvertibleBitMix.Mix64(value: (entry.Salt ^ id));

        if ((entry.Ground is { } ground) && (entry.Projection is { } projection)) {
            var outcome = (entry.Radial
                ? projection.Project(direction: -up, facing: up, field: ground, from: (frame.FixedPosition + (up * ((entry.Outer * frame.FixedScale) + projection.FromOffset.Length))),
                    hit: out var hit, origin: candidate, reach: (((entry.Outer - entry.Inner) * frame.FixedScale) + projection.Reach))
                : projection.Project(facing: up, field: ground, hit: out hit, origin: candidate));

            if (outcome == WorldSurfaceProjectionOutcome.TooSteep) { return false; }
            if (outcome == WorldSurfaceProjectionOutcome.Landed) {
                hasSurface = true;
                normal = hit.Normal;
                position = projection.Root(hit: in hit);
                if (entry.Program is { ReadsCurvature: true }) {
                    _ = ground.TryMeanCurvature(meanCurvature: out curvature, point: FixedPosition.FromLocal(local: hit.Point), step: entry.CurvatureStep, unitNormal: hit.Normal);
                }
                if (entry.Program is { ReadsMaterial: true }) {
                    _ = ground.TryDistance(distance: out _, material: out material, position: FixedPosition.FromLocal(local: hit.Point));
                }
            } else if (projection.RequireHit) {
                return false;
            }
        }
        var facing = FixedQ4816.Clamp(maximum: FixedQ4816.One, minimum: -FixedQ4816.One, value: FixedVector3.Dot(left: normal, right: up));
        var slope = (hasSurface ? (FixedQ4816.Acos(value: facing) * RadiansToDegrees) : FixedQ4816.Zero);
        SdfSpatialResult result = default;

        if (entry.Program is { } program) {
            var context = new SdfSpatialContext(
                Altitude: (entry.Radial ? ((position - frame.FixedPosition).Length - (entry.Radius * frame.FixedScale)) : position.Y),
                CellId: mixed, Curvature: curvature, Depth: FixedQ4816.Zero, Footprint: FixedQ4816.Zero, HasSurface: hasSurface,
                LocalPosition: frame.ToLocal(point: position), Material: material, Normal: normal, Position: position, Rank: rank,
                Seed: entry.Seed, Slope: slope, Up: up);

            result = program.Evaluate(context: in context, fields: fields);
            if (rank >= result.Density) { return false; }
            if (result.HasOffset) {
                var cap = entry.OffsetCap;

                position += new FixedVector3(X: FixedQ4816.Clamp(value: result.Offset.X, minimum: -cap, maximum: cap),
                    Y: FixedQ4816.Clamp(value: result.Offset.Y, minimum: -cap, maximum: cap), Z: FixedQ4816.Clamp(value: result.Offset.Z, minimum: -cap, maximum: cap));
            }
        }
        var lo = unchecked((uint)mixed);
        var hi = unchecked((uint)(mixed >> 32));
        var variant = 0;

        if (result.HasVariant) {
            variant = (int)Math.Clamp(value: (FixedQ4816.Floor(value: result.Variant).Value >> FixedQ4816.FractionBitCount), min: 0L, max: (entry.Variants.Length - 1L));
        } else if (entry.Variants.Length > 1) {
            var pick = Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: (entry.Seed ^ 0x11111111u));

            while ((variant < (entry.Thresholds.Length - 1)) && (pick > entry.Thresholds[variant])) { variant++; }
        }
        var variantScale = FixedQ4816.Lerp(amount: Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: (entry.Seed ^ 0x22222222u)), from: entry.MinScales[variant], to: entry.MaxScales[variant]);
        var programScale = (result.HasScale ? FixedQ4816.Clamp(value: result.Scale, minimum: MinimumScale, maximum: entry.ScaleCap) : FixedQ4816.One);
        var scale = FixedQ4816.Max(x: MinimumScale, y: ((frame.FixedScale * variantScale) * programScale));
        var rotation = (entry.Radial ? FixedQuaternion.FromTo(from: FixedVector3.UnitY, to: up) : FixedQuaternion.Identity);
        var axis = FixedVector3.Cross(left: up, right: normal);

        if (hasSurface && (entry.Align > FixedQ4816.Zero) && (axis.LengthSquared > FixedQ4816.Zero)) {
            rotation = (FixedQuaternion.FromAxisAngle(angle: (FixedQ4816.Acos(value: facing) * entry.Align), axis: axis.Normalize()) * rotation).Normalize();
        }
        var tilt = (result.HasTilt
            ? FixedQ4816.FromDegrees(degrees: result.Tilt)
            : ((entry.MaxTilt > FixedQ4816.Zero) ? (Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: (entry.Seed ^ 0x33333333u)) * entry.MaxTilt) : FixedQ4816.Zero));

        if (tilt != FixedQ4816.Zero) {
            var (sin, cos) = FixedQ4816.SinCos(angle: (Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: (entry.Seed ^ 0x44444444u)) * FixedQ4816.Tau));
            var tiltAxis = rotation.Rotate(vector: new FixedVector3(X: cos, Y: FixedQ4816.Zero, Z: sin));

            if (tiltAxis.LengthSquared > FixedQ4816.Zero) { rotation = (FixedQuaternion.FromAxisAngle(angle: tilt, axis: tiltAxis.Normalize()) * rotation).Normalize(); }
        }
        var yaw = (frame.FixedYawRadians + (result.HasYaw
            ? FixedQ4816.FromDegrees(degrees: result.Yaw)
            : ((entry.YawRange > FixedQ4816.Zero) ? ((Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: (entry.Seed ^ 0x55555555u)) - Half) * entry.YawRange) : FixedQ4816.Zero)));

        if (yaw != FixedQ4816.Zero) {
            var yawAxis = rotation.Rotate(vector: FixedVector3.UnitY);

            if (yawAxis.LengthSquared > FixedQ4816.Zero) { rotation = (FixedQuaternion.FromAxisAngle(angle: yaw, axis: yawAxis.Normalize()) * rotation).Normalize(); }
        }
        var offset = (entry.Variants[variant].MaterialOffset + (result.HasMaterialOffset ? result.MaterialOffset : 0));
        // Bounds hold every variant, since a state override can show any of them at this transform.
        var extent = FixedQ4816.Zero;

        foreach (var radius in entry.VariantRadii) { extent = FixedQ4816.Max(x: extent, y: radius); }
        // The density kept the sample only while its rank lay below it, so the share is below one; a placement with no
        // program keeps every sample, at a density of one.
        var kept = ((entry.Program is null) ? FixedQ4816.One : result.Density);

        instance = new WorldScatterInstance(Bounds: FixedAabb.Around(center: position, radius: (extent * scale)), Id: mixed, MaterialOffset: Math.Max(val1: 0, val2: offset),
            Position: position, Rotation: rotation, Scale: scale, ThinRank: (rank / kept), Variant: variant);
        return true;
    }
    private static Entry Compile(WorldDefinition definition, IReadOnlyDictionary<string, CompiledPlacementFrame> frames, WorldPlacement placement, ulong worldSeed) {
        var scatter = placement.Scatter!;
        var frame = FrameOf(definition: definition, frames: frames, placement: placement);
        var salt = ProbeHash.Create();

        salt.Add(value: worldSeed);
        salt.Add(value: placement.Id);
        salt.Add(value: scatter.Seed);
        var program = ((scatter.Program is { } definitionProgram) ? SdfSpatialProgram.Of(definition: definitionProgram) : null);
        WorldScatterPrototypeVariant[] variants = ((scatter.Variants is { Count: > 0 } authored) ? [.. authored] : [new WorldScatterPrototypeVariant(PrototypeId: placement.PrototypeId)]);
        var creations = new WorldPrototype[variants.Length];
        var radii = new FixedQ4816[variants.Length];
        var minScales = new FixedQ4816[variants.Length];
        var maxScales = new FixedQ4816[variants.Length];
        var thresholds = new FixedQ4816[variants.Length];
        var total = FixedQ4816.Zero;
        var largest = FixedQ4816.Zero;

        for (var i = 0; (i < variants.Length); i++) {
            var creation = (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: variants[i].PrototypeId)
                ?? throw new InvalidOperationException(message: $"Scatter placement '{placement.Id}' names the missing creation '{variants[i].PrototypeId}'."));

            creations[i] = creation;
            radii[i] = CreationStampEmitter.ContactReach(document: creation.EngineDocument, margin: (placement.Solid?.Margin ?? 0f));
            if (radii[i] == FixedQ4816.MaxValue) { throw new InvalidOperationException(message: $"Scatter placement '{placement.Id}' shows '{variants[i].PrototypeId}', which has no finite bound."); }
            minScales[i] = FixedQ4816.FromDouble(value: variants[i].ScaleMin);
            maxScales[i] = FixedQ4816.FromDouble(value: variants[i].ScaleMax);
            total += FixedQ4816.Max(x: FixedQ4816.FromRawBits(value: 1L), y: FixedQ4816.FromDouble(value: variants[i].Weight));
            thresholds[i] = total;
            largest = FixedQ4816.Max(x: largest, y: (radii[i] * maxScales[i]));
        }
        for (var i = 0; (i < variants.Length); i++) { thresholds[i] = ((i == (variants.Length - 1)) ? FixedQ4816.One : (thresholds[i] / total)); }

        var cellSize = FixedQ4816.FromDouble(value: scatter.CellSize);
        var radius = FixedQ4816.FromDouble(value: (scatter.Radius ?? 0f));
        var inner = FixedQ4816.Max(x: FixedQ4816.Zero, y: (radius + FixedQ4816.FromDouble(value: (scatter.AltitudeMin ?? 0f))));
        var outer = FixedQ4816.Max(x: MinimumScale, y: (radius + FixedQ4816.FromDouble(value: (scatter.AltitudeMax ?? 0f))));
        var spacing = FixedQ4816.FromDouble(value: scatter.MinSpacing);
        FixedAabb domain;

        if (scatter.Domain == WorldScatterDomainKind.Radial) {
            // A surface shell samples a band one spacing thick about the sphere, which TryBuild lays onto it.
            if ((outer - inner) <= spacing) { (inner, outer) = (FixedQ4816.Max(x: FixedQ4816.Zero, y: (radius - (spacing * Half))), (radius + (spacing * Half))); }
            domain = FixedAabb.Around(center: FixedVector3.Zero, radius: outer);
        } else {
            var bounds = scatter.Bounds!;

            domain = new FixedAabb(Maximum: FixedVector3.FromVector3(value: bounds.Max), Minimum: FixedVector3.FromVector3(value: bounds.Min));
        }
        var ground = ((placement.Surface is not null) ? WorldPlacementStamp.GroundOf(definition: definition, placement: placement) : null);
        WorldSurfaceProjection? projection = ((placement.Surface is { } surface) ? new WorldSurfaceProjection(policy: surface) : null);
        var whole = new SdfSpatialRegion(Altitude: FixedInterval.Entire, Box: FixedAabb.Everywhere, LocalBox: domain, Rank: new FixedInterval(lower: FixedQ4816.Zero, upper: FixedQ4816.One),
            Seed: 0u, Slope: new FixedInterval(lower: FixedQ4816.Zero, upper: Ninety));
        Span<FixedInterval> lanes = stackalloc FixedInterval[3];
        // The program's scale and offset over the whole domain, with the fields unknown: where the interval tier bounds
        // them, the bound is the cap; elsewhere the certified cap holds instances inside the reach.
        var scaleCap = FixedQ4816.One;
        var offsetCap = FixedQ4816.Zero;

        if (program?.OutputBounds(fields: SdfSpatialProgram.UnknownFields, kind: SdfSpatialOutputKind.Scale, lanes: lanes, region: in whole) == true) {
            scaleCap = (lanes[0].IsUnbounded ? UnboundedScaleCap : FixedQ4816.Max(x: MinimumScale, y: lanes[0].Upper));
        }
        if (program?.OutputBounds(fields: SdfSpatialProgram.UnknownFields, kind: SdfSpatialOutputKind.Offset, lanes: lanes, region: in whole) == true) {
            foreach (var lane in lanes) {
                offsetCap = (lane.IsUnbounded ? FixedQ4816.Max(x: offsetCap, y: cellSize) : FixedQ4816.Max(x: offsetCap, y: FixedQ4816.Max(x: FixedQ4816.Abs(value: lane.Lower), y: FixedQ4816.Abs(value: lane.Upper))));
            }
        }
        var travel = (projection?.Displacement ?? FixedQ4816.Zero) + ((scatter.Domain == WorldScatterDomainKind.Radial) ? ((outer - inner) * frame.FixedScale) : FixedQ4816.Zero);

        return new Entry {
            Align = FixedQ4816.FromDouble(value: scatter.AlignToSurface),
            CellSize = cellSize,
            Creations = creations,
            CurvatureStep = FixedQ4816.FromDouble(value: (scatter.CurvatureStep ?? Math.Clamp(value: (scatter.MinSpacing * 0.25f), min: 0.1f, max: 2f))),
            Domain = domain,
            Frame = frame,
            Ground = ground,
            Inner = inner,
            MaxScales = maxScales,
            MaxTilt = FixedQ4816.FromDegrees(degrees: scatter.MaxTiltDegrees),
            MinScales = minScales,
            OffsetCap = offsetCap,
            Outer = outer,
            Placement = placement,
            Program = program,
            Projection = projection,
            Radius = radius,
            Reach = ((((largest * scaleCap) * frame.FixedScale) + (offsetCap * FixedQ4816.Sqrt(value: FixedQ4816.FromInteger(value: 3L)))) + travel),
            Salt = salt.Value,
            ScaleCap = scaleCap,
            Scatter = scatter,
            Seed = unchecked(((uint)salt.Value) ^ ((uint)(salt.Value >> 32)) ^ scatter.Seed),
            Spacing = spacing,
            StateTable = (string.IsNullOrWhiteSpace(value: scatter.StateTable) ? null : scatter.StateTable),
            Thresholds = thresholds,
            VariantRadii = radii,
            Variants = variants,
            Travel = travel,
            WorldSeed = worldSeed,
            YawRange = FixedQ4816.FromDegrees(degrees: scatter.RandomYaw),
        };
    }
}
/// <summary>The scatter work a process has done: cells generated and the instances they hold, outside simulation state.</summary>
public static class WorldScatterWork {
    private static readonly WorkKind Cells = new("world.scatter.cells-generated", "count", WorkClass.Deterministic);
    private static readonly WorkKind Instances = new("world.scatter.instances-generated", "count", WorkClass.Deterministic);
    private static readonly WorkKind ContactCells = new("world.scatter.contact-cells", "count", WorkClass.Deterministic);
    private static readonly WorkKind Compositions = new("world.scatter.compositions", "count", WorkClass.Deterministic);
    private static readonly WorkKind StampCells = new("world.scatter.stamp-cells-hashed", "cells", WorkClass.Deterministic);
    private static readonly WorkKind StreamedCells = new("world.scatter.cells-streamed", "cells", WorkClass.Pacing);

    /// <summary>Gets the process totals; readers take differences for a work window.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(kinds: [Cells, Instances, ContactCells, Compositions, StampCells, StreamedCells], name: "world.scatter");

    /// <summary>Counts one generated cell.</summary>
    /// <param name="instances">The instances it holds.</param>
    public static void Generated(int instances) {
        ProcessWork.Add(Cells, 1L);
        ProcessWork.Add(Instances, instances);
    }
    /// <summary>Counts one cell's contact colliders compiled.</summary>
    public static void ContactCellBuilt() => ProcessWork.Add(ContactCells, 1L);
    /// <summary>Counts one query set composed from the attached colliders and scatter cells.</summary>
    public static void Composed() => ProcessWork.Add(Compositions, 1L);
    /// <summary>Counts the lattice cells one field stamp hashed for one field row.</summary>
    /// <param name="cells">The cells hashed.</param>
    public static void StampHashed(int cells) => ProcessWork.Add(StampCells, cells);
    /// <summary>Counts the cells a presentation update judged against its views, which it does only when a view entered
    /// another cell of a placement's grid.</summary>
    /// <param name="cells">The cells judged.</param>
    public static void Streamed(int cells) => ProcessWork.Add(StreamedCells, cells);
}
/// <summary>A world's resident scatter cells, shared in-process by the authority and every presentation of the same
/// definition (<see cref="Of"/>): each cell is held under its content identity, the cell and the input stamp it was
/// generated against, so readers of different field values never evict each other's cells, and an older stamp ages out
/// by recency. Reads are lock-free over the published cells; residency is one byte-weighted
/// <see cref="ContentAddressedLruCache{TKey, TValue}"/>.</summary>
public sealed class WorldScatterStore {
    /// <summary>The bytes of cells a store keeps resident.</summary>
    public const long ByteBudget = (64L << 20);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Identity(WorldScatterCellKey Key, ulong Stamp);

    private static readonly CodeDerivedTable<WorldScatterGenerator, WorldScatterStore> Stores = new();

    private readonly ConcurrentDictionary<Identity, WorldScatterCell> m_published = new();
    private readonly ContentAddressedLruCache<Identity, WorldScatterCell> m_resident;
    private readonly Lock m_gate = new();

    /// <summary>Initializes a new instance of the <see cref="WorldScatterStore"/> class over a generator.</summary>
    /// <param name="generator">The generator cells are made by.</param>
    public WorldScatterStore(WorldScatterGenerator generator) {
        ArgumentNullException.ThrowIfNull(argument: generator);
        Generator = generator;
        m_resident = new ContentAddressedLruCache<Identity, WorldScatterCell>(capacity: (1 << 16), getWeight: static cell => cell.Bytes, weightCapacity: ByteBudget,
            onEvicted: cell => m_published.TryRemove(item: new KeyValuePair<Identity, WorldScatterCell>(new Identity(Key: cell.Key, Stamp: cell.Stamp), cell)));
    }

    /// <summary>Gets the generator cells are made by.</summary>
    public WorldScatterGenerator Generator { get; }
    /// <summary>Gets the cells resident now.</summary>
    public int Count => m_published.Count;
    /// <summary>Gets the bytes of the cells resident now.</summary>
    public long Bytes {
        get { lock (m_gate) { return m_resident.Weight; } }
    }

    /// <summary>Returns the store shared by every reader of a definition.</summary>
    /// <param name="definition">The world definition.</param>
    /// <returns>The store.</returns>
    public static WorldScatterStore Of(WorldDefinition definition) =>
        Stores.GetValue(key: WorldScatterGenerator.Of(definition: definition), derive: static generator => new WorldScatterStore(generator: generator));

    /// <summary>Reads a resident cell without generating, lock-free.</summary>
    /// <param name="key">The cell.</param>
    /// <param name="stamp">The input stamp the reader needs.</param>
    /// <param name="cell">The cell, when resident.</param>
    /// <returns><see langword="true"/> when the cell is resident at <paramref name="stamp"/>.</returns>
    public bool TryPeek(WorldScatterCellKey key, ulong stamp, out WorldScatterCell cell) =>
        m_published.TryGetValue(key: new Identity(Key: key, Stamp: stamp), value: out cell!);
    /// <summary>Returns a cell at some field values, generating and publishing it when it is not resident. Two readers
    /// that race on one cell generate the same instances, and the first published is the one both keep.</summary>
    /// <param name="key">The cell.</param>
    /// <param name="fields">The field values.</param>
    /// <param name="stamp">The cell's stamp at <paramref name="fields"/> (<see cref="WorldScatterGenerator.Stamp"/>).</param>
    /// <returns>The cell.</returns>
    public WorldScatterCell Get(WorldScatterCellKey key, WorldScatterFields fields, ulong stamp) {
        var identity = new Identity(Key: key, Stamp: stamp);

        if (m_published.TryGetValue(key: identity, value: out var held)) { return held; }
        var made = Generator.Generate(fields: fields, key: key);

        WorldScatterWork.Generated(instances: made.Instances.Length);
        var cell = m_published.GetOrAdd(key: identity, value: made);

        if (ReferenceEquals(objA: cell, objB: made)) {
            lock (m_gate) { m_resident.Set(hash: identity, value: made); }
        }
        return cell;
    }
    /// <summary>Marks cells most recently used, so residency keeps the ones a reader is using; one lock per call.</summary>
    /// <param name="cells">The cells in use.</param>
    public void Retain(ReadOnlySpan<WorldScatterCell> cells) {
        lock (m_gate) {
            foreach (var cell in cells) { _ = m_resident.TryGet(hash: new Identity(Key: cell.Key, Stamp: cell.Stamp), value: out _); }
        }
    }
}
