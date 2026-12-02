using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

namespace Puck.World;

/// <summary>Deterministic fixed-point field lattice sampler for procedural placement programs.</summary>
public interface IWorldFieldSampler : ISpatialFieldReader { }
/// <summary>Default <see cref="IWorldFieldSampler"/> backed by a <see cref="WorldDefinition"/>'s compiled initial fields.</summary>
public sealed class WorldDefinitionFieldSampler : IWorldFieldSampler {
    private readonly (string Name, FieldLattice Lattice)[] m_regions;

    /// <summary>Compiles every physical field lattice declared on <paramref name="definition"/> at its authored seed.</summary>
    /// <param name="definition">The world definition supplying field regions and programs.</param>
    public WorldDefinitionFieldSampler(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var regions = definition.FieldRegions;
        var programs = definition.FieldPrograms;
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        var compiled = new (string Name, FieldLattice Lattice)[regions.Count];

        for (var index = 0; (index < regions.Count); index++) {
            var region = regions[index];
            var input = region.CompileLatticeInput(program: programs[index]);

            compiled[index] = (region.Name, new FieldLattice(input: input, worldSeed: worldSeed));
        }

        m_regions = compiled;
    }

    /// <inheritdoc/>
    public bool TrySample(string? regionName, string fieldRowName, FixedVector3 worldPosition, out FixedQ4816 value) {
        if (string.IsNullOrEmpty(value: fieldRowName)) {
            value = FixedQ4816.Zero;
            return false;
        }

        for (var index = 0; (index < m_regions.Length); index++) {
            var (name, lattice) = m_regions[index];

            if ((regionName is not null) && !string.Equals(a: name, b: regionName, comparisonType: StringComparison.Ordinal)) {
                continue;
            }
            if (lattice.TryFieldIndex(field: out var fieldIndex, name: fieldRowName) &&
                lattice.TrySampleBilinear(field: fieldIndex, value: out value, worldPosition: in worldPosition)) {
                return true;
            }
        }

        value = FixedQ4816.Zero;
        return false;
    }
}
/// <summary>Reads sparse keyed integer cells controlling individual procedural scatter instances (<c>-1</c> hides, positive overrides variant).</summary>
public interface IWorldScatterStateReader {
    /// <summary>Reads an integer override for <paramref name="key"/> in keyed state row <paramref name="rowName"/>.</summary>
    /// <param name="rowName">The keyed Int state row name.</param>
    /// <param name="key">The instance key formatted via <see cref="WorldProceduralPlacementCache.FormatCanonicalKey"/>.</param>
    /// <param name="value">The stored integer value when present.</param>
    /// <returns><see langword="true"/> when the key exists in the state row; otherwise <see langword="false"/>.</returns>
    bool TryReadInt(string rowName, string key, out long value);
}
/// <summary>Default <see cref="IWorldScatterStateReader"/> reading initial state cells directly from a <see cref="WorldDefinition"/>.</summary>
public sealed class WorldDefinitionScatterStateReader : IWorldScatterStateReader {
    private readonly StateArena m_arena;
    private readonly WorldDefinition m_definition;

    /// <summary>Initializes a state reader over <paramref name="definition"/>.</summary>
    /// <param name="definition">The world definition supplying declared state rows.</param>
    public WorldDefinitionScatterStateReader(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        m_definition = definition;
        m_arena = WorldStateReader.Arena(definition: definition);
    }

    /// <inheritdoc/>
    public bool TryReadInt(string rowName, string key, out long value) {
        if (string.IsNullOrEmpty(value: rowName) || string.IsNullOrEmpty(value: key)) {
            value = 0L;
            return false;
        }

        return WorldStateReader.TryReadWhole(
            arena: m_arena,
            definition: m_definition,
            engineTick: 0UL,
            key: key,
            rowName: rowName,
            tick: 0UL,
            whole: out value
        );
    }
}
/// <summary>Coordinates identifying one streaming grid cell of a procedural scatter placement.</summary>
/// <param name="PlacementIndex">The placement row index inside <see cref="WorldDefinition.Placements"/>.</param>
/// <param name="CellX">Cell coordinate along world +X.</param>
/// <param name="CellY">Cell coordinate along world +Y (<c>0</c> for planar scatter).</param>
/// <param name="CellZ">Cell coordinate along world +Z.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WorldProceduralCellKey(int PlacementIndex, int CellX, int CellY, int CellZ);
/// <summary>One deterministic generated scatter occurrence in world Q48.16 space.</summary>
/// <param name="CanonicalId">Window- and <c>CellSize</c>-invariant 64-bit identity.</param>
/// <param name="VariantIndex">Selected variant index.</param>
/// <param name="PrototypeId">Creation prototype id for this instance.</param>
/// <param name="Position">Final resolved world position in Q48.16.</param>
/// <param name="Rotation">Final resolved orientation in Q48.16.</param>
/// <param name="Scale">Final uniform scale factor in Q48.16.</param>
/// <param name="MaterialOffset">Material palette shift applied without re-baking geometry.</param>
/// <param name="Rank">Progressive thinning rank in <c>(0, 1)</c>.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WorldProceduralInstance(
    ulong CanonicalId,
    int VariantIndex,
    string PrototypeId,
    FixedVector3 Position,
    FixedQuaternion Rotation,
    FixedQ4816 Scale,
    int MaterialOffset,
    FixedQ4816 Rank
);
/// <summary>
/// Deterministic, thread-safe, pure-Q48.16 LRU generator for on-demand procedural scatter placements.
/// Shared identically by server collision and client presentation streaming.
/// </summary>
public sealed class WorldProceduralPlacementCache {
    private sealed class ScatterEntry {
        public required int PlacementIndex;
        public required WorldPlacement Placement;
        public required WorldPlacementScatter Scatter;
        public required CompiledPlacementFrame RootFrame;
        public required uint EffectiveSeed;
        public required ulong PlacementSalt;
        public required FixedSpatialProgram? Program;
        public required WorldScatterPrototypeVariant[] Variants;
        public required FixedQ4816[] VariantMinScales;
        public required FixedQ4816[] VariantMaxScales;
        public required FixedQ4816[] VariantCumulativeThresholds;
        public required FixedQ4816 CellSize;
        public required FixedQ4816 Spacing;
        public required FixedQ4816 DomainMinX;
        public required FixedQ4816 DomainMinY;
        public required FixedQ4816 DomainMinZ;
        public required FixedQ4816 DomainMaxX;
        public required FixedQ4816 DomainMaxY;
        public required FixedQ4816 DomainMaxZ;
        public required FixedAabb DomainBounds;
        public required FixedQ4816 RadialRadius;
        public required FixedQ4816 RadialInnerRadius;
        public required FixedQ4816 RadialOuterRadius;
        public required FixedQ4816 AlignToSurface;
        public required FixedQ4816 RandomYawRadians;
        public required FixedQ4816 MaxTiltRadians;
        public required FixedQ4816 CurvatureStep;
        public required IFieldEvaluator? GroundField;
        public required IWorldQuery? GroundQuery;
        public required SdfFieldEvaluator? GroundSdfEvaluator;
        public required FixedVector3 SurfaceFromOffset;
        public required FixedVector3 SurfaceDirection;
        public required FixedQ4816 SurfaceReach;
        public required FixedQ4816 SurfaceOffset;
        public required FixedQ4816 SurfaceMinFacing;
        public required bool ReadsFields;
        public required string? StateTable;
    }
    private sealed class CachedCell(WorldProceduralCellKey key, WorldProceduralInstance[] instances, long generation) {
        public WorldProceduralCellKey Key { get; } = key;
        public WorldProceduralInstance[] Instances { get; } = instances;
        public long Generation { get; } = generation;
    }

