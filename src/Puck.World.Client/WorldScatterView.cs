using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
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
/// <see cref="SdfMeshInstance"/> rows. The cells of the field rows the programs read that a delivery moved are restored
/// into the view's own fixed-point lattices, so a cell is generated from the same values the authority holds and lands in
/// the store under the same stamp, and only a shown cell whose footprint reads a moved cell is stamped again. A cell whose stamp moved stays drawn until its regenerated cell swaps in. Cells
/// missing from the store are generated across the job pool between one frame's update and the next, reading lattices
/// that stay unchanged until the fork is joined. State overrides are applied when copies are laid out, using the
/// mirror's row versions and the delivered clocks for rows with time traits.
/// </summary>
public sealed class WorldScatterView {
    // The most cells one fork generates; the rest wait for the next frame's fork.
    private const int MaxCellsPerFork = 64;

    private sealed class Shown {
        public Shown(WorldScatterCell cell) {
            Cell = cell;
            Targets = new WorldPickTarget?[cell.Instances.Length];
            Copies = new int[cell.Instances.Length];
            Array.Fill(array: Copies, value: -1);
        }

        public readonly WorldScatterCell Cell;
        // Each instance's pick target, made the first time it is drawn and again only when an override changes its variant.
        public readonly WorldPickTarget?[] Targets;
        // Each instance's position in the copies, or -1 while it draws none.
        public readonly int[] Copies;
        // Whether the cell's instances hold positions in the copies (LayOut).
        public bool Placed;
        // Whether an instance that draws waits for its variant's template, so the next lay-out writes the cell again.
        public bool Missing;
    }
    // Each lattice keeps, for each row the scatter programs sample, the delivered row and revision it last restored and
    // its cursor into the row's change journal, and marks the cells a restore moved since the last stream pass.
    private sealed class DeliveredLattice {
        public readonly FieldLattice Lattice;
        public readonly string Region;
        public readonly string?[] Rows;
        public readonly (WorldFieldCells? Cells, ulong Version)[] Restored;
        public readonly GpuRowCursor[] Cursors;
        public readonly FieldCellMarks Marks;

