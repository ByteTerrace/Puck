using System.Numerics;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

namespace Puck.World.Server;

/// <summary>
/// Server-side on-demand physics cache for procedural scatter placements. Shares cell generation with
/// <see cref="WorldProceduralPlacementCache"/> and materializes <see cref="FixedStaticCollider"/> cells and
/// <see cref="IFieldEvaluator"/>/<see cref="IFieldBounds"/> queries without boot-time allocation.
/// </summary>
internal sealed class WorldProceduralColliderCache {
    private sealed class LiveFieldSampler(WorldDefinition definition) : IWorldFieldSampler {
        private readonly WorldDefinitionFieldSampler m_fallback = new(definition: definition);

        public IReadOnlyList<WorldFieldRegion> Regions { get; set; } = [];

        public ulong ComputeRevisionSignature() {
            var regions = Regions;
            var sig = ((ulong)regions.Count);

            for (var i = 0; (i < regions.Count); i++) {
                sig = unchecked((sig * 1099511628211UL) ^ ((ulong)regions[i].Lattice.Revision));
            }

            return sig;
        }
        public bool TrySample(string? regionName, string fieldRowName, FixedVector3 worldPosition, out FixedQ4816 value) {
            var regions = Regions;

            if (regions.Count > 0) {
                for (var i = 0; (i < regions.Count); i++) {
                    var region = regions[i];

                    if ((regionName is not null) && !string.Equals(a: region.Name, b: regionName, comparisonType: StringComparison.Ordinal)) {
                        continue;
                    }
                    if (region.Lattice.TryFieldIndex(field: out var fieldIndex, name: fieldRowName) &&
                        region.Lattice.TrySampleBilinear(field: fieldIndex, value: out value, worldPosition: in worldPosition)) {
                        return true;
                    }
                }

                value = FixedQ4816.Zero;
                return false;
            }

            return m_fallback.TrySample(fieldRowName: fieldRowName, regionName: regionName, value: out value, worldPosition: worldPosition);
        }
    }
    private sealed class LiveStateReader(WorldDefinition definition) : IWorldScatterStateReader {
        private readonly WorldDefinitionScatterStateReader m_fallback = new(definition: definition);

        public WorldDefinition Definition { get; set; } = definition;

        public StateArena? Arena { get; set; }
        public ulong EngineTick { get; set; }
        public ulong Tick { get; set; }

        public bool TryReadInt(string rowName, string key, out long value) {
            if (Arena is not { } arena) {
                return m_fallback.TryReadInt(key: key, rowName: rowName, value: out value);
            }

            return WorldStateReader.TryReadWhole(
                arena: arena,
                definition: Definition,
                engineTick: EngineTick,
                key: key,
                rowName: rowName,
                tick: Tick,
                whole: out value
            );
        }
    }
    private sealed class TrackedStateTable(string rowName) {
        public string RowName { get; } = rowName;

        public StateArena? LastArena { get; set; }

        public int Ordinal { get; set; } = -1;

        public ulong LastVersion { get; set; }
    }
    private sealed class VariantContactData {
        public required CreationDocument Document;
        public required bool EmitsContact;
        public required bool CollidesAsField;
        public required FixedQ4816 Margin;
        public required float RawMargin;
        public required FixedStaticCollider? LocalReliefCollider;
        public required IFieldEvaluator? LocalField;
        public required IFieldBounds? LocalBounds;
        public required FixedQ4816 LocalBoundRadius;
        public required bool LocalUnbounded;
    }
    private sealed class ScatterPhysicsEntry {
        public required int PlacementIndex;
        public required WorldPlacement Placement;
        public required bool Holdable;
        public required bool HoldableGrantedByOverride;
        public required int SolidMaterialId;
        public required VariantContactData[] Variants;
        public required FixedAabb DomainBounds;
        public required FixedQ4816 CellSize;
        public required FixedQ4816 MaxVariantWorldRadius;
        public required FixedQ4816 MinStepScale;
        public required bool ReadsFields;
        public required string? StateTable;
    }
    private sealed class CachedColliderCell(
        WorldProceduralCellKey key,
        FixedAabb bounds,
        FixedStaticCollider[] colliders,
        int[] instanceIndices,
        WorldProceduralInstance[] instances,
        int[] variantIndices,
        bool unbounded
    ) {
        public WorldProceduralCellKey Key { get; } = key;
        public FixedAabb Bounds { get; } = bounds;
        public FixedStaticCollider[] Colliders { get; } = colliders;
        public int[] InstanceIndices { get; } = instanceIndices;
        public WorldProceduralInstance[] Instances { get; } = instances;
        public int[] VariantIndices { get; } = variantIndices;
        public bool Unbounded { get; } = unbounded;
    }
    private sealed class ProceduralSolidFieldAdapter(WorldProceduralColliderCache owner) : IFieldEvaluator, IFieldBounds {
        private static readonly FixedQ4816 FarDistance = FixedQ4816.FromInteger(value: 1_000_000_000L);
        private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.5);
        private static readonly FixedQ4816 LinearSlack = FixedQ4816.FromRawBits(value: 8L);
        private static readonly FixedQ4816 DefaultGradientEpsilon = FixedQ4816.FromDouble(value: 0.01);