    private static readonly FixedQ4816 SurfaceNormalBackoff = FixedQ4816.FromDouble(value: 0.02);
    private static readonly FixedQ4816 RadToDeg = FixedQ4816.FromDouble(value: (180.0 / Math.PI));
    private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.5);
    private static readonly FixedQ4816 MinimumScaleFloor = FixedQ4816.FromDouble(value: 0.01);
    private static readonly FixedQ4816 RadialThinMargin = FixedQ4816.FromDouble(value: 0.25);
    private readonly Lock m_gate = new();

    private readonly int m_maxCachedCells;
    private readonly ScatterEntry?[] m_entriesByPlacementIndex;
    private readonly int[] m_scatterPlacementIndices;

    private readonly Dictionary<WorldProceduralCellKey, LinkedListNode<CachedCell>> m_cache = [];
    private readonly LinkedList<CachedCell> m_lru = new();

    private IWorldFieldSampler m_fieldSampler;
    private IWorldScatterStateReader m_stateReader;
    private long m_generation;

    /// <summary>Creates a procedural placement cache over <paramref name="definition"/>.</summary>
    /// <param name="definition">The compiled world definition.</param>
    /// <param name="fieldSampler">Optional live physical field sampler; defaults to <see cref="WorldDefinitionFieldSampler"/>.</param>
    /// <param name="stateReader">Optional live sparse state reader; defaults to <see cref="WorldDefinitionScatterStateReader"/>.</param>
    /// <param name="maxCachedCells">Maximum LRU cell count retained in memory.</param>
    public WorldProceduralPlacementCache(
        WorldDefinition definition,
        IWorldFieldSampler? fieldSampler = null,
        IWorldScatterStateReader? stateReader = null,
        int maxCachedCells = 2048
    ) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        m_maxCachedCells = Math.Max(val1: 16, val2: maxCachedCells);
        m_fieldSampler = (fieldSampler ?? new WorldDefinitionFieldSampler(definition: definition));
        m_stateReader = (stateReader ?? new WorldDefinitionScatterStateReader(definition: definition));

        var placements = definition.Placements;
        var placementsById = new Dictionary<string, WorldPlacement>(capacity: placements.Count, comparer: StringComparer.Ordinal);

        for (var i = 0; (i < placements.Count); i++) {
            if (placements[i] is { } p) {
                placementsById[p.Id] = p;
            }
        }

        m_entriesByPlacementIndex = new ScatterEntry?[placements.Count];

        var indices = new List<int>();
        var frames = definition.PlacementFrames;
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        var anyReadsFields = false;
        var anyReadsState = false;

        for (var index = 0; (index < placements.Count); index++) {
            var placement = placements[index];

            if ((placement is null) || (placement.Scatter is null)) {
                continue;
            }

            var entry = BuildEntry(
                creationLookup: id => WorldDefinitionRows.FindCreation(creations: definition.Creations, id: id),
                definition: definition,
                frames: frames,
                placement: placement,
                placementIndex: index,
                placementsById: placementsById,
                worldSeed: worldSeed
            );

            m_entriesByPlacementIndex[index] = entry;
            indices.Add(item: index);
            anyReadsFields |= entry.ReadsFields;
            anyReadsState |= (entry.StateTable is not null);
        }

        m_scatterPlacementIndices = indices.ToArray();
        AnyReadsFields = anyReadsFields;
        AnyReadsStateTable = anyReadsState;
    }

    /// <summary>Gets indices inside <see cref="WorldDefinition.Placements"/> that declare procedural scatter.</summary>
    public IReadOnlyList<int> ScatterPlacementIndices => m_scatterPlacementIndices;
    /// <summary>Gets whether any procedural scatter placement reads physical lattice fields.</summary>
    public bool AnyReadsFields { get; }
    /// <summary>Gets whether any procedural scatter placement binds a sparse state override table.</summary>
    public bool AnyReadsStateTable { get; }

    /// <summary>Formats a canonical 64-bit instance identifier into its deterministic sparse state key string.</summary>
    /// <param name="canonicalId">The instance canonical identity.</param>
    /// <returns>The invariant decimal string key.</returns>
    public static string FormatCanonicalKey(ulong canonicalId) =>
        canonicalId.ToString(provider: CultureInfo.InvariantCulture);
    /// <summary>Swaps the backing field sampler and invalidates cached cells for field-reading placements.</summary>
    /// <param name="sampler">The replacement sampler.</param>
    public void SetFieldSampler(IWorldFieldSampler sampler) {
        ArgumentNullException.ThrowIfNull(argument: sampler);

        lock (m_gate) {
            m_fieldSampler = sampler;
        }
    }
    /// <summary>Swaps the backing sparse state reader.</summary>
    /// <param name="stateReader">The replacement reader.</param>
    public void SetStateReader(IWorldScatterStateReader stateReader) {
        ArgumentNullException.ThrowIfNull(argument: stateReader);

        lock (m_gate) {
            m_stateReader = stateReader;
        }
    }
    /// <summary>Invalidates all cached cells belonging to placements that read lattice fields.</summary>
    public void InvalidateFields() {
        lock (m_gate) {
            m_generation++;
            InvalidateWhere(predicate: entry => entry.ReadsFields);
        }
    }
    /// <summary>Invalidates cached cells for placements bound to <paramref name="stateTable"/> (or all state-bound placements when null).</summary>
    /// <param name="stateTable">The modified state row name, or <see langword="null"/> for all.</param>
    public void InvalidateStateTable(string? stateTable = null) {
        lock (m_gate) {
            m_generation++;
            InvalidateWhere(predicate: entry => ((entry.StateTable is not null) && ((stateTable is null) || string.Equals(a: entry.StateTable, b: stateTable, comparisonType: StringComparison.Ordinal))));
        }
    }
    /// <summary>Evicts every cached cell.</summary>
    public void Clear() {
        lock (m_gate) {
            m_generation++;
            m_cache.Clear();
            m_lru.Clear();
        }
    }
    /// <summary>Returns the placement record for a scatter placement index.</summary>
    /// <param name="placementIndex">The placement index.</param>
    public WorldPlacement GetPlacement(int placementIndex) => GetEntry(placementIndex: placementIndex).Placement;
    /// <summary>Returns the resolved variant descriptors for a scatter placement index.</summary>
    /// <param name="placementIndex">The placement index.</param>
    public WorldScatterPrototypeVariant[] GetVariants(int placementIndex) => GetEntry(placementIndex: placementIndex).Variants;
    /// <summary>Returns whether the scatter placement at <paramref name="placementIndex"/> reads any lattice field.</summary>
    /// <param name="placementIndex">The placement index.</param>
    public bool ReadsFields(int placementIndex) => GetEntry(placementIndex: placementIndex).ReadsFields;
    /// <summary>Returns whether the scatter placement at <paramref name="placementIndex"/> reads a sparse state table.</summary>
    /// <param name="placementIndex">The placement index.</param>
    public bool ReadsStateTable(int placementIndex) => (GetEntry(placementIndex: placementIndex).StateTable is not null);
    /// <summary>Returns the outer domain bounding box for a scatter placement.</summary>
    /// <param name="placementIndex">The placement index.</param>
    public FixedAabb GetPlacementDomainBounds(int placementIndex) => GetEntry(placementIndex: placementIndex).DomainBounds;
    /// <summary>Returns the clipped world bounding box for one procedural grid cell.</summary>
    /// <param name="key">The procedural cell key.</param>
    public FixedAabb GetCellBounds(WorldProceduralCellKey key) {
        var entry = GetEntry(placementIndex: key.PlacementIndex);

        if (!TryComputeCellBox(entry: entry, cellX: key.CellX, cellY: key.CellY, cellZ: key.CellZ, max: out var max, min: out var min)) {
            return FixedAabb.Empty;
        }

        return new FixedAabb(Maximum: max, Minimum: min);
    }
    /// <summary>Appends every grid cell intersecting the sphere <c>(center, radius)</c>.</summary>
    /// <param name="placementIndex">The scatter placement index.</param>
    /// <param name="center">The query center in world space.</param>
    /// <param name="radius">The spherical reach in world units.</param>
    /// <param name="destination">Output list receiving overlapping cell keys.</param>
    public void GetCellsInSphere(int placementIndex, FixedVector3 center, FixedQ4816 radius, List<WorldProceduralCellKey> destination) {
        ArgumentNullException.ThrowIfNull(argument: destination);

        if (radius <= FixedQ4816.Zero) {
            return;
        }

        var box = FixedAabb.Around(center: center, radius: radius);

        GetCellsInAabb(bounds: in box, destination: destination, placementIndex: placementIndex);
    }
    /// <summary>Appends every grid cell intersecting <paramref name="bounds"/>.</summary>
    /// <param name="placementIndex">The scatter placement index.</param>
    /// <param name="bounds">The world-space query AABB.</param>
    /// <param name="destination">Output list receiving overlapping cell keys.</param>
    public void GetCellsInAabb(int placementIndex, in FixedAabb bounds, List<WorldProceduralCellKey> destination) {
        ArgumentNullException.ThrowIfNull(argument: destination);

        var entry = GetEntry(placementIndex: placementIndex);

        if (bounds.IsEmpty || !entry.DomainBounds.Intersects(other: in bounds)) {
            return;
        }

        var minX = FixedQ4816.Max(x: bounds.Minimum.X, y: entry.DomainMinX);
        var maxX = FixedQ4816.Min(x: bounds.Maximum.X, y: entry.DomainMaxX);
        var minZ = FixedQ4816.Max(x: bounds.Minimum.Z, y: entry.DomainMinZ);
        var maxZ = FixedQ4816.Min(x: bounds.Maximum.Z, y: entry.DomainMaxZ);

        if ((maxX < minX) || (maxZ < minZ)) {
            return;
        }

        var cellRaw = ((Int128)entry.CellSize.Value);
        var cxMin = FloorCell(coord: minX.Value, cellRaw: cellRaw);
        var cxMax = FloorCell(coord: maxX.Value, cellRaw: cellRaw);
        var czMin = FloorCell(coord: minZ.Value, cellRaw: cellRaw);
        var czMax = FloorCell(coord: maxZ.Value, cellRaw: cellRaw);

        if (entry.Scatter.Domain == WorldScatterDomainKind.Planar) {
            for (var cz = czMin; (cz <= czMax); cz++) {
                for (var cx = cxMin; (cx <= cxMax); cx++) {
                    if (TryComputeCellBox(cellX: cx, cellY: 0, cellZ: cz, entry: entry, max: out _, min: out _)) {
                        destination.Add(item: new WorldProceduralCellKey(CellX: cx, CellY: 0, CellZ: cz, PlacementIndex: placementIndex));
                    }
                }
            }

            return;
        }

        var minY = FixedQ4816.Max(x: bounds.Minimum.Y, y: entry.DomainMinY);
        var maxY = FixedQ4816.Min(x: bounds.Maximum.Y, y: entry.DomainMaxY);

        if (maxY < minY) {
            return;
        }

        var cyMin = FloorCell(coord: minY.Value, cellRaw: cellRaw);
        var cyMax = FloorCell(coord: maxY.Value, cellRaw: cellRaw);

        for (var cy = cyMin; (cy <= cyMax); cy++) {
            for (var cz = czMin; (cz <= czMax); cz++) {
                for (var cx = cxMin; (cx <= cxMax); cx++) {
                    if (TryComputeCellBox(cellX: cx, cellY: cy, cellZ: cz, entry: entry, max: out _, min: out _)) {
                        destination.Add(item: new WorldProceduralCellKey(CellX: cx, CellY: cy, CellZ: cz, PlacementIndex: placementIndex));
                    }
                }
            }
        }
    }
    /// <summary>Returns cached or deterministically generated instances for <paramref name="key"/>.</summary>
    /// <param name="key">The procedural cell key.</param>
    /// <returns>Sorted array of generated instances inside the cell (capped at <see cref="WorldPlacementScatter.MaxPerCell"/>).</returns>
    public WorldProceduralInstance[] GetOrGenerateCell(WorldProceduralCellKey key) {
        long generation;
        IWorldFieldSampler fieldSampler;
        IWorldScatterStateReader stateReader;

        lock (m_gate) {
            if (m_cache.TryGetValue(key: key, value: out var existingNode)) {
                m_lru.Remove(node: existingNode);
                m_lru.AddFirst(node: existingNode);
                return existingNode.Value.Instances;
            }

            generation = m_generation;
            fieldSampler = m_fieldSampler;
            stateReader = m_stateReader;
        }

        var entry = GetEntry(placementIndex: key.PlacementIndex);
        var generated = GenerateCell(
            entry: entry,
            fieldSampler: fieldSampler,
            key: key,
            stateReader: stateReader
        );

        lock (m_gate) {
            if (m_cache.TryGetValue(key: key, value: out var raceNode)) {
                m_lru.Remove(node: raceNode);
                m_lru.AddFirst(node: raceNode);
                return raceNode.Value.Instances;
            }

            if (generation == m_generation) {
                var cell = new CachedCell(generation: generation, instances: generated, key: key);
                var node = m_lru.AddFirst(value: cell);

                m_cache[key] = node;

                while (m_cache.Count > m_maxCachedCells) {
                    var last = m_lru.Last;

                    if (last is null) {
                        break;
                    }

                    m_lru.RemoveLast();
                    m_cache.Remove(key: last.Value.Key);
                }
            }
        }

        return generated;
    }

    private ScatterEntry GetEntry(int placementIndex) {
        if (((uint)placementIndex) >= ((uint)m_entriesByPlacementIndex.Length)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(placementIndex));
        }

        return (m_entriesByPlacementIndex[placementIndex] ?? throw new ArgumentException(message: $"Placement index {placementIndex} does not declare procedural scatter.", paramName: nameof(placementIndex)));
    }
    private void InvalidateWhere(Func<ScatterEntry, bool> predicate) {
        var node = m_lru.First;

        while (node is not null) {
            var next = node.Next;
            var entry = m_entriesByPlacementIndex[node.Value.Key.PlacementIndex];

            if ((entry is not null) && predicate(arg: entry)) {
                m_lru.Remove(node: node);
                m_cache.Remove(key: node.Value.Key);
            }

            node = next;
        }
    }
    private static ScatterEntry BuildEntry(
        WorldDefinition definition,
        IReadOnlyDictionary<string, CompiledPlacementFrame> frames,
        IReadOnlyDictionary<string, WorldPlacement> placementsById,
        Func<string, WorldPrototype?> creationLookup,
        WorldPlacement placement,
        int placementIndex,
        ulong worldSeed
    ) {
        var scatter = placement.Scatter!;
        var rootFrame = (frames.TryGetValue(key: placement.Id, value: out var compiledFrame)
            ? compiledFrame
            : WorldPlacementStamp.ResolveFrame(definition: definition, row: placement));
        var saltHash = Fnv1aHash.Create();

        saltHash.Add(value: worldSeed);
        saltHash.Add(value: placement.Id);
        saltHash.Add(value: scatter.Seed);

        var placementSalt = saltHash.Value;
        var effectiveSeed = unchecked(((uint)placementSalt) ^ ((uint)(placementSalt >> 32)) ^ scatter.Seed);

        FixedSpatialProgram? compiledProgram = null;

        if ((scatter.Program is not null) &&
            !FixedSpatialProgram.TryCompile(definition: scatter.Program, program: out compiledProgram, reason: out var programError)) {
            throw new InvalidOperationException(message: $"Placement '{placement.Id}'.scatter.program failed to compile: {programError}");
        }

        WorldScatterPrototypeVariant[] variants;

        if (scatter.Variants is { Count: > 0 } authoredVariants) {
            variants = [.. authoredVariants];
        } else {
            variants = [
                new WorldScatterPrototypeVariant(
                    MaterialOffset: 0,
                    PrototypeId: placement.PrototypeId,
                    ScaleMax: 1f,
                    ScaleMin: 1f,
                    Weight: 1f
                ),
            ];
        }

        var minScales = new FixedQ4816[variants.Length];
        var maxScales = new FixedQ4816[variants.Length];
        var thresholds = new FixedQ4816[variants.Length];
        var totalWeight = FixedQ4816.Zero;

        for (var i = 0; (i < variants.Length); i++) {
            minScales[i] = FixedQ4816.FromDouble(value: variants[i].ScaleMin);
            maxScales[i] = FixedQ4816.FromDouble(value: variants[i].ScaleMax);
            totalWeight += FixedQ4816.Max(x: FixedQ4816.FromRawBits(value: 1L), y: FixedQ4816.FromDouble(value: variants[i].Weight));
            thresholds[i] = totalWeight;
        }

        for (var i = 0; (i < variants.Length); i++) {
            thresholds[i] = ((i == (variants.Length - 1))
                ? FixedQ4816.One
                : (thresholds[i] / totalWeight));
        }

        var domainMinX = FixedQ4816.Zero;
        var domainMinY = FixedQ4816.Zero;
        var domainMinZ = FixedQ4816.Zero;
        var domainMaxX = FixedQ4816.Zero;
        var domainMaxY = FixedQ4816.Zero;
        var domainMaxZ = FixedQ4816.Zero;
        var radialRadius = FixedQ4816.Zero;
        var radialInner = FixedQ4816.Zero;
        var radialOuter = FixedQ4816.Zero;

        if (scatter.Domain == WorldScatterDomainKind.Radial) {
            radialRadius = FixedQ4816.FromDouble(value: scatter.Radius!.Value);
            var altMin = FixedQ4816.FromDouble(value: (scatter.AltitudeMin ?? 0f));
            var altMax = FixedQ4816.FromDouble(value: (scatter.AltitudeMax ?? 0f));

            radialInner = FixedQ4816.Max(x: FixedQ4816.Zero, y: (radialRadius + altMin));
            radialOuter = FixedQ4816.Max(x: FixedQ4816.FromDouble(value: 0.01), y: (radialRadius + altMax));

            var origin = rootFrame.FixedPosition;

            domainMinX = (origin.X - radialOuter);
            domainMinY = (origin.Y - radialOuter);
            domainMinZ = (origin.Z - radialOuter);
            domainMaxX = (origin.X + radialOuter);
            domainMaxY = (origin.Y + radialOuter);
            domainMaxZ = (origin.Z + radialOuter);
        } else {
            var bounds = scatter.Bounds!;

            domainMinX = FixedQ4816.FromDouble(value: bounds.Min.X);
            domainMinY = FixedQ4816.FromDouble(value: bounds.Min.Y);
            domainMinZ = FixedQ4816.FromDouble(value: bounds.Min.Z);
            domainMaxX = FixedQ4816.FromDouble(value: bounds.Max.X);
            domainMaxY = FixedQ4816.FromDouble(value: bounds.Max.Y);
            domainMaxZ = FixedQ4816.FromDouble(value: bounds.Max.Z);
        }

        IFieldEvaluator? groundField = null;
        IWorldQuery? groundQuery = null;
        SdfFieldEvaluator? groundSdf = null;
        var surfaceFromOffset = FixedVector3.Zero;
        var surfaceDirection = -FixedVector3.UnitY;
        var surfaceReach = FixedQ4816.Zero;
        var surfaceOffset = FixedQ4816.Zero;
        var surfaceMinFacing = FixedQ4816.Zero;

        if (placement.Surface is { Targets.Count: > 0 } surface) {
            surfaceFromOffset = FixedVector3.FromVector3(value: surface.FromOffset);
            surfaceDirection = FixedVector3.FromVector3(value: surface.Direction).Normalize();
            surfaceReach = FixedQ4816.FromDouble(value: surface.Reach);
            surfaceOffset = FixedQ4816.FromDouble(value: surface.Offset);
            surfaceMinFacing = FixedQ4816.FromDouble(value: surface.MinFacing);

            var builder = new SdfProgramBuilder();
            var anySurfaceShape = false;

            for (var targetIdx = 0; (targetIdx < surface.Targets.Count); targetIdx++) {
                var targetMaterial = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
                var targetId = surface.Targets[targetIdx];

                if (!placementsById.TryGetValue(key: targetId, value: out var targetPlacement) || (targetPlacement.Solid is null)) {
                    continue;
                }

                var targetCreation = creationLookup(arg: targetPlacement.ShownPrototypeId);

                if ((targetCreation is null) || !CreationStampEmitter.EmitsContact(document: targetCreation.EngineDocument)) {
                    continue;
                }

                var stamp = WorldPlacementStamp.Resolve(definition: definition, placement: targetPlacement);

                foreach (var instance in stamp.Instances) {
                    var transform = new FixedCreationStampTransform(
                        Origin: instance.Origin,
                        ReflectionNormal: instance.ReflectionNormal,
                        Rotation: stamp.FixedRotation,
                        Scale: stamp.Frame.FixedScale
                    );

                    CreationStampEmitter.EmitContact(
                        applyRelief: true,
                        builder: builder,
                        document: targetCreation.EngineDocument,
                        margin: targetPlacement.Solid.Margin,
                        material: targetMaterial,
                        transform: transform
                    );
                    anySurfaceShape = true;
                }
            }

            if (anySurfaceShape) {
                groundSdf = new SdfFieldEvaluator(
                    program: builder.Build(),
                    reading: SdfFieldReading.Contact,
                    recordsRegions: true,
                    regional: true
                );
                groundField = groundSdf;
                groundQuery = new FieldWorldQuery(field: groundSdf);
            }
        }

        var defaultCurvatureStep = Math.Clamp(value: (scatter.MinSpacing * 0.25f), min: 0.1f, max: 2.0f);

        return new ScatterEntry {
            AlignToSurface = FixedQ4816.FromDouble(value: scatter.AlignToSurface),
            CellSize = FixedQ4816.FromDouble(value: scatter.CellSize),
            CurvatureStep = FixedQ4816.FromDouble(value: (scatter.CurvatureStep ?? defaultCurvatureStep)),
            DomainBounds = new FixedAabb(
                Maximum: new FixedVector3(X: domainMaxX, Y: domainMaxY, Z: domainMaxZ),
                Minimum: new FixedVector3(X: domainMinX, Y: domainMinY, Z: domainMinZ)
            ),
            DomainMaxX = domainMaxX,
            DomainMaxY = domainMaxY,
            DomainMaxZ = domainMaxZ,
            DomainMinX = domainMinX,
            DomainMinY = domainMinY,
            DomainMinZ = domainMinZ,
            EffectiveSeed = effectiveSeed,
            GroundField = groundField,
            GroundQuery = groundQuery,
            GroundSdfEvaluator = groundSdf,
            MaxTiltRadians = FixedQ4816.FromDegrees(degrees: scatter.MaxTiltDegrees),
            Placement = placement,
            PlacementIndex = placementIndex,
            PlacementSalt = placementSalt,
            Program = compiledProgram,
            RadialInnerRadius = radialInner,
            RadialOuterRadius = radialOuter,
            RadialRadius = radialRadius,
            RandomYawRadians = FixedQ4816.FromDegrees(degrees: scatter.RandomYaw),
            ReadsFields = (compiledProgram is { ReferencedFields.Count: > 0 }),
            RootFrame = rootFrame,
            Scatter = scatter,
            Spacing = FixedQ4816.FromDouble(value: scatter.MinSpacing),
            StateTable = (string.IsNullOrWhiteSpace(value: scatter.StateTable) ? null : scatter.StateTable),
            SurfaceDirection = surfaceDirection,
            SurfaceFromOffset = surfaceFromOffset,
            SurfaceMinFacing = surfaceMinFacing,
            SurfaceOffset = surfaceOffset,
            SurfaceReach = surfaceReach,
            VariantCumulativeThresholds = thresholds,
            VariantMaxScales = maxScales,
            VariantMinScales = minScales,
            Variants = variants,
        };
    }
    private static int FloorCell(long coord, Int128 cellRaw) {
        var (quotient, remainder) = Int128.DivRem(left: coord, right: cellRaw);

        if ((remainder != 0) && ((coord < 0) ^ (cellRaw < 0))) {
            quotient--;
        }

        return ((int)Int128.Clamp(max: int.MaxValue, min: int.MinValue, value: quotient));
    }
    private static bool TryComputeCellBox(ScatterEntry entry, int cellX, int cellY, int cellZ, out FixedVector3 min, out FixedVector3 max) {
        var cellRaw = ((Int128)entry.CellSize.Value);
        var cxMinRaw = (cellRaw * cellX);
        var cxMaxRaw = (cxMinRaw + cellRaw);
        var czMinRaw = (cellRaw * cellZ);
        var czMaxRaw = (czMinRaw + cellRaw);
        var minX = FixedQ4816.Max(x: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: cxMinRaw)), y: entry.DomainMinX);
        var maxX = FixedQ4816.Min(x: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: cxMaxRaw)), y: entry.DomainMaxX);
        var minZ = FixedQ4816.Max(x: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: czMinRaw)), y: entry.DomainMinZ);
        var maxZ = FixedQ4816.Min(x: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: czMaxRaw)), y: entry.DomainMaxZ);

        if ((maxX <= minX) || (maxZ <= minZ)) {
            min = FixedVector3.Zero;
            max = FixedVector3.Zero;
            return false;
        }

        if (entry.Scatter.Domain == WorldScatterDomainKind.Planar) {
            if (cellY != 0) {
                min = FixedVector3.Zero;
                max = FixedVector3.Zero;
                return false;
            }

            min = new FixedVector3(X: minX, Y: entry.DomainMinY, Z: minZ);
            max = new FixedVector3(X: maxX, Y: entry.DomainMaxY, Z: maxZ);
            return true;
        }

        var cyMinRaw = (cellRaw * cellY);
        var cyMaxRaw = (cyMinRaw + cellRaw);
        var minY = FixedQ4816.Max(x: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: cyMinRaw)), y: entry.DomainMinY);
        var maxY = FixedQ4816.Min(x: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: cyMaxRaw)), y: entry.DomainMaxY);

        if (maxY <= minY) {
            min = FixedVector3.Zero;
            max = FixedVector3.Zero;
            return false;
        }

        min = new FixedVector3(X: minX, Y: minY, Z: minZ);
        max = new FixedVector3(X: maxX, Y: maxY, Z: maxZ);
        return true;
    }
    private static WorldProceduralInstance[] GenerateCell(
        ScatterEntry entry,
        WorldProceduralCellKey key,
        IWorldFieldSampler fieldSampler,
        IWorldScatterStateReader stateReader
    ) {
        if (!TryComputeCellBox(entry: entry, cellX: key.CellX, cellY: key.CellY, cellZ: key.CellZ, max: out var maxBox, min: out var minBox)) {
            return [];
        }

        var candidates = new List<WorldProceduralInstance>();
        var samples2D = ((entry.Scatter.Domain == WorldScatterDomainKind.Planar) ? new List<ProgressiveBlueNoiseSample2D>() : null);
        var samples3D = ((entry.Scatter.Domain != WorldScatterDomainKind.Planar) ? new List<ProgressiveBlueNoiseSample3D>() : null);

        if (samples2D is not null) {
            ProgressiveBlueNoise.SampleRegion2D(
                destination: samples2D,
                maxRank: FixedQ4816.One,
                maxX: maxBox.X,
                maxZ: maxBox.Z,
                minX: minBox.X,
                minZ: minBox.Z,
                seed: entry.EffectiveSeed,
                spacing: entry.Spacing
            );

            for (var index = 0; (index < samples2D.Count); index++) {
                var sample = samples2D[index];
                var candidate = new FixedVector3(X: sample.X, Y: entry.RootFrame.FixedPosition.Y, Z: sample.Z);

                if (TryBuildInstance(
                    candidatePosition: candidate,
                    entry: entry,
                    fieldSampler: fieldSampler,
                    instance: out var built,
                    rank: sample.Rank,
                    sampleCanonicalId: sample.CanonicalId,
                    stateReader: stateReader
                )) {
                    candidates.Add(item: built);
                }
            }
        } else {
            ProgressiveBlueNoise.SampleRegion3D(
                destination: samples3D!,
                max: maxBox,
                maxRank: FixedQ4816.One,
                min: minBox,
                seed: entry.EffectiveSeed,
                spacing: entry.Spacing
            );

            var rootOrigin = entry.RootFrame.FixedPosition;

            for (var index = 0; (index < samples3D!.Count); index++) {
                var sample = samples3D[index];
                var candidate = sample.Position;

                if (entry.Scatter.Domain == WorldScatterDomainKind.Radial) {
                    var relative = (candidate - rootOrigin);

                    if (relative.LengthSquared == FixedQ4816.Zero) {
                        continue;
                    }

                    var dist = relative.Length;

                    if (entry.GroundField is null) {
                        var isThinShell = ((entry.RadialOuterRadius - entry.RadialInnerRadius) < entry.Spacing);
                        var lo = (isThinShell
                            ? FixedQ4816.Max(x: FixedQ4816.FromDouble(value: 0.01), y: (entry.RadialRadius - RadialThinMargin))
                            : entry.RadialInnerRadius);
                        var hi = (isThinShell
                            ? (entry.RadialRadius + RadialThinMargin)
                            : entry.RadialOuterRadius);

                        if ((dist < lo) || (dist > hi)) {
                            continue;
                        }
                        if (isThinShell) {
                            candidate = (rootOrigin + (relative.Normalize() * entry.RadialRadius));
                        }
                    } else {
                        var lowBound = FixedQ4816.Max(x: FixedQ4816.FromDouble(value: 0.01), y: (entry.RadialInnerRadius - entry.Spacing));

                        if ((dist < lowBound) || (dist > entry.RadialOuterRadius)) {
                            continue;
                        }
                    }
                }

                if (TryBuildInstance(
                    candidatePosition: candidate,
                    entry: entry,
                    fieldSampler: fieldSampler,
                    instance: out var built,
                    rank: sample.Rank,
                    sampleCanonicalId: sample.CanonicalId,
                    stateReader: stateReader
                )) {
                    candidates.Add(item: built);
                }
            }
        }

        if (candidates.Count == 0) {
            return [];
        }

        candidates.Sort(comparison: static (a, b) => {
            var rankCmp = a.Rank.CompareTo(other: b.Rank);

            return ((rankCmp != 0) ? rankCmp : a.CanonicalId.CompareTo(value: b.CanonicalId));
        });

        var cap = entry.Scatter.MaxPerCell;

        if (candidates.Count > cap) {
            candidates.RemoveRange(count: (candidates.Count - cap), index: cap);
        }

        return [.. candidates];
    }
    private static bool TryBuildInstance(
        ScatterEntry entry,
        FixedVector3 candidatePosition,
        ulong sampleCanonicalId,
        FixedQ4816 rank,
        IWorldFieldSampler fieldSampler,
        IWorldScatterStateReader stateReader,
        out WorldProceduralInstance instance
    ) {
        instance = default;

        var canonicalId = MixCanonicalId(placementSalt: entry.PlacementSalt, sampleCanonicalId: sampleCanonicalId);
        var overrideVariant = -1;

        if (entry.StateTable is { } stateTable) {
            if (stateReader.TryReadInt(key: FormatCanonicalKey(canonicalId: canonicalId), rowName: stateTable, value: out var stateValue)) {
                if (stateValue < 0L) {
                    return false;
                }
                if (stateValue > 0L) {
                    overrideVariant = ((int)((stateValue - 1L) % entry.Variants.Length));
                }
            }
        }

        var rootOrigin = entry.RootFrame.FixedPosition;
        var isRadial = (entry.Scatter.Domain == WorldScatterDomainKind.Radial);
        var position = candidatePosition;
        var hasSurface = false;
        var upVector = FixedVector3.UnitY;

        if (isRadial) {
            var radialVec = (candidatePosition - rootOrigin);

            upVector = ((radialVec.LengthSquared == FixedQ4816.Zero) ? FixedVector3.UnitY : radialVec.Normalize());
        }

        var surfaceNormal = upVector;
        var curvature = FixedQ4816.Zero;
        var surfaceMaterial = 0;

        if ((entry.Placement.Surface is { } surface) && (entry.GroundField is not null) && (entry.GroundQuery is not null)) {
            FixedVector3 rayOrigin;
            FixedVector3 rayDirection;
            FixedQ4816 rayReach;

            if (isRadial) {
                rayDirection = -upVector;
                rayOrigin = (rootOrigin + (upVector * (entry.RadialOuterRadius + entry.SurfaceFromOffset.Length)));
                rayReach = ((entry.RadialOuterRadius - entry.RadialInnerRadius) + entry.SurfaceReach);
            } else {
                rayOrigin = (candidatePosition + entry.SurfaceFromOffset);
                rayDirection = entry.SurfaceDirection;
                rayReach = entry.SurfaceReach;
            }

            if (!FixedSurfaceQuery.TryRaycast(
                candidate: out var hit,
                direction: in rayDirection,
                field: entry.GroundField,
                normalBackoff: SurfaceNormalBackoff,
                origin: in rayOrigin,
                query: entry.GroundQuery,
                reach: rayReach,
                requireExact: true,
                sampledNormal: out _
            )) {
                if (surface.RequireHit) {
                    return false;
                }
            } else {
                if (isRadial) {
                    var hitOffset = (hit.Point - rootOrigin);

                    upVector = ((hitOffset.LengthSquared == FixedQ4816.Zero) ? upVector : hitOffset.Normalize());
                }

                var facing = FixedVector3.Dot(left: hit.Normal, right: upVector);

                if (facing < entry.SurfaceMinFacing) {
                    return false;
                }

                hasSurface = true;
                surfaceNormal = hit.Normal;
                position = (hit.Point + (hit.Normal * entry.SurfaceOffset));

                var hitPos = new FixedPosition(cellX: 0L, cellY: 0L, cellZ: 0L, local: hit.Point);

                if ((entry.Program is { ReadsCurvature: true }) && (entry.GroundSdfEvaluator is not null)) {
                    _ = entry.GroundSdfEvaluator.TryMeanCurvature(
                        meanCurvature: out curvature,
                        point: hitPos,
                        step: entry.CurvatureStep,
                        unitNormal: hit.Normal
                    );
                }
                _ = entry.GroundField.TryDistance(distance: out _, material: out surfaceMaterial, position: hitPos);
            }
        }

        var localPosition = (position - rootOrigin);
        var slopeDot = FixedQ4816.Clamp(maximum: FixedQ4816.One, minimum: -FixedQ4816.One, value: FixedVector3.Dot(left: surfaceNormal, right: upVector));
        var sinAngle = FixedQ4816.Sqrt(value: FixedQ4816.Max(x: FixedQ4816.Zero, y: (FixedQ4816.One - (slopeDot * slopeDot))));
        var slopeDegrees = (hasSurface
            ? (FixedQ4816.Atan2(x: slopeDot, y: sinAngle) * RadToDeg)
            : FixedQ4816.Zero);
        var altitude = (isRadial ? (localPosition.Length - entry.RadialRadius) : position.Y);
        var programDensity = FixedQ4816.One;
        FixedSpatialResult evalResult = default;

        if (entry.Program is { } program) {
            var context = new FixedSpatialContext(
                Altitude: altitude,
                CellId: canonicalId,
                Curvature: curvature,
                Depth: FixedQ4816.Zero,
                HasSurface: hasSurface,
                LocalPosition: localPosition,
                Material: surfaceMaterial,
                Normal: surfaceNormal,
                Position: position,
                Rank: rank,
                Seed: entry.EffectiveSeed,
                Slope: slopeDegrees,
                Up: upVector
            );

            evalResult = program.Evaluate(context: in context, fields: fieldSampler);
            programDensity = evalResult.Density;

            if (rank >= programDensity) {
                return false;
            }
            if (evalResult.HasOffset) {
                position += evalResult.Offset;
            }
        }

        var lo = unchecked((uint)canonicalId);
        var hi = unchecked((uint)(canonicalId >> 32));
        var variantIndex = 0;

        if (overrideVariant >= 0) {
            variantIndex = overrideVariant;
        } else if (evalResult.HasVariant) {
            var rawIdx = ((long)(FixedQ4816.Floor(value: evalResult.Variant).Value >> FixedQ4816.FractionBitCount));

            variantIndex = ((int)Math.Clamp(max: (entry.Variants.Length - 1), min: 0L, value: rawIdx));
        } else if (entry.Variants.Length > 1) {
            var variantHash = Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: entry.EffectiveSeed ^ 0x11111111u);

            for (var i = 0; (i < entry.VariantCumulativeThresholds.Length); i++) {
                if (variantHash <= entry.VariantCumulativeThresholds[i]) {
                    variantIndex = i;
                    break;
                }
            }
        }

        var selectedVariant = entry.Variants[variantIndex];
        var scaleHash = Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: entry.EffectiveSeed ^ 0x22222222u);
        var variantScale = FixedQ4816.Lerp(amount: scaleHash, from: entry.VariantMinScales[variantIndex], to: entry.VariantMaxScales[variantIndex]);
        var scale = (entry.RootFrame.FixedScale * variantScale);

        if (evalResult.HasScale) {
            scale *= FixedQ4816.Max(x: MinimumScaleFloor, y: evalResult.Scale);
        }

        scale = FixedQ4816.Max(x: MinimumScaleFloor, y: scale);

        var materialOffset = (selectedVariant.MaterialOffset + (evalResult.HasMaterialOffset ? evalResult.MaterialOffset : 0));

        if (materialOffset < 0) {
            materialOffset = 0;
        }

        var rotation = (isRadial
            ? FixedQuaternion.FromTo(from: FixedVector3.UnitY, to: upVector)
            : FixedQuaternion.Identity);

        if (hasSurface && (entry.AlignToSurface > FixedQ4816.Zero)) {
            var fullAngle = FixedQ4816.Atan2(x: slopeDot, y: sinAngle);
            var cross = FixedVector3.Cross(left: upVector, right: surfaceNormal);

            if ((fullAngle > FixedQ4816.Zero) && (cross.LengthSquared > FixedQ4816.Zero)) {
                var alignAngle = (fullAngle * entry.AlignToSurface);

                rotation = (FixedQuaternion.FromAxisAngle(angle: alignAngle, axis: cross.Normalize()) * rotation).Normalize();
            }
        }

        var tiltAngle = (evalResult.HasTilt
            ? FixedQ4816.FromDegrees(degrees: evalResult.Tilt)
            : ((entry.MaxTiltRadians > FixedQ4816.Zero)
                ? (Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: entry.EffectiveSeed ^ 0x33333333u) * entry.MaxTiltRadians)
                : FixedQ4816.Zero));

        if (tiltAngle != FixedQ4816.Zero) {
            var tiltAzimuth = (Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: entry.EffectiveSeed ^ 0x44444444u) * FixedQ4816.Tau);

            var (sinAz, cosAz) = FixedQ4816.SinCos(angle: tiltAzimuth);
            var localAxis = new FixedVector3(X: cosAz, Y: FixedQ4816.Zero, Z: sinAz);
            var worldAxis = rotation.Rotate(vector: localAxis);

            if (worldAxis.LengthSquared > FixedQ4816.Zero) {
                rotation = (FixedQuaternion.FromAxisAngle(angle: tiltAngle, axis: worldAxis.Normalize()) * rotation).Normalize();
            }
        }

        var randomYawOffset = (evalResult.HasYaw
            ? FixedQ4816.FromDegrees(degrees: evalResult.Yaw)
            : ((entry.RandomYawRadians > FixedQ4816.Zero)
                ? ((Pcg3dLatticeNoise.Hash01(x: lo, y: hi, z: entry.EffectiveSeed ^ 0x55555555u) - Half) * entry.RandomYawRadians)
                : FixedQ4816.Zero));
        var totalYaw = (entry.RootFrame.FixedYawRadians + randomYawOffset);

        if (totalYaw != FixedQ4816.Zero) {
            var yawAxis = rotation.Rotate(vector: FixedVector3.UnitY);

            if (yawAxis.LengthSquared > FixedQ4816.Zero) {
                rotation = (FixedQuaternion.FromAxisAngle(angle: totalYaw, axis: yawAxis.Normalize()) * rotation).Normalize();
            }
        }

        instance = new WorldProceduralInstance(
            CanonicalId: canonicalId,
            MaterialOffset: materialOffset,
            Position: position,
            PrototypeId: selectedVariant.PrototypeId,
            Rank: rank,
            Rotation: rotation,
            Scale: scale,
            VariantIndex: variantIndex
        );
        return true;
    }
    private static ulong MixCanonicalId(ulong placementSalt, ulong sampleCanonicalId) {
        var mixed = placementSalt ^ sampleCanonicalId;

        mixed ^= (mixed >> 30);
        mixed *= 0xBF58476D1CE4E5B9UL;
        mixed ^= (mixed >> 27);
        mixed *= 0x94D049BB133111EBUL;
        mixed ^= (mixed >> 31);
        return mixed;
    }
}