        public DeliveredLattice(FieldLattice lattice, WorldFieldsSection region, HashSet<(string? Region, string Row)> reads) {
            Lattice = lattice;
            Region = region.Name;
            Rows = new string?[lattice.FieldCount];
            Restored = new (WorldFieldCells?, ulong)[lattice.FieldCount];
            Cursors = new GpuRowCursor[lattice.FieldCount];
            Marks = new FieldCellMarks(lattice: lattice);
            foreach (var row in region.Fields) {
                if ((reads.Contains(item: (region.Name, row.Name)) || reads.Contains(item: (null, row.Name))) &&
                    lattice.TryFieldIndex(field: out var field, name: row.Name)) { Rows[field] = row.Name; }
            }
            for (var field = 0; (field < Cursors.Length); field++) { Cursors[field] = new GpuRowCursor(); }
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
    // The shown cells a restored field cell left behind their stamp, each until a cell at its new stamp replaces it or it
    // is no longer shown.
    private readonly HashSet<WorldScatterCellKey> m_stale = [];
    private readonly HashSet<WorldScatterCellKey> m_wanted = [];
    private readonly List<WorldScatterCellKey> m_evict = [];
    private readonly List<WorldScatterCell> m_retain = [];
    private readonly List<Vector3> m_viewers = [];
    // Each placement's cell under each view (placement-major), with the cell's whole world box, as of this update and as
    // of the last stream: the wanted cells are a function of these cells alone.
    private readonly List<(WorldScatterCellKey Cell, FixedAabb Box)> m_viewerCells = [];
    private readonly List<WorldScatterCellKey> m_streamedCells = [];
    // The copies drawn now, each beside the shown cell and instance it draws, and the copies no instance draws, kept for
    // the next instance a cell shows. A copy keeps its position while its instance draws (LayOut).
    private readonly List<SdfMeshInstance> m_copies = [];
    private readonly List<(Shown Shown, int Instance)> m_owners = [];
    private readonly Stack<SdfMeshInstance> m_spare = [];
    private readonly List<int> m_vacated = [];
    // The cells shown since the last lay-out that no longer are (evicted, regenerated or forgotten), whose copies the next
    // lay-out gives back; no cell still shown is ever here.
    private readonly List<Shown> m_dropped = [];
    private readonly List<WorldScatterCellKey> m_placing = [];
    private readonly Generation m_generation = new();

    private WorldDefinition? m_definition;
    private WorldStateMirror? m_mirror;
    private WorldScatterStore? m_store;
    private WorldScatterFields m_fields = WorldScatterFields.None;
    private DeliveredLattice[] m_lattices = [];
    // Each lattice's marks, in region order, which the stream pass reads a shown cell's footprint against.
    private FieldCellMarks?[] m_marks = [];
    // Whether a restore marked cells since the last stream pass.
    private bool m_fieldsMarked;
    // The runs of one row a journal collect names, and the raw values of one run being restored.
    private readonly GpuUploadRuns m_restoreRuns = new(capacity: 64);
    private long[] m_restoreRaw = [];
    private ulong[] m_overrideVersions = [];
    private (ulong Tick, ulong EngineTick) m_overrideTime;
    private bool m_hasTimedOverrides;
    // Each placement's stream radius, and the radius a drawn cell is kept within, in fixed point, by placement.
    private FixedQ4816[] m_streamRadii = [];
    private FixedQ4816[] m_keepRadii = [];
    // Whether the next update streams whatever the views' cells: the definition or a placement's stamp moved.
    private bool m_streamStale = true;
    // Whether any scatter program samples a field row, and what the lattices were then compiled from (Adopt).
    private bool m_readsFields;
    private IReadOnlyList<WorldFieldsSection>? m_fieldRegions;
    private IReadOnlyList<WorldFieldProgram>? m_fieldPrograms;
    private ulong m_worldSeed;
    // Each placement's variants' templates, resolved once a lay-out (TemplatesOf).
    private ScatterTemplate?[]?[] m_templates = [];
    private JobPool? m_forkPool;
    private JobPool.ForkOperation m_fork;
    private bool m_forkOpen;
    private bool m_missing;
    private bool m_templatesMissing;
    private long m_laidOutTemplates = -1L;

    /// <summary>Gets the rows drawn now. A copy keeps its position for as long as its instance draws, so a stream step
    /// moves only the copies of the cells it shows and evicts: an evicted copy's position takes the last copy, and a newly
    /// shown cell's copies follow the rest, in the order of placement, then cell, then each cell's instances by thinning
    /// rank.</summary>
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
    /// cells, templates or overrides moved. A view moving inside the cells it streams changes no copy: each copy carries
    /// its thinning (<see cref="SdfMeshThin"/>), which every view applies to what it draws.</summary>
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
        // cells: until then the cells already shown stand, and no new generation opens over the one in flight. A
        // definition that arrives meanwhile waits its turn too, since the generation reads the lattices and the store
        // of the definition it opened under.
        Span<long> marks = stackalloc long[(UpdateSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        var cellsMoved = JoinGeneration(wait: false);

        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!ReferenceEquals(objA: definition, objB: m_definition)) {
            if (m_forkOpen) { return false; }
            cellsMoved |= Adopt(definition: definition);
        }
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (m_store is not { } store) {
            if (m_copies.Count == 0) { return false; }
            foreach (var copy in m_copies) { m_spare.Push(item: copy); }
            m_copies.Clear();
            m_owners.Clear();
            m_dropped.Clear();
            return true;
        }
        var generator = store.Generator;

        // Restored values move the stamps of the cells whose footprints read them, which only a stream pass compares. An
        // open generation samples the lattices, so their values move only between generations.
        if (!m_forkOpen) { m_streamStale |= SyncFields(mirror: mirror); }
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (m_viewers.Count == 0) { m_viewers.Add(item: fallbackViewer); }
        if (!m_forkOpen) {
            cellsMoved |= Stream(generator: generator, store: store);
            marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
            cellsMoved |= OpenGeneration(jobs: jobs, store: store);
        } else {
            marks[4] = marks[3];
        }
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();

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
        // A cell drawn already is written again only when what its copies read beside the cell moved: the overrides or
        // the templates. A stream step alone lays out the cells it showed and gives back those it dropped.
        var relay = (overridesMoved || (templateVersion != m_laidOutTemplates));
        var changed = ((cellsMoved || relay || m_templatesMissing) &&
            LayOut(generator: generator, mirror: mirror, relay: relay, resolveTemplate: resolveTemplate, templateVersion: templateVersion));

        marks[6] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: UpdateSteps, source: "Puck.World.Client", tag: "[world.scatter] long update", countName: "cells", count: m_shown.Count);
        return changed;
    }

