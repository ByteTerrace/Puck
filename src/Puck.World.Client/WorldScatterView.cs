using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Physics.Fields;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>The template a scatter variant's copies draw: its emitted instance range, how far its material offset may
/// reach, and whether it reads materials in the root's frame.</summary>
internal readonly record struct ScatterTemplate(SdfMeshTemplateRange Range, int MaxMaterialOffset, bool UsesRootMaterialFrame);

/// <summary>
/// A presentation's view of its world's streamed scatter: the cells around every active view, read from the world's one
/// <see cref="WorldScatterStore"/> (shared with an authority in the same process), drawn as pooled
/// <see cref="SdfMeshInstance"/> rows. Field rows the programs read are restored into the view's own fixed-point
/// lattices when a row's mirror value moves, so a cell is generated from the same values the authority holds and lands in
/// the store under the same stamp. A cell whose stamp moved stays drawn until its regenerated cell swaps in. Cells
/// missing from the store are generated across the job pool between one frame's update and the next, reading lattices
/// that stay unchanged until the fork is joined. State overrides are applied when copies are laid out, using the
/// mirror's row versions and the delivered clocks for rows with time traits.
/// </summary>
public sealed class WorldScatterView {
    // The most cells one fork generates; the rest wait for the next frame's fork.
    private const int MaxCellsPerFork = 64;
    // How far, in metres, a view moves before thinning lays copies out again.
    private const float ThinningStep = 0.5f;

    private sealed class Shown(WorldScatterCell cell) {
        public readonly WorldScatterCell Cell = cell;
        // Each instance's pick target, made the first time it is drawn and again only when an override changes its variant.
        public readonly WorldPickTarget?[] Targets = new WorldPickTarget?[cell.Instances.Length];
    }
    // One lattice with its fields' delivered rows: each field's row binding (null for a field no row names), the mirror
    // change it last restored, and the raw values a restore writes, which start at the compiled initial values.
    private sealed class DeliveredLattice {
        public readonly FieldLattice Lattice;
        public readonly StateBinding?[] Rows;
        public readonly int[] Restored;
        public readonly long[][] Raw;
        public readonly FieldLattice.Checkpoint Checkpoint;

        public DeliveredLattice(FieldLattice lattice, WorldFieldsSection region) {
            Lattice = lattice;
            Rows = new StateBinding?[lattice.FieldCount];
            Restored = new int[lattice.FieldCount];
            Raw = new long[lattice.FieldCount][];
            foreach (var row in region.Fields) {
                if (lattice.TryFieldIndex(field: out var field, name: row.Name)) { Rows[field] = new StateBinding(Key: null, Row: row.Name, Target: false); }
            }
            for (var field = 0; (field < Raw.Length); field++) {
                Raw[field] = new long[lattice.CellCount];
                for (var cell = 0; (cell < lattice.CellCount); cell++) { Raw[field][cell] = lattice.Value(cell: cell, field: field).Value; }
            }
            Checkpoint = new FieldLattice.Checkpoint(Raw: Raw);
        }
    }
    private sealed class Generation : IJobPartitions {
        public readonly List<WorldScatterCellKey> Keys = [];
        public readonly List<ulong> Stamps = [];
        public WorldScatterCell?[] Cells = [];
        public WorldScatterStore? Store;
        public WorldScatterFields? Fields;

        public void Run(int partition) => Cells[partition] = Store!.Get(fields: Fields!, key: Keys[partition], stamp: Stamps[partition]);
    }

    private readonly Dictionary<WorldScatterCellKey, Shown> m_shown = [];
    private readonly HashSet<WorldScatterCellKey> m_wanted = [];
    private readonly List<WorldScatterCellKey> m_order = [];
    private readonly List<WorldScatterCellKey> m_evict = [];
    private readonly List<WorldScatterCell> m_retain = [];
    private readonly List<Vector3> m_viewers = [];
    private readonly List<Vector3> m_laidOutViewers = [];
    // Each placement's cell under each view (placement-major), with the cell's whole world box, as of this update and as
    // of the last stream: the wanted cells are a function of these cells alone.
    private readonly List<(WorldScatterCellKey Cell, FixedAabb Box)> m_viewerCells = [];
    private readonly List<WorldScatterCellKey> m_streamedCells = [];
    private readonly List<SdfMeshInstance> m_pool = [];
    private readonly List<SdfMeshInstance> m_copies = [];
    private readonly Generation m_generation = new();