        [ThreadStatic]
        private static List<WorldProceduralCellKey>? Cells;

        public FieldEvaluatorCapabilities Capabilities => new(StepScale: owner.MinStepScale, WarpFree: true);
        public FixedQ4816 StepScale => owner.MinStepScale;

        public bool TryDistance(FixedPosition position, out FixedQ4816 distance, out int material) {
            distance = FixedQ4816.Zero;
            material = 0;

            if (!position.TryDelta(origin: FixedPosition.Zero, delta: out var worldPoint)) {
                return false;
            }

            if (owner.m_entries.Length == 0) {
                distance = FarDistance;
                return true;
            }

            var cells = (Cells ??= []);
            var bestDistance = FarDistance;
            var bestMaterial = 0;
            var found = false;
            var outsideBound = FarDistance;

            for (var entryIndex = 0; (entryIndex < owner.m_entries.Length); entryIndex++) {
                var entry = owner.m_entries[entryIndex];
                var domainGap = PointToAabbDistance(box: in entry.DomainBounds, point: in worldPoint);
                var minPossibleFromDomain = FixedQ4816.Max(x: FixedQ4816.Zero, y: (domainGap - entry.MaxVariantWorldRadius));

                if (found && (minPossibleFromDomain >= bestDistance)) {
                    outsideBound = FixedQ4816.Min(x: outsideBound, y: minPossibleFromDomain);
                    continue;
                }

                var queryRadius = FixedQ4816.Max(x: entry.CellSize, y: (entry.MaxVariantWorldRadius + FixedQ4816.FromInteger(value: 2L)));

                cells.Clear();
                owner.m_placementCache.GetCellsInSphere(center: worldPoint, destination: cells, placementIndex: entry.PlacementIndex, radius: queryRadius);

                var unvisitedLower = FixedQ4816.Max(x: minPossibleFromDomain, y: FixedQ4816.Max(x: FixedQ4816.Zero, y: (queryRadius - entry.MaxVariantWorldRadius)));

                if (cells.Count == 0) {
                    outsideBound = FixedQ4816.Min(x: outsideBound, y: minPossibleFromDomain);
                    continue;
                }

                outsideBound = FixedQ4816.Min(x: outsideBound, y: unvisitedLower);

                for (var c = 0; (c < cells.Count); c++) {
                    var cell = owner.GetOrBuildCell(entry: entry, key: cells[c]);

                    for (var i = 0; (i < cell.Instances.Length); i++) {
                        ref readonly var inst = ref cell.Instances[i];
                        var variant = entry.Variants[cell.VariantIndices[i]];

                        if (!variant.EmitsContact || (variant.LocalField is null) || (inst.Scale <= FixedQ4816.Zero)) {
                            continue;
                        }

                        var delta = (worldPoint - inst.Position);

                        if (!variant.LocalUnbounded && found) {
                            var sphereClearance = (delta.Length - (variant.LocalBoundRadius * inst.Scale));

                            if (sphereClearance >= bestDistance) {
                                continue;
                            }
                        }

                        var localVec = (inst.Rotation.Conjugate().Rotate(vector: delta) / inst.Scale);

                        if (!variant.LocalField.TryDistance(distance: out var localDist, material: out _, position: FixedPosition.FromLocal(local: localVec))) {
                            continue;
                        }

                        var worldDist = (localDist * inst.Scale);

                        if (!found || (worldDist < bestDistance)) {
                            bestDistance = worldDist;
                            bestMaterial = entry.SolidMaterialId;
                            found = true;
                        }
                    }
                }
            }

            if (!found) {
                distance = outsideBound;
                material = 0;
                return true;
            }

            if (outsideBound < bestDistance) {
                distance = outsideBound;
                material = 0;
                return true;
            }

            distance = bestDistance;
            material = bestMaterial;
            return true;
        }
        public bool TryFieldGradient(FixedPosition position, out FixedVector3 gradient) =>
            TryFieldGradient(position: position, epsilon: FixedQ4816.Zero, gradient: out gradient);
        public bool TryFieldGradient(FixedPosition position, FixedQ4816 epsilon, out FixedVector3 gradient) {
            gradient = FixedVector3.Zero;

            if (!position.TryDelta(origin: FixedPosition.Zero, delta: out var worldPoint) || (owner.m_entries.Length == 0)) {
                return false;
            }

            var cells = (Cells ??= []);
            var bestDistance = FarDistance;
            var hasWinner = false;
            WorldProceduralInstance winningInst = default;
            VariantContactData? winningVariant = null;

            for (var entryIndex = 0; (entryIndex < owner.m_entries.Length); entryIndex++) {
                var entry = owner.m_entries[entryIndex];
                var domainGap = PointToAabbDistance(box: in entry.DomainBounds, point: in worldPoint);

                if (hasWinner && ((domainGap - entry.MaxVariantWorldRadius) >= bestDistance)) {
                    continue;
                }

                var queryRadius = FixedQ4816.Max(x: entry.CellSize, y: (entry.MaxVariantWorldRadius + FixedQ4816.FromInteger(value: 2L)));

                cells.Clear();
                owner.m_placementCache.GetCellsInSphere(center: worldPoint, destination: cells, placementIndex: entry.PlacementIndex, radius: queryRadius);

                for (var c = 0; (c < cells.Count); c++) {
                    var cell = owner.GetOrBuildCell(entry: entry, key: cells[c]);

                    for (var i = 0; (i < cell.Instances.Length); i++) {
                        ref readonly var inst = ref cell.Instances[i];
                        var variant = entry.Variants[cell.VariantIndices[i]];

                        if (!variant.EmitsContact || (variant.LocalField is null) || (inst.Scale <= FixedQ4816.Zero)) {
                            continue;
                        }

                        var delta = (worldPoint - inst.Position);
                        var localVec = (inst.Rotation.Conjugate().Rotate(vector: delta) / inst.Scale);

                        if (!variant.LocalField.TryDistance(distance: out var localDist, material: out _, position: FixedPosition.FromLocal(local: localVec))) {
                            continue;
                        }

                        var worldDist = (localDist * inst.Scale);

                        if (!hasWinner || (worldDist < bestDistance)) {
                            bestDistance = worldDist;
                            winningInst = inst;
                            winningVariant = variant;
                            hasWinner = true;
                        }
                    }
                }
            }

            if (hasWinner && (winningVariant?.LocalField is { } winnerField)) {
                var delta = (worldPoint - winningInst.Position);
                var localVec = (winningInst.Rotation.Conjugate().Rotate(vector: delta) / winningInst.Scale);
                var winnerEpsilon = (epsilon / winningInst.Scale);

                if (winnerField.TryFieldGradient(epsilon: winnerEpsilon, gradient: out var localGrad, position: FixedPosition.FromLocal(local: localVec))) {
                    var worldGrad = winningInst.Rotation.Rotate(vector: localGrad);

                    if (worldGrad.LengthSquared > FixedQ4816.Zero) {
                        gradient = worldGrad.Normalize();
                        return true;
                    }
                }
            }

            var eps = ((epsilon > FixedQ4816.Zero) ? epsilon : DefaultGradientEpsilon);

            // Fall back to central difference when near boundaries or outside active instances.
            if (
                !position.TryTranslate(delta: new FixedVector3(X: eps, Y: FixedQ4816.Zero, Z: FixedQ4816.Zero), result: out var pxP) ||
                !position.TryTranslate(delta: new FixedVector3(X: -eps, Y: FixedQ4816.Zero, Z: FixedQ4816.Zero), result: out var pxM) ||
                !position.TryTranslate(delta: new FixedVector3(X: FixedQ4816.Zero, Y: eps, Z: FixedQ4816.Zero), result: out var pyP) ||
                !position.TryTranslate(delta: new FixedVector3(X: FixedQ4816.Zero, Y: -eps, Z: FixedQ4816.Zero), result: out var pyM) ||
                !position.TryTranslate(delta: new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.Zero, Z: eps), result: out var pzP) ||
                !position.TryTranslate(delta: new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.Zero, Z: -eps), result: out var pzM) ||
                !TryDistance(distance: out var dxP, material: out _, position: pxP) ||
                !TryDistance(distance: out var dxM, material: out _, position: pxM) ||
                !TryDistance(distance: out var dyP, material: out _, position: pyP) ||
                !TryDistance(distance: out var dyM, material: out _, position: pyM) ||
                !TryDistance(distance: out var dzP, material: out _, position: pzP) ||
                !TryDistance(distance: out var dzM, material: out _, position: pzM)
            ) {
                return false;
            }

            var diff = new FixedVector3(X: (dxP - dxM), Y: (dyP - dyM), Z: (dzP - dzM));

            if (diff.LengthSquared <= FixedQ4816.Zero) {
                return false;
            }

            gradient = diff.Normalize();
            return (gradient.LengthSquared > FixedQ4816.Zero);
        }
        public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
            distance = FixedInterval.FromPoint(value: FixedQ4816.Zero);

            if (!lower.TryDelta(origin: FixedPosition.Zero, delta: out var lowerWorld) ||
                !upper.TryDelta(origin: FixedPosition.Zero, delta: out var upperWorld)) {
                return false;
            }

            if ((lowerWorld.X > upperWorld.X) || (lowerWorld.Y > upperWorld.Y) || (lowerWorld.Z > upperWorld.Z)) {
                throw new ArgumentException(message: $"The box's lower corner {lowerWorld} exceeds its upper corner {upperWorld}.", paramName: nameof(lower));
            }

            if (owner.m_entries.Length == 0) {
                distance = FixedInterval.FromPoint(value: FarDistance);
                return true;
            }

            var worldBox = new FixedAabb(Maximum: upperWorld, Minimum: lowerWorld);
            var boxCenter = ((lowerWorld + upperWorld) * Half);
            var boxHalf = ((upperWorld - lowerWorld) * Half);
            var cells = (Cells ??= []);
            var best = new FixedInterval(lower: FarDistance, upper: FarDistance);
            var hasInstanceBound = false;
            var outsideLower = FarDistance;

            for (var entryIndex = 0; (entryIndex < owner.m_entries.Length); entryIndex++) {
                var entry = owner.m_entries[entryIndex];
                var boxDomainGap = AabbDistance(a: in worldBox, b: in entry.DomainBounds);
                var domainLower = FixedQ4816.Max(x: FixedQ4816.Zero, y: (boxDomainGap - entry.MaxVariantWorldRadius));
                var searchBox = worldBox.Grow(margin: FixedQ4816.Max(x: entry.CellSize, y: (entry.MaxVariantWorldRadius + FixedQ4816.FromInteger(value: 2L))));

                if (!searchBox.Intersects(other: in entry.DomainBounds)) {
                    outsideLower = FixedQ4816.Min(x: outsideLower, y: domainLower);
                    continue;
                }

                var unvisitedLower = FixedQ4816.Max(x: domainLower, y: FixedQ4816.Max(x: FixedQ4816.Zero, y: (entry.CellSize - entry.MaxVariantWorldRadius)));

                outsideLower = FixedQ4816.Min(x: outsideLower, y: unvisitedLower);
                cells.Clear();
                owner.m_placementCache.GetCellsInAabb(bounds: in searchBox, destination: cells, placementIndex: entry.PlacementIndex);

                for (var c = 0; (c < cells.Count); c++) {
                    var cell = owner.GetOrBuildCell(entry: entry, key: cells[c]);

                    for (var i = 0; (i < cell.Instances.Length); i++) {
                        ref readonly var inst = ref cell.Instances[i];
                        var variant = entry.Variants[cell.VariantIndices[i]];

                        if (!variant.EmitsContact || (variant.LocalBounds is null) || (inst.Scale <= FixedQ4816.Zero)) {
                            continue;
                        }

                        var rotInv = inst.Rotation.Conjugate();
                        var localCenter = (rotInv.Rotate(vector: (boxCenter - inst.Position)) / inst.Scale);
                        var localHalf = ((AbsRotateHalf(half: boxHalf, rotation: rotInv) / inst.Scale) + new FixedVector3(X: LinearSlack, Y: LinearSlack, Z: LinearSlack));
                        var localLower = FixedPosition.FromLocal(local: (localCenter - localHalf));
                        var localUpper = FixedPosition.FromLocal(local: (localCenter + localHalf));

                        if (!variant.LocalBounds.TryDistanceBounds(distance: out var localInterval, lower: localLower, upper: localUpper)) {
                            return false;
                        }

                        var scaled = (localInterval * FixedInterval.FromPoint(value: inst.Scale));

                        if (scaled.IsUnbounded) {
                            return false;
                        }

                        var worldInterval = new FixedInterval(
                            lower: (scaled.Lower - LinearSlack),
                            upper: (scaled.Upper + LinearSlack)
                        );

                        best = (hasInstanceBound ? FixedInterval.Min(first: best, second: worldInterval) : worldInterval);
                        hasInstanceBound = true;
                    }
                }
            }

            var outsideInterval = new FixedInterval(lower: outsideLower, upper: FarDistance);

            distance = (hasInstanceBound ? FixedInterval.Min(first: best, second: outsideInterval) : outsideInterval);
            return true;
        }

        private static FixedVector3 AbsRotateHalf(FixedVector3 half, in FixedQuaternion rotation) =>
            FixedAabb.OrientedHalfExtent(halfExtent: half, rotation: in rotation);
        private static FixedQ4816 PointToAabbDistance(in FixedVector3 point, in FixedAabb box) {
            var dx = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (box.Minimum.X - point.X), y: (point.X - box.Maximum.X)));
            var dy = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (box.Minimum.Y - point.Y), y: (point.Y - box.Maximum.Y)));
            var dz = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (box.Minimum.Z - point.Z), y: (point.Z - box.Maximum.Z)));

            return new FixedVector3(X: dx, Y: dy, Z: dz).Length;
        }
        private static FixedQ4816 AabbDistance(in FixedAabb a, in FixedAabb b) {
            var dx = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (b.Minimum.X - a.Maximum.X), y: (a.Minimum.X - b.Maximum.X)));
            var dy = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (b.Minimum.Y - a.Maximum.Y), y: (a.Minimum.Y - b.Maximum.Y)));
            var dz = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (b.Minimum.Z - a.Maximum.Z), y: (a.Minimum.Z - b.Maximum.Z)));

            return new FixedVector3(X: dx, Y: dy, Z: dz).Length;
        }
    }

    private const int MaxCachedColliderCells = 2048;

    private readonly Lock m_gate = new();

    private readonly LiveFieldSampler m_fieldSampler;
    private readonly LiveStateReader m_stateReader;
    private readonly WorldProceduralPlacementCache m_placementCache;
    private readonly ScatterPhysicsEntry[] m_entries;
    private readonly ScatterPhysicsEntry?[] m_entriesByPlacement;
    private readonly TrackedStateTable[] m_trackedTables;

    private readonly Dictionary<WorldProceduralCellKey, LinkedListNode<CachedColliderCell>> m_cellCache = [];
    private readonly LinkedList<CachedColliderCell> m_cellLru = new();

    private IReadOnlyList<WorldFieldRegion>? m_lastRegions;
    private ulong m_lastFieldRevision;
    private bool m_hasFieldRevision;
    private long m_generation;

    [ThreadStatic]
    private static List<WorldProceduralCellKey>? QueryCells;

    public WorldProceduralColliderCache(
        WorldDefinition definition,
        IReadOnlyList<WorldFieldRegion>? regions = null,
        int materialIdBase = 0,
        bool defaultGrip = false
    ) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        m_fieldSampler = new LiveFieldSampler(definition: definition) {
            Regions = (regions ?? []),
        };
        m_stateReader = new LiveStateReader(definition: definition);
        m_placementCache = new WorldProceduralPlacementCache(
            definition: definition,
            fieldSampler: m_fieldSampler,
            stateReader: m_stateReader
        );
        m_lastRegions = regions;
        if (regions is { Count: > 0 }) {
            m_lastFieldRevision = m_fieldSampler.ComputeRevisionSignature();
            m_hasFieldRevision = true;
        }

        var entries = new List<ScatterPhysicsEntry>();
        var byPlacement = new ScatterPhysicsEntry?[definition.Placements.Count];
        var tableNames = new HashSet<string>(comparer: StringComparer.Ordinal);
        var variantCache = new Dictionary<(string PrototypeId, float Margin), VariantContactData>();
        var minStepScale = FixedQ4816.One;

        foreach (var placementIndex in m_placementCache.ScatterPlacementIndices) {
            var placement = m_placementCache.GetPlacement(placementIndex: placementIndex);

            if (placement.Solid is not { } solid) {
                continue;
            }

            var scatter = placement.Scatter!;
            var rawVariants = m_placementCache.GetVariants(placementIndex: placementIndex);
            var variantData = new VariantContactData[rawVariants.Length];
            var maxVariantRadius = FixedQ4816.Zero;
            var rootScale = FixedQ4816.FromDouble(value: placement.Scale);

            for (var v = 0; (v < rawVariants.Length); v++) {
                var variant = rawVariants[v];
                var creation = (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: variant.PrototypeId)
                    ?? throw new InvalidOperationException(message: $"Scatter placement '{placement.Id}' references missing prototype '{variant.PrototypeId}'."));
                var cacheKey = (variant.PrototypeId, solid.Margin);

                if (!variantCache.TryGetValue(key: cacheKey, value: out var contact)) {
                    contact = BuildVariantContact(document: creation.EngineDocument, margin: solid.Margin);
                    variantCache[cacheKey] = contact;
                }

                variantData[v] = contact;

                var maxScale = (rootScale * FixedQ4816.FromDouble(value: variant.ScaleMax));
                var variantWorldRadius = (contact.LocalBoundRadius * maxScale);

                if (variantWorldRadius > maxVariantRadius) {
                    maxVariantRadius = variantWorldRadius;
                }
                if (contact.LocalField is { } lf) {
                    minStepScale = FixedQ4816.Min(x: minStepScale, y: lf.Capabilities.StepScale);
                }
            }

            var readsFields = m_placementCache.ReadsFields(placementIndex: placementIndex);
            var stateTable = (string.IsNullOrWhiteSpace(value: scatter.StateTable) ? null : scatter.StateTable);

            if (stateTable is not null) {
                _ = tableNames.Add(item: stateTable);
            }

            var materialId = (materialIdBase + entries.Count);
            var entry = new ScatterPhysicsEntry {
                CellSize = FixedQ4816.FromDouble(value: scatter.CellSize),
                DomainBounds = m_placementCache.GetPlacementDomainBounds(placementIndex: placementIndex),
                Holdable = (placement.Grip?.Holdable ?? defaultGrip),
                HoldableGrantedByOverride = (placement.Grip is not null),
                MaxVariantWorldRadius = FixedQ4816.Max(x: maxVariantRadius, y: FixedQ4816.FromDouble(value: 0.25)),
                MinStepScale = minStepScale,
                Placement = placement,
                PlacementIndex = placementIndex,
                ReadsFields = readsFields,
                SolidMaterialId = materialId,
                StateTable = stateTable,
                Variants = variantData,
            };

            entries.Add(item: entry);
            byPlacement[placementIndex] = entry;
        }

        m_entries = entries.ToArray();
        m_entriesByPlacement = byPlacement;
        MinStepScale = minStepScale;

        var tracked = new List<TrackedStateTable>(capacity: tableNames.Count);

        foreach (var tableName in tableNames) {
            tracked.Add(item: new TrackedStateTable(rowName: tableName));
        }

        m_trackedTables = tracked.ToArray();
        SolidField = new ProceduralSolidFieldAdapter(owner: this);
    }

    public int EntryCount => m_entries.Length;
    public FixedQ4816 MinStepScale { get; }
    public IFieldEvaluator SolidField { get; }

    public IEnumerable<(bool Holdable, bool GrantedByOverride, int MaterialId)> EnumerateSolidGrips() {
        for (var i = 0; (i < m_entries.Length); i++) {
            yield return (m_entries[i].Holdable, m_entries[i].HoldableGrantedByOverride, m_entries[i].SolidMaterialId);
        }
    }
    public void SyncLiveState(
        IReadOnlyList<WorldFieldRegion>? regions,
        WorldDefinition? definition,
        StateArena? arena,
        ulong tick,
        ulong engineTick
    ) {
        if (m_entries.Length == 0) {
            return;
        }

        var invalidateFields = false;

        if (regions is not null) {
            m_fieldSampler.Regions = regions;

            if (m_placementCache.AnyReadsFields) {
                var sig = m_fieldSampler.ComputeRevisionSignature();

                if (!m_hasFieldRevision || !ReferenceEquals(objA: m_lastRegions, objB: regions) || (sig != m_lastFieldRevision)) {
                    m_lastRegions = regions;
                    m_lastFieldRevision = sig;
                    m_hasFieldRevision = true;
                    invalidateFields = true;
                }
            }
        }

        if (invalidateFields) {
            m_placementCache.InvalidateFields();
            InvalidateColliderCells(predicate: static e => e.ReadsFields);
        }

        if (definition is not null) {
            m_stateReader.Definition = definition;
        }

        m_stateReader.Tick = tick;
        m_stateReader.EngineTick = engineTick;

        var currentArena = (arena ?? ((definition is not null) ? WorldStateReader.Arena(definition: definition) : null));

        m_stateReader.Arena = currentArena;

        if ((m_trackedTables.Length > 0) && (currentArena is not null)) {
            for (var i = 0; (i < m_trackedTables.Length); i++) {
                var tracker = m_trackedTables[i];
                var changed = false;

                if (!ReferenceEquals(objA: tracker.LastArena, objB: currentArena)) {
                    tracker.LastArena = currentArena;
                    tracker.Ordinal = (currentArena.Catalog.TryResolve(handle: out var handle, lane: StateLane.Document, name: tracker.RowName)
                        ? handle.Ordinal
                        : -1);
                    tracker.LastVersion = ((tracker.Ordinal >= 0) ? currentArena.RowVersion(rowOrdinal: tracker.Ordinal) : 0UL);
                    changed = true;
                } else if (tracker.Ordinal >= 0) {
                    var version = currentArena.RowVersion(rowOrdinal: tracker.Ordinal);

                    if (version != tracker.LastVersion) {
                        tracker.LastVersion = version;
                        changed = true;
                    }
                }

                if (changed) {
                    m_placementCache.InvalidateStateTable(stateTable: tracker.RowName);
                    InvalidateColliderCells(predicate: e => string.Equals(a: e.StateTable, b: tracker.RowName, comparisonType: StringComparison.Ordinal));
                }
            }
        }
    }
    public void CollectColliders(
        in FixedAabb queryBounds,
        List<FixedStaticCollider> destination,
        List<bool>? holdableOverrides = null,
        bool holdableOnly = false
    ) {
        if ((m_entries.Length == 0) || queryBounds.IsEmpty) {
            return;
        }

        var cells = (QueryCells ??= []);

        for (var e = 0; (e < m_entries.Length); e++) {
            var entry = m_entries[e];

            if (holdableOnly && !entry.Holdable) {
                continue;
            }

            var inflated = queryBounds.Grow(margin: entry.MaxVariantWorldRadius);

            if (!inflated.Intersects(other: in entry.DomainBounds)) {
                continue;
            }

            cells.Clear();
            m_placementCache.GetCellsInAabb(bounds: in inflated, destination: cells, placementIndex: entry.PlacementIndex);

            for (var c = 0; (c < cells.Count); c++) {
                var cell = GetOrBuildCell(entry: entry, key: cells[c]);

                if ((cell.Colliders.Length == 0) || (!cell.Unbounded && !cell.Bounds.Intersects(other: in queryBounds))) {
                    continue;
                }

                destination.AddRange(collection: cell.Colliders);

                if (holdableOverrides is not null) {
                    for (var k = 0; (k < cell.Colliders.Length); k++) {
                        holdableOverrides.Add(item: entry.HoldableGrantedByOverride);
                    }
                }
            }
        }
    }

    private CachedColliderCell GetOrBuildCell(ScatterPhysicsEntry entry, WorldProceduralCellKey key) {
        long generation;

        lock (m_gate) {
            if (m_cellCache.TryGetValue(key: key, value: out var existing)) {
                m_cellLru.Remove(node: existing);
                m_cellLru.AddFirst(node: existing);
                return existing.Value;
            }

            generation = m_generation;
        }

        var instances = m_placementCache.GetOrGenerateCell(key: key);
        var built = BuildCellColliders(entry: entry, instances: instances, key: key);

        lock (m_gate) {
            if (m_cellCache.TryGetValue(key: key, value: out var race)) {
                m_cellLru.Remove(node: race);
                m_cellLru.AddFirst(node: race);
                return race.Value;
            }

            if (generation == m_generation) {
                var node = m_cellLru.AddFirst(value: built);

                m_cellCache[key] = node;

                while (m_cellCache.Count > MaxCachedColliderCells) {
                    var last = m_cellLru.Last;

                    if (last is null) {
                        break;
                    }

                    m_cellLru.RemoveLast();
                    m_cellCache.Remove(key: last.Value.Key);
                }
            }
        }

        return built;
    }
    private void InvalidateColliderCells(Func<ScatterPhysicsEntry, bool> predicate) {
        lock (m_gate) {
            m_generation++;

            var node = m_cellLru.First;

            while (node is not null) {
                var next = node.Next;
                var entry = m_entriesByPlacement[node.Value.Key.PlacementIndex];

                if ((entry is not null) && predicate(arg: entry)) {
                    m_cellLru.Remove(node: node);
                    m_cellCache.Remove(key: node.Value.Key);
                }

                node = next;
            }
        }
    }
    private static CachedColliderCell BuildCellColliders(ScatterPhysicsEntry entry, WorldProceduralCellKey key, WorldProceduralInstance[] instances) {
        var variantIndices = new int[instances.Length];

        if (instances.Length == 0) {
            return new CachedColliderCell(
                bounds: FixedAabb.Empty,
                colliders: [],
                instanceIndices: [],
                instances: instances,
                key: key,
                unbounded: false,
                variantIndices: []
            );
        }

        var colliders = new List<FixedStaticCollider>(capacity: instances.Length);
        var instanceIndices = new List<int>(capacity: instances.Length);
        var box = FixedAabb.Empty;
        var unbounded = false;

        for (var i = 0; (i < instances.Length); i++) {
            ref readonly var inst = ref instances[i];

            variantIndices[i] = inst.VariantIndex;

            var variant = entry.Variants[inst.VariantIndex];

            if (!variant.EmitsContact) {
                continue;
            }

            if (variant.CollidesAsField) {
                if (variant.LocalReliefCollider is not { } localRelief) {
                    continue;
                }

                var placed = localRelief.Placed(origin: inst.Position, rotation: inst.Rotation, scale: inst.Scale);

                colliders.Add(item: placed);
                instanceIndices.Add(item: i);

                if (variant.LocalUnbounded || (placed.Kind == FixedStaticColliderKind.HalfSpace)) {
                    unbounded = true;
                } else {
                    box = box.Enclose(other: ColliderBounds(collider: in placed));
                }

                continue;
            }

            var transform = new FixedCreationStampTransform(
                Origin: inst.Position,
                ReflectionNormal: null,
                Rotation: inst.Rotation,
                Scale: inst.Scale
            );

            CreationStampEmitter.VisitFixedPrimitiveCopies(
                document: variant.Document,
                transform: transform,
                visitor: copy => {
                    var collider = WorldColliderSet.CompilePrimitiveCollider(copy: in copy, margin: variant.Margin);

                    colliders.Add(item: collider);
                    instanceIndices.Add(item: i);

                    if (collider.Kind == FixedStaticColliderKind.HalfSpace) {
                        unbounded = true;
                    } else {
                        box = box.Enclose(other: ColliderBounds(collider: in collider));
                    }
                }
            );
        }

        return new CachedColliderCell(
            bounds: box,
            colliders: [.. colliders],
            instanceIndices: [.. instanceIndices],
            instances: instances,
            key: key,
            unbounded: unbounded,
            variantIndices: variantIndices
        );
    }
    private static VariantContactData BuildVariantContact(CreationDocument document, float margin) {
        var emits = CreationStampEmitter.EmitsContact(document: document);

        if (!emits) {
            return new VariantContactData {
                CollidesAsField = false,
                Document = document,
                EmitsContact = false,
                LocalBoundRadius = FixedQ4816.Zero,
                LocalBounds = null,
                LocalField = null,
                LocalReliefCollider = null,
                LocalUnbounded = false,
                Margin = FixedQ4816.FromDouble(value: margin),
                RawMargin = margin,
            };
        }

        var fixedMargin = FixedQ4816.FromDouble(value: margin);
        var identity = new FixedCreationStampTransform(
            Origin: FixedVector3.Zero,
            ReflectionNormal: null,
            Rotation: FixedQuaternion.Identity,
            Scale: FixedQ4816.One
        );
        var collidesAsField = WorldColliderSet.CollidesAsField(document: document);
        var localRelief = (collidesAsField ? WorldColliderSet.CompileReliefCollider(document: document, margin: margin) : null);
        var hasJitter = CreationStampEmitter.HasFieldBackedJitter(document: document);
        var hasNonJitter = CreationStampEmitter.EmitsNonFieldJitterContact(document: document);

        IFieldEvaluator? localField = null;
        IFieldBounds? localBounds = null;
        var unbounded = false;
        var reachRadius = FixedQ4816.Zero;

        if (hasNonJitter) {
            var builder = new SdfProgramBuilder();
            var contactMaterial = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            CreationStampEmitter.EmitContact(
                applyRelief: true,
                builder: builder,
                document: document,
                margin: margin,
                material: contactMaterial,
                omitFieldBackedJitter: hasJitter,
                transform: identity
            );

            var sdf = new SdfFieldEvaluator(program: builder.Build());

            localField = sdf;
            localBounds = new SdfBoundsCache(field: sdf);
            reachRadius = (FixedQ4816.FromDouble(value: CreationStampEmitter.RenderReach(document: document, fontFor: null, scale: 1f)) + FixedQ4816.Max(x: FixedQ4816.Zero, y: fixedMargin));
        }

        if (hasJitter) {
            var jitterFields = CreationStampEmitter.BuildFieldBackedJitterFields(
                document: document,
                margin: margin,
                materialId: 0,
                transform: identity,
                unbounded: out var jitterUnbounded,
                worldBounds: out var jitterBox
            );

            unbounded |= jitterUnbounded;
            foreach (var jf in jitterFields) {
                localField = ((localField is null) ? jf : new UnionField(a: localField, b: jf));
                localBounds = ((localBounds is null) ? jf : new FieldBoundsUnion(a: localBounds, b: jf));
            }
            if (!jitterBox.IsEmpty) {
                var maxCorner = FixedVector3.Max(left: FixedVector3.Abs(value: jitterBox.Minimum), right: FixedVector3.Abs(value: jitterBox.Maximum));

                reachRadius = FixedQ4816.Max(x: reachRadius, y: maxCorner.Length);
            }
        }

        CreationStampEmitter.VisitFixedPrimitiveCopies(
            document: document,
            omitFieldBackedJitter: hasJitter,
            transform: identity,
            visitor: copy => {
                if (copy.Shape.Type == SdfSolidPrimitive.Plane) {
                    unbounded = true;
                } else {
                    var box = FixedAabb.FromCenter(center: copy.Center, extent: (copy.HalfExtents + new FixedVector3(X: fixedMargin, Y: fixedMargin, Z: fixedMargin)));
                    var maxCorner = FixedVector3.Max(left: FixedVector3.Abs(value: box.Minimum), right: FixedVector3.Abs(value: box.Maximum));

                    reachRadius = FixedQ4816.Max(x: reachRadius, y: maxCorner.Length);
                }
            }
        );

        return new VariantContactData {
            CollidesAsField = collidesAsField,
            Document = document,
            EmitsContact = true,
            LocalBoundRadius = FixedQ4816.Max(x: reachRadius, y: FixedQ4816.FromDouble(value: 0.1)),
            LocalBounds = localBounds,
            LocalField = localField,
            LocalReliefCollider = localRelief,
            LocalUnbounded = unbounded,
            Margin = fixedMargin,
            RawMargin = margin,
        };
    }
    private static FixedAabb ColliderBounds(in FixedStaticCollider collider) => collider.Kind switch {
        FixedStaticColliderKind.Sphere => FixedAabb.Around(center: collider.Center, radius: collider.Extent.X),
        FixedStaticColliderKind.AxisAlignedBox => FixedAabb.FromCenter(center: collider.Center, extent: collider.Extent),
        FixedStaticColliderKind.OrientedBox or FixedStaticColliderKind.Field or FixedStaticColliderKind.Superellipsoid =>
            FixedAabb.AboutOriented(center: collider.Center, halfExtent: (collider.Extent + new FixedVector3(X: collider.Radius, Y: collider.Radius, Z: collider.Radius)), rotation: collider.Rotation),
        FixedStaticColliderKind.RoundedBox or FixedStaticColliderKind.ChamferedBox =>
            FixedAabb.AboutOriented(center: collider.Center, halfExtent: (collider.Extent + new FixedVector3(X: collider.Radius, Y: collider.Radius, Z: collider.Radius)), rotation: collider.Rotation),
        FixedStaticColliderKind.Cylinder =>
            FixedAabb.AboutOriented(center: collider.Center, halfExtent: new FixedVector3(X: (collider.Extent.X + collider.Radius), Y: (collider.Extent.Y + collider.Radius), Z: (collider.Extent.Z + collider.Radius)), rotation: collider.Rotation),
        _ => FixedAabb.Everywhere,
    };
}
