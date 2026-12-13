using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

namespace Puck.World.Server;

/// <summary>
/// The solid scatter placements of a world as a cell-indexed contact source beside a <see cref="WorldColliderSet"/>'s
/// attached colliders. Cells come from the world's one <see cref="WorldScatterStore"/>, shared with every presentation in
/// the process; each cell's colliders and fields are compiled once into an immutable <see cref="Cell"/> held against the
/// generated cell and its state stamp, so every read is lock-free. An analytic query composes the cells its bounds can
/// reach after the attached set, copying their compiled bounds (<see cref="FixedStaticColliderSet.Compose"/>), and each
/// caller's scratch context (a partition's, or the stepping thread's) keeps its last composition while the cells and the
/// attached set stand. A field query visits the cells whose
/// instances can reach the point, each instance culled by its certified bounds. Scatter takes no part in a provider's
/// static geometry, so navigation never bakes against cells that stream.
/// </summary>
internal sealed class WorldScatterContact {
    private static readonly FixedQ4816 FarDistance = FixedQ4816.FromInteger(value: 1_000_000_000L);
    private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.5);
    private static readonly FixedQ4816 DefaultGradientEpsilon = FixedQ4816.FromDouble(value: 0.01);

    private sealed class Variant {
        public required CreationDocument Document;
        public required bool Emits;
        public required bool AsField;
        public required FixedStaticCollider? Relief;
        public required FixedQ4816 Margin;
        // The contact field as a field collider at the creation's own frame, placed per instance.
        public required FixedStaticCollider? Surface;
    }
    private sealed class Entry {
        public required int Placement;
        public required int Material;
        public required bool Holdable;
        public required bool GrantedByOverride;
        public required Variant[] Variants;
        public required string? StateRow;
        public required FixedQ4816 CellSize;
        // Written only by Sync, on the stepping thread, between solves.
        public int StateOrdinal = -1;
        public ulong StateGeneration;
        public ulong StateStamp;
    }
    /// <summary>One generated cell's compiled contact: immutable once published.</summary>
    internal sealed class Cell {
        public required WorldScatterCell Source;
        public required ulong StateStamp;
        public required int Placement;
        public required bool GrantedByOverride;
        public required FixedStaticColliderSet Colliders;
        // Each collider's identity, from its instance's 64-bit id and its ordinal within the instance, never an index
        // that depends on which cells a query composed: a hold compares two probes by it.
        public required int[] Identities;
        public required Fielded[] Instances;
    }
    /// <summary>One instance's posed contact field, with the certified world box that holds it.</summary>
    internal readonly record struct Fielded(FixedStaticCollider Collider, FixedAabb Bounds, int Material);
    /// <summary>A scratch context's last composition of the attached set and the scatter cells a query reached.</summary>
    internal sealed class Composed {
        public readonly FixedStaticColliderSet Set = new();
        public readonly List<Cell> Cells = [];
        public readonly List<int> Identities = [];
        public readonly List<bool> Grips = [];
        // The sets a composition reads, held only while it composes.
        public readonly List<FixedStaticColliderSet> Parts = [];
        public FixedStaticColliderSet? Base;
        public ulong BaseVersion;
        public int BaseCount;

        /// <summary>Returns a collider's identity: its index for an attached collider, its stable scatter identity after.</summary>
        /// <param name="index">The collider's index in <see cref="Set"/>.</param>
        /// <returns>The identity.</returns>
        public int Identity(int index) => ((index < BaseCount) ? index : Identities[(index - BaseCount)]);
    }

    // Reads an override as the presentation's mirror does (WorldStateMirror.TryReadInt): an integer cell under a key the
    // arena already holds, so the authority and every view keep and drop the same instances.
    private sealed class StateReader(WorldScatterContact owner) : IWorldScatterState {
        public bool TryRead(string row, ulong id, out long value) =>
            Puck.State.StateReader.TryReadInteger(arena: (owner.m_arena ?? WorldStateReader.Arena(definition: owner.m_definition)), index: id, rowName: row,
                time: ArenaTime.At(engineTick: owner.m_engineTick, tick: owner.m_tick), value: out value);
    }

    private sealed class Compositions {
        public readonly Composed Contact = new();
        public readonly Composed Holdable = new();
    }

    // Each caller's compositions, by the scratch context it queries with: a partition's or the stepping thread's, never
    // the thread's, so two partitions that run at once never share one, and a partition finds its own on whichever
    // thread runs it. An entry lives no longer than its context.
    private readonly CodeDerivedTable<ScratchContext, Compositions> m_compositions = new();

    private readonly WorldScatterStore m_store;
    private readonly Entry[] m_entries;
    private readonly int m_materialBase;
    private readonly CodeDerivedTable<WorldScatterCell, Cell> m_cells = new();
    private readonly StateReader m_state;
    private WorldDefinition m_definition;
    private StateArena? m_arena;
    private StateCatalog? m_catalog;
    private ulong m_tick;
    private ulong m_engineTick;
    private IReadOnlyList<WorldFieldRegion>? m_regions;
    private WorldScatterFields m_fields;

    private WorldScatterContact(WorldDefinition definition, WorldScatterStore store, Entry[] entries, int materialBase) {
        m_definition = definition;
        m_store = store;
        m_entries = entries;
        m_materialBase = materialBase;
        m_state = new StateReader(owner: this);
        m_fields = WorldScatterFields.Initial(definition: definition);
        StepScale = FixedQ4816.One;
        foreach (var entry in entries) {
            foreach (var variant in entry.Variants) {
                if (variant.Surface is { } surface) { StepScale = FixedQ4816.Min(x: StepScale, y: surface.Field!.Field.Capabilities.StepScale); }
            }
        }
        Field = new ScatterField(owner: this);
    }

    /// <summary>Gets the smallest step scale any variant's contact field declares.</summary>
    public FixedQ4816 StepScale { get; }
    /// <summary>Gets the scatter cells as one field, for a field provider's moving union.</summary>
    public IFieldEvaluator Field { get; }

    /// <summary>Compiles a definition's solid scatter placements, or returns <see langword="null"/> when it declares none.</summary>
    /// <param name="definition">The world definition.</param>
    /// <param name="defaultGrip">The world's default hold policy.</param>
    /// <param name="materialBase">The first moving-material slot the placements take: each one's contact material is
    /// <c>-(materialBase + ordinal) - 1</c>.</param>
    /// <returns>The source.</returns>
    public static WorldScatterContact? Of(WorldDefinition definition, bool defaultGrip, int materialBase) {
        if (!WorldScatterGenerator.Declares(definition: definition, solidOnly: true)) { return null; }
        var store = WorldScatterStore.Of(definition: definition);
        var generator = store.Generator;
        var entries = new List<Entry>();
        var variants = new Dictionary<(string Prototype, float Margin), Variant>();

        foreach (var index in generator.Placements) {
            var placement = generator.Placement(placement: index);

            if (placement.Solid is not { } solid) { continue; }
            var shown = generator.Variants(placement: index);
            var compiled = new Variant[shown.Count];

            for (var v = 0; (v < shown.Count); v++) {
                var key = (shown[v].PrototypeId, solid.Margin);

                if (!variants.TryGetValue(key: key, value: out var variant)) {
                    var creation = WorldDefinitionRows.FindCreation(creations: definition.Creations, id: shown[v].PrototypeId)!;

                    variants[key] = variant = CompileVariant(document: creation.EngineDocument, margin: solid.Margin);
                }
                compiled[v] = variant;
            }
            entries.Add(item: new Entry {
                CellSize = FixedQ4816.FromDouble(value: placement.Scatter!.CellSize),
                GrantedByOverride = (placement.Grip is not null),
                Holdable = (placement.Grip?.Holdable ?? defaultGrip),
                Material = (-(materialBase + entries.Count) - 1),
                Placement = index,
                StateRow = generator.StateTable(placement: index),
                Variants = compiled,
            });
        }
        return ((entries.Count == 0) ? null : new WorldScatterContact(definition: definition, entries: [.. entries], materialBase: materialBase, store: store));
    }

    /// <summary>Returns whether a moving-material slot is one of these placements, and its hold policy.</summary>
    /// <param name="slot">The slot, <c>-material - 1</c>.</param>
    /// <param name="holdable">Whether the placement is holdable.</param>
    /// <param name="grantedByOverride">Whether a placement grip, rather than the world default, decided it.</param>
    /// <returns><see langword="true"/> when the slot is a scatter placement's.</returns>
    public bool TryHoldable(int slot, out bool holdable, out bool grantedByOverride) {
        var ordinal = (slot - m_materialBase);

        if (((uint)ordinal) >= ((uint)m_entries.Length)) {
            holdable = grantedByOverride = false;
            return false;
        }
        holdable = m_entries[ordinal].Holdable;
        grantedByOverride = m_entries[ordinal].GrantedByOverride;
        return true;
    }
    /// <summary>Takes the tick's live inputs: the field lattices the programs read and the state the overrides read.
    /// Called on the stepping thread before any solve of the tick.</summary>
    /// <param name="definition">The authority's live definition.</param>
    /// <param name="regions">The live field regions.</param>
    /// <param name="tick">The authority tick.</param>
    /// <param name="engineTick">The engine-time boundary of the tick.</param>
    /// <param name="changed">The box an override change can have moved contact in, grown over each placement whose
    /// overrides changed; the field values' own changes the contact field's version already carries.</param>
    public void Sync(WorldDefinition definition, IReadOnlyList<WorldFieldRegion> regions, ulong tick, ulong engineTick, ref WorldColliderBox changed) {
        var arena = WorldStateReader.Arena(definition: definition);
        var catalog = arena.Catalog;
        var replaced = (!ReferenceEquals(objA: arena, objB: m_arena) || !ReferenceEquals(objA: catalog, objB: m_catalog));
        var clocksMoved = ((tick != m_tick) || (engineTick != m_engineTick));

        if (!ReferenceEquals(objA: regions, objB: m_regions)) {
            m_regions = regions;
            m_fields = ((regions.Count == 0)
                ? WorldScatterFields.Initial(definition: definition)
                : new WorldScatterFields(regions: [.. regions.Select(static region => (region.Name, region.Lattice))]));
        }
        foreach (var entry in m_entries) {
            if (entry.StateRow is not { } row) { continue; }
            if (replaced) {
                entry.StateOrdinal = (catalog.TryResolve(handle: out var handle, lane: StateLane.Document, name: row) ? handle.Ordinal : -1);
            }
            var ordinal = entry.StateOrdinal;
            var generation = ((ordinal >= 0) ? arena.RowGeneration(rowOrdinal: ordinal) : 0UL);
            var timed = ((ordinal >= 0) && arena.Layout[ordinal].HasTraits);

            if (replaced || (generation != entry.StateGeneration) || (timed && clocksMoved)) {
                entry.StateGeneration = generation;
                entry.StateStamp++;
                changed.Fold(m_store.Generator.Extent(placement: entry.Placement));
            }
        }
        (m_definition, m_arena, m_catalog, m_tick, m_engineTick) = (definition, arena, catalog, tick, engineTick);
    }
    /// <summary>Composes a base set with the scatter colliders a query's bounds can reach, or returns
    /// <see langword="null"/> when no cell reaches them.</summary>
    /// <param name="bounds">The world box the query's body stays inside.</param>
    /// <param name="baseSet">The attached set the composition starts with.</param>
    /// <param name="baseVersion">A value that changes whenever <paramref name="baseSet"/>'s content may have.</param>
    /// <param name="baseGrips">The base set's grip overrides, parallel to it, for a holdable query; otherwise <see langword="null"/>.</param>
    /// <param name="scratch">The caller's scratch context, whose composition this keeps and answers.</param>
    /// <returns>The context's composition, valid until the context's next query.</returns>
    public Composed? Query(in FixedAabb bounds, FixedStaticColliderSet baseSet, ulong baseVersion, ScratchContext scratch, IReadOnlyList<bool>? baseGrips = null) {
        if (bounds.IsEmpty) { return null; }
        var holdable = (baseGrips is not null);
        var compositions = m_compositions.GetValue(key: scratch, derive: static _ => new Compositions());
        var memo = (holdable ? compositions.Holdable : compositions.Contact);
        // The reached cells are written over the memo's own list as they are found, so no list is gathered beside it:
        // the memo still stands only while every cell matches the one its composition holds at that place.
        var stands = (ReferenceEquals(objA: memo.Base, objB: baseSet) && (memo.BaseVersion == baseVersion));
        // Until the cell walk and composition complete, the memo's inputs may no longer describe its set.
        memo.Base = null;
        var count = 0;

        try {
            foreach (var entry in m_entries) {
                if (holdable && !entry.Holdable) { continue; }
                foreach (var key in m_store.Generator.CellsTouching(box: in bounds, placement: entry.Placement)) {
                    var cell = CellOf(entry: entry, key: key, stamp: m_store.Generator.Stamp(fields: m_fields, key: key));

                    if ((cell.Colliders.Count == 0) || !cell.Source.Bounds.Intersects(other: in bounds)) { continue; }
                    if (count < memo.Cells.Count) {
                        stands &= ReferenceEquals(objA: memo.Cells[count], objB: cell);
                        memo.Cells[count] = cell;
                    } else {
                        stands = false;
                        memo.Cells.Add(item: cell);
                    }
                    count++;
                }
            }
            if (count == 0) { return null; }
            stands &= (count == memo.Cells.Count);
            memo.Cells.RemoveRange(count: (memo.Cells.Count - count), index: count);
            if (!stands) {
                Compose(memo: memo, baseSet: baseSet, baseGrips: baseGrips);
                WorldScatterWork.Composed();
            }
            (memo.Base, memo.BaseVersion, memo.BaseCount) = (baseSet, baseVersion, baseSet.Count);
            return memo;
        } finally {
            if (memo.Base is null) {
                if (memo.Set.Count != 0) { memo.Set.Compose(parts: []); }
                memo.Cells.Clear();
                memo.Identities.Clear();
                memo.Grips.Clear();
            }
        }
    }

    private static void Compose(Composed memo, FixedStaticColliderSet baseSet, IReadOnlyList<bool>? baseGrips) {
        var parts = memo.Parts;
        memo.Identities.Clear();
        memo.Grips.Clear();
        try {
            parts.Add(item: baseSet);
            if (baseGrips is not null) {
                foreach (var grip in baseGrips) { memo.Grips.Add(item: grip); }
            }
            foreach (var cell in memo.Cells) {
                parts.Add(item: cell.Colliders);
                memo.Identities.AddRange(collection: cell.Identities);
                for (var index = 0; (baseGrips is not null) && (index < cell.Identities.Length); index++) { memo.Grips.Add(item: cell.GrantedByOverride); }
            }
            memo.Set.Compose(parts: CollectionsMarshal.AsSpan(list: parts));
        } finally {
            parts.Clear();
        }
    }
    private Cell CellOf(Entry entry, WorldScatterCellKey key, ulong stamp) {
        var source = m_store.Get(fields: m_fields, key: key, stamp: stamp);

        return m_cells.GetValue(key: source, state: (Owner: this, Entry: entry), derive: static (cell, state) => state.Owner.Build(entry: state.Entry, source: cell),
            holds: static (held, _, state) => (held.StateStamp == state.Entry.StateStamp));
    }
    private Cell Build(Entry entry, WorldScatterCell source) {
        var colliders = new List<FixedStaticCollider>();
        var groups = new List<int>();
        var identities = new List<int>();
        var fielded = new List<Fielded>();
        var instances = source.Instances;
        var generator = m_store.Generator;
        var instance = -1;
        var id = 0UL;
        var ordinal = 0;
        var margin = FixedQ4816.Zero;

        void Add(FixedStaticCollider collider) {
            colliders.Add(item: collider);
            // One group an instance, so a composed query culls instance by instance through the group's box.
            groups.Add(item: (-2 - instance));
            identities.Add(item: Identity(id: id, ordinal: ordinal++));
        }
        var visit = (Action<FixedCreationStampPrimitiveCopy>)(copy => Add(collider: WorldColliderSet.CompilePrimitiveCollider(copy: in copy, margin: margin)));

        for (instance = 0; (instance < instances.Length); instance++) {
            ref readonly var occurrence = ref instances[instance];

            if (!generator.TryOverride(instance: in occurrence, placement: entry.Placement, state: m_state, variant: out var shown)) { continue; }
            var variant = entry.Variants[shown];

            if (!variant.Emits) { continue; }
            (id, ordinal, margin) = (occurrence.Id, 0, variant.Margin);
            if (variant.Surface is { } surface) {
                fielded.Add(item: new Fielded(Bounds: occurrence.Bounds, Material: entry.Material,
                    Collider: surface.Placed(origin: occurrence.Position, rotation: occurrence.Rotation, scale: occurrence.Scale)));
            }
            if (variant.AsField) {
                if (variant.Relief is { } relief) { Add(collider: relief.Placed(origin: occurrence.Position, rotation: occurrence.Rotation, scale: occurrence.Scale)); }
                continue;
            }
            CreationStampEmitter.VisitFixedPrimitiveCopies(document: variant.Document, visitor: visit,
                transform: new FixedCreationStampTransform(Origin: occurrence.Position, ReflectionNormal: null, Rotation: occurrence.Rotation, Scale: occurrence.Scale));
        }
        var set = new FixedStaticColliderSet();

        set.Refresh(colliders: CollectionsMarshal.AsSpan(list: colliders), groups: CollectionsMarshal.AsSpan(list: groups));
        WorldScatterWork.ContactCellBuilt();
        return new Cell {
            Colliders = set, GrantedByOverride = entry.GrantedByOverride, Identities = [.. identities], Instances = [.. fielded],
            Placement = entry.Placement, Source = source, StateStamp = entry.StateStamp,
        };
    }
    // A negative identity no attached index takes, from the instance's id and the collider's ordinal within it: the
    // ordinal-th word of a SplitMix64 stream seeded with the id.
    private static int Identity(ulong id, int ordinal) =>
        (-1 - (int)(InvertibleBitMix.Mix64(value: unchecked(id + (((ulong)(uint)ordinal) * SplitMix64.GoldenGamma))) & 0x7FFFFFFFUL));
    private static Variant CompileVariant(CreationDocument document, float margin) {
        var fixedMargin = FixedQ4816.FromDouble(value: margin);

        if (!CreationStampEmitter.EmitsContact(document: document)) {
            return new Variant { AsField = false, Document = document, Emits = false, Margin = fixedMargin, Relief = null, Surface = null };
        }
        var identity = new FixedCreationStampTransform(Origin: FixedVector3.Zero, ReflectionNormal: null, Rotation: FixedQuaternion.Identity, Scale: FixedQ4816.One);
        var asField = CreationStampEmitter.CollidesAsField(document: document);
        var hasJitter = CreationStampEmitter.HasFieldBackedJitter(document: document);
        IFieldEvaluator? field = null;
        IFieldBounds? bounds = null;

        if (CreationStampEmitter.EmitsNonFieldJitterContact(document: document)) {
            var builder = new SdfProgramBuilder();
            var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            CreationStampEmitter.EmitContact(applyRelief: true, builder: builder, document: document, margin: margin, material: material, omitFieldBackedJitter: hasJitter, transform: identity);
            var sdf = new SdfFieldEvaluator(program: builder.Build());

            field = sdf;
            bounds = new SdfBoundsCache(field: sdf);
        }
        if (hasJitter) {
            foreach (var jitter in CreationStampEmitter.BuildFieldBackedJitterFields(document: document, margin: margin, materialId: 0, transform: identity, unbounded: out _, worldBounds: out _)) {
                field = ((field is null) ? jitter : new UnionField(a: field, b: jitter));
                bounds = ((bounds is null) ? jitter : new FieldBoundsUnion(a: bounds, b: jitter));
            }
        }
        var reach = CreationStampEmitter.ContactReach(document: document, margin: margin);

        return new Variant {
            AsField = asField,
            Document = document,
            Emits = true,
            Margin = fixedMargin,
            Relief = (asField ? WorldColliderSet.CompileReliefCollider(document: document, margin: margin) : null),
            Surface = ((field is null) ? null : FixedStaticCollider.FieldSurface(center: FixedVector3.Zero, field: new FixedColliderField(field: field, gradientStep: FixedColliderField.DefaultGradientStep) { Bounds = bounds },
                halfExtent: new FixedVector3(X: reach, Y: reach, Z: reach), rotation: FixedQuaternion.Identity)),
        };
    }

    // The fielded cells near a box: every cell whose instances can reach the box grown by one cell's half-width, and in
    // `unvisited` a distance every instance of every other cell lies beyond, since its certified bounds miss the grown box.
    private NearCells CellsNear(in FixedAabb box, out FixedQ4816 unvisited) {
        unvisited = FarDistance;
        foreach (var entry in m_entries) {
            var extent = m_store.Generator.Extent(placement: entry.Placement);

            unvisited = FixedQ4816.Min(x: unvisited, y: FixedQ4816.Max(x: (entry.CellSize * Half), y: extent.DistanceTo(other: in box)));
        }
        return new NearCells(box: in box, owner: this);
    }

    // The cells CellsNear names, generated entry by entry as they are enumerated.
    private struct NearCells(in FixedAabb box, WorldScatterContact owner) {
        private readonly FixedAabb m_box = box;
        private int m_entry = -1;
        private WorldScatterGenerator.TouchingCells m_keys;

        public Cell Current { readonly get; private set; } = null!;

        public readonly NearCells GetEnumerator() => this;
        public bool MoveNext() {
            var entries = owner.m_entries;
            var generator = owner.m_store.Generator;

            while (true) {
                while (m_keys.MoveNext()) {
                    var key = m_keys.Current;
                    var cell = owner.CellOf(entry: entries[m_entry], key: key, stamp: generator.Stamp(fields: owner.m_fields, key: key));

                    if (cell.Instances.Length > 0) {
                        Current = cell;
                        return true;
                    }
                }
                if ((m_entry + 1) >= entries.Length) {
                    m_entry = entries.Length;
                    return false;
                }
                var entry = entries[++m_entry];

                m_keys = generator.CellsTouching(box: m_box.Grow(margin: (entry.CellSize * Half)), placement: entry.Placement);
            }
        }
    }

    private sealed class ScatterField(WorldScatterContact owner) : IFieldEvaluator, IFieldBounds {
        public FieldEvaluatorCapabilities Capabilities => new(StepScale: owner.StepScale, WarpFree: true);
        public FixedQ4816 StepScale => owner.StepScale;

        public bool TryDistance(FixedPosition position, out FixedQ4816 distance, out int material) {
            distance = FarDistance;
            material = 0;
            if (!position.TryDelta(delta: out var point, origin: FixedPosition.Zero)) { return false; }
            var nearest = Nearest(point: in point, best: out var best, outside: out var outside);

            (distance, material) = ((nearest is { } found) && (best <= outside)) ? (best, found.Material) : (outside, 0);
            return true;
        }
        public bool TryFieldGradient(FixedPosition position, out FixedVector3 gradient) => TryFieldGradient(epsilon: FixedQ4816.Zero, gradient: out gradient, position: position);
        public bool TryFieldGradient(FixedPosition position, FixedQ4816 epsilon, out FixedVector3 gradient) {
            gradient = FixedVector3.Zero;
            if (!position.TryDelta(delta: out var point, origin: FixedPosition.Zero)) { return false; }
            if ((Nearest(point: in point, best: out var best, outside: out var outside) is { } found) && (best <= outside) &&
                WorldPosedField.TryGradient(collider: found.Collider, epsilon: ((epsilon > FixedQ4816.Zero) ? epsilon : DefaultGradientEpsilon), gradient: out var world, point: in point) &&
                (world.LengthSquared > FixedQ4816.Zero)) {
                gradient = world.Normalize();
                return true;
            }
            return false;
        }
        public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
            distance = FixedInterval.FromPoint(value: FixedQ4816.Zero);
            if (!lower.TryDelta(delta: out var min, origin: FixedPosition.Zero) || !upper.TryDelta(delta: out var max, origin: FixedPosition.Zero)) { return false; }
            if ((min.X > max.X) || (min.Y > max.Y) || (min.Z > max.Z)) {
                throw new ArgumentException(message: $"The box's lower corner {min} exceeds its upper corner {max}.", paramName: nameof(lower));
            }
            var box = new FixedAabb(Maximum: max, Minimum: min);
            var best = new FixedInterval(lower: FarDistance, upper: FarDistance);
            var found = false;
            var near = owner.CellsNear(box: in box, unvisited: out var outside);

            foreach (var cell in near) {
                foreach (ref readonly var instance in cell.Instances.AsSpan()) {
                    if (found && (instance.Bounds.DistanceTo(other: in box) >= best.Lower)) { continue; }
                    if (!WorldPosedField.TryBounds(collider: instance.Collider, distance: out var value, lower: in min, upper: in max) || value.IsUnbounded) { return false; }
                    best = (found ? FixedInterval.Min(first: best, second: value) : value);
                    found = true;
                }
            }
            var far = new FixedInterval(lower: outside, upper: FarDistance);

            distance = (found ? FixedInterval.Min(first: best, second: far) : far);
            return true;
        }

        // The instance nearest a point among the cells near it, its distance, and the distance every unvisited instance
        // lies beyond.
        private Fielded? Nearest(in FixedVector3 point, out FixedQ4816 best, out FixedQ4816 outside) {
            Fielded? winner = null;
            var near = owner.CellsNear(box: FixedAabb.Around(center: point, radius: FixedQ4816.Zero), unvisited: out outside);

            best = FarDistance;
            foreach (var cell in near) {
                foreach (ref readonly var instance in cell.Instances.AsSpan()) {
                    if (instance.Bounds.DistanceTo(point: point) >= best) { continue; }
                    if (WorldPosedField.TryDistance(collider: instance.Collider, distance: out var found, material: out _, point: in point) && (found < best)) {
                        best = found;
                        winner = instance;
                    }
                }
            }
            return winner;
        }
    }
}