    private WorldDefinition? m_definition;
    private WorldStateMirror? m_mirror;
    private WorldScatterStore? m_store;
    private WorldScatterFields m_fields = WorldScatterFields.None;
    private DeliveredLattice[] m_lattices = [];
    private ulong[] m_overrideVersions = [];
    private (ulong Tick, ulong EngineTick) m_overrideTime;
    private bool m_hasTimedOverrides;
    // Each placement's stream radius, and the radius a drawn cell is kept within, in fixed point, by placement.
    private FixedQ4816[] m_streamRadii = [];
    private FixedQ4816[] m_keepRadii = [];
    // Whether the next update streams whatever the views' cells: the definition or a placement's stamp moved.
    private bool m_streamStale = true;
    private ScatterTemplate?[] m_templates = [];
    private bool m_thins;
    private JobPool? m_forkPool;
    private JobPool.ForkOperation m_fork;
    private bool m_forkOpen;
    private bool m_missing;
    private bool m_templatesMissing;
    private long m_laidOutTemplates = -1L;

    /// <summary>Gets the rows drawn now, in a canonical order: placement, then cell, then each cell's instances by rank.</summary>
    public IReadOnlyList<SdfMeshInstance> Copies => m_copies;
    /// <summary>Gets whether a wanted cell is still being generated or a drawn cell's variant has no template yet.</summary>
    public bool HasPendingCells => (m_forkOpen || m_missing || m_templatesMissing);