    // The steps a long update's diagnostic line names, in the order Update runs them.
    private static readonly string[] UpdateSteps = ["join", "adopt", "fields", "stream", "generate", "lay-out"];
    /// <summary>Lays the drawn cells' copies out again over newly emitted templates, streaming nothing.</summary>
    /// <param name="resolveTemplate">Resolves a prototype id to its emitted template, or null while it has none.</param>
    /// <param name="templateVersion">The version of the emitted templates.</param>
    /// <returns><see langword="true"/> when <see cref="Copies"/> changed.</returns>
    internal bool LayOutTemplates(Func<string, ScatterTemplate?> resolveTemplate, long templateVersion) =>
        ((m_store is { } store) && (m_shown.Count > 0) &&
            LayOut(generator: store.Generator, mirror: m_mirror, relay: true, resolveTemplate: resolveTemplate, templateVersion: templateVersion));

    // Takes a definition in; true when the cells shown were forgotten. A definition that keeps the store keeps its
    // generator (WorldScatterGenerator.Of answers one generator while every scatter row compiles from the same inputs
    // at the same index), so every cell, copy and stream radius stands, and with the lattices its programs sample
    // unchanged nothing is generated or laid out again: a document that moved other rows costs the scatter nothing.
    private bool Adopt(WorldDefinition definition) {
        var store = (WorldScatterGenerator.Declares(definition: definition) ? WorldScatterStore.Of(definition: definition) : null);
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        // The lattices are compiled from the field regions, their programs and the world seed, and are read only by a
        // program that samples a field row.
        var fieldsStand = (!m_readsFields || (ReferenceEquals(objA: definition.FieldRegions, objB: m_fieldRegions) &&
            ReferenceEquals(objA: definition.FieldPrograms, objB: m_fieldPrograms) && (worldSeed == m_worldSeed)));

        if ((store is null) || !ReferenceEquals(objA: store, objB: m_store) || !fieldsStand) {
            Reset(definition: definition, store: store, worldSeed: worldSeed);
            return true;
        }
        m_definition = definition;
        BindOverrides(definition: definition, generator: store.Generator);
        return false;
    }
    private void Reset(WorldDefinition definition, WorldScatterStore? store, ulong worldSeed) {
        m_definition = definition;
        m_mirror = null;
        // The copies stand until the next lay-out vacates the cells this forgets, so Update reports their change.
        m_dropped.AddRange(collection: m_shown.Values);
        m_shown.Clear();
        m_stale.Clear();
        m_wanted.Clear();
        m_streamedCells.Clear();
        m_streamStale = true;
        m_laidOutTemplates = -1L;
        m_missing = false;
        m_templatesMissing = false;
        m_hasTimedOverrides = false;
        m_readsFields = false;
        m_fieldRegions = null;
        m_fieldPrograms = null;
        m_worldSeed = worldSeed;
        m_store = store;
        m_fields = WorldScatterFields.None;
        m_lattices = [];
        m_marks = [];
        m_fieldsMarked = false;
        if (store is null) { return; }
        var generator = store.Generator;
        var reads = new HashSet<(string? Region, string Row)>();

        foreach (var placement in generator.Placements) {
            if (generator.Placement(placement: placement).Scatter?.Program is not { } program) { continue; }
            foreach (var field in SdfSpatialProgram.Of(definition: program).Fields) { reads.Add(item: SdfSpatialProgram.SplitField(field: field)); }
        }
        // Programs that sample no field row read no lattice, so none is compiled for them.
        if (reads.Count > 0) {
            var lattices = WorldScatterFields.Lattices(definition: definition);

            m_readsFields = true;
            m_fieldRegions = definition.FieldRegions;
            m_fieldPrograms = definition.FieldPrograms;
            m_lattices = new DeliveredLattice[lattices.Length];
            m_marks = new FieldCellMarks?[lattices.Length];
            for (var index = 0; (index < lattices.Length); index++) {
                m_lattices[index] = new DeliveredLattice(lattice: lattices[index].Lattice, region: definition.FieldRegions[index], reads: reads);
                m_marks[index] = m_lattices[index].Marks;
            }
            m_fields = new WorldScatterFields(regions: lattices);
        }
        m_overrideVersions = new ulong[definition.Placements.Count];
        m_streamRadii = new FixedQ4816[definition.Placements.Count];
        m_keepRadii = new FixedQ4816[definition.Placements.Count];
        foreach (var placement in generator.Placements) {
            var scatter = generator.Placement(placement: placement).Scatter!;
            var reach = scatter.StreamReach();

            m_streamRadii[placement] = FixedQ4816.FromDouble(value: reach);
            m_keepRadii[placement] = FixedQ4816.FromDouble(value: (reach + scatter.CellSize));
        }
        BindOverrides(definition: definition, generator: generator);
    }
    // Reads from a definition's state rows whether any override row carries time traits, which move an override
    // without moving its row's version.
    private void BindOverrides(WorldDefinition definition, WorldScatterGenerator generator) {
        m_hasTimedOverrides = false;
        foreach (var placement in generator.Placements) {
            if ((generator.StateTable(placement: placement) is { } rowName) &&
                (WorldDefinitionRows.FindStateRow(name: rowName, rows: definition.State) is { } row)) {
                m_hasTimedOverrides |= ArenaLayout.HasTraits(row: row);
            }
        }
    }
    // Restores into each lattice the cells of its sampled rows a delivery moved since they were last restored, read from
    // each row's change journal through the lattice's own cursor (every cell when the journal cannot prove the window),
    // and marks each cell whose value it changed; true when any did. Runs only while no generation reads the lattices.
    private bool SyncFields(WorldStateMirror? mirror) {
        if (mirror is null) { return false; }
        var moved = false;

        foreach (var delivered in m_lattices) {
            var lattice = delivered.Lattice;

            for (var field = 0; (field < delivered.Rows.Length); field++) {
                if ((delivered.Rows[field] is not { } row) ||
                    (mirror.FieldCells(region: delivered.Region, row: row) is not { } cells) || (cells.Count != lattice.CellCount)) { continue; }
                using var read = cells.EnterRead();
                var version = (Cells: cells, Version: cells.Version);

                if (version == delivered.Restored[field]) { continue; }
                var cursor = delivered.Cursors[field];
                var revision = cells.Revision;

                _ = cursor.Collect(into: m_restoreRuns, reader: cells.Changes, revision: revision, rows: cells.Count, table: cells, through: revision);
                for (var run = 0; (run < m_restoreRuns.Count); run++) {
                    moved |= Restore(cells: cells, count: m_restoreRuns.Length(index: run), delivered: delivered, field: field, start: m_restoreRuns.Start(index: run));
                }
                cursor.Commit();
                delivered.Restored[field] = version;
            }
        }
        m_fieldsMarked |= moved;
        return moved;
    }
    // Restores one run of a row's cells into its lattice, a stretch of changed cells at a time, marking each stretch;
    // true when any cell changed.
    private bool Restore(DeliveredLattice delivered, int field, WorldFieldCells cells, int start, int count) {
        var lattice = delivered.Lattice;
        var raw = ArrayCapacity.EnsureScratch(ref m_restoreRaw, count);
        var changed = false;
        var stretch = -1;

        for (var index = 0; (index <= count); index++) {
            var cell = (start + index);
            var moves = ((index < count) && (lattice.Value(cell: cell, field: field).Value != (raw[index] = cells.ReadRaw(cell: cell))));

            if (moves && (stretch < 0)) { stretch = index; }
            if (moves || (stretch < 0)) { continue; }
            _ = lattice.RestoreRun(field: field, raw: raw.AsSpan(start: stretch, length: (index - stretch)), start: (start + stretch));
            delivered.Marks.MarkRun(count: (index - stretch), field: field, start: (start + stretch));
            changed = true;
            stretch = -1;
        }
        return changed;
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
        // A shown cell's stamp stands unless a cell its footprint reads was restored since it was shown: the marks hold every
        // cell a restore changed since the last pass, and no restore runs while a generation holds the stamps it opened
        // with. Every shown cell they touch, wanted or only kept, stays stale until a cell at its new stamp replaces it,
        // however many passes the generation limit takes.
        if (m_fieldsMarked) {
            foreach (var key in m_shown.Keys) {
                if (generator.StampTouches(fields: m_fields, key: key, marks: m_marks)) { _ = m_stale.Add(item: key); }
            }
            foreach (var delivered in m_lattices) { delivered.Marks.Clear(); }
            m_fieldsMarked = false;
        }
        foreach (var key in m_wanted) {
            var shown = m_shown.GetValueOrDefault(key: key);

            if ((shown is not null) && !m_stale.Contains(item: key)) { continue; }
            var stamp = generator.Stamp(fields: m_fields, key: key);

            if ((shown is not null) && (shown.Cell.Stamp == stamp)) {
                _ = m_stale.Remove(item: key);
                continue;
            }
            if (store.TryPeek(cell: out var resident, key: key, stamp: stamp)) {
                Show(cell: resident);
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
        foreach (var key in m_evict) {
            if (m_shown.Remove(key: key, value: out var evicted)) { m_dropped.Add(item: evicted); }
            _ = m_stale.Remove(item: key);
        }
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
                Show(cell: cell);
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
    // Lays the shown cells' copies out: each drawing instance's copy is written in place at the position it holds, an
    // instance that stops drawing, or whose cell was evicted or regenerated, gives its position back, and a newly drawing
    // one takes a position past the rest. A position given back takes the last copy, so the copies stay dense and a
    // stream step moves only the copies of the cells it changed, never the copies of every cell ordered after them.
    // Without `relay` a cell placed already is written again only while it waits for a template (Shown.Missing): what
    // else its copies read (its instances, the overrides and the templates) stands, so the step costs the cells it
    // showed and dropped.
    private bool LayOut(WorldScatterGenerator generator, WorldStateMirror? mirror, bool relay, Func<string, ScatterTemplate?> resolveTemplate, long templateVersion) {
        var state = (IWorldScatterState?)mirror;
        var changed = false;

        m_retain.Clear();
        m_vacated.Clear();
        if (m_templates.Length < m_overrideVersions.Length) { m_templates = new ScatterTemplate?[]?[m_overrideVersions.Length]; }
        Array.Clear(array: m_templates);
        // The copies of cells no longer shown, or shown as a regenerated cell, give their positions back.
        foreach (var dropped in m_dropped) {
            var held = dropped.Copies;

            for (var index = 0; (index < held.Length); index++) {
                if (held[index] < 0) { continue; }
                m_vacated.Add(item: held[index]);
                held[index] = -1;
            }
        }
        m_dropped.Clear();
        changed |= Vacate();
        // The cells already placed are written in place, in any order; the cells shown since are placed in the canonical
        // order after them, so a first lay-out reads placement, cell and rank.
        m_placing.Clear();
        m_templatesMissing = false;
        foreach (var (key, shown) in m_shown) {
            m_retain.Add(item: shown.Cell);
            if (!shown.Placed) { m_placing.Add(item: key); continue; }
            if (relay || shown.Missing) { changed |= LayOutCell(generator: generator, resolveTemplate: resolveTemplate, shown: shown, state: state); }
            m_templatesMissing |= shown.Missing;
        }
        changed |= Vacate();
        m_placing.Sort(comparison: static (a, b) => {
            var placement = a.Placement.CompareTo(value: b.Placement);

            if (placement != 0) { return placement; }
            var y = a.Y.CompareTo(value: b.Y);

            if (y != 0) { return y; }
            var z = a.Z.CompareTo(value: b.Z);

            return ((z != 0) ? z : a.X.CompareTo(value: b.X));
        });
        foreach (var key in m_placing) {
            var shown = m_shown[key];

            shown.Placed = true;
            changed |= LayOutCell(generator: generator, resolveTemplate: resolveTemplate, shown: shown, state: state);
            m_templatesMissing |= shown.Missing;
        }
        m_store?.Retain(cells: CollectionsMarshal.AsSpan(list: m_retain));
        m_retain.Clear();
        m_laidOutTemplates = templateVersion;
        return changed;
    }
    // Writes one shown cell's copies: an instance that draws writes the copy at its position, or takes a new one past the
    // rest; one that no longer draws queues its position to be given back (Vacate). True when any copy changed.
    private bool LayOutCell(WorldScatterGenerator generator, Func<string, ScatterTemplate?> resolveTemplate, Shown shown, IWorldScatterState? state) {
        var key = shown.Cell.Key;
        var instances = shown.Cell.Instances;
        var placement = generator.Placement(placement: key.Placement);
        var scatter = placement.Scatter!;
        var variants = generator.Variants(placement: key.Placement);
        var band = ((scatter.ThinFrom is { } from) && (scatter.ThinTo is { } to))
            ? new SdfMeshThin(Far: to, Near: from, Rank: 0f, Shrink: (scatter.ThinShrink ?? 0f))
            : default;
        var changed = false;
        var missing = false;
        var templates = m_templates[key.Placement];

        if (templates is null) {
            templates = m_templates[key.Placement] = new ScatterTemplate?[variants.Count];
            for (var variant = 0; (variant < variants.Count); variant++) { templates[variant] = resolveTemplate(arg: variants[variant].PrototypeId); }
        }
        for (var index = 0; (index < instances.Length); index++) {
            ref readonly var instance = ref instances[index];
            var held = shown.Copies[index];
            var draws = generator.TryOverride(instance: in instance, placement: key.Placement, state: state, variant: out var variant);
            ScatterTemplate template = default;

            if (draws && (templates[variant] is { Range.InstanceCount: > 0 } resolved)) {
                template = resolved;
            } else {
                missing |= draws;
                draws = false;
            }
            if (!draws) {
                if (held >= 0) { m_vacated.Add(item: held); }
                continue;
            }
            var position = instance.Position.ToVector3();
            var thin = (band.Thins ? (band with { Rank = (float)(double)instance.ThinRank }) : default);
            var prototype = variants[variant].PrototypeId;

            if ((shown.Targets[index] is not { } target) || !string.Equals(a: target.Prototype, b: prototype, comparisonType: StringComparison.Ordinal)) {
                target = new WorldPickTarget(Placement: placement.Id, BodyIndex: null) { Prototype = prototype, Scatter = instance.Id };
                shown.Targets[index] = target;
            }
            var offset = Math.Clamp(max: template.MaxMaterialOffset, min: 0,
                value: ((instance.MaterialOffset - variants[instance.Variant].MaterialOffset) + variants[variant].MaterialOffset));
            var transform = new DynamicTransform(Orientation: instance.Rotation.ToQuaternion(), Position: position);
            var scale = (float)(double)instance.Scale;

            if (held >= 0) {
                changed |= m_copies[held].Update(assetSlot: 0, audience: SdfMeshAudience.Neutral, clip: null, identity: target, isDynamic: false, material: 0,
                    materialOffset: offset, mesh: null, motionIdentity: null, otherAssetSlots: [], scale: scale, templateRange: template.Range, transform: transform,
                    usesRootMaterialFrame: template.UsesRootMaterialFrame, thin: thin);
                continue;
            }
            if (m_spare.TryPop(result: out var copy)) {
                _ = copy.Update(assetSlot: 0, audience: SdfMeshAudience.Neutral, clip: null, identity: target, isDynamic: false, material: 0,
                    materialOffset: offset, mesh: null, motionIdentity: null, otherAssetSlots: [], scale: scale, templateRange: template.Range, transform: transform,
                    usesRootMaterialFrame: template.UsesRootMaterialFrame, thin: thin);
            } else {
                copy = new SdfMeshInstance(AssetSlot: 0, Identity: target, IsDynamic: false, Scale: scale, Transform: transform) {
                    MaterialOffset = offset,
                    Incidental = true,
                    TemplateRange = template.Range,
                    UsesRootMaterialFrame = template.UsesRootMaterialFrame,
                    Thin = thin,
                };
            }
            shown.Copies[index] = m_copies.Count;
            m_copies.Add(item: copy);
            m_owners.Add(item: (shown, index));
            changed = true;
        }
        shown.Missing = missing;
        return changed;
    }
    // Shows a cell in place of the one shown at its key, whose copies the next lay-out gives back.
    private void Show(WorldScatterCell cell) {
        if (m_shown.TryGetValue(key: cell.Key, value: out var replaced)) { m_dropped.Add(item: replaced); }
        m_shown[cell.Key] = new Shown(cell: cell);
        _ = m_stale.Remove(item: cell.Key);
    }
    // Gives back the positions LayOut queued, from the last: each takes the copy at the end, whose instance's position
    // follows it. True when any was given back.
    private bool Vacate() {
        if (m_vacated.Count == 0) { return false; }
        m_vacated.Sort();
        for (var at = (m_vacated.Count - 1); (at >= 0); at--) {
            var position = m_vacated[at];
            var last = (m_copies.Count - 1);
            var (owner, instance) = m_owners[position];

            if (ReferenceEquals(objA: m_shown.GetValueOrDefault(key: owner.Cell.Key), objB: owner)) { owner.Copies[instance] = -1; }
            m_spare.Push(item: m_copies[position]);
            if (position != last) {
                var moved = m_owners[last];

                m_copies[position] = m_copies[last];
                m_owners[position] = moved;
                moved.Shown.Copies[moved.Instance] = position;
            }
            m_copies.RemoveAt(index: last);
            m_owners.RemoveAt(index: last);
        }
        m_vacated.Clear();
        return true;
    }
}
