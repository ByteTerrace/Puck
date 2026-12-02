using System.Collections.Concurrent;
using System.Numerics;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

internal readonly record struct ProceduralTemplate(SdfMeshTemplateRange Range, int MaxMaterialOffset, bool UsesRootMaterialFrame);

/// <summary>
/// Client-side asynchronous procedural scatter manager. Shares Q48.16 generation with
/// <see cref="WorldProceduralPlacementCache"/>, mirrors live fields/state without allocation races,
/// applies camera-distance hysteresis and rank thinning, and reuses pooled <see cref="SdfMeshInstance"/> rows.
/// </summary>
public sealed class WorldProceduralAssets {
    private sealed record ScatterPickIdentity(string PlacementId, ulong CanonicalId);
    private sealed class FieldSnapshot(FixedVector3 origin, FixedQ4816 cellSize, int width, int depth, int layers, FixedQ4816[] values) {
        public FixedVector3 Origin { get; } = origin;
        public FixedQ4816 CellSize { get; } = cellSize;
        public int Width { get; } = width;
        public int Depth { get; } = depth;
        public int Layers { get; } = layers;
        public FixedQ4816[] Values { get; } = values;

        public bool TrySampleBilinear(in FixedVector3 worldPosition, out FixedQ4816 value) {
            if ((Width <= 0) || (Depth <= 0) || (Layers <= 0) || (CellSize <= FixedQ4816.Zero) || (Values.Length < (Width * Depth))) {
                value = FixedQ4816.Zero;
                return false;
            }

            var half = FixedQ4816.FromDouble(value: 0.5);
            var fx = (((worldPosition.X - Origin.X) / CellSize) - half);
            var fz = (((worldPosition.Z - Origin.Z) / CellSize) - half);
            var maxX = FixedQ4816.FromInteger(value: (Width - 1));
            var maxZ = FixedQ4816.FromInteger(value: (Depth - 1));

            fx = FixedQ4816.Clamp(maximum: maxX, minimum: FixedQ4816.Zero, value: fx);
            fz = FixedQ4816.Clamp(maximum: maxZ, minimum: FixedQ4816.Zero, value: fz);

            var x0 = ((int)(FixedQ4816.Floor(value: fx).Value >> FixedQ4816.FractionBitCount));
            var z0 = ((int)(FixedQ4816.Floor(value: fz).Value >> FixedQ4816.FractionBitCount));
            var x1 = Math.Min(val1: (Width - 1), val2: (x0 + 1));
            var z1 = Math.Min(val1: (Depth - 1), val2: (z0 + 1));
            var tx = (fx - FixedQ4816.FromInteger(value: x0));
            var tz = (fz - FixedQ4816.FromInteger(value: z0));

            var v00 = Values[(((z0 * Layers) * Width) + x0)];
            var v10 = Values[(((z0 * Layers) * Width) + x1)];
            var v01 = Values[(((z1 * Layers) * Width) + x0)];
            var v11 = Values[(((z1 * Layers) * Width) + x1)];

            var a = FixedQ4816.Lerp(amount: tx, from: v00, to: v10);
            var b = FixedQ4816.Lerp(amount: tx, from: v01, to: v11);

            value = FixedQ4816.Lerp(amount: tz, from: a, to: b);
            return true;
        }
    }
    private sealed class LiveClientFieldSampler(WorldDefinition definition) : IWorldFieldSampler {
        private readonly WorldDefinition m_definition = definition;
        private readonly WorldDefinitionFieldSampler m_fallback = new(definition: definition);
        private readonly Dictionary<(string Region, string Field), (int Slot, int Changed)> m_tracked = [];
        private Dictionary<(string Region, string Field), FieldSnapshot> m_snapshots = [];