    /// <summary>Records where the frame's views stand, which the next <see cref="Update"/> streams around. Changes no copy.</summary>
    /// <param name="viewers">The views' camera positions, in metres.</param>
    public void NoteViewers(ReadOnlySpan<Vector3> viewers) {
        m_viewers.Clear();
        foreach (var viewer in viewers) { m_viewers.Add(item: viewer); }
    }
    /// <summary>Joins the last frame's generation, streams cells around the views <see cref="NoteViewers"/> recorded (or
    /// <paramref name="fallbackViewer"/> before any), opens the next generation, and lays copies out again when their
    /// cells, templates, overrides or thinning moved.</summary>
    /// <param name="definition">The presentation definition.</param>
    /// <param name="mirror">The state mirror field rows and overrides are read from, or <see langword="null"/>.</param>
    /// <param name="jobs">The job pool cells are generated on, or <see langword="null"/> to generate them here.</param>
    /// <param name="fallbackViewer">The position streamed around while no view has been recorded, in metres.</param>
    /// <param name="resolveTemplate">Resolves a prototype id to its emitted template, or null while it has none.</param>
    /// <param name="templateVersion">The version of the emitted templates, which moves on every emission.</param>
    /// <returns><see langword="true"/> when <see cref="Copies"/> changed.</returns>
    internal bool Update(WorldDefinition definition, WorldStateMirror? mirror, JobPool? jobs, Vector3 fallbackViewer,
        Func<string, ScatterTemplate?> resolveTemplate, long templateVersion) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: resolveTemplate);
        // A frame takes the last generation only once the workers have finished it, never waiting on or running its
        // cells: until then the cells already shown stand, and no new generation opens over the one in flight.
        var definitionMoved = !ReferenceEquals(objA: definition, objB: m_definition);
        var cellsMoved = JoinGeneration(wait: definitionMoved);

        if (definitionMoved) {
            Reset(definition: definition);
            cellsMoved = true;
        }
        if (m_store is not { } store) {
            if (m_copies.Count == 0) { return false; }
            m_copies.Clear();
            return true;
        }
        var generator = store.Generator;

        // Restored values move the stamps of the cells whose footprints read them, which only a stream pass compares.
        m_streamStale |= SyncFields(mirror: mirror);
        if (m_viewers.Count == 0) { m_viewers.Add(item: fallbackViewer); }
        if (!m_forkOpen) {
            cellsMoved |= Stream(generator: generator, store: store);
            cellsMoved |= OpenGeneration(jobs: jobs, store: store);
        }

        var overrideTime = (mirror is null ? default : (mirror.Tick, mirror.EngineTick));
        var overridesMoved = (!ReferenceEquals(objA: mirror, objB: m_mirror) || (m_hasTimedOverrides && (overrideTime != m_overrideTime)));
        m_overrideTime = overrideTime;

        foreach (var placement in generator.Placements) {
            if (generator.StateTable(placement: placement) is not { } row) { continue; }
            var version = (mirror?.RowVersion(rowName: row) ?? 0UL);

            overridesMoved |= (version != m_overrideVersions[placement]);
            m_overrideVersions[placement] = version;
        }
        m_mirror = mirror;
        if (!cellsMoved && !overridesMoved && (templateVersion == m_laidOutTemplates) && !m_templatesMissing && !ThinningMoved()) { return false; }
        return LayOut(generator: generator, mirror: mirror, resolveTemplate: resolveTemplate, templateVersion: templateVersion);
    }
    /// <summary>Lays the drawn cells' copies out again over newly emitted templates, streaming nothing.</summary>
    /// <param name="resolveTemplate">Resolves a prototype id to its emitted template, or null while it has none.</param>
    /// <param name="templateVersion">The version of the emitted templates.</param>
    /// <returns><see langword="true"/> when <see cref="Copies"/> changed.</returns>
    internal bool LayOutTemplates(Func<string, ScatterTemplate?> resolveTemplate, long templateVersion) =>
        ((m_store is { } store) && (m_shown.Count > 0) &&
            LayOut(generator: store.Generator, mirror: m_mirror, resolveTemplate: resolveTemplate, templateVersion: templateVersion));

    private void Reset(WorldDefinition definition) {
        m_definition = definition;
        m_mirror = null;
        m_shown.Clear();
        m_pool.Clear();
        m_wanted.Clear();
        m_streamedCells.Clear();
        m_streamStale = true;
        m_laidOutTemplates = -1L;
        m_laidOutViewers.Clear();
        m_missing = false;
        m_templatesMissing = false;
        m_hasTimedOverrides = false;
        if (!WorldScatterGenerator.Declares(definition: definition)) {
            m_store = null;
            m_fields = WorldScatterFields.None;
            m_lattices = [];
            m_thins = false;
            return;
        }
        var store = WorldScatterStore.Of(definition: definition);
        var generator = store.Generator;
        var lattices = WorldScatterFields.Lattices(definition: definition);

        m_store = store;
        m_lattices = new DeliveredLattice[lattices.Length];
        for (var index = 0; (index < lattices.Length); index++) {
            m_lattices[index] = new DeliveredLattice(lattice: lattices[index].Lattice, region: definition.FieldRegions[index]);
        }
        m_fields = new WorldScatterFields(regions: lattices);
        m_overrideVersions = new ulong[definition.Placements.Count];
        m_streamRadii = new FixedQ4816[definition.Placements.Count];
        m_keepRadii = new FixedQ4816[definition.Placements.Count];
        m_thins = false;
        foreach (var placement in generator.Placements) {
            var scatter = generator.Placement(placement: placement).Scatter!;

            if ((generator.StateTable(placement: placement) is { } rowName) &&
                (WorldDefinitionRows.FindStateRow(name: rowName, rows: definition.State) is { } row)) {
                m_hasTimedOverrides |= ArenaLayout.HasTraits(row: row);
            }
            m_streamRadii[placement] = FixedQ4816.FromDouble(value: scatter.StreamRadius);
            m_keepRadii[placement] = FixedQ4816.FromDouble(value: (scatter.StreamRadius + scatter.CellSize));
            m_thins |= ((scatter.ThinFrom is { } from) && (scatter.ThinTo is { } to) && (to > from));
        }
    }
    // Restores every lattice one of whose delivered rows moved since it was last restored; true when any did. Runs only
    // while no generation reads the lattices.
    private bool SyncFields(WorldStateMirror? mirror) {
        if (mirror is null) { return false; }
        var moved = false;

        foreach (var delivered in m_lattices) {
            var lattice = delivered.Lattice;
            var restore = false;

            for (var field = 0; (field < delivered.Rows.Length); field++) {
                // A row the mirror holds no number for (one kept to the simulation) keeps the compiled initial values.
                if ((delivered.Rows[field] is not { } binding) || (mirror.SlotOf(binding: in binding, conversion: WorldStateConversion.Row) is var slot && (slot < 0))) { continue; }
                var changed = mirror.Changed(slot: slot);

                if (changed == delivered.Restored[field]) { continue; }
                var values = mirror.RowValues(slot: slot);

                if (values.Length < lattice.CellCount) { continue; }
                var raw = delivered.Raw[field];

                for (var cell = 0; (cell < raw.Length); cell++) { raw[cell] = FixedQ4816.FromDouble(value: values[cell]).Value; }
                delivered.Restored[field] = changed;
                restore = true;
            }
            if (!restore) { continue; }
            lattice.Restore(checkpoint: delivered.Checkpoint);
            moved = true;
        }
        return moved;
    }
    // Chooses the cells within each placement's stream radius of the cell under any view, keeps a drawn cell until it is a
    // cell beyond, and takes each wanted cell at its current stamp from the store when it is resident there; the rest are
    // queued for the next generation. The wanted cells depend on the views' cells alone, never where in a cell a view
    // stands, so a view that moves inside its cell, or stands still, streams nothing: the pass runs only when a view
    // crosses into another cell, a stamp or the definition moved, or a wanted cell is still missing (queued, or landed by
    // the generation just joined). True when the drawn cells changed.
    private bool Stream(WorldScatterGenerator generator, WorldScatterStore store) {
        m_viewerCells.Clear();
        foreach (var placement in generator.Placements) {
            foreach (var viewer in m_viewers) {
                var cell = generator.CellAt(box: out var box, placement: placement, point: FixedVector3.FromVector3(value: viewer));

                m_viewerCells.Add(item: (cell, box));
            }
        }

        var crossed = (m_viewerCells.Count != m_streamedCells.Count);

        for (var index = 0; (!crossed && (index < m_viewerCells.Count)); index++) { crossed = (m_viewerCells[index].Cell != m_streamedCells[index]); }
        if (!crossed && !m_streamStale && !m_missing) { return false; }
        m_streamStale = false;

        var moved = false;

        m_generation.Keys.Clear();
        m_generation.Stamps.Clear();
        m_missing = false;
        if (crossed) {
            m_wanted.Clear();
            m_streamedCells.Clear();
            foreach (var (cell, box) in m_viewerCells) {
                var radius = m_streamRadii[cell.Placement];

                m_streamedCells.Add(item: cell);
                var judged = 0;

                foreach (var key in generator.CellsTouching(box: box.Grow(margin: radius), placement: cell.Placement)) {
                    judged++;
                    if (generator.CellBox(key: key).DistanceTo(other: in box) <= radius) { _ = m_wanted.Add(item: key); }
                }
                WorldScatterWork.Streamed(cells: judged);
            }
        }
        foreach (var key in m_wanted) {
            var stamp = generator.Stamp(fields: m_fields, key: key);

            if (m_shown.TryGetValue(key: key, value: out var shown) && (shown.Cell.Stamp == stamp)) { continue; }
            if (store.TryPeek(cell: out var resident, key: key, stamp: stamp)) {
                m_shown[key] = new Shown(cell: resident);
                moved = true;
                continue;
            }
            m_missing = true;
            if (m_generation.Keys.Count < MaxCellsPerFork) {
                m_generation.Keys.Add(item: key);
                m_generation.Stamps.Add(item: stamp);
            }
        }
        m_evict.Clear();
        foreach (var (key, shown) in m_shown) {
            if (m_wanted.Contains(item: key)) { continue; }
            var keep = m_keepRadii[key.Placement];
            var box = generator.CellBox(key: key);
            var near = false;

            foreach (var (cell, viewed) in m_viewerCells) { near |= ((cell.Placement == key.Placement) && (box.DistanceTo(other: in viewed) <= keep)); }
            if (!near) { m_evict.Add(item: key); }
        }
        foreach (var key in m_evict) { _ = m_shown.Remove(key: key); }
        return (moved || (m_evict.Count > 0));
    }
    // Opens a generation of the queued cells across the pool, joined by the next update; without a pool the cells are
    // generated and swapped in here, and true says some landed.
    private bool OpenGeneration(JobPool? jobs, WorldScatterStore store) {
        var count = m_generation.Keys.Count;

        if (count == 0) { return false; }
        if (m_generation.Cells.Length < MaxCellsPerFork) { m_generation.Cells = new WorldScatterCell?[MaxCellsPerFork]; }
        m_generation.Store = store;
        m_generation.Fields = m_fields;
        m_forkOpen = true;
        m_forkPool = jobs;
        try {
            if (jobs is not null) {
                jobs.Open(body: m_generation, fork: ref m_fork, jobClass: JobClass.Frame, partitions: count);
                return false;
            }
            for (var partition = 0; (partition < count); partition++) { m_generation.Run(partition: partition); }
        } catch when (m_fork.Equals(default(JobPool.ForkOperation))) {
            ReleaseGeneration();
            throw;
        }
        return JoinGeneration();
    }
    // Settles the open generation and swaps its cells in over the ones they regenerate; true when any landed. Without
    // `wait` it settles only a generation the workers have finished, and leaves one still running open.
    private bool JoinGeneration(bool wait = true) {
        if (!m_forkOpen) { return false; }
        try {
            if (m_forkPool is { } pool) {
                if (wait) {
                    pool.Join(fork: ref m_fork);
                } else if (!pool.TryJoinFinished(fork: ref m_fork)) {
                    return false;
                }
            }
        } catch when (m_fork.Equals(default(JobPool.ForkOperation))) {
            ReleaseGeneration();
            throw;
        }

        var landed = false;

        try {
            for (var partition = 0; (partition < m_generation.Keys.Count); partition++) {
                if (m_generation.Cells[partition] is not { } cell) { continue; }
                if ((m_store is not { } store) || !ReferenceEquals(objA: store.Generator, objB: m_generation.Store?.Generator) || !m_wanted.Contains(item: cell.Key)) { continue; }
                m_shown[cell.Key] = new Shown(cell: cell);
                landed = true;
            }
            return landed;
        } finally {
            ReleaseGeneration();
        }
    }
    // A returned or failed fork leaves no live partition. A deadline leaves the fork and its buffers with the joiner.
    private void ReleaseGeneration() {
        m_forkPool = null;
        m_forkOpen = false;
        m_generation.Store = null;
        m_generation.Fields = null;
        Array.Clear(array: m_generation.Cells, index: 0, length: m_generation.Keys.Count);
        m_generation.Keys.Clear();
        m_generation.Stamps.Clear();
    }
    private bool ThinningMoved() {
        if (!m_thins) { return false; }
        if (m_viewers.Count != m_laidOutViewers.Count) { return true; }
        for (var index = 0; (index < m_viewers.Count); index++) {
            if (Vector3.DistanceSquared(value1: m_viewers[index], value2: m_laidOutViewers[index]) > (ThinningStep * ThinningStep)) { return true; }
        }
        return false;
    }
    private bool LayOut(WorldScatterGenerator generator, WorldStateMirror? mirror, Func<string, ScatterTemplate?> resolveTemplate, long templateVersion) {
        var state = (IWorldScatterState?)mirror;
        var previous = m_copies.Count;
        var changed = false;
        var used = 0;

        m_templatesMissing = false;
        m_order.Clear();
        m_order.AddRange(collection: m_shown.Keys);
        m_order.Sort(comparison: static (a, b) => {
            var placement = a.Placement.CompareTo(value: b.Placement);

            if (placement != 0) { return placement; }
            var y = a.Y.CompareTo(value: b.Y);

            if (y != 0) { return y; }
            var z = a.Z.CompareTo(value: b.Z);

            return ((z != 0) ? z : a.X.CompareTo(value: b.X));
        });
        m_retain.Clear();

        var current = -1;
        var variants = (IReadOnlyList<WorldScatterPrototypeVariant>)[];
        var placementId = string.Empty;
        float thinFrom = 0f, thinTo = 0f;
        var thins = false;

        foreach (var key in m_order) {
            var shown = m_shown[key];
            var instances = shown.Cell.Instances;

            m_retain.Add(item: shown.Cell);
            if (key.Placement != current) {
                current = key.Placement;
                var placement = generator.Placement(placement: current);
                var scatter = placement.Scatter!;

                variants = generator.Variants(placement: current);
                placementId = placement.Id;
                thins = ((scatter.ThinFrom is { } from) && (scatter.ThinTo is { } to) && (to > from));
                thinFrom = (scatter.ThinFrom ?? 0f);
                thinTo = (scatter.ThinTo ?? 0f);
                if (m_templates.Length < variants.Count) { m_templates = new ScatterTemplate?[variants.Count]; }
                for (var variant = 0; (variant < variants.Count); variant++) { m_templates[variant] = resolveTemplate(arg: variants[variant].PrototypeId); }
            }
            for (var index = 0; (index < instances.Length); index++) {
                ref readonly var instance = ref instances[index];

                if (!generator.TryOverride(instance: in instance, placement: current, state: state, variant: out var variant)) { continue; }
                if (m_templates[variant] is not { Range.InstanceCount: > 0 } template) {
                    m_templatesMissing = true;
                    continue;
                }
                var position = instance.Position.ToVector3();

                if (thins && !KeptByThinning(position: position, rank: instance.Rank, thinFrom: thinFrom, thinTo: thinTo)) { continue; }
                var prototype = variants[variant].PrototypeId;

                if ((shown.Targets[index] is not { } target) || !string.Equals(a: target.Prototype, b: prototype, comparisonType: StringComparison.Ordinal)) {
                    target = new WorldPickTarget(Placement: placementId, BodyIndex: null) { Prototype = prototype, Scatter = instance.Id };
                    shown.Targets[index] = target;
                }
                var offset = Math.Clamp(max: template.MaxMaterialOffset, min: 0,
                    value: ((instance.MaterialOffset - variants[instance.Variant].MaterialOffset) + variants[variant].MaterialOffset));
                var transform = new DynamicTransform(Orientation: instance.Rotation.ToQuaternion(), Position: position);
                var scale = (float)(double)instance.Scale;

                if (used < m_pool.Count) {
                    changed |= m_pool[used].Update(assetSlot: 0, audience: SdfMeshAudience.Neutral, clip: null, identity: target, isDynamic: false, material: 0,
                        materialOffset: offset, mesh: null, motionIdentity: null, otherAssetSlots: [], scale: scale, templateRange: template.Range, transform: transform,
                        usesRootMaterialFrame: template.UsesRootMaterialFrame);
                } else {
                    m_pool.Add(item: new SdfMeshInstance(AssetSlot: 0, Identity: target, IsDynamic: false, Scale: scale, Transform: transform) {
                        MaterialOffset = offset,
                        Incidental = true,
                        TemplateRange = template.Range,
                        UsesRootMaterialFrame = template.UsesRootMaterialFrame,
                    });
                    changed = true;
                }
                used++;
            }
        }
        m_store?.Retain(cells: CollectionsMarshal.AsSpan(list: m_retain));
        m_retain.Clear();
        m_laidOutTemplates = templateVersion;
        m_laidOutViewers.Clear();
        m_laidOutViewers.AddRange(collection: m_viewers);
        changed |= (used != previous);
        m_copies.Clear();
        for (var index = 0; (index < used); index++) { m_copies.Add(item: m_pool[index]); }
        return changed;
    }
    // Whether progressive thinning keeps an instance: kept within thinFrom of the nearest view, dropped beyond thinTo, and
    // between them kept while its rank is below the share of the band still ahead of it.
    private bool KeptByThinning(Vector3 position, FixedQ4816 rank, float thinFrom, float thinTo) {
        // The root is monotonic, so the root of the least squared distance is the least distance: one root an instance.
        var nearestSquared = float.MaxValue;

        foreach (var viewer in m_viewers) { nearestSquared = Math.Min(val1: nearestSquared, val2: Vector3.DistanceSquared(value1: viewer, value2: position)); }

        var nearest = MathF.Sqrt(x: nearestSquared);

        if (nearest <= thinFrom) { return true; }
        if (nearest >= thinTo) { return false; }
        return ((float)(double)rank < (1f - ((nearest - thinFrom) / (thinTo - thinFrom))));
    }
}