        public bool SyncFromMirror(WorldStateMirror? mirror) {
            if ((mirror is null) || (m_definition.FieldRegions.Count == 0)) {
                return false;
            }

            Dictionary<(string Region, string Field), FieldSnapshot>? next = null;
            var changedAny = false;

            foreach (var region in m_definition.FieldRegions) {
                var lattice = region.Lattice;

                foreach (var row in region.Fields) {
                    var key = (region.Name, row.Name);
                    var slot = mirror.SlotOf(binding: new StateBinding(Key: null, Row: row.Name, Target: false), conversion: WorldStateConversion.Row);

                    if (slot < 0) {
                        continue;
                    }

                    var changed = mirror.Changed(slot: slot);
                    var values = mirror.RowValues(slot: slot);
                    var expectedCount = ((lattice.Width * lattice.Depth) * lattice.Layers);

                    if (values.Length < expectedCount) {
                        continue;
                    }

                    if (!m_tracked.TryGetValue(key: key, value: out var prev) || (prev.Slot != slot) || (prev.Changed != changed)) {
                        next ??= new Dictionary<(string Region, string Field), FieldSnapshot>(dictionary: m_snapshots);

                        var fixedValues = new FixedQ4816[expectedCount];

                        for (var i = 0; (i < expectedCount); i++) {
                            fixedValues[i] = FixedQ4816.FromDouble(value: values[i]);
                        }

                        next[key] = new FieldSnapshot(
                            cellSize: FixedQ4816.FromDouble(value: lattice.CellSize),
                            depth: lattice.Depth,
                            layers: lattice.Layers,
                            origin: FixedVector3.FromVector3(value: lattice.Origin),
                            values: fixedValues,
                            width: lattice.Width
                        );
                        m_tracked[key] = (slot, changed);
                        changedAny = true;
                    }
                }
            }

            if (next is not null) {
                Volatile.Write(location: ref m_snapshots, value: next);
            }

            return changedAny;
        }
        public bool TrySample(string? regionName, string fieldRowName, FixedVector3 worldPosition, out FixedQ4816 value) {
            if (string.IsNullOrEmpty(value: fieldRowName)) {
                value = FixedQ4816.Zero;
                return false;
            }

            var snapshots = Volatile.Read(location: ref m_snapshots);

            if (snapshots.Count > 0) {
                if (regionName is not null) {
                    if (snapshots.TryGetValue(key: (regionName, fieldRowName), value: out var exact) &&
                        exact.TrySampleBilinear(value: out value, worldPosition: in worldPosition)) {
                        return true;
                    }
                } else {
                    foreach (var (k, snapshot) in snapshots) {
                        if (string.Equals(a: k.Field, b: fieldRowName, comparisonType: StringComparison.Ordinal) &&
                            snapshot.TrySampleBilinear(value: out value, worldPosition: in worldPosition)) {
                            return true;
                        }
                    }
                }
            }

            return m_fallback.TrySample(fieldRowName: fieldRowName, regionName: regionName, value: out value, worldPosition: worldPosition);
        }
    }
    private sealed class LiveClientStateReader(WorldDefinition definition) : IWorldScatterStateReader {
        private readonly WorldDefinitionScatterStateReader m_fallback = new(definition: definition);

        private WorldStateMirror? m_mirror;

        public void SetMirror(WorldStateMirror? mirror) => Volatile.Write(location: ref m_mirror, value: mirror);
        public bool TryReadInt(string rowName, string key, out long value) {
            var mirror = Volatile.Read(location: ref m_mirror);

            if ((mirror is not null) && mirror.TryReadInt(key: key, rowName: rowName, value: out value)) {
                return true;
            }

            return m_fallback.TryReadInt(key: key, rowName: rowName, value: out value);
        }
    }
    private readonly record struct CompletedCell(WorldProceduralCellKey Key, long Generation, WorldProceduralInstance[] Instances);

    private readonly ConcurrentQueue<CompletedCell> m_completed = new();
    private readonly Dictionary<WorldProceduralCellKey, WorldProceduralInstance[]> m_residentCells = [];
    private readonly HashSet<WorldProceduralCellKey> m_inFlightKeys = [];
    private readonly HashSet<WorldProceduralCellKey> m_desiredSet = [];
    private readonly List<WorldProceduralCellKey> m_desiredList = [];
    private readonly List<WorldProceduralCellKey> m_evictScratch = [];
    private readonly List<WorldProceduralCellKey> m_sortedKeys = [];
    private readonly List<SdfMeshInstance> m_instancePool = [];
    private readonly List<SdfMeshInstance> m_activeCopies = [];

    private WorldDefinition? m_definition;
    private WorldProceduralPlacementCache? m_cache;
    private LiveClientFieldSampler? m_fieldSampler;
    private LiveClientStateReader? m_stateReader;
    private long m_generation;
    private int m_inFlightCount;

    private long m_lastMirrorRevision = -1L;
    private long m_lastTemplateVersion = -1L;

    private Vector3 m_lastThinViewer;
    private bool m_hasThinning;
    private bool m_dirty;

    /// <summary>Gets the active rendered <see cref="SdfMeshInstance"/> rows produced by streamed procedural cells.</summary>
    public IReadOnlyList<SdfMeshInstance> Copies => m_activeCopies;
    /// <summary>Gets whether background cells remain queued or copies must still catch up to viewer/template changes.</summary>
    public bool HasPendingCells =>
        ((Volatile.Read(location: ref m_inFlightCount) > 0) || !m_completed.IsEmpty || m_dirty);

    /// <summary>Marks active procedural copies for template refresh after static asset re-emission.</summary>
    public void MarkTemplatesDirty() {
        if (m_cache is { ScatterPlacementIndices.Count: > 0 }) {
            m_dirty = true;
        }
    }

    /// <summary>Refreshes already-resident procedural copies once new static template ranges have been emitted.</summary>
    internal bool RefreshTemplates(Func<string, ProceduralTemplate?> resolveTemplate, long templateVersion, Vector3 viewerPosition) {
        ArgumentNullException.ThrowIfNull(argument: resolveTemplate);

        if ((m_cache is null) || (m_residentCells.Count == 0)) {
            return false;
        }

        var changed = RebuildActiveCopies(
            anyTemplateMissing: out var anyTemplateMissing,
            resolveTemplate: resolveTemplate,
            viewerPosition: viewerPosition
        );

        m_lastTemplateVersion = templateVersion;
        m_lastThinViewer = viewerPosition;
        m_dirty = (m_dirty || anyTemplateMissing || (Volatile.Read(location: ref m_inFlightCount) > 0));
        return changed;
    }
    /// <summary>Updates streamed cells around <paramref name="viewerPosition"/>, draining finished background work and pooling <see cref="SdfMeshInstance"/> rows.</summary>
    internal bool Update(
        WorldDefinition definition,
        WorldStateMirror? mirror,
        Vector3 viewerPosition,
        Func<string, ProceduralTemplate?> resolveTemplate,
        long templateVersion,
        bool synchronous = false
    ) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: resolveTemplate);

        var copiesChanged = false;
        var cellsDirty = false;

        if (!ReferenceEquals(objA: definition, objB: m_definition)) {
            ResetDefinition(definition: definition, mirror: mirror);
            cellsDirty = true;
        }

        if ((m_cache is null) || (m_cache.ScatterPlacementIndices.Count == 0)) {
            if (m_activeCopies.Count > 0) {
                m_activeCopies.Clear();
                m_dirty = false;
                return true;
            }

            m_dirty = false;
            return false;
        }

        m_stateReader?.SetMirror(mirror: mirror);

        if ((mirror is not null) && (m_fieldSampler?.SyncFromMirror(mirror: mirror) == true)) {
            _ = Interlocked.Increment(location: ref m_generation);
            m_inFlightKeys.Clear();
            m_cache.InvalidateFields();
            RemoveResidentWhere(predicate: idx => m_cache.ReadsFields(placementIndex: idx));
            cellsDirty = true;
        }

        var mirrorRev = (mirror?.Revision ?? -1L);

        if (mirrorRev != m_lastMirrorRevision) {
            m_lastMirrorRevision = mirrorRev;

            if (m_cache.AnyReadsStateTable) {
                _ = Interlocked.Increment(location: ref m_generation);
                m_inFlightKeys.Clear();
                m_cache.InvalidateStateTable();
                RemoveResidentWhere(predicate: idx => m_cache.ReadsStateTable(placementIndex: idx));
                cellsDirty = true;
            }
        }

        while (m_completed.TryDequeue(result: out var completed)) {
            m_inFlightKeys.Remove(item: completed.Key);

            if (completed.Generation != Volatile.Read(location: ref m_generation)) {
                continue;
            }

            m_residentCells[completed.Key] = completed.Instances;
            cellsDirty = true;
        }

        var viewerFixed = FixedVector3.FromVector3(value: viewerPosition);

        m_desiredSet.Clear();
        m_desiredList.Clear();

        foreach (var placementIndex in m_cache.ScatterPlacementIndices) {
            var scatter = m_cache.GetPlacement(placementIndex: placementIndex).Scatter!;
            var streamRadius = FixedQ4816.FromDouble(value: scatter.StreamRadius);

            m_desiredList.Clear();
            m_cache.GetCellsInSphere(center: viewerFixed, destination: m_desiredList, placementIndex: placementIndex, radius: streamRadius);

            for (var i = 0; (i < m_desiredList.Count); i++) {
                _ = m_desiredSet.Add(item: m_desiredList[i]);
            }
        }

        m_evictScratch.Clear();
        foreach (var key in m_residentCells.Keys) {
            if (m_desiredSet.Contains(item: key)) {
                continue;
            }

            var scatter = m_cache.GetPlacement(placementIndex: key.PlacementIndex).Scatter!;
            var evictRadius = FixedQ4816.FromDouble(value: (scatter.StreamRadius + scatter.CellSize));
            var cellBounds = m_cache.GetCellBounds(key: key);

            if (PointToAabbDistance(box: in cellBounds, point: in viewerFixed) > evictRadius) {
                m_evictScratch.Add(item: key);
            }
        }

        if (m_evictScratch.Count > 0) {
            for (var i = 0; (i < m_evictScratch.Count); i++) {
                _ = m_residentCells.Remove(key: m_evictScratch[i]);
            }

            cellsDirty = true;
        }

        var currentGen = Volatile.Read(location: ref m_generation);
        var queuedAny = false;

        foreach (var desiredKey in m_desiredSet) {
            if (m_residentCells.ContainsKey(key: desiredKey)) {
                continue;
            }

            if (synchronous) {
                m_residentCells[desiredKey] = m_cache.GetOrGenerateCell(key: desiredKey);
                cellsDirty = true;
            } else if (m_inFlightKeys.Add(item: desiredKey)) {
                EnqueueCellWork(cache: m_cache, generation: currentGen, key: desiredKey);
                queuedAny = true;
            }
        }

        var templateMoved = (templateVersion != m_lastTemplateVersion);
        var thinningMoved = (m_hasThinning && (Vector3.DistanceSquared(value1: viewerPosition, value2: m_lastThinViewer) > 0.01f));

        if (cellsDirty || templateMoved || thinningMoved || m_dirty) {
            copiesChanged = RebuildActiveCopies(
                anyTemplateMissing: out var anyTemplateMissing,
                resolveTemplate: resolveTemplate,
                viewerPosition: viewerPosition
            );
            m_lastTemplateVersion = templateVersion;
            m_lastThinViewer = viewerPosition;
            m_dirty = (anyTemplateMissing || queuedAny);
        } else {
            m_dirty = queuedAny;
        }

        return copiesChanged;
    }

    /// <summary>Queues newly needed cells and marks pending state when the presenter updates the frame view position.</summary>
    public void NoteViewerPosition(WorldDefinition definition, WorldStateMirror? mirror, Vector3 viewerPosition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (!HasScatter(definition: definition)) {
            return;
        }

        if (!ReferenceEquals(objA: definition, objB: m_definition)) {
            ResetDefinition(definition: definition, mirror: mirror);
            m_dirty = true;
        }

        if (m_cache is null) {
            return;
        }

        m_stateReader?.SetMirror(mirror: mirror);

        var viewerFixed = FixedVector3.FromVector3(value: viewerPosition);
        var currentGen = Volatile.Read(location: ref m_generation);

        foreach (var placementIndex in m_cache.ScatterPlacementIndices) {
            var scatter = m_cache.GetPlacement(placementIndex: placementIndex).Scatter!;
            var streamRadius = FixedQ4816.FromDouble(value: scatter.StreamRadius);

            m_desiredList.Clear();
            m_cache.GetCellsInSphere(center: viewerFixed, destination: m_desiredList, placementIndex: placementIndex, radius: streamRadius);

            for (var i = 0; (i < m_desiredList.Count); i++) {
                var key = m_desiredList[i];

                if (!m_residentCells.ContainsKey(key: key) && m_inFlightKeys.Add(item: key)) {
                    EnqueueCellWork(cache: m_cache, generation: currentGen, key: key);
                    m_dirty = true;
                }
            }
        }

        if (m_hasThinning && (Vector3.DistanceSquared(value1: viewerPosition, value2: m_lastThinViewer) > 0.01f)) {
            m_dirty = true;
        }
    }

    private void ResetDefinition(WorldDefinition definition, WorldStateMirror? mirror) {
        _ = Interlocked.Increment(location: ref m_generation);
        m_residentCells.Clear();
        m_inFlightKeys.Clear();
        while (m_completed.TryDequeue(result: out _)) { }

        m_definition = definition;
        m_lastMirrorRevision = -1L;
        m_lastTemplateVersion = -1L;
        m_lastThinViewer = Vector3.Zero;

        if (!HasScatter(definition: definition)) {
            m_cache = null;
            m_fieldSampler = null;
            m_stateReader = null;
            m_hasThinning = false;
            m_dirty = false;
            return;
        }

        m_fieldSampler = new LiveClientFieldSampler(definition: definition);
        m_stateReader = new LiveClientStateReader(definition: definition);
        m_stateReader.SetMirror(mirror: mirror);
        _ = m_fieldSampler.SyncFromMirror(mirror: mirror);
        m_cache = new WorldProceduralPlacementCache(
            definition: definition,
            fieldSampler: m_fieldSampler,
            stateReader: m_stateReader
        );

        var hasThin = false;

        foreach (var idx in m_cache.ScatterPlacementIndices) {
            var scatter = m_cache.GetPlacement(placementIndex: idx).Scatter!;

            if ((scatter.ThinFrom is not null) && (scatter.ThinTo is not null)) {
                hasThin = true;
                break;
            }
        }

        m_hasThinning = hasThin;
        m_dirty = (m_cache.ScatterPlacementIndices.Count > 0);
    }
    private void RemoveResidentWhere(Func<int, bool> predicate) {
        m_evictScratch.Clear();
        foreach (var key in m_residentCells.Keys) {
            if (predicate(arg: key.PlacementIndex)) {
                m_evictScratch.Add(item: key);
            }
        }

        for (var i = 0; (i < m_evictScratch.Count); i++) {
            _ = m_residentCells.Remove(key: m_evictScratch[i]);
        }
    }
    private void EnqueueCellWork(WorldProceduralPlacementCache cache, long generation, WorldProceduralCellKey key) {
        _ = Interlocked.Increment(location: ref m_inFlightCount);
        ThreadPool.UnsafeQueueUserWorkItem(
            callBack: state => {
                var (owner, workCache, workGen, workKey) = state;

                try {
                    if (Volatile.Read(location: ref owner.m_generation) == workGen) {
                        var instances = workCache.GetOrGenerateCell(key: workKey);

                        owner.m_completed.Enqueue(item: new CompletedCell(Generation: workGen, Instances: instances, Key: workKey));
                    } else {
                        owner.m_completed.Enqueue(item: new CompletedCell(Generation: workGen, Instances: [], Key: workKey));
                    }
                } finally {
                    _ = Interlocked.Decrement(location: ref owner.m_inFlightCount);
                }
            },
            preferLocal: false,
            state: (this, cache, generation, key)
        );
    }
    private bool RebuildActiveCopies(
        Vector3 viewerPosition,
        Func<string, ProceduralTemplate?> resolveTemplate,
        out bool anyTemplateMissing
    ) {
        anyTemplateMissing = false;

        var cache = m_cache;

        if (cache is null) {
            if (m_activeCopies.Count == 0) {
                return false;
            }

            m_activeCopies.Clear();
            return true;
        }

        m_sortedKeys.Clear();
        foreach (var key in m_residentCells.Keys) {
            m_sortedKeys.Add(item: key);
        }

        m_sortedKeys.Sort(comparison: static (a, b) => {
            var p = a.PlacementIndex.CompareTo(value: b.PlacementIndex);

            if (p != 0) { return p; }
            var y = a.CellY.CompareTo(value: b.CellY);

            if (y != 0) { return y; }
            var z = a.CellZ.CompareTo(value: b.CellZ);

            return ((z != 0) ? z : a.CellX.CompareTo(value: b.CellX));
        });

        var previousCount = m_activeCopies.Count;
        var changed = false;
        var used = 0;

        for (var k = 0; (k < m_sortedKeys.Count); k++) {
            var key = m_sortedKeys[k];
            var instances = m_residentCells[key];

            if (instances.Length == 0) {
                continue;
            }

            var placement = cache.GetPlacement(placementIndex: key.PlacementIndex);
            var scatter = placement.Scatter!;
            var placementId = placement.Id;
            var hasThin = ((scatter.ThinFrom is { } thinFromVal) && (scatter.ThinTo is { } thinToVal) && (thinToVal > thinFromVal));
            var thinFrom = (scatter.ThinFrom ?? 0f);
            var thinTo = (scatter.ThinTo ?? 0f);

            for (var i = 0; (i < instances.Length); i++) {
                ref readonly var inst = ref instances[i];

                if (resolveTemplate(arg: inst.PrototypeId) is not { Range.InstanceCount: > 0 } template) {
                    anyTemplateMissing = true;
                    continue;
                }

                var pos = inst.Position.ToVector3();

                if (hasThin) {
                    var dist = Vector3.Distance(value1: viewerPosition, value2: pos);

                    if (dist >= thinTo) {
                        continue;
                    }
                    if (dist > thinFrom) {
                        var t = ((dist - thinFrom) / (thinTo - thinFrom));
                        var keepCeiling = (1f - t);

                        if (((float)((double)inst.Rank)) >= keepCeiling) {
                            continue;
                        }
                    }
                }

                var rot = inst.Rotation.ToQuaternion();
                var scale = ((float)((double)inst.Scale));
                var clampedMatOffset = Math.Clamp(max: template.MaxMaterialOffset, min: 0, value: inst.MaterialOffset);
                var identity = new ScatterPickIdentity(CanonicalId: inst.CanonicalId, PlacementId: placementId);
                var transform = new DynamicTransform(Orientation: rot, Position: pos);

                SdfMeshInstance copy;

                if (used < m_instancePool.Count) {
                    copy = m_instancePool[used];
                    changed |= copy.Update(
                        assetSlot: 0,
                        audience: SdfMeshAudience.Neutral,
                        clip: null,
                        identity: identity,
                        isDynamic: false,
                        material: 0,
                        materialOffset: clampedMatOffset,
                        mesh: null,
                        motionIdentity: null,
                        otherAssetSlots: [],
                        scale: scale,
                        templateRange: template.Range,
                        transform: transform,
                        usesRootMaterialFrame: template.UsesRootMaterialFrame
                    );
                } else {
                    copy = new SdfMeshInstance(
                        AssetSlot: 0,
                        Identity: identity,
                        IsDynamic: false,
                        Scale: scale,
                        Transform: transform
                    ) {
                        MaterialOffset = clampedMatOffset,
                        TemplateRange = template.Range,
                        UsesRootMaterialFrame = template.UsesRootMaterialFrame,
                    };
                    m_instancePool.Add(item: copy);
                    changed = true;
                }

                used++;
            }
        }

        if (used != previousCount) {
            changed = true;
        }

        m_activeCopies.Clear();
        for (var i = 0; (i < used); i++) {
            m_activeCopies.Add(item: m_instancePool[i]);
        }

        return changed;
    }
    private static bool HasScatter(WorldDefinition definition) {
        var placements = definition.Placements;

        for (var i = 0; (i < placements.Count); i++) {
            if (placements[i]?.Scatter is not null) {
                return true;
            }
        }

        return false;
    }
    private static FixedQ4816 PointToAabbDistance(in FixedVector3 point, in FixedAabb box) {
        var dx = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (box.Minimum.X - point.X), y: (point.X - box.Maximum.X)));
        var dy = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (box.Minimum.Y - point.Y), y: (point.Y - box.Maximum.Y)));
        var dz = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (box.Minimum.Z - point.Z), y: (point.Z - box.Maximum.Z)));

        return new FixedVector3(X: dx, Y: dy, Z: dz).Length;
    }
}
