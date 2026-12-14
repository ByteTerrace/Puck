using System.Diagnostics.CodeAnalysis;
using Puck.World.Authoring;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>
/// The analytic <see cref="IContactField"/> — the document-derived, fixed-point, allocation-free-at-steady-state
/// contact provider. It compiles convex colliders from solid screens and every primitive copy in a solid creation
/// placement, so grounding has one owner and the walkable slope means one
/// thing across the whole world.
/// </summary>
/// <remarks>
/// <para>A body contributes up to <see cref="WorldCollider.MaxVolumes"/> sphere, capsule, or oriented-box volumes.
/// Resolution depenetrates each from every collider, killing the velocity component driving into each resolved
/// surface. A support push whose normal's <c>+Y</c> alignment clears the compiled
/// <see cref="FixedWorldCollision.GroundedThreshold"/> grounds the body. Lateral edge approach instead reports an
/// obstruction and the full clearance a step-up needs; vertical landing retains the rounded surface normal.</para>
/// <para>Single-pass-per-iteration relaxation (up to <c>MaxIterations</c>): two adjacent solid boxes can push a body
/// back and forth within one tick. Accepted at authoring scale; the fix (push-order by penetration depth) is cheap and
/// additive. Boxes retain the drawn fillet through <see cref="FixedStaticCollider.RoundedBox"/>; chamfered Boxes
/// and Superellipsoids use their exact convex support maps, a round capsule is the rounded box around its segment, and a
/// capsule scaled unlike in X and Z is the superellipsoid elongated along its segment. Spheres and plain circular cylinders
/// use their closest-point geometry, a rounded or chamfered rim included.
/// A creation whose shapes carve, smooth or otherwise blend each other, or that carries relief, collides as its composed
/// field (<see cref="CreationStampEmitter.CollidesAsField"/>); any other finite primitive uses its oriented bounding box
/// (<see cref="FixedStaticCollider.Box"/>). A
/// solid screen still uses its world-axis bounding box, exact only for an axis-aligned slab. A sweep
/// visits only the colliders a 4 m grid over world X and Z places near its move, and rejects any whose padded world
/// bounds miss the body's before its exact query; neither cull changes the result.</para>
/// <para>A placement carrying both a solid and an attach facet compiles no static collider here — its origin/yaw are
/// not the row's authored transform, they are a live body's resolved pose. <see cref="RefreshAttached"/> recomputes
/// those colliders once per tick, before any body advances, so every body's <see cref="Resolve"/> call this tick
/// depenetrates against the same snapshot rather than repeating the recompute per body.</para>
/// </remarks>
public sealed partial class WorldColliderSet : IContactField {
    private List<FixedStaticCollider> m_attachedColliders = [];
    // The attached row each collider in m_attachedColliders came from, parallel to it.
    private List<int> m_attachedColliderRows = [];
    // The refresh before the latest one: the colliders a body that was grounded last tick stood on, and their rows.
    private List<FixedStaticCollider> m_previousAttachedColliders = [];
    private List<int> m_previousAttachedColliderRows = [];

    // Each attached row's resolved origin at the latest refresh and at the one before it, and whether the row resolved
    // at each: the difference is the displacement a body standing on the row rides (TryRideDisplacement).
    private FixedVector3[] m_attachedOrigins;
    private FixedVector3[] m_previousAttachedOrigins;
    private FixedQuaternion[] m_attachedRotations;
    private FixedQuaternion[] m_previousAttachedRotations;
    private bool[] m_attachedResolved;
    private bool[] m_previousAttachedResolved;

    // Every ATTACHED solid row (Attach + Solid both set — refused only under the FIELD provider, see the validator):
    // its geometry cannot join m_colliders above because its origin/yaw are not the row's static authored transform,
    // they are a live body's pose. RefreshAttached recomputes m_attachedColliders from these once per tick. Attached
    // Hold queries retain each moving row's authored grip policy beside the sampled colliders.
    private sealed record MovingSolidRow(WorldPlacement Placement, WorldPrototype Creation, FixedVector3 Origin,
        FixedQuaternion Rotation, FixedVector3? ReflectionNormal) {
        // The row's scale before its live size: a static row's composed frame scale (its own and its parents'), an
        // attached row's own, since it rides a body and has no static frame.
        public required FixedQ4816 FrameScale { get; init; }
        public CompiledPlacementFrame RestSpace { get; init; }
        public string? Space { get; init; }

        public FixedQ4816 SpaceRatio = FixedQ4816.One;
        public StateBinding? SizeBinding { get; } = StateBinding.Parse(token: Creation.Document.SizeBy);
        public CellName SizeKey { get; } = CellName.Parse(candidate: ((StateBinding.Parse(token: Creation.Document.SizeBy)?.Key is StateBinding.BodyKey)
            ? IndexKeyCache.Get(index: (Placement.Attach!.BodyIndex ?? 0)) : (StateBinding.Parse(token: Creation.Document.SizeBy)?.Key ?? StateRow.SlotKey.Value)));

        public StateCatalog? SizeCatalog;
        public StateHandle SizeHandle;
    }

    private readonly List<MovingSolidRow> m_attachedRows;

    private FixedQ4816[] m_attachedScales;
    private FixedQ4816[] m_previousAttachedScales;

    private readonly WorldSolidScale[] m_sampledScales;
    private readonly int[] m_scaleSlots;

    // Each of the static colliders' stable identity (StaticIdentity), index for index: what a rigid body's stored
    // surface slots name a static collider by (SurfaceIdentity). Reposing a space's range keeps it, as the order does.
    private readonly int[] m_identities;
    // The static colliders with their bounds and grid, compiled once: what every solve runs over, and the static
    // geometry navigation plans against (StaticField).
    private FixedStaticContactField m_static;

    // m_attachedColliders with each one's world bounds, grouped by row, published from it at the end of every refresh or
    // restore that rebuilds it, which are the only writers between solves; and the set the refresh before published,
    // which m_previousAttachedColliders matches index for index (TryRideDisplacement culls by its bounds). A refresh
    // swaps the two, so a row that stood still keeps its compiled bounds from two refreshes back.
    private FixedStaticColliderSet m_attachedSet = new();
    private FixedStaticColliderSet m_previousAttachedSet = new();

    // The content each published set holds, as a generation of m_attachedColliders: a refresh that poses no row afresh
    // and moves none keeps the generation, since every row then records the colliders it recorded the refresh before
    // (m_posedRows' invariant), so a set already holding it is not compiled again. Zero is no known content.
    private ulong m_attachedContent;
    private ulong m_attachedContentCount;
    private ulong m_attachedSetHolds;
    private ulong m_previousAttachedSetHolds;
    private ulong m_movingHoldableSetHolds;
    // Whether the refresh in progress posed a row afresh rather than replaying its last posing.
    private bool m_reposed;

    // Whether each attached row moved at the latest refresh (AttachedRowMoved), read once a row.
    private readonly bool[] m_attachedRowMoved;

    // m_attachedSet less the live rows the sweep in progress leaves out (Excludes), with the holdable subset and its
    // grip overrides, populated lazily only when a fallback path (scatter or TryNearestSurfaceAlongDirection) asks for them.
    private readonly FixedStaticColliderSet m_excludedSet = new();
    private readonly FixedStaticColliderSet m_excludedHoldableSet = new();
    private readonly List<bool> m_excludedGripOverrides = [];
    private bool m_excludedDirty;
    private bool m_excludedHoldableDirty;

    // Whether a row is kept by the sweep in progress, the filter EnsureExcluded copies the sets through.
    private readonly Func<int, bool> m_keepsRow;

    private int m_rideExcludedRow = -1;

    // The pass bits (m_passSlots) the body whose sweeps are in progress holds, set only by HoldPasses.
    private ulong m_heldPasses;
    private bool m_excluding;

    private FixedStaticColliderSet QueryAttachedSet {
        get {
            if (!m_excluding) { return m_attachedSet; }
            EnsureExcluded();
            return m_excludedSet;
        }
    }

    // The pass registers the live rows name (WorldSolid.Passes), one bit each in first-named order: each register's slot
    // in the register file, and each live row's mask of the registers that let a body through it.
    private readonly int[] m_passSlots;
    private readonly ulong[] m_rowPasses;

    // The live rows met from one side (WorldSolid.From), in row order; each live row's place among them, -1 for a row
    // met from every side; and each one's direction in its own frame, unit length.
    private readonly int[] m_sidedRows;
    private readonly int[] m_rowSideOrdinals;
    private readonly FixedVector3[] m_sideDirections;
    // The sided rows the body whose sweeps are in progress passes, one bit each in m_sidedRows order, set only by
    // HoldPasses, and the masks its scopes have finished with.
    private ulong[] m_passedSides;
    private readonly Stack<ulong[]> m_sideMasks = new();
    // Names the mask in m_passedSides among every mask this set has held, zero while it passes no row: equal names mean
    // equal masks, so an answer kept under one is given again only under the same one (TryHoldableStamp, TrySupportStamp).
    private ulong m_passedSidesName;
    private ulong m_sideMaskNames;

    private readonly FixedStaticColliderSet m_bornSupportSet = new();
    private static readonly FixedStaticColliderSet EmptyColliders = new(colliders: []);

    /// <summary>Gets the register-file slots of the pass registers this set's live rows name, in bit order: a body's
    /// held mask (<see cref="HoldPasses"/>) sets bit <c>i</c> when it holds the counter in slot <c>i</c> nonzero. Empty
    /// when no row is gated, so a world without passes reads no register.</summary>
    internal ReadOnlySpan<int> PassSlots => m_passSlots;
    /// <summary>Gets the length, in 64-bit words, of the mask <see cref="PassedSides"/> writes and
    /// <see cref="HoldPasses"/> reads: one bit for each live row met from one side. Zero when no row is.</summary>
    internal int SideMaskWords => m_passedSides.Length;

    // Whether the sweep in progress leaves a live row out: the support its ride displaces, a row one of whose passes
    // the moving body holds, or a sided row the moving body does not stand clear of. Every query of the live rows asks
    // it, through QueryAttachedSet or PosedField.
    private bool Excludes(int row) => ((row == m_rideExcludedRow) || ((m_rowPasses[row] & m_heldPasses) != 0UL) || PassesSide(row: row));
    private bool PassesSide(int row) {
        var ordinal = m_rowSideOrdinals[row];

        return ((ordinal >= 0) && ((m_passedSides[(ordinal >> 6)] & (1UL << (ordinal & 63))) != 0UL));
    }
    private void RefreshExcluded() {
        m_dynamicVersion++;
        m_excluding = ((m_rideExcludedRow >= 0) || (m_heldPasses != 0UL) || (m_passedSidesName != 0UL));
        m_excludedDirty = m_excluding;
        m_excludedHoldableDirty = m_excluding;
    }

    private void EnsureExcluded() {
        if (!m_excludedDirty) { return; }
        m_excludedSet.RefreshFrom(keeps: m_keepsRow, source: m_attachedSet);
        m_excludedDirty = false;
    }

    private void EnsureExcludedHoldable() {
        if (!m_excludedHoldableDirty) { return; }
        m_excludedGripOverrides.Clear();
        m_excludedGripOverrides.EnsureCapacity(capacity: m_movingGripOverrides.Count);
        for (var index = 0; (index < m_movingHoldableRows.Count); index++) {
            if (!Excludes(row: m_movingHoldableRows[index])) { m_excludedGripOverrides.Add(item: m_movingGripOverrides[index]); }
        }
        m_excludedHoldableSet.RefreshFrom(keeps: m_keepsRow, source: m_movingHoldableSet);
        m_excludedHoldableDirty = false;
    }

    private readonly struct ActiveRowFilter(WorldColliderSet owner) : IColliderGroupFilter {
        public bool Keeps(int key) => !owner.Excludes(row: key);
    }

    private readonly struct FilteredOpeningFilter(FixedQ4816 girth, FixedQ4816[] openings, WorldColliderSet owner) : IColliderGroupFilter {
        public bool Keeps(int key) => (!owner.Excludes(row: key) && ((((uint)key) >= ((uint)openings.Length)) || (openings[key] <= girth)));
    }

    // During a ride only the support being displaced is omitted: its new pose may already enclose the start.
    // Every other solid, portal and neighbouring authority still participates through the body's normal sweep door.
    internal RideSweep ExcludeRideSupport(int row) {
        if (m_rideExcludedRow >= 0) { throw new InvalidOperationException(message: "A ride sweep is already active."); }
        m_rideExcludedRow = row;
        RefreshExcluded();
        return new RideSweep(owner: this);
    }

    internal readonly ref struct RideSweep(WorldColliderSet owner) {
        public void Dispose() {
            owner.m_rideExcludedRow = -1;
            owner.RefreshExcluded();
        }
    }

    /// <summary>Leaves out, for every query until the scope ends, each live row one of whose passes the given mask
    /// holds and each sided row the given mask passes: the sweeps of the one body they were read for. A scope opened
    /// inside another holds its own masks and gives the outer ones back when it ends. Only
    /// <see cref="WorldPopulation.HoldPasses"/> calls it, from the serial step: a body that passes a row never steps in
    /// a kit partition, so the set is never read with a mask while another thread queries it.</summary>
    /// <param name="held">The pass bits the body holds, in <see cref="PassSlots"/> order.</param>
    /// <param name="sides">The sided rows the body passes, as <see cref="PassedSides"/> wrote them:
    /// <see cref="SideMaskWords"/> words.</param>
    /// <returns>The scope, which restores the previous masks when disposed.</returns>
    internal PassSweep HoldPasses(ulong held, scoped ReadOnlySpan<ulong> sides) {
        var previous = m_heldPasses;

        if ((held == previous) && sides.SequenceEqual(other: m_passedSides)) { return default; }

        var outer = m_passedSides;
        var outerName = m_passedSidesName;
        var mask = (m_sideMasks.TryPop(result: out var spare) ? spare : new ulong[outer.Length]);

        sides.CopyTo(destination: mask);
        m_heldPasses = held;
        m_passedSides = mask;
        m_passedSidesName = (sides.ContainsAnyExcept(value: 0UL) ? ++m_sideMaskNames : 0UL);
        RefreshExcluded();
        return new PassSweep(owner: this, previous: previous, outerSides: outer, outerSidesName: outerName);
    }

    internal readonly ref struct PassSweep(WorldColliderSet? owner, ulong previous, ulong[]? outerSides, ulong outerSidesName) {
        public void Dispose() {
            if (owner is null) { return; }
            owner.m_sideMasks.Push(item: owner.m_passedSides);
            owner.m_heldPasses = previous;
            owner.m_passedSides = outerSides!;
            owner.m_passedSidesName = outerSidesName;
            owner.RefreshExcluded();
        }
    }

    // How far past a body's own bounds PassedSides looks for a sided row beyond the travel the body last made: a metre,
    // more than a step carries a body from rest. A row further off cannot be met this step, so how the body stands to
    // it is not asked.
    private static readonly FixedQ4816 SideLead = FixedQ4816.One;

    /// <summary>Writes the sided rows (<see cref="WorldSolid.From"/>) a body at a pose passes: each row within its
    /// reach whose colliders it does not stand clear of along the row's side, its lowest point along that direction
    /// lower than their highest by more than the contact skin. A body standing on such a row therefore meets it, and
    /// one below it, beside it below its top, or part way through it does not.</summary>
    /// <param name="position">The body's world position.</param>
    /// <param name="orientation">The body's world orientation.</param>
    /// <param name="volumes">The body's convex volumes, scaled.</param>
    /// <param name="travel">The distance, in metres, the body moved in its last step.</param>
    /// <param name="passed">The mask written, <see cref="SideMaskWords"/> words: bit <c>i</c> set when the body passes
    /// the <c>i</c>-th sided row.</param>
    /// <returns><see langword="true"/> when the body passes at least one row.</returns>
    internal bool PassedSides(FixedVector3 position, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, FixedQ4816 travel, Span<ulong> passed) {
        passed.Clear();
        if ((m_sidedRows.Length == 0) || volumes.IsEmpty) { return false; }

        var bounds = FixedAabb.Empty;

        foreach (ref readonly var volume in volumes) {
            bounds = bounds.Enclose(other: FixedColliderBounds.WorldBounds(orientation: in orientation, position: position, volume: in volume));
        }
        bounds = bounds.Grow(margin: (((travel + travel) + SideLead) + ContactReach));

        var any = false;

        for (var ordinal = 0; (ordinal < m_sidedRows.Length); ordinal++) {
            var posed = m_posedRows[m_sidedRows[ordinal]];

            if (!posed.Posed || !bounds.Intersects(other: in posed.SideBox)) { continue; }

            var lowest = FixedQ4816.MaxValue;

            foreach (ref readonly var volume in volumes) {
                lowest = FixedQ4816.Min(x: lowest, y: FixedColliderBounds.MinimumProjection(normal: posed.SideAxis, orientation: in orientation, position: position, volume: in volume));
            }
            if (lowest < (posed.SideTop - m_solver.ContactSkin)) {
                passed[(ordinal >> 6)] |= (1UL << (ordinal & 63));
                any = true;
            }
        }
        return any;
    }
    // Gives each live row met from one side its place among them and its unit direction in its own frame.
    private static (int[] Rows, int[] Ordinals, FixedVector3[] Directions) SideGates(IReadOnlyList<MovingSolidRow> rows) {
        var sided = new List<int>();
        var ordinals = new int[rows.Count];
        var directions = new List<FixedVector3>();

        for (var row = 0; (row < rows.Count); row++) {
            ordinals[row] = -1;
            if (rows[row].Placement.Solid!.From is not { } from) { continue; }
            ordinals[row] = sided.Count;
            sided.Add(item: row);
            directions.Add(item: FixedVector3.FromVector3(value: from).Normalize());
        }
        return (sided.ToArray(), ordinals, directions.ToArray());
    }

    // Gives each distinct pass register the live rows name a bit, in first-named order, and each live row the mask of
    // its own. A name that is no declared counter is left out (the validator refuses it), and so is one past the
    // mask's width (WorldSolid.MaxPassRegisters, which the validator also refuses).
    private static (int[] Slots, ulong[] Rows) PassGates(WorldDefinition definition, IReadOnlyList<MovingSolidRow> rows) {
        var slots = new List<int>();
        var masks = new ulong[rows.Count];

        for (var row = 0; (row < rows.Count); row++) {
            foreach (var name in (rows[row].Placement.Solid!.Passes ?? [])) {
                if (!WorldBodyStateReads.TryResolveSlot(definition: definition, kind: out var kind, name: name, slot: out var slot) ||
                    (kind != Puck.Physics.Motion.ActionStateKind.Counter)) {
                    continue;
                }
                var bit = slots.IndexOf(item: slot);

                if (bit < 0) {
                    if (slots.Count == WorldSolid.MaxPassRegisters) { continue; }
                    bit = slots.Count;
                    slots.Add(item: slot);
                }
                masks[row] |= (1UL << bit);
            }
        }
        return (slots.ToArray(), masks);
    }

    public IReadOnlyList<WorldDiagnosticCollider> DiagnosticColliders { get; private set; } = [];

    // The holdable subset of m_colliders, filtered at build time rather than the full array gated after the fact:
    // filtering first is the difference between "the nearest holdable surface along the probe" and "the nearest
    // surface along the probe, if it is holdable", and the latter lets an ordinary floor shadow every holdable wall
    // beside it. Parallel to m_holdableGrantedByOverride. Compiled with its own bounds and grid, so a hold probe traces
    // only the holdable colliders near its ray; the static field itself when every collider is holdable.
    private FixedStaticContactField m_holdable;

    // Whether a per-placement WorldPlacementGrip override (rather than the world's own DefaultGrip) is what made
    // the collider at the same index in m_holdable holdable — the read-back's "which policy layer granted it" fact.
    private readonly bool[] m_holdableGrantedByOverride;
    private readonly bool m_defaultGrip;

    // The holdable subset of m_attachedColliders, published with its bounds beside m_attachedSet.
    private readonly List<FixedStaticCollider> m_movingHoldable = [];
    // The row each collider in m_movingHoldable came from, parallel to it.
    private readonly List<int> m_movingHoldableRows = [];
    private readonly FixedStaticColliderSet m_movingHoldableSet = new();

    // Advances wherever the attached and moving holdable sets can change content: a publish of new attached content
    // (PublishAttached publishes both from one content generation, so the attached set changes content only where the
    // holdable set does), a refresh whose fold moved, a scatter or space change, and every restore. The static sets never
    // change, and what a query leaves out is the stamp's mask and sides (TryHoldableStamp, TrySupportStamp).
    private ulong m_contentRevision;
    // The solid scatter placements, composed after the attached colliders by the queries that reach their cells.
    private WorldScatterContact? m_scatter;
    // Advances whenever the attached sets a query starts from may change content: every exclusion refresh, which follows
    // every publish and restore.
    private ulong m_dynamicVersion;

    private readonly List<bool> m_movingGripOverrides = [];

    internal bool MovingHoldable(int row, out bool grantedByOverride) {
        if ((m_scatter is { } scatter) && scatter.TryHoldable(grantedByOverride: out grantedByOverride, holdable: out var holdable, slot: row)) { return holdable; }
        var grip = m_attachedRows[row].Placement.Grip;

        grantedByOverride = (grip is not null);
        return (grip?.Holdable ?? m_defaultGrip);
    }

    private readonly FixedStaticContactSolver m_solver;

    // A running fold of the last-refreshed m_attachedColliders, so RefreshAttached can tell whether the carrier
    // actually moved without keeping a second snapshot array. AttachedRevision only advances when the fold changes —
    // never on every call — so a world with no moving attached row (the common case) never wakes a sleeping body.
    private ulong m_attachedHash;
    // The box every attached row that moved since the last TakeAttachedChange swept through: its colliders before and
    // after each move. A sleeping body outside it cannot meet any collider that moved, so a moving carrier wakes only
    // what it nears.
    private WorldColliderBox m_attachedMoves;

    private void BindMovingField(int row, MovingSolidRow moving, bool movingOnly) {
        var (placement, creation, _, rotation, reflection) = moving;
        m_fieldContactRows[row] = (movingOnly || CreationStampEmitter.CollidesAsField(document: creation.EngineDocument));
        m_attachedFields[row] = ReliefCollider(creation.EngineDocument,
            new FixedCreationStampTransform(FixedVector3.Zero, FixedQuaternion.Identity, moving.FrameScale, ((reflection is { } normal) ? rotation.RotateInverse(vector: normal) : null)),
            placement.Solid!.Margin, partitioned: false);
    }

    private WorldColliderSet(FixedStaticCollider[] colliders, int[] identities, FixedStaticCollider[] holdableColliders, bool[] holdableGrantedByOverride, FixedWorldCollision tuning, List<MovingSolidRow> attachedRows, (int[] Slots, ulong[] Rows) passes, bool movingOnly, bool defaultGrip, FixedStaticContactField? previousStatic = null, FixedStaticContactField? previousHoldable = null) {
        m_defaultGrip = defaultGrip;
        (m_passSlots, m_rowPasses) = passes;
        (m_sidedRows, m_rowSideOrdinals, m_sideDirections) = SideGates(rows: attachedRows);
        m_passedSides = new ulong[((m_sidedRows.Length + 63) >> 6)];
        m_identities = identities;
        m_holdableGrantedByOverride = holdableGrantedByOverride;
        m_attachedRows = attachedRows;
        var placements = attachedRows.Select(selector: row => row.Placement.Id.ToString()).Distinct(comparer: StringComparer.Ordinal).ToArray();

        m_sampledScales = placements.Select(selector: id => new WorldSolidScale(Placement: id, Scale: FixedQ4816.Zero)).ToArray();
        m_scaleSlots = attachedRows.Select(selector: row => Array.IndexOf(array: placements, value: row.Placement.Id.ToString())).ToArray();
        m_attachedFields = new FixedStaticCollider?[attachedRows.Count];
        m_fieldContactRows = new bool[attachedRows.Count];
        m_scaledAttachedFields = new FixedStaticCollider?[attachedRows.Count];
        m_scaledAttachedSizes = new FixedQ4816[attachedRows.Count];
        m_liveFields = new FixedStaticCollider?[attachedRows.Count];
        var estimatedAttached = 0;
        for (var row = 0; (row < attachedRows.Count); row++) {
            BindMovingField(row, attachedRows[row], movingOnly);
            estimatedAttached += EstimateRowAttachedColliders(row: row, rowData: attachedRows[row]);
        }
        if (estimatedAttached > 0) {
            ReserveAttachedStorage(colliderCapacity: estimatedAttached);
        }
        m_attachedVisitor = RecordAttachedCopy;
        m_keepsRow = row => !Excludes(row: row);
        m_rowOpenings = new FixedQ4816[attachedRows.Count];
        m_posedRows = new PosedRow[attachedRows.Count];
        for (var row = 0; (row < attachedRows.Count); row++) { m_posedRows[row] = new PosedRow(); }
        m_attachedScales = new FixedQ4816[attachedRows.Count];
        m_previousAttachedScales = new FixedQ4816[attachedRows.Count];
        m_attachedOrigins = new FixedVector3[attachedRows.Count];
        m_previousAttachedOrigins = new FixedVector3[attachedRows.Count];
        m_attachedRotations = new FixedQuaternion[attachedRows.Count];
        m_previousAttachedRotations = new FixedQuaternion[attachedRows.Count];
        m_attachedResolved = new bool[attachedRows.Count];
        m_previousAttachedResolved = new bool[attachedRows.Count];
        m_attachedRowMoved = new bool[attachedRows.Count];
        m_attachedNetRevisions = new int[attachedRows.Count];
        m_previousAttachedNetRevisions = new int[attachedRows.Count];
        m_solver = new FixedStaticContactSolver(
            ContactSkin: tuning.ContactSkin,
            GroundedThreshold: tuning.GroundedThreshold,
            MaxIterations: tuning.MaxIterations
        );
        m_static = (((previousStatic is not null) && (previousStatic.Solver == m_solver))
            ? previousStatic
            : new FixedStaticContactField(colliders: colliders, solver: m_solver));
        m_holdable = (holdableColliders.AsSpan().SequenceEqual(other: colliders)
            ? m_static
            : (((previousHoldable is not null) && (previousHoldable.Solver == m_solver) && previousHoldable.Set.SequenceEquals(other: holdableColliders))
                ? previousHoldable
                : new FixedStaticContactField(colliders: holdableColliders, solver: m_solver)));
        ContactReach = tuning.ContactReach;
    }

    /// <summary>Gets the static colliders alone as a contact field: what a body collides with here apart from the
    /// attached solids that move each tick. It never changes and may be read from any thread, so navigation bakes
    /// against it off the authority's tick.</summary>
    public FixedStaticContactField StaticField {
        get {
            m_sharedGeometry = true;
            if (ReferenceEquals(objA: m_static, objB: m_holdable)) { m_sharedHoldable = true; }
            return m_static;
        }
    }
    private volatile bool m_sharedGeometry;
    private volatile bool m_sharedHoldable;

    private static readonly Lock StaticCacheLock = new();
    private static readonly (WeakReference<WorldDefinition>? Definition, WeakReference<FixedStaticContactField>? Field)[] StaticCache =
        new (WeakReference<WorldDefinition>?, WeakReference<FixedStaticContactField>?)[4];
    private static int StaticCacheNext;

    internal static bool TryGetSharedStaticField(WorldDefinition definition, [NotNullWhen(true)] out FixedStaticContactField? field) {
        lock (StaticCacheLock) {
            for (var index = 0; (index < StaticCache.Length); index++) {
                var (defRef, fieldRef) = StaticCache[index];

                if ((defRef is not null) && (fieldRef is not null) &&
                    defRef.TryGetTarget(target: out var cachedDef) &&
                    fieldRef.TryGetTarget(target: out var cachedField) &&
                    SameStaticGeometry(left: cachedDef, right: definition)) {
                    field = cachedField;
                    return true;
                }
            }
        }
        field = null;
        return false;
    }

    private static void CacheStaticField(WorldDefinition definition, WorldColliderSet set) {
        set.m_sharedGeometry = true;
        if (ReferenceEquals(objA: set.m_static, objB: set.m_holdable)) { set.m_sharedHoldable = true; }
        lock (StaticCacheLock) {
            var emptySlot = -1;

            for (var index = 0; (index < StaticCache.Length); index++) {
                var (defRef, fieldRef) = StaticCache[index];

                if ((defRef is null) || (fieldRef is null) ||
                    !defRef.TryGetTarget(target: out var cachedDef) ||
                    !fieldRef.TryGetTarget(target: out _)) {
                    if (emptySlot < 0) {
                        emptySlot = index;
                    }
                    continue;
                }
                if (SameStaticGeometry(left: cachedDef, right: definition)) {
                    StaticCache[index] = (new WeakReference<WorldDefinition>(definition), new WeakReference<FixedStaticContactField>(set.m_static));
                    return;
                }
            }

            var targetSlot = ((emptySlot >= 0) ? emptySlot : (StaticCacheNext++ & 3));

            StaticCache[targetSlot] = (new WeakReference<WorldDefinition>(definition), new WeakReference<FixedStaticContactField>(set.m_static));
        }
    }

    private static bool SameStaticGeometry(WorldDefinition left, WorldDefinition right) {
        if (!Equals(objA: left.Collision, objB: right.Collision) ||
            ((left.Generation?.WorldSeed ?? 0UL) != (right.Generation?.WorldSeed ?? 0UL)) ||
            !SameStaticScreens(left: left.Screens, right: right.Screens, leftRaw: left.ScreensRaw, rightRaw: right.ScreensRaw)) {
            return false;
        }
        // Geometry reads the rows. Comparing a cache candidate must not introduce a
        // dependency on placement authoring policy that a cold build never reads.
        if (ReferenceEquals(objA: left.PlacementRowsRaw, objB: right.PlacementRowsRaw) &&
            ReferenceEquals(objA: left.CreationsRaw, objB: right.CreationsRaw)) {
            return true;
        }

        var leftPlacements = left.Placements;
        var rightPlacements = right.Placements;

        if (leftPlacements.Count != rightPlacements.Count) {
            return false;
        }

        var sameCreations = ReferenceEquals(objA: left.CreationsRaw, objB: right.CreationsRaw);

        try {
            for (var index = 0; (index < leftPlacements.Count); index++) {
                var lp = leftPlacements[index];
                var rp = rightPlacements[index];

                if (!ReferenceEquals(objA: lp, objB: rp)) {
                    if (!WorldStateDocumentValues.SameBindingSource(left: lp, right: rp) ||
                        !Equals(objA: lp.Holding, objB: rp.Holding) ||
                        !string.Equals(a: lp.Id, b: rp.Id, comparisonType: StringComparison.Ordinal) ||
                        !string.Equals(a: lp.PrototypeId, b: rp.PrototypeId, comparisonType: StringComparison.Ordinal) ||
                        !string.Equals(a: lp.Parent, b: rp.Parent, comparisonType: StringComparison.Ordinal) ||
                        !Equals(objA: lp.Solid, objB: rp.Solid) ||
                        !Equals(objA: lp.Grip, objB: rp.Grip) ||
                        ((lp.Attach is null) != (rp.Attach is null)) ||
                        ((lp.Deal is null) != (rp.Deal is null)) ||
                        ((lp.Scatter is null) != (rp.Scatter is null)) ||
                        !Equals(objA: lp.Turn, objB: rp.Turn) ||
                        !Equals(objA: lp.Surface, objB: rp.Surface) ||
                        !Equals(objA: lp.Mirror, objB: rp.Mirror) ||
                        !Equals(objA: lp.Distribution, objB: rp.Distribution) ||
                        (lp.YawDegrees != rp.YawDegrees) ||
                        (lp.PitchDegrees != rp.PitchDegrees) ||
                        (lp.RollDegrees != rp.RollDegrees) ||
                        (lp.DealSlot != rp.DealSlot) ||
                        !((ReferenceEquals(objA: lp.Position, objB: rp.Position) && ReferenceEquals(objA: lp.Scale, objB: rp.Scale)) ||
                            (WorldDefinitionRows.ResolvedFrame(definition: left, placement: lp) == WorldDefinitionRows.ResolvedFrame(definition: right, placement: rp)))) {
                        return false;
                    }
                }
                if (!sameCreations && (lp.Solid is not null) && (lp.Deal is null) && (lp.Scatter is null)) {
                    var lc = WorldDefinitionRows.FindCreation(creations: left.Creations, id: lp.ShownPrototypeId);
                    var rc = WorldDefinitionRows.FindCreation(creations: right.Creations, id: rp.ShownPrototypeId);

                    if (!SameStaticCreation(left: lc, right: rc)) {
                        return false;
                    }
                }
            }
        } catch (InvalidOperationException) {
            return false;
        }
        return true;
    }

    private static bool SameStaticScreens(IReadOnlyList<WorldScreen> left, IReadOnlyList<WorldScreen> right, object? leftRaw, object? rightRaw) {
        if (ReferenceEquals(objA: leftRaw, objB: rightRaw)) {
            return true;
        }
        if (left.Count != right.Count) {
            return false;
        }
        try {
            for (var index = 0; (index < left.Count); index++) {
                var ls = left[index];
                var rs = right[index];

                if (ReferenceEquals(objA: ls, objB: rs)) { continue; }
                if ((ls.Solid is null) && (rs.Solid is null)) { continue; }
                if ((ls.Solid is null) || (rs.Solid is null)) { return false; }
                if (!WorldStateDocumentValues.SameBindingSource(left: ls, right: rs) ||
                    !Equals(objA: ls.Solid, objB: rs.Solid) ||
                    !string.Equals(a: ls.Parent, b: rs.Parent, comparisonType: StringComparison.Ordinal) ||
                    (ls.Index != rs.Index) ||
                    (ls.HalfWidth != rs.HalfWidth) ||
                    (ls.HalfHeight != rs.HalfHeight) ||
                    (ls.HalfDepth != rs.HalfDepth) ||
                    (ls.Round != rs.Round) ||
                    !(ReferenceEquals(objA: ls.Origin, objB: rs.Origin) || (ls.Origin.Value == rs.Origin.Value)) ||
                    !(ReferenceEquals(objA: ls.Right, objB: rs.Right) || (ls.Right.Value == rs.Right.Value)) ||
                    !(ReferenceEquals(objA: ls.Up, objB: rs.Up) || (ls.Up.Value == rs.Up.Value))) {
                    return false;
                }
            }
        } catch (InvalidOperationException) {
            return false;
        }
        return true;
    }

    private static bool SameStaticCreation(WorldPrototype? left, WorldPrototype? right) {
        if (ReferenceEquals(objA: left, objB: right)) {
            return true;
        }
        if ((left is null) || (right is null) ||
            !WorldStateDocumentValues.SameBindingSource(left: left, right: right) ||
            !Equals(objA: left.Id, objB: right.Id) ||
            !ReferenceEquals(objA: left.Document.Noise, objB: right.Document.Noise) ||
            !Equals(objA: left.Document.Contact, objB: right.Document.Contact) ||
            !string.Equals(a: left.Document.SizeBy, b: right.Document.SizeBy, comparisonType: StringComparison.Ordinal) ||
            !ReferenceEquals(objA: left.Document.SizeAbout, objB: right.Document.SizeAbout)) {
            return false;
        }
        return SameStaticShapes(left: left.Document.Shapes, right: right.Document.Shapes);
    }

    private static bool SameStaticShapes(IReadOnlyList<Authoring.ShapeDocument>? left, IReadOnlyList<Authoring.ShapeDocument>? right) {
        if (ReferenceEquals(objA: left, objB: right)) {
            return true;
        }
        if ((left is null) || (right is null) || (left.Count != right.Count)) {
            return false;
        }
        for (var index = 0; (index < left.Count); index++) {
            var ls = left[index];
            var rs = right[index];

            if (ReferenceEquals(objA: ls, objB: rs)) { continue; }
            if (!WorldStateDocumentValues.SameBindingSource(left: ls, right: rs) ||
                !ReferenceEquals(objA: ls.Domain, objB: rs.Domain) ||
                !(ReferenceEquals(objA: ls.Position, objB: rs.Position) || (ls.Position.Value == rs.Position.Value)) ||
                !(ReferenceEquals(objA: ls.Rotation, objB: rs.Rotation) || (ls.Rotation.Value == rs.Rotation.Value)) ||
                !(ReferenceEquals(objA: ls.Scale, objB: rs.Scale) || (ls.Scale.Value == rs.Scale.Value)) ||
                (ls.SmoothRadius != rs.SmoothRadius)) {
                return false;
            }
        }
        return true;
    }
    private readonly record struct ResponseRange(int First, int Holdable, int Moving, int Count, int Space = -1);
    private Dictionary<int, ResponseRange> m_responseRanges = [];
    private IReadOnlyList<WorldPlacement>? m_rows;
    /// <summary>Gets a counter that advances whenever <see cref="RefreshAttached"/> finds an attached solid row at a
    /// different resolved pose than the snapshot it replaces — never on a call that leaves every collider unchanged.
    /// A sleeping body compares this against the value it last observed to decide whether a moving carrier woke it.</summary>
    public ulong AttachedRevision { get; private set; }

    /// <summary>Gets how far past a body's collider surface a collider of this set still acts on the body, in metres:
    /// the tuning's <see cref="FixedWorldCollision.ContactReach"/>, the reach of a carrier's support
    /// (<see cref="TryRideDisplacement"/>).</summary>
    internal FixedQ4816 ContactReach { get; }

    /// <summary>Gets the number of solid boxes in the set.</summary>
    public int BoxCount { get; private init; }
    /// <summary>Gets the number of solid circular cylinders in the set.</summary>
    public int CylinderCount { get; private init; }
    /// <summary>Gets the number of placement-derived boxes in the set.</summary>
    public int PlacementBoxCount { get; private init; }
    /// <summary>Gets the number of placement-derived circular cylinders in the set.</summary>
    public int PlacementCylinderCount { get; private init; }
    /// <summary>Gets the number of placement-derived half-spaces in the set.</summary>
    public int PlacementPlaneCount { get; private init; }
    /// <summary>Gets the number of placement-derived spheres in the set.</summary>
    public int PlacementSphereCount { get; private init; }
    /// <summary>Gets the number of solid half-spaces in the set.</summary>
    public int PlaneCount { get; private init; }
    /// <summary>Gets the total collider count.</summary>
    public int SolidCount => ((((SphereCount + BoxCount) + CylinderCount) + PlaneCount) + FieldCount);
    /// <summary>Gets the number of field colliders in the set: one per stamped copy of a creation that collides as its composed field (<see cref="CreationStampEmitter.CollidesAsField"/>).</summary>
    public int FieldCount { get; private init; }
    /// <summary>Gets the number of solid spheres in the set.</summary>
    public int SphereCount { get; private init; }

    /// <summary>Measures the analytic collider vocabulary without materializing the collider array.</summary>
    /// <param name="definition">The live world definition.</param>
    /// <returns>The screen and placement contribution.</returns>
    internal static WorldContactCensus Measure(WorldDefinition definition) {
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        var spheres = 0L;
        var boxes = 0L;
        var planes = 0L;
        var placementSpheres = 0L;
        var placementBoxes = 0L;
        var placementCylinders = 0L;
        var placementPlanes = 0L;
        var placementFields = 0L;
        var unsupported = 0L;

        foreach (var screen in definition.Screens) {
            if (screen.Solid is not null) {
                boxes++;
            }
        }

        foreach (var placement in definition.Placements) {
            if (
                (placement.Scatter is not null) ||
                (placement.Solid is null) ||
                (WorldDefinitionRows.FindCreation(
                creations: definition.Creations,
                id: placement.ShownPrototypeId
            ) is not { } creation)
            ) {
                continue;
            }

            var copies = WorldPlacementStamp.Resolve(definition, placement, worldSeed: worldSeed).Count;

            // A creation that collides as its composed field compiles one field collider per copy that keeps a contact shape.
            if (CreationStampEmitter.CollidesAsField(document: creation.EngineDocument)) {
                if (CreationStampEmitter.EmitsContact(document: creation.EngineDocument)) {
                    placementFields = BinaryIntegerFunctions.AddSaturating(left: placementFields, right: copies);
                }

                continue;
            }

            foreach (var shape in (creation.Document.Shapes ?? [])) {
                if (!CreationStampEmitter.EmitsContact(shape: shape)) {
                    continue;
                }

                // A shape carrying domain ops compiles one collider PER EXPANDED COPY, exactly as Build emits them —
                // counting the authored shape once would under-report the census the placement budget is read against.
                var shapeCopies = (ShapeDomainOps.TryExpand(
                    domain: shape.Domain,
                    subject: shape.Position,
                    frames: out var frames,
                    refusal: out _
                )
                    ? CreationStampLattice.MultiplySaturated(
                        ceiling: long.MaxValue,
                        left: copies,
                        right: frames.Length
                    )
                    : copies
                );

                if (shape.Type == SdfSolidPrimitive.Plane) {
                    placementPlanes = BinaryIntegerFunctions.AddSaturating(
                        left: placementPlanes,
                        right: shapeCopies
                    );
                } else if (
                    (shape.Type == SdfSolidPrimitive.Sphere) &&
                    CreationStampEmitter.IsIsotropicallyScaled(shape: shape)
                ) {
                    placementSpheres = BinaryIntegerFunctions.AddSaturating(
                        left: placementSpheres,
                        right: shapeCopies
                    );
                } else if ((shape.Type == SdfSolidPrimitive.Cylinder) &&
                    (MathF.Abs(x: shape.Scale.X) == MathF.Abs(x: shape.Scale.Z))) {
                    placementCylinders = BinaryIntegerFunctions.AddSaturating(left: placementCylinders, right: shapeCopies);
                } else {
                    placementBoxes = BinaryIntegerFunctions.AddSaturating(
                        left: placementBoxes,
                        right: shapeCopies
                    );
                }
            }
        }

        spheres = BinaryIntegerFunctions.AddSaturating(
            left: spheres,
            right: placementSpheres
        );
        boxes = BinaryIntegerFunctions.AddSaturating(
            left: boxes,
            right: placementBoxes
        );
        planes = BinaryIntegerFunctions.AddSaturating(
            left: planes,
            right: placementPlanes
        );

        return new WorldContactCensus(
            BoxCount: boxes,
            CylinderCount: placementCylinders,
            PlacementBoxCount: placementBoxes,
            PlacementCylinderCount: placementCylinders,
            PlacementPlaneCount: placementPlanes,
            PlacementSphereCount: placementSpheres,
            PlaneCount: planes,
            SphereCount: spheres,
            UnsupportedPlacementCount: unsupported
        ) { PlacementFieldCount = placementFields };
    }

    private static void FoldCollider(in FixedStaticCollider collider, ref ProbeHash hash) {
        hash.Add(value: ((byte)collider.Kind));
        collider.Center.AppendHash(hash: ref hash);
        collider.Extent.AppendHash(hash: ref hash);
        hash.Add(value: collider.Radius.Value);
        hash.Add(value: collider.Chamfer.Value);
        hash.Add(value: collider.Exponent.Value);
        hash.Add(value: collider.Elongation.Value);
        collider.Rotation.AppendHash(hash: ref hash);
    }

    // Boxes retain their authored rounding (sharp without one), and circular cylinders, capsules and ellipsoids their
    // surface; other finite primitives retain a bound.
    private static readonly FixedQ4816 SqrtTwo = FixedQ4816.Sqrt(value: FixedQ4816.FromInteger(value: 2));
    private static readonly FixedQ4816 BevelFactor = (FixedQ4816.FromInteger(value: 2) - SqrtTwo);
    private static readonly FixedQ4816 EllipsoidColliderExponent = FixedQ4816.FromDouble(value: SdfProgramBuilder.MinSuperellipsoidExponent);

    // The one collider a solid row compiles for a creation's primitive copy, static and attached rows alike: a plane a
    internal static FixedStaticCollider CompilePrimitiveCollider(in FixedCreationStampPrimitiveCopy copy, FixedQ4816 margin) =>
        CopyCollider(copy: in copy, margin: margin);

    // One primitive copy's analytic collider — the world-axis bounds only carry an outer envelope, never this shape. A
    // half-space, an exponent-2 ellipsoid-family shape scaled alike on every axis a sphere, anything else its finite
    // collider; each grown by the margin.
    private static FixedStaticCollider CopyCollider(in FixedCreationStampPrimitiveCopy copy, FixedQ4816 margin) {
        if (ShapePointOps.DeformsContact(shape: copy.Shape) && (copy.Shape.Type != SdfSolidPrimitive.Plane)) {
            return FixedStaticCollider.Box(center: copy.Center, halfExtents: (copy.LocalHalfExtents + new FixedVector3(X: margin, Y: margin, Z: margin)), rotation: copy.Rotation);
        }
        if (copy.Shape.Type == SdfSolidPrimitive.Plane) {
            var normal = copy.PlaneNormal;

            return FixedStaticCollider.HalfSpace(point: (copy.Center + (normal * margin)), normal: normal);
        }
        if (IsSphereCopy(copy: copy)) {
            var sphereBounds = SdfSolidGeometry.GetLocalBounds(type: copy.Shape.Type);

            return FixedStaticCollider.Sphere(center: copy.Center, radius: ((FixedQ4816.FromDouble(value: sphereBounds.HalfExtents.X) * copy.UniformScale) + margin));
        }

        return PlacementFinite(copy: copy, margin: margin);
    }
    // An exponent-2 member of the ellipsoid family scaled alike on every axis: its field is a sphere's distance.
    private static bool IsSphereCopy(in FixedCreationStampPrimitiveCopy copy) =>
        ((copy.UniformScale > FixedQ4816.Zero) && (EllipsoidExponent(copy: in copy) == SdfProgramBuilder.MinSuperellipsoidExponent));
    // The exponent a Sphere, Ellipsoid or Superellipsoid emits with (a sphere and an ellipsoid emit the exponent-2 shape),
    // or null for any other primitive.
    private static float? EllipsoidExponent(in FixedCreationStampPrimitiveCopy copy) => copy.Shape.Type switch {
        SdfSolidPrimitive.Sphere or SdfSolidPrimitive.Ellipsoid => SdfProgramBuilder.MinSuperellipsoidExponent,
        SdfSolidPrimitive.Superellipsoid => ShapeDocument.EffectiveExponent(exponent: copy.Shape.Exponent),
        _ => null,
    };
    // Whether a copy's contact field is its spheroid's true distance: the one predicate that chooses the revolved ellipse
    // the field emits (SdfSolidGeometry.IsSpheroid), so the copy's exact collider (ExactCollider) and its reach (CopyReach)
    // follow the field. A deformed copy collides as its composed field.
    private static bool IsSpheroidCopy(in FixedCreationStampPrimitiveCopy copy) =>
        ((EllipsoidExponent(copy: in copy) is { } exponent) && !ShapePointOps.DeformsContact(shape: copy.Shape) &&
        SdfSolidGeometry.IsSpheroid(exponent: exponent, scale: copy.Shape.Scale, type: copy.Shape.Type));
    // A compiled collider with the authored source the diagnostics name it by.
    private static WorldDiagnosticCollider DiagnosticOf(in FixedStaticCollider collider, in FixedCreationStampPrimitiveCopy copy, WorldPlacement placement, WorldPrototype creation) =>
        new(collider, placement.Id.ToString(), creation.Id.ToString(),
            (copy.Shape.Name?.ToString() ?? copy.Shape.Id.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)),
            $"{copy.Shape.Type}/{copy.Shape.Blend}", placement.Solid!.Margin, !creation.EngineDocument.IsGlassShape(shape: copy.Shape));
    private static FixedStaticCollider PlacementFinite(in FixedCreationStampPrimitiveCopy copy, FixedQ4816 margin) {
        if (copy.Shape.Type == SdfSolidPrimitive.Box) {
            var stampScale = copy.StampScale;
            // The drawn box insets its rounding by at most its smallest half-extent (SdfSolidGeometry's Box arms).
            var smallest = FixedQ4816.Min(x: copy.LocalHalfExtents.X, y: FixedQ4816.Min(x: copy.LocalHalfExtents.Y, y: copy.LocalHalfExtents.Z));
            var radius = FixedQ4816.Min(x: (FixedQ4816.FromDouble(value: (copy.Shape.Rounding ?? 0f)) * stampScale), y: smallest);
            var chamfer = (FixedQ4816.FromDouble(value: (copy.Shape.Chamfer ?? 0f)) * stampScale);
            var inner = FixedVector3.Max(left: FixedVector3.Zero, right: (copy.LocalHalfExtents - new FixedVector3(X: radius, Y: radius, Z: radius)));

            if (chamfer > FixedQ4816.Zero) {
                // Match SdfProgramBuilder.ChamferedRectangle's erosion, including the cap/profile corner.
                var insetChamfer = FixedQ4816.Max(x: FixedQ4816.Zero, y: (chamfer - (radius * BevelFactor)));

                return FixedStaticCollider.ChamferedBox(copy.Center, copy.Rotation, inner, insetChamfer, (radius + margin));
            }
            return FixedStaticCollider.RoundedBox(copy.Center, copy.Rotation, inner, (radius + margin));
        }
        if (copy.Shape.Type == SdfSolidPrimitive.Capsule) {
            // A capsule is its segment, which runs 0.5·scale.y from the shape's position along its own Y (SdfSolidGeometry's
            // unit law), swept by the ellipsoid of its radii (SdfSolidGeometry.CapsuleRadii); the copy's centre is its box's
            // (SdfSolidGeometry.LocalBox), the segment's midpoint. Scaled alike in X and Z the ellipsoid is a ball and the
            // capsule a rounded box whose inner box is the segment; otherwise it is the elongated ellipsoid the field draws,
            // whose distance contact measures outside it, inside the field's margined gauge.
            var radii = (FixedVector3.FromVector3(value: SdfSolidGeometry.CapsuleRadii(scale: copy.Shape.Scale)) * copy.StampScale);
            var halfSegment = (FixedQ4816.FromDouble(value: SdfSolidGeometry.CapsuleHalfSegment(scaleY: copy.Shape.Scale.Y)) * copy.StampScale);

            if (radii.X == radii.Z) {
                return FixedStaticCollider.RoundedBox(copy.Center, copy.Rotation,
                    new FixedVector3(X: FixedQ4816.Zero, Y: halfSegment, Z: FixedQ4816.Zero), (radii.X + margin));
            }
            return FixedStaticCollider.Superellipsoid(center: copy.Center, elongation: halfSegment, exponent: EllipsoidColliderExponent,
                radii: radii, rotation: copy.Rotation) with { Radius = margin };
        }
        if (EllipsoidExponent(copy: in copy) is { } exponent) {
            // Its radii swept by the margin. At exponent two the collider measures the ellipsoid's true distance, which is
            // a spheroid's field (IsSpheroidCopy) and a triaxial ellipsoid's surface, whose gauge field dilates farther
            // along its long axes under a margin; a higher exponent's distance is its gauge.
            return FixedStaticCollider.Superellipsoid(copy.Center, copy.Rotation, copy.LocalHalfExtents, FixedQ4816.FromDouble(value: exponent)) with { Radius = margin };
        }
        if ((copy.Shape.Type == SdfSolidPrimitive.Cylinder) && (copy.LocalHalfExtents.X == copy.LocalHalfExtents.Z)) {
            // The drawn cylinder exactly (SdfSolidGeometry's Cylinder arms): a chamfer cuts both rims of the outer
            // cylinder (the revolved chamfered rectangle, which draws no rounding), and a rounding insets the core by
            // its radius and offsets it back out; both are clamped to the lesser of radius and half-height, as the
            // builder clamps them. The margin dilates either by a sphere.
            var radius = copy.LocalHalfExtents.X;
            var halfHeight = copy.LocalHalfExtents.Y;
            var ceiling = FixedQ4816.Min(x: radius, y: halfHeight);
            var chamfer = FixedQ4816.Min(x: (FixedQ4816.FromDouble(value: (copy.Shape.Chamfer ?? 0f)) * copy.StampScale), y: ceiling);

            if (chamfer > FixedQ4816.Zero) {
                return FixedStaticCollider.Cylinder(center: copy.Center, chamfer: chamfer, halfHeight: halfHeight, offset: margin, radius: radius,
                    rotation: copy.Rotation);
            }
            var rounding = FixedQ4816.Clamp(value: (FixedQ4816.FromDouble(value: (copy.Shape.Rounding ?? 0f)) * copy.StampScale),
                minimum: FixedQ4816.Zero, maximum: ceiling);

            return FixedStaticCollider.Cylinder(center: copy.Center, halfHeight: (halfHeight - rounding), offset: (rounding + margin),
                radius: (radius - rounding), rotation: copy.Rotation);
        }
        return FixedStaticCollider.Box(
            center: copy.Center,
            halfExtents: (copy.LocalHalfExtents + new FixedVector3(
                X: margin,
                Y: margin,
                Z: margin
            )),
            rotation: copy.Rotation
        );
    }
    // A solid screen's slab as drawn (WorldScreenStamper.Emit, and the field provider's WorldSolidField twin): a box of
    // its half-width, half-height and half-depth along Right, Up and their cross product, centred one half-depth behind
    // the front face's Origin, its edges rounded by Round, the whole dilated by the margin. A frame whose axes all lie on
    // world axes keeps the axis-aligned box exactly; any other turns the box (FixedQuaternion.FromBasis). The authored
    // Right and Up are the box's axes only because the validator refuses a skewed frame (WorldDefinitionValidator's
    // screen basis rule), so this frame and the orthonormal one the client stamps are the same.
    private static FixedStaticCollider ScreenCollider(WorldScreen screen, FixedQ4816 margin) {
        var right = FixedVector3.FromVector3(value: screen.Right).Normalize();
        var up = FixedVector3.FromVector3(value: screen.Up).Normalize();
        var normal = FixedVector3.Cross(left: right, right: up).Normalize();
        var halfDepth = FixedQ4816.FromDouble(value: screen.HalfDepth);
        var half = new FixedVector3(X: FixedQ4816.FromDouble(value: screen.HalfWidth), Y: FixedQ4816.FromDouble(value: screen.HalfHeight), Z: halfDepth);
        var center = (FixedVector3.FromVector3(value: screen.Origin) - (normal * halfDepth));
        var round = FixedQ4816.Clamp(value: FixedQ4816.FromDouble(value: screen.Round), minimum: FixedQ4816.Zero,
            maximum: FixedQ4816.Min(x: half.X, y: FixedQ4816.Min(x: half.Y, y: half.Z)));
        // A sphere offset rounds the edges; an eroding margin past the rounding leaves a sharp box of the eroded extent.
        var offset = FixedQ4816.Max(x: FixedQ4816.Zero, y: (round + margin));
        var core = (half + new FixedVector3(X: (margin - offset), Y: (margin - offset), Z: (margin - offset)));

        if (FixedStaticCollider.IsWorldAxis(axis: right) && FixedStaticCollider.IsWorldAxis(axis: up)) {
            var extent = FixedAabb.OrientedHalfExtent(axisX: right, axisY: up, axisZ: normal, halfExtent: core);

            return ((offset == FixedQ4816.Zero)
                ? FixedStaticCollider.AxisAlignedBox(center: center, halfExtents: extent)
                : FixedStaticCollider.RoundedBox(center: center, innerHalfExtents: extent, radius: offset, rotation: FixedQuaternion.Identity));
        }

        var rotation = FixedQuaternion.FromBasis(right: right, up: up);

        return ((offset == FixedQ4816.Zero)
            ? FixedStaticCollider.Box(center: center, halfExtents: core, rotation: rotation)
            : FixedStaticCollider.RoundedBox(center: center, innerHalfExtents: core, radius: offset, rotation: rotation));
    }

    /// <summary>Builds the analytic contact field from a definition.</summary>
    /// <param name="definition">The world definition supplying the collision tuning and solid rows.</param>
    /// <param name="previous">A set built from an earlier definition, whose colliders for each row that stands as it
    /// was (the same row, showing the same creation at the same resolved frame) are taken rather than compiled again, or
    /// <see langword="null"/> to compile every row.</param>
    /// <returns>The analytic field.</returns>
    /// <param name="movingOnly">Builds only moving roots as composed fields for the global field provider.</param>
    /// <param name="previousDefinition">The document the previous set was compiled or carried over against.</param>
    public static WorldColliderSet Build(WorldDefinition definition, WorldColliderSet? previous = null, bool movingOnly = false, WorldDefinition? previousDefinition = null) =>
        CompileParts(definition, previous, previousDefinition, movingOnly ? Parts.Moving : Parts.All);

    // Navigation borrows the static field only. It never refreshes a moving body or
    // samples scatter, so it needs no attached rows, moving broad phase or sweep buffers.
    internal static WorldColliderSet BuildStatic(WorldDefinition definition, WorldColliderSet? previous, WorldDefinition? previousDefinition) =>
        CompileParts(definition, previous, previousDefinition, Parts.Static);

    private enum Parts { All, Static, Moving }

    // Compiled placements already own their arrays. Collect the runs in placement order
    // and flatten once into the posed field, without growing a second large collider list.
    private sealed class ColliderRuns {
        private readonly List<FixedStaticCollider[]> m_runs = [];
        public int Count { get; private set; }

        public void AddRange(FixedStaticCollider[] collection) {
            if (collection.Length == 0) { return; }
            m_runs.Add(collection);
            Count = checked(Count + collection.Length);
        }

        public FixedStaticCollider[] ToArray() {
            if (Count == 0) { return []; }
            var result = new FixedStaticCollider[Count];
            var at = 0;
            foreach (var run in m_runs) {
                run.AsSpan().CopyTo(result.AsSpan(at));
                at += run.Length;
            }
            return result;
        }
    }

    private static WorldColliderSet CompileParts(WorldDefinition definition, WorldColliderSet? previous, WorldDefinition? previousDefinition, Parts parts) {
        var movingOnly = parts == Parts.Moving;
        var collision = definition.Collision;
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);

        var tuning = FixedWorldCollision.Compile(collision: collision);
        var colliders = new ColliderRuns();
        var identities = new List<int>();
        var diagnosticColliders = new List<WorldDiagnosticCollider>();
        var holdableColliders = new ColliderRuns();
        var holdableGrantedByOverride = new List<bool>();
        var worldDefaultGrip = definition.Collision.DefaultHold;
        var attachedRows = new List<MovingSolidRow>();
        var spaces = WorldPlacementFrameCompilation.MovingSpaces(definition: definition);
        var ranges = new List<SpaceRange>();
        var frames = definition.PlacementFrames;
        var responsesByRow = new Dictionary<int, ResponseRange>();
        var placementsCompiled = new Dictionary<WorldPlacement, PlacementColliders>(comparer: ReferenceEqualityComparer.Instance);
        var boxes = 0;
        var placementSpheres = 0;
        var placementBoxes = 0;
        var placementCylinders = 0;
        var placementPlanes = 0;
        var fields = 0;
        var holdingMove = ((previousDefinition is not null) && !definition.HoldingsFrom(previous: previousDefinition).IsEmpty);

        foreach (var screen in definition.Screens) {
            if (movingOnly || (screen.Solid is not { } solid)) {
                continue;
            }

            var rowMargin = FixedQ4816.FromDouble(value: solid.Margin);

            var screenCollider = ScreenCollider(margin: rowMargin, screen: screen);

            var diagnostic = new WorldDiagnosticCollider(screenCollider, $"screen:{screen.Index}", "screen", "slab", "box", solid.Margin);

            if (screen.Parent is { } parent) {
                ranges.Add(item: new(null, parent, [screenCollider], [diagnostic], colliders.Count, (worldDefaultGrip ? holdableColliders.Count : -1)));
            }
            colliders.AddRange([screenCollider]);
            identities.Add(item: StaticIdentity(ordinal: 0, row: screen.Index, screen: true));
            diagnosticColliders.Add(item: diagnostic);
            // A screen carries no grip facet — its collider always follows the world default, never an override.
            if (worldDefaultGrip) {
                holdableColliders.AddRange([screenCollider]);
                holdableGrantedByOverride.Add(item: false);
            }
            boxes++;
        }

        for (var row = 0; (row < definition.Placements.Count); row++) {
            var placement = definition.Placements[row];
            // A dealt template or scatter placement materializes no static colliders at boot; scatter cells stream through
            // m_scatter.
            if (
                (placement.Solid is null) ||
                (placement.Deal is not null) ||
                (placement.Scatter is not null) ||
                (WorldDefinitionRows.FindCreation(
                creations: definition.Creations,
                id: placement.ShownPrototypeId
            ) is not { } creation)
            ) {
                continue;
            }

            // An ATTACHED solid row's authored Position/YawDegrees are inert (see WorldPlacement's own doc) — its
            // geometry rides a live body instead — and a sized or turning row's moves with state, so each is recomputed
            // every tick by RefreshAttached rather than compiled here once. Collected separately; never folded into the
            // static m_colliders array.
            if (WorldPlacementStamp.CollidesLive(creation: creation, placement: placement)) {
                if (parts == Parts.Static) { continue; }
                var firstMoving = attachedRows.Count;
                if (placement.Attach is not null) {
                    attachedRows.Add(item: new MovingSolidRow(placement, creation, default, FixedQuaternion.Identity, null) { FrameScale = FixedQ4816.FromDouble(value: placement.Scale) });
                } else {
                    var movingStamp = WorldPlacementStamp.Resolve(definition, placement, worldSeed: worldSeed);

                    var owner = ((placement.Surface is null) ? spaces.GetValueOrDefault(key: placement.Id) : null);

                    foreach (var instance in movingStamp.Instances) {
                        attachedRows.Add(item: new MovingSolidRow(placement, creation, instance.Origin, movingStamp.FixedRotation, instance.ReflectionNormal) {
                            FrameScale = movingStamp.Frame.FixedScale,
                            Space = owner,
                            RestSpace = ((owner is null) ? default : frames[owner]),
                        });
                    }
                }
                if (placement.Respond is { Count: > 0 }) {
                    responsesByRow[row] = new(-1, -1, firstMoving, attachedRows.Count - firstMoving);
                }
                continue;
            }

            if (movingOnly) { continue; }
            var resolvedFrame = WorldDefinitionRows.ResolvedFrame(
                definition: definition,
                placement: placement
            );

            var stamp = WorldPlacementStamp.Resolve(definition, placement, worldSeed: worldSeed);

            var space = ((placement.Surface is null) ? spaces.GetValueOrDefault(key: placement.Id) : null);

            if (space is not null) {
                stamp = stamp.RelativeTo(parent: frames[space]);
                resolvedFrame = stamp.Frame;
            }
            var prior = (holdingMove ? previousDefinition!.Placements[row] : placement);
            var compiled = (Matching(compiled: previous?.m_placements.GetValueOrDefault(key: prior), creation: creation, defaultGrip: worldDefaultGrip, frame: resolvedFrame, stamp: stamp, worldSeed: worldSeed) ??
                (CompiledPlacements.TryGetValue(key: placement, value: out var shared)
                    ? Matching(compiled: shared, creation: creation, defaultGrip: worldDefaultGrip, frame: resolvedFrame, stamp: stamp, worldSeed: worldSeed)
                    : null));

            if (compiled is null) {
                WorldBootWork.Count(kind: WorldBootWork.ColliderPlacementsCompiled);
                compiled = CompilePlacement(
                    creation: creation,
                    defaultGrip: worldDefaultGrip,
                    frame: resolvedFrame,
                    placement: placement,
                    stamp: stamp,
                    worldSeed: worldSeed
                );

                if (placement.Respond is { Count: > 0 } responses) {
                    compiled = CompileShows(
                        creations: definition.Creations,
                        placement: placement,
                        responses: responses,
                        shown: compiled
                    );
                }
                CompiledPlacements.AddOrUpdate(key: placement, value: compiled);
            } else {
                WorldBootWork.Count(kind: WorldBootWork.ColliderPlacementsReused);
            }

            if (placement.Respond is { Count: > 0 }) {
                responsesByRow[row] = new(colliders.Count, compiled.Holdable ? holdableColliders.Count : -1, -1, compiled.Colliders.Length, space is null ? -1 : ranges.Count);
                placementsCompiled[placement] = compiled;
            }
            if (space is null) { placementsCompiled[placement] = compiled; } else { ranges.Add(item: new(placement, space, compiled.Colliders, compiled.Diagnostics, colliders.Count, (compiled.Holdable ? holdableColliders.Count : -1))); }
            colliders.AddRange(collection: compiled.Colliders);
            for (var ordinal = 0; (ordinal < compiled.Colliders.Length); ordinal++) { identities.Add(item: StaticIdentity(ordinal: ordinal, row: row, screen: false)); }
            diagnosticColliders.AddRange(collection: compiled.Diagnostics);
            if (compiled.Holdable) {
                holdableColliders.AddRange(collection: compiled.Colliders);
                for (var index = 0; (index < compiled.Colliders.Length); index++) {
                    holdableGrantedByOverride.Add(item: compiled.HoldableIsOverride);
                }
            }
            boxes += compiled.Boxes;
            placementSpheres += compiled.Spheres;
            placementBoxes += compiled.Boxes;
            placementCylinders += compiled.Cylinders;
            placementPlanes += compiled.Planes;
            fields += compiled.Fields;
        }

        var posedColliders = colliders.ToArray();
        var posedHoldable = holdableColliders.Count == colliders.Count ? posedColliders : holdableColliders.ToArray();
        var posedDiagnostics = diagnosticColliders.ToArray();

        foreach (var range in ranges) { range.Place(frames[range.Root], posedColliders, posedDiagnostics, posedHoldable); }
        var reuseStatic = (((previous is not null) &&
            previous.m_static.Set.SequenceEquals(other: posedColliders))
                ? previous.m_static
                : null);

        var set = new WorldColliderSet(
            holdableColliders: posedHoldable,
            holdableGrantedByOverride: holdableGrantedByOverride.ToArray(),
            colliders: posedColliders,
            identities: identities.ToArray(),
            tuning: tuning,
            attachedRows: attachedRows, passes: PassGates(definition: definition, rows: attachedRows), movingOnly: movingOnly, defaultGrip: worldDefaultGrip,
            previousStatic: reuseStatic,
            previousHoldable: previous?.m_holdable
        ) {
            BoxCount = boxes,
            CylinderCount = placementCylinders,
            DiagnosticColliders = posedDiagnostics,
            FieldCount = fields,
            PlacementBoxCount = placementBoxes,
            PlacementCylinderCount = placementCylinders,
            PlacementPlaneCount = placementPlanes,
            PlacementSphereCount = placementSpheres,
            PlaneCount = placementPlanes,
            SphereCount = placementSpheres,
            m_placements = placementsCompiled,
            m_responseRanges = responsesByRow,
            m_rows = movingOnly ? null : definition.Placements,
            m_spaceRanges = ranges,
            m_spaceTable = frames,
        };

        if (previous is not null) {
            if (ReferenceEquals(set.m_static, previous.m_static)) {
                previous.m_sharedGeometry = set.m_sharedGeometry = true;
            }
            if (ReferenceEquals(set.m_holdable, previous.m_holdable)) {
                previous.m_sharedHoldable = set.m_sharedHoldable = true;
            }
        }

        if (parts != Parts.Static) { set.m_scatter = WorldScatterContact.Of(defaultGrip: worldDefaultGrip, definition: definition, materialBase: attachedRows.Count); }
        if (!movingOnly) {
            CacheStaticField(definition: definition, set: set);
        }

        return set;
    }

    // One static solid row's colliders, compiled from the creation it shows at its resolved frame, with the inputs they
    // were compiled from. A responding row also holds the colliders of every creation it can show, compiled with it at
    // the same frame (Shows, keyed by creation and holding this entry too), so a response change compiles nothing.
    private sealed record PlacementColliders(WorldPrototype Creation, CompiledPlacementFrame Frame, ulong WorldSeed, bool DefaultGrip,
        CompiledPlacementStamp Stamp,
        FixedStaticCollider[] Colliders, WorldDiagnosticCollider[] Diagnostics, bool Holdable, bool HoldableIsOverride, int Spheres,
        int Boxes, int Cylinders, int Planes, IReadOnlyDictionary<WorldPrototype, PlacementColliders>? Shows = null, int Fields = 0);

    // Compiles a responding row's colliders for its authored creation and every response entry's, beside the one it
    // shows, and returns the shown entry holding them all.
    private static PlacementColliders CompileShows(IReadOnlyList<WorldPrototype> creations, WorldPlacement placement, IReadOnlyList<WorldPlacementResponse> responses, PlacementColliders shown) {
        var shows = new Dictionary<WorldPrototype, PlacementColliders>(comparer: ReferenceEqualityComparer.Instance);

        for (var index = -1; (index < responses.Count); index++) {
            var id = ((index < 0) ? placement.PrototypeId : responses[index]?.PrototypeId);

            if (
                (id is null) ||
                (WorldDefinitionRows.FindCreation(creations: creations, id: id) is not { } creation) ||
                shows.ContainsKey(key: creation)
            ) {
                continue;
            }

            shows[creation] = (ReferenceEquals(objA: creation, objB: shown.Creation)
                ? shown
                : CompilePlacement(
                    creation: creation,
                    defaultGrip: shown.DefaultGrip,
                    frame: shown.Frame,
                    placement: placement,
                    stamp: shown.Stamp,
                    worldSeed: shown.WorldSeed
                )
            );
        }

        foreach (var creation in shows.Keys.ToArray()) {
            shows[creation] = (shows[creation] with { Shows = shows });
        }

        return (shows.TryGetValue(key: shown.Creation, value: out var entry)
            ? entry
            : (shown with { Shows = shows }));
    }

    // The static solid rows this set compiled, by row, so a set built from a later definition takes the rows that stand.
    private Dictionary<WorldPlacement, PlacementColliders> m_placements = new(comparer: ReferenceEqualityComparer.Instance);

    /// <summary>Takes a response change into this set in place when it moves no collider: each changed row now shows
    /// another creation, and when that creation compiles, at the row's frame, to exactly the colliders and grip the
    /// row had, the set keeps every collider and only names the new creation in its diagnostics.</summary>
    /// <param name="previous">The definition the set was last built or carried over.</param>
    /// <param name="definition">The definition the response change installed: the same rows, with the changed ones
    /// showing other creations.</param>
    /// <param name="rows">The indices of the rows whose shown creation the change moved.</param>
    /// <returns><see langword="true"/> when the set now stands for <paramref name="definition"/>; <see langword="false"/>
    /// when a changed row's colliders differ (or it is attached), so the set must be built again, and nothing was
    /// changed.</returns>
    internal bool TryCarryAcrossHolding(WorldDefinition previous, WorldDefinition definition, IReadOnlyList<int> rows) {
        List<(int Row, WorldPlacement Before, WorldPlacement After, PlacementColliders Compiled)>? carried = null;

        foreach (var row in rows) {
            var before = previous.Placements[row];
            var after = definition.Placements[row];

            // A dealt template and a row with no solid facet compile nothing here.
            if ((after.Solid is null) || (after.Deal is not null)) {
                continue;
            }
            if (
                !m_responseRanges.TryGetValue(row, out var range) || range.Space >= 0 ||
                !m_placements.TryGetValue(key: before, value: out var compiled) ||
                (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: after.ShownPrototypeId) is not { } creation) ||
                WorldPlacementStamp.CollidesLive(creation: creation, placement: after)
            ) {
                return false;
            }

            var next = (ReferenceEquals(objA: creation, objB: compiled.Creation)
                ? compiled
                : ((compiled.Shows?.GetValueOrDefault(key: creation)) ?? CompilePlacement(
                    creation: creation,
                    defaultGrip: compiled.DefaultGrip,
                    frame: compiled.Frame,
                    placement: after,
                    stamp: compiled.Stamp,
                    worldSeed: compiled.WorldSeed
                ))
            );

            if (
                (next.Holdable != compiled.Holdable) ||
                (next.HoldableIsOverride != compiled.HoldableIsOverride) ||
                !next.Colliders.AsSpan().SequenceEqual(other: compiled.Colliders)
            ) {
                return false;
            }

            (carried ??= []).Add(item: (row, before, after, next));
        }

        m_rows = definition.Placements;
        if (carried is null) {
            return true;
        }

        var diagnostics = (WorldDiagnosticCollider[])DiagnosticColliders;

        foreach (var (row, before, after, next) in carried) {
            var compiled = m_placements[before];

            _ = m_placements.Remove(key: before);
            m_placements[after] = next;

            if (compiled.Diagnostics.Length == 0) {
                continue;
            }

            next.Diagnostics.CopyTo(array: diagnostics, index: m_responseRanges[row].First);
        }

        return true;
    }
    // Preflight the entire change before writing the first row. A topology
    // change (new ordinal count, grip partition, space or live/static split)
    // needs the constructor. A same-layout change only replaces its slices.
    /// <summary>Refits a direct holding change into the live set, preserving published
    /// static fields. Returns false without changing the set if its layout must change.</summary>
    public bool TryRefit(WorldDefinition previous, WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(definition);
        if (m_rows is null || m_rows.Count != previous.Placements.Count) { return false; }
        var moves = definition.HoldingsFrom(previous);
        if (moves.IsEmpty) { return false; }
        foreach (var projected in definition.Placements) {
            if (projected.Surface is not { } surface) { continue; }
            foreach (var (row, _) in moves) {
                if (surface.Targets.Contains(definition.Placements[row].Id, StringComparer.Ordinal)) { return false; }
            }
        }
        var movingChanged = false;
        var staticChanged = false;
        var holdableChanged = false;
        foreach (var (row, _) in moves) {
            var after = definition.Placements[row];
            if (after.Solid is null || after.Deal is not null) { continue; }
            if (!ReferenceEquals(m_rows[row], previous.Placements[row]) || !m_responseRanges.TryGetValue(row, out var range) ||
                WorldDefinitionRows.FindCreation(creations: definition.Creations, id: after.ShownPrototypeId) is not { } creation) { return false; }
            if (range.Moving >= 0) {
                if (!WorldPlacementStamp.CollidesLive(creation: creation, placement: after) || range.Count == 0 ||
                    m_attachedRows[range.Moving].Creation.Document.SizeBy != creation.Document.SizeBy) { return false; }
                movingChanged = true;
            } else {
                if (WorldPlacementStamp.CollidesLive(creation: creation, placement: after) ||
                    !m_placements.TryGetValue(previous.Placements[row], out var prior) ||
                    prior.Shows?.GetValueOrDefault(creation) is not { } next ||
                    next.Holdable != prior.Holdable || next.HoldableIsOverride != prior.HoldableIsOverride ||
                    next.Colliders.Length != range.Count || next.Boxes != prior.Boxes || next.Spheres != prior.Spheres ||
                    next.Cylinders != prior.Cylinders || next.Fields != prior.Fields || next.Planes != prior.Planes) { return false; }
                staticChanged = true;
                if (range.Holdable >= 0) { holdableChanged = true; }
            }
        }
        if (staticChanged) {
            // Readers on a navigation job keep the old immutable field via copy-on-write fork.
            var all = ReferenceEquals(m_static, m_holdable);
            if (m_sharedGeometry) {
                m_static = m_static.ForkForRefit();
                m_sharedGeometry = false;
                if (all) {
                    m_holdable = m_static;
                    m_sharedHoldable = false;
                }
            }
            if (holdableChanged && !ReferenceEquals(m_static, m_holdable) && m_sharedHoldable) {
                m_holdable = m_holdable.ForkForRefit();
                m_sharedHoldable = false;
            }
        }
        foreach (var (row, _) in moves) {
            var after = definition.Placements[row];
            if (after.Solid is null || after.Deal is not null) { continue; }
            var range = m_responseRanges[row];
            var creation = WorldDefinitionRows.FindCreation(creations: definition.Creations, id: after.ShownPrototypeId)!;
            if (range.Moving >= 0) {
                for (var index = range.Moving; index < range.Moving + range.Count; index++) {
                    var moving = m_attachedRows[index] with { Placement = after, Creation = creation };
                    m_attachedRows[index] = moving;
                    BindMovingField(index, moving, movingOnly: false);
                    m_scaledAttachedFields[index] = null;
                    m_scaledAttachedSizes[index] = default;
                    m_posedRows[index].Posed = false;
                    var rowEstimate = EstimateRowAttachedColliders(row: index, rowData: moving);
                    if (rowEstimate > m_posedRows[index].Colliders.Capacity) {
                        m_posedRows[index].EnsureCapacity(count: rowEstimate);
                    }
                }
            } else {
                var before = previous.Placements[row];
                var next = m_placements[before].Shows![creation];
                var diagnostics = (WorldDiagnosticCollider[])DiagnosticColliders;
                var colliders = next.Colliders;
                if (range.Space >= 0) {
                    var space = m_spaceRanges[range.Space] with {
                        Placement = after, Colliders = next.Colliders, Diagnostics = next.Diagnostics,
                    };
                    m_spaceRanges[range.Space] = space;
                    colliders = new FixedStaticCollider[range.Count];
                    for (var i = 0; i < range.Count; i++) {
                        var frame = space.Frame;
                        var collider = next.Colliders[i].Placed(frame.FixedPosition, frame.FixedRotation, frame.FixedScale);
                        colliders[i] = collider;
                        diagnostics[range.First + i] = next.Diagnostics[i] with { Collider = collider };
                    }
                } else {
                    next.Diagnostics.CopyTo(diagnostics, range.First);
                }
                m_static.Refit(range.First, colliders);
                if (range.Holdable >= 0 && !ReferenceEquals(m_static, m_holdable)) {
                    m_holdable.Refit(range.Holdable, colliders);
                }
                m_placements.Remove(before);
                m_placements[after] = next;
            }
        }
        m_rows = definition.Placements;
        if (movingChanged) {
            var totalEstimate = 0;
            for (var index = 0; (index < m_attachedRows.Count); index++) {
                totalEstimate += EstimateRowAttachedColliders(row: index, rowData: m_attachedRows[index]);
            }
            if (totalEstimate > 0) { ReserveAttachedStorage(colliderCapacity: totalEstimate); }
            ReposeAttached(null);
        }
        m_contentRevision++;
        return true;
    }

    private int EstimateRowAttachedColliders(int row, MovingSolidRow rowData) {
        var count = (m_fieldContactRows[row] ? 1 : EstimatePrimitiveCopies(document: rowData.Creation.EngineDocument));

        if (rowData.Placement.Net is { } net) {
            var columns = Math.Max(val1: 2, val2: net.Columns);
            var rows = Math.Max(val1: 2, val2: net.Rows);

            count += (((columns - 1) * rows) + (columns * (rows - 1)) + ((columns - 1) * (rows - 1)));
        }
        return count;
    }

    private void ReserveAttachedStorage(int colliderCapacity) {
        m_attachedColliders.EnsureCapacity(capacity: colliderCapacity);
        m_attachedColliderRows.EnsureCapacity(capacity: colliderCapacity);
        m_previousAttachedColliders.EnsureCapacity(capacity: colliderCapacity);
        m_previousAttachedColliderRows.EnsureCapacity(capacity: colliderCapacity);
        m_movingHoldable.EnsureCapacity(capacity: colliderCapacity);
        m_movingHoldableRows.EnsureCapacity(capacity: colliderCapacity);
        m_movingGripOverrides.EnsureCapacity(capacity: colliderCapacity);
        m_attachedSet.Reserve(colliderCapacity: colliderCapacity, groupCapacity: m_attachedRows.Count);
        m_previousAttachedSet.Reserve(colliderCapacity: colliderCapacity, groupCapacity: m_attachedRows.Count);
        m_movingHoldableSet.Reserve(colliderCapacity: colliderCapacity, groupCapacity: m_attachedRows.Count);
    }

    // A changed contact source can move roots of rows whose own holding did not change.
    internal static bool MovesProjectedSurfaces(WorldDefinition definition, IReadOnlyList<int> rows) {
        foreach (var projected in definition.Placements) {
            if (projected.Surface is not { } surface) { continue; }
            foreach (var row in rows) {
                if (surface.Targets.Contains(definition.Placements[row].Id, StringComparer.Ordinal)) { return true; }
            }
        }
        return false;
    }

    // Every set's compiled placements, shared across the sets built in this process (the authority's, a navigation's, a
    // prediction's): a placement's colliders are a function of the row, its creation, stamp, frame, world seed and
    // default grip alone, and Matching checks every one of those before an entry is taken.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPlacement, PlacementColliders> CompiledPlacements = new();

    // The compiled colliders, or the shown creation's among them, when they were compiled from these inputs.
    private static PlacementColliders? Matching(PlacementColliders? compiled, WorldPrototype creation, CompiledPlacementStamp stamp, CompiledPlacementFrame frame, ulong worldSeed, bool defaultGrip) {
        if ((compiled is not null) && !ReferenceEquals(objA: compiled.Creation, objB: creation)) {
            compiled = compiled.Shows?.GetValueOrDefault(key: creation);
        }
        return (((compiled is not null) && ReferenceEquals(objA: compiled.Stamp, objB: stamp) && (compiled.Frame == frame) &&
            (compiled.WorldSeed == worldSeed) && (compiled.DefaultGrip == defaultGrip)) ? compiled : null);
    }
    private static PlacementColliders CompilePlacement(WorldPlacement placement, WorldPrototype creation, CompiledPlacementFrame frame, ulong worldSeed, bool defaultGrip, CompiledPlacementStamp stamp) {
        var solid = placement.Solid!;
        var margin = FixedQ4816.FromDouble(value: solid.Margin);
        var colliders = new List<FixedStaticCollider>();
        var diagnostics = new List<WorldDiagnosticCollider>();
        var spheres = 0;
        var boxes = 0;
        var cylinders = 0;
        var planes = 0;
        var fields = 0;
        var composed = CreationStampEmitter.CollidesAsField(document: creation.EngineDocument);
        var rotation = stamp.FixedRotation;
        var fieldsByFrame = (composed ? new Dictionary<FixedCreationStampTransform, Puck.SignedDistance.Queries.SdfFieldEvaluator>() : null);

        stamp.ForEachFixed(visitor: instance => {
            var transform = new FixedCreationStampTransform(
                Origin: instance.Origin,
                Rotation: rotation,
                Scale: stamp.Frame.FixedScale,
                ReflectionNormal: instance.ReflectionNormal
            );

            if (composed) {
                if (ReliefCollider(document: creation.EngineDocument, margin: solid.Margin, shared: fieldsByFrame, transform: transform) is not { } relief) {
                    return;
                }

                colliders.Add(item: relief);
                diagnostics.Add(item: new WorldDiagnosticCollider(relief, placement.Id.ToString(), creation.Id.ToString(), "relief",
                    "Field/relief", solid.Margin));
                fields++;
                return;
            }

            CreationStampEmitter.VisitFixedPrimitiveCopies(
            document: creation.EngineDocument,
            transform: transform,
            visitor: copy => {
                var placementCollider = CopyCollider(copy: copy, margin: margin);

                if (copy.Shape.Type == SdfSolidPrimitive.Plane) {
                    planes++;
                } else if (placementCollider.Kind == FixedStaticColliderKind.Sphere) {
                    spheres++;
                } else if (placementCollider.Kind == FixedStaticColliderKind.Cylinder) {
                    cylinders++;
                } else {
                    boxes++;
                }
                colliders.Add(item: placementCollider);
                diagnostics.Add(item: DiagnosticOf(collider: placementCollider, copy: copy, creation: creation, placement: placement));
            }
        );
        }
        );

        // Every collider a distribution/mirror expands this ONE row into shares its ONE grip decision — see
        // WorldPlacementGrip's own remarks.
        return new PlacementColliders(
            Creation: creation,
            Frame: frame,
            Stamp: stamp,
            WorldSeed: worldSeed,
            DefaultGrip: defaultGrip,
            Colliders: colliders.ToArray(),
            Diagnostics: diagnostics.ToArray(),
            Holdable: (placement.Grip?.Holdable ?? defaultGrip),
            HoldableIsOverride: (placement.Grip is not null),
            Spheres: spheres,
            Boxes: boxes,
            Cylinders: cylinders,
            Planes: planes,
            Fields: fields
        );
    }

    /// <summary>Recomputes every ATTACHED solid row's colliders from the live population's CURRENT body poses — the
    /// dynamic counterpart to the static loop <see cref="Build"/> already compiled once for every stationary solid
    /// row. Called exactly once per tick (<see cref="WorldPopulation.AdvanceSimulated"/>, before any body advances),
    /// so every body's <see cref="Resolve"/> this tick sees the SAME snapshot — an attached solid's carrier is read
    /// as of the END of the PREVIOUS tick, the same one-tick relationship a pushed body already has to every other
    /// body's pose. Reuses <see cref="m_attachedColliders"/>'s backing storage (<see cref="List{T}.Clear"/> keeps the
    /// capacity). A size binding is sampled from the same authority tick; its local field is reused while size holds.</summary>
    /// <param name="population">The live population supplying each attached row's target body pose — the SAME
    /// resolve <see cref="WorldPlacementAttachment.TryResolve"/> answers for <c>world.attachments</c>.</param>
    /// <param name="tick">The authority simulation tick being sampled.</param>
    /// <param name="engineTick">The engine-time boundary of that tick.</param>
    /// <param name="definition">The authority's current state projection, including any replaced arena.</param>
    /// <exception cref="ArgumentNullException"><paramref name="population"/> is <see langword="null"/>.</exception>
    public void RefreshAttached(WorldPopulation population, WorldDefinition definition, ulong tick, ulong engineTick) {
        ArgumentNullException.ThrowIfNull(argument: population);
        if (m_scatter is { } scatter) {
            var changed = default(WorldColliderBox);

            scatter.Sync(changed: ref changed, definition: definition, engineTick: engineTick, regions: population.FieldRegions, tick: tick);
            if (changed.Any) {
                m_attachedMoves.Fold(box: changed.Box);
                AttachedRevision++;
                m_contentRevision++;
            }
        }
        RefreshSpaces(definition: definition);

        if (m_attachedRows.Count == 0) {
            return;
        }

        (m_previousAttachedColliders, m_attachedColliders) = (m_attachedColliders, m_previousAttachedColliders);
        (m_previousAttachedColliderRows, m_attachedColliderRows) = (m_attachedColliderRows, m_previousAttachedColliderRows);
        (m_previousAttachedScales, m_attachedScales) = (m_attachedScales, m_previousAttachedScales);
        (m_previousAttachedOrigins, m_attachedOrigins) = (m_attachedOrigins, m_previousAttachedOrigins);
        (m_previousAttachedRotations, m_attachedRotations) = (m_attachedRotations, m_previousAttachedRotations);
        (m_previousAttachedResolved, m_attachedResolved) = (m_attachedResolved, m_previousAttachedResolved);
        (m_previousAttachedNetRevisions, m_attachedNetRevisions) = (m_attachedNetRevisions, m_previousAttachedNetRevisions);
        (m_previousAttachedSet, m_attachedSet) = (m_attachedSet, m_previousAttachedSet);
        (m_previousAttachedSetHolds, m_attachedSetHolds) = (m_attachedSetHolds, m_previousAttachedSetHolds);
        m_attachedColliders.Clear();
        m_attachedColliderRows.Clear();
        m_movingHoldable.Clear(); m_movingHoldableRows.Clear(); m_movingGripOverrides.Clear();
        Array.Clear(array: m_attachedResolved);
        Array.Clear(array: m_liveFields);
        m_reposed = false;
        RefreshAttachedRows(definition: definition, engineTick: engineTick, population: population, tick: tick);

        var moved = false;

        for (var row = 0; (row < m_attachedRows.Count); row++) {
            moved |= (m_attachedRowMoved[row] = AttachedRowMoved(row: row));
        }
        if (moved) {
            FoldAttachedMoves(colliders: m_previousAttachedColliders, rows: m_previousAttachedColliderRows);
            FoldAttachedMoves(colliders: m_attachedColliders, rows: m_attachedColliderRows);
        }
        if (moved || m_reposed || (m_attachedContent == 0UL)) { m_attachedContent = ++m_attachedContentCount; }
        PublishAttached();
        RefreshExcluded();
    }

    // Publishes the attached colliders and their holdable subset, each grouped by row, into each set that does not
    // already hold them.
    private void PublishAttached() {
        if (m_attachedSetHolds != m_attachedContent) {
            m_attachedSet.Refresh(colliders: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_attachedColliders),
                groups: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_attachedColliderRows));
            m_attachedSetHolds = m_attachedContent;
        }
        if (m_movingHoldableSetHolds != m_attachedContent) {
            m_movingHoldableSet.Refresh(colliders: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_movingHoldable),
                groups: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_movingHoldableRows));
            m_movingHoldableSetHolds = m_attachedContent;
            // The holdable set's content may differ even where no collider's geometry did (one row withdrawn and
            // another of the same pose resolved, with another grip), so every publish of it moves the holdable stamp:
            // a hold cached against the set before is never given against the set after.
            m_contentRevision++;
        }
    }

    /// <summary>Collects the active bodies that carry an attached solid row (<see cref="WorldPlacementAttachment"/>),
    /// ascending and each once: the bodies whose poses <see cref="RefreshAttached"/> reads.</summary>
    /// <param name="population">The population the rows' carriers resolve in.</param>
    /// <param name="carriers">Receives the carriers' indices, after it is cleared.</param>
    internal void CollectCarriers(WorldPopulation population, List<int> carriers) {
        carriers.Clear();
        for (var row = 0; (row < m_attachedRows.Count); row++) {
            if ((m_attachedRows[row].Placement.Attach is { } attach) && attach.TryCarrier(index: out var carrier, carriers: population) &&
                population.IsActive(index: carrier) && !carriers.Contains(item: carrier)) {
                carriers.Add(item: carrier);
            }
        }
        carriers.Sort();
    }
    /// <summary>Takes the box that every attached row moved since the previous take swept through: the bounds of its
    /// colliders before and after each move, empty when no row moved.</summary>
    /// <returns>The box; a body whose bounds miss it cannot meet any collider that moved.</returns>
    internal WorldColliderBox TakeAttachedChange() {
        var moves = m_attachedMoves;

        m_attachedMoves = default;
        return moves;
    }
    /// <summary>Grows a box over the colliders this set compiled for the given rows of the definition it stands for:
    /// a static row's colliders, and an attached row's at its latest refresh.</summary>
    /// <param name="definition">The definition this set was built or carried over.</param>
    /// <param name="rows">The indices of the placement rows to bound.</param>
    /// <param name="box">The box to grow.</param>
    internal void FoldRows(WorldDefinition definition, IReadOnlyList<int> rows, ref WorldColliderBox box) {
        foreach (var row in rows) {
            var placement = definition.Placements[row];

            if (m_responseRanges.TryGetValue(row, out var indexed) && indexed.First >= 0) {
                var staticSet = m_static.Set;
                for (var i = 0; (i < indexed.Count); i++) { box.Fold(collider: in staticSet.ColliderAt(index: (indexed.First + i))); }
            } else if (m_placements.TryGetValue(key: placement, value: out var compiled)) {
                foreach (ref readonly var collider in compiled.Colliders.AsSpan()) { box.Fold(collider: in collider); }
            } else {
                var staticSet = m_static.Set;
                foreach (var range in m_spaceRanges) {
                    if (!ReferenceEquals(objA: range.Placement, objB: placement)) { continue; }
                    for (var i = 0; (i < range.Colliders.Length); i++) { box.Fold(collider: in staticSet.ColliderAt(index: (range.First + i))); }
                }
            }
            for (var attached = 0; (attached < m_attachedRows.Count); attached++) {
                if (!ReferenceEquals(objA: m_attachedRows[attached].Placement, objB: placement)) { continue; }
                if (!m_attachedResolved[attached]) { box.Fold(box: FixedAabb.Everywhere); }
                for (var index = 0; (index < m_attachedColliders.Count); index++) {
                    if (m_attachedColliderRows[index] == attached) { box.Fold(collider: m_attachedColliders[index]); }
                }
            }
        }
    }

    // A row moved when it resolves at one refresh and not the other, or at another origin, rotation, size or net pose at
    // both.
    private bool AttachedRowMoved(int row) => ((m_attachedResolved[row] != m_previousAttachedResolved[row]) ||
        (m_attachedResolved[row] && ((m_attachedOrigins[row] != m_previousAttachedOrigins[row]) || (m_attachedRotations[row] != m_previousAttachedRotations[row]) ||
        (m_attachedScales[row] != m_previousAttachedScales[row]) || (m_attachedNetRevisions[row] != m_previousAttachedNetRevisions[row]))));

    /// <summary>Gets or sets the authority's nets, which a net row's colliders are posed from (<see cref="WorldNets"/>);
    /// a set with no nets poses a net row at rest. Set by the population as it installs the set.</summary>
    internal WorldNets Nets {
        get;
        set {
            field = value;
            for (var row = 0; (row < m_attachedRows.Count); row++) {
                var placement = m_attachedRows[row].Placement;

                m_rowOpenings[row] = (((placement.Net is not null) && value.TryPanel(id: placement.Id, panel: out var panel)) ? panel.Opening : FixedQ4816.Zero);
            }
        }
    } = WorldNets.Empty;

    // Each attached row's mesh opening (WorldNets.Panel.Opening), zero for a row that is no net: what a body narrower
    // than it passes through.
    private readonly FixedQ4816[] m_rowOpenings;

    // Keeps a holdable group unless it is a net whose opening is wider than the asking body's girth.
    private readonly record struct OpeningFilter(FixedQ4816 Girth, FixedQ4816[] Openings) : IColliderGroupFilter {
        public bool Keeps(int key) => ((((uint)key) >= ((uint)Openings.Length)) || (Openings[key] <= Girth));
    }

    // Each row's net revision at the latest refresh and the one before it: the net row moved when they differ.
    private int[] m_attachedNetRevisions;
    private int[] m_previousAttachedNetRevisions;

    // A net row's movement over its latest step at a point on it, or null for a row that is no net or a point off it.
    private FixedVector3? NetDisplacement(int row, in FixedVector3 point) {
        if ((m_attachedRows[row].Placement.Net is null) || !Nets.TryPanel(id: m_attachedRows[row].Placement.Id, panel: out var panel) ||
            !panel.TryLocate(column: out var column, contactReach: ContactReach, point: in point, row: out var gridRow)) {
            return null;
        }
        return panel.Net.DisplacementAt(column: column, row: gridRow, stepTicks: panel.LastStepTicks);
    }

    /// <summary>Returns how far the net a body holds moved under its hold's anchor over its latest step: what the body
    /// rides before its own step, as a body standing on a carrier rides it (<see cref="TryRideDisplacement"/>).</summary>
    /// <param name="anchor">The hold's anchor.</param>
    /// <param name="stepTicks">The step's length, in engine ticks.</param>
    /// <param name="displacement">The displacement, in metres.</param>
    /// <param name="supportRow">The net row the anchor lies on.</param>
    /// <returns>Whether the anchor lies on a net row that moved it.</returns>
    public bool TryHeldDisplacement(in FixedVector3 anchor, ulong stepTicks, out FixedVector3 displacement, out int supportRow) {
        for (var row = 0; (row < m_attachedRows.Count); row++) {
            if (Excludes(row: row) || (NetDisplacement(point: in anchor, row: row) is not { } moved)) { continue; }
            displacement = moved;
            supportRow = row;
            return (moved != FixedVector3.Zero);
        }
        displacement = FixedVector3.Zero;
        supportRow = -1;
        return false;
    }

    // Records a net row's cell colliders as its net stands, or the row's rest layout when the set holds no net for it.
    // Records a net row's colliders as its net stands, or its rest layout when the set holds no net for it: its strands,
    // which bodies meet and pass between, and the sheet over its cells, which a hold takes (WorldNets.Panel).
    private void RecordNetColliders(int row, WorldPlacementNet facet, FixedQ4816 scale) {
        var placement = m_attachedRows[row].Placement;

        if (Nets.TryPanel(id: placement.Id, panel: out var panel)) {
            var panelColliders = panel.Colliders();
            var panelHoldColliders = panel.HoldColliders();

            EnsureAttachedRoom(contactCount: panelColliders.Length, holdableCount: panelHoldColliders.Length, posedCount: 0);
            m_attachedNetRevisions[row] = panel.Net.Revision;
            foreach (ref readonly var collider in panelColliders) { RecordAttachedCollider(attached: collider, holdable: false, capture: false); }
            foreach (ref readonly var collider in panelHoldColliders) { RecordAttachedCollider(attached: collider, contact: false, capture: false); }
            return;
        }
        var moving = m_attachedRows[row];
        var rest = new FixedNet(spec: facet.SpecAt(origin: moving.Origin, rotation: moving.Rotation, scale: (moving.FrameScale * scale)));
        var radius = ((FixedQ4816.FromDouble(value: facet.Strand) * moving.FrameScale) / FixedQ4816.FromInteger(value: 2));
        // A moving net row poses afresh every tick it moves: its colliders are written into the refresh's scratch, which
        // each recording copies out of before the next row reuses it.
        var strands = NetScratch(count: rest.FreeStrandCount, scratch: ref m_netStrands);
        var cells = NetScratch(count: rest.CellCount, scratch: ref m_netCells);

        EnsureAttachedRoom(contactCount: strands.Length, holdableCount: cells.Length, posedCount: (strands.Length + cells.Length));
        rest.StrandColliders(destination: strands, radius: radius);
        rest.CellColliders(destination: cells, radius: radius);
        m_attachedNetRevisions[row] = 0;
        foreach (var collider in strands) { RecordAttachedCollider(attached: collider, holdable: false); }
        foreach (var collider in cells) { RecordAttachedCollider(attached: collider, contact: false); }
    }

    private void EnsureAttachedRoom(int contactCount, int holdableCount, int posedCount) {
        if (contactCount > 0) {
            m_attachedColliders.EnsureCapacity(capacity: (m_attachedColliders.Count + contactCount));
            m_attachedColliderRows.EnsureCapacity(capacity: (m_attachedColliderRows.Count + contactCount));
        }
        if ((holdableCount > 0) && MovingHoldable(grantedByOverride: out _, row: m_refreshRow)) {
            m_movingHoldable.EnsureCapacity(capacity: (m_movingHoldable.Count + holdableCount));
            m_movingHoldableRows.EnsureCapacity(capacity: (m_movingHoldableRows.Count + holdableCount));
            m_movingGripOverrides.EnsureCapacity(capacity: (m_movingGripOverrides.Count + holdableCount));
        }
        m_capturing?.EnsureCapacity(count: posedCount);
    }
    private FixedStaticCollider[] m_netStrands = [];
    private FixedStaticCollider[] m_netCells = [];
    private static Span<FixedStaticCollider> NetScratch(int count, ref FixedStaticCollider[] scratch) {
        if (scratch.Length < count) { scratch = new FixedStaticCollider[Math.Max(val1: count, val2: (scratch.Length * 2))]; }
        return scratch.AsSpan(start: 0, length: count);
    }
    private void FoldAttachedMoves(List<FixedStaticCollider> colliders, List<int> rows) {
        for (var index = 0; (index < colliders.Count); index++) {
            if (m_attachedRowMoved[rows[index]]) { m_attachedMoves.Fold(collider: colliders[index]); }
        }
    }

    // This single-threaded refresh reuses its visitor and working fold for every attached row.
    private readonly Action<FixedCreationStampPrimitiveCopy> m_attachedVisitor;

    private ProbeHash m_refreshHash;
    private FixedQ4816 m_refreshMargin;
    private int m_refreshRow;

    // Immutable local composed fields; refresh only carries their fixed-point frame, never recompiles relief.
    private readonly FixedStaticCollider?[] m_attachedFields;
    private readonly bool[] m_fieldContactRows;
    private readonly FixedStaticCollider?[] m_scaledAttachedFields;
    private readonly FixedQ4816[] m_scaledAttachedSizes;

    private void RecordAttachedCopy(FixedCreationStampPrimitiveCopy copy) {
        RecordAttachedCollider(attached: CopyCollider(copy: copy, margin: m_refreshMargin));
    }
    // Records one of the refreshing row's colliders: as one bodies meet (`contact`), and as one a hold takes where the
    // row's grip is holdable (`holdable`). A collider recorded while a posing is captured joins its record.
    private void RecordAttachedCollider(FixedStaticCollider attached, bool contact = true, bool holdable = true, bool capture = true) {
        if (contact) {
            if (attached.Field is not null) { m_liveFields[m_refreshRow] = attached; }
            m_attachedColliders.Add(item: attached);
            m_attachedColliderRows.Add(item: m_refreshRow);
        }
        if (holdable && MovingHoldable(grantedByOverride: out var grantedByOverride, row: m_refreshRow)) {
            m_movingHoldable.Add(item: attached); m_movingHoldableRows.Add(item: m_refreshRow); m_movingGripOverrides.Add(item: grantedByOverride);
        }
        if (capture) {
            m_capturing?.Record(collider: in attached, contact: contact, holdable: holdable);
        }
    }

    /// <summary>Returns every attached solid row its carrier resolved at the latest refresh, at the pose that refresh
    /// sampled (the one every solve this tick runs against), with the colliders compiled there and their authored
    /// sources: what a diagnostic compares with the authored solid at the same pose. A row whose carrier is inactive
    /// collides with nothing and is absent.</summary>
    /// <returns>The posed rows, in attached-row order.</returns>
    public IReadOnlyList<WorldAttachedDiagnostic> DiagnosticAttached() {
        var rows = new List<WorldAttachedDiagnostic>();

        for (var row = 0; (row < m_attachedRows.Count); row++) {
            if (!m_attachedResolved[row] || (m_attachedScales[row] <= FixedQ4816.Zero)) { continue; }

            var (placement, creation, _, _, reflection) = m_attachedRows[row];
            var margin = (FixedQ4816.FromDouble(value: placement.Solid!.Margin) * m_attachedScales[row]);
            var colliders = new List<WorldDiagnosticCollider>();
            var pose = new WorldPosedSolid(Creation: creation, Origin: m_attachedOrigins[row], Placement: placement, Rotation: m_attachedRotations[row], Scale: (m_attachedRows[row].FrameScale * m_attachedScales[row]), ReflectionNormal: reflection);

            if (m_fieldContactRows[row]) {
                if (PosedAttachedField(row, pose.Origin, pose.Rotation, m_attachedScales[row]) is { } field) {
                    // Diagnostic witnesses are world-space geometry. The live field's program stays in its local
                    // frame, but its immutable compile-pose bases cannot be used at a moved or scaled pose.
                    var bases = new List<FixedStaticCollider>();

                    CreationStampEmitter.VisitFixedPrimitiveCopies(document: creation.EngineDocument, transform: pose.Transform,
                        visitor: copy => bases.Add(item: CopyCollider(copy: copy, margin: margin)));
                    var sampled = field.Field!;

                    field = field with {
                        Field = new FixedColliderField(sampled.Field, sampled.GradientStep, sampled.Bounded) {
                            Bases = bases,
                            Bounds = sampled.Bounds,
                        },
                    };
                    colliders.Add(item: new WorldDiagnosticCollider(field, placement.Id.ToString(), creation.Id.ToString(), "relief", "Field/relief", placement.Solid!.Margin));
                }
            } else {
                CreationStampEmitter.VisitFixedPrimitiveCopies(document: creation.EngineDocument, transform: pose.Transform,
                    visitor: copy => colliders.Add(item: DiagnosticOf(collider: CopyCollider(copy: copy, margin: margin), copy: copy, creation: creation, placement: placement)));
            }
            rows.Add(item: new WorldAttachedDiagnostic(Colliders: colliders, Pose: pose));
        }

        return rows;
    }

    private void RefreshAttachedRows(WorldPopulation population, WorldDefinition definition, ulong tick, ulong engineTick) {
        m_refreshHash = ProbeHash.Create();
        var arena = WorldStateReader.Arena(definition: definition);
        var time = new ArenaTime(tick, engineTick, definition.SimulationRateHz, definition.Dynamics);

        var frames = definition.PlacementFrames;

        for (var row = 0; (row < m_attachedRows.Count); row++) {
            var moving = m_attachedRows[row];
            var origin = moving.Origin;
            var rotation = moving.Rotation;

            if (moving.Space is { } owner) {
                var frame = frames[owner];

                moving.SpaceRatio = (frame.FixedScale / moving.RestSpace.FixedScale);
                if (frame != moving.RestSpace) {
                    origin = frame.ToWorld(point: moving.RestSpace.ToLocal(point: origin));
                    rotation = ((frame.FixedRotation * moving.RestSpace.FixedRotation.Conjugate()) * rotation);
                }
            }

            if (moving.Placement.Attach is { } attach) {
                if (!WorldPlacementAttachment.TryResolve(attach: attach, population: population, position: out origin, reason: out _, yawRadians: out var yaw)) { continue; }
                rotation = FixedQuaternion.FromAxisAngle(angle: yaw, axis: FixedVector3.UnitY);
            }
            // A turning row turns about its own up axis, through its origin, on top of whatever yaw placed it.
            if (moving.Placement.Turn is { } turn) {
                rotation = (rotation * FixedQuaternion.FromAxisAngle(angle: turn.YawRadiansAt(arena: arena, definition: definition, engineTick: engineTick, tick: tick), axis: FixedVector3.UnitY));
            }
            // A shifting row moves by its offset, in world axes, from wherever it stands.
            if (moving.Placement.Shift is { } shift) {
                origin += shift.OffsetAt(arena: arena, definition: definition, engineTick: engineTick, tick: tick);
            }
            var scale = FixedQ4816.One;

            if (moving.SizeBinding is { } binding) {
                if (!ReferenceEquals(objA: moving.SizeCatalog, objB: arena.Catalog)) {
                    if (!arena.Catalog.TryResolve(StateLane.Document, binding.Row, out moving.SizeHandle)) {
                        throw new InvalidOperationException(message: $"Solid size binding '{binding.Row}' no longer resolves.");
                    }
                    moving.SizeCatalog = arena.Catalog;
                }
                scale = ((arena.Keys.TryResolve(moving.SizeKey, out var key) && arena.TryReadLive(moving.SizeHandle.Ordinal, key, time, out var value))
                    ? WorldCreationSize.Of(value: value) : FixedQ4816.Zero);
                // The size scales about the creation's pivot, which stays where the unsized creation holds it, as drawn.
                if ((scale > FixedQ4816.Zero) && (moving.Creation.Document.SizePivot() is var pivot) && (pivot != System.Numerics.Vector3.Zero)) {
                    origin += rotation.Rotate(vector: (FixedVector3.FromVector3(value: pivot) * ((moving.FrameScale * moving.SpaceRatio) * (FixedQ4816.One - scale))));
                }
            }

            RestoreAttachedRow(origin: origin, rotation: rotation, row: row, scale: (scale * moving.SpaceRatio));
            m_refreshHash.Add(value: scale.Value);
        }
        if (m_refreshHash.Value != m_attachedHash) {
            m_attachedHash = m_refreshHash.Value;
            AttachedRevision++;
            m_contentRevision++;
        }
    }

    /// <summary>Publishes the authority-sampled root sizes in storage borrowed until the next snapshot, like its body entries.</summary>
    public WorldSolidScale[] SampledScales() {
        for (var row = 0; (row < m_attachedRows.Count); row++) {
            var slot = m_scaleSlots[row];

            m_sampledScales[slot] = m_sampledScales[slot] with { Scale = (m_attachedResolved[row] ? (m_attachedScales[row] / m_attachedRows[row].SpaceRatio) : FixedQ4816.Zero) };
        }
        return m_sampledScales;
    }
    /// <summary>Finds a walkable contact against the previous attached geometry and returns its carrier's
    /// transform displacement. The same narrowphase and slope limit as ordinary contact decide support; a yawed box is
    /// therefore just as rideable as an axis-aligned one. Ties retain placement and volume order.</summary>
    /// <param name="position">The body's previous foot point.</param>
    /// <param name="orientation">The body's orientation.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="volumes">The body's scaled collider volumes.</param>
    /// <param name="displacement">The foot point's displacement under the carrier's translation and yaw, or, on a net
    /// row, the net's own movement under the foot over its latest step.</param>
    /// <param name="supportRow">The moving row whose material surface supplies the displacement.</param>
    /// <param name="turn">The carrier's rotation over the same refreshes, which a rider's heading turns by; identity
    /// for a carrier that did not turn, a net and a newly born solid.</param>
    /// <param name="stepTicks">The step's length, in engine ticks, over which a net's movement is read.</param>
    /// <param name="scratch">The scratch the support search's candidate list is borrowed from: the rider's partition's,
    /// or the stepping thread's.</param>
    /// <returns>Whether a moving support was found.</returns>
    public bool TryRideDisplacement(FixedVector3 position, in FixedQuaternion orientation, in FixedVector3 up,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, ulong stepTicks, out FixedVector3 displacement, out int supportRow,
        out FixedQuaternion turn, ScratchContext scratch) {
        ArgumentNullException.ThrowIfNull(argument: scratch);
        displacement = FixedVector3.Zero;
        supportRow = -1;
        turn = FixedQuaternion.Identity;
        var found = false;
        var bestDepth = FixedQ4816.Zero;
        var skin = ContactReach;
        var bounds = FixedAabb.Empty;

        foreach (ref readonly var volume in volumes) {
            bounds = bounds.Enclose(other: FixedColliderBounds.WorldBounds(orientation: in orientation, position: position, volume: in volume));
        }
        // Only a collider whose bounds come within the skin of the body's can push it, so the rows whose bounds miss
        // are passed over whole.
        using var held = scratch.List<int>();
        var candidates = m_previousAttachedSet.Candidates(region: bounds, scratch: held, skin: skin);
        var visits = (candidates.IsActive ? candidates.Indices.Length : m_previousAttachedColliders.Count);

        for (var visit = 0; (visit < visits); visit++) {
            var index = (candidates.IsActive ? candidates.Indices[visit] : visit);
            var collider = m_previousAttachedColliders[index];
            var row = m_previousAttachedColliderRows[index];

            if (Excludes(row: row) || !m_attachedResolved[row] || !m_previousAttachedResolved[row] || (m_attachedScales[row] <= FixedQ4816.Zero) || (m_previousAttachedScales[row] <= FixedQ4816.Zero)) {
                continue;
            }
            foreach (ref readonly var volume in volumes) {
                if (!collider.TryGetPush(orientation: in orientation, position: position, push: out var push, skin: skin,
                    uncertain: out _, volume: in volume) ||
                    (FixedVector3.Dot(left: push.Normal, right: up) < m_solver.GroundedThreshold) ||
                    (found && (push.Penetration <= bestDepth))) {
                    continue;
                }
                var carriedPoint = position;

                if (NetDisplacement(row: row, point: (position + FixedRigidWitness.Anchor(volume, FixedVector3.Zero, orientation, -push.Normal))) is { } carried) {
                    found = true;
                    supportRow = row;
                    bestDepth = push.Penetration;
                    displacement = carried;
                    turn = FixedQuaternion.Identity;
                    continue;
                }
                if (m_attachedScales[row] != m_previousAttachedScales[row]) {
                    var probe = (position + FixedRigidWitness.Anchor(volume, FixedVector3.Zero, orientation, -push.Normal));

                    if (!FixedSurfaceQuery.TryNearest([collider], [], probe, (skin + push.Penetration), out var surface)) { continue; }
                    // Only the material point on the support scales. Body standoff, skin and overhang do not.
                    carriedPoint = surface.Point;
                }
                found = true;
                supportRow = row;
                bestDepth = push.Penetration;
                var offset = (carriedPoint - m_previousAttachedOrigins[row]);
                var sameRotation = (m_attachedRotations[row] == m_previousAttachedRotations[row]);
                var local = (sameRotation ? offset : m_previousAttachedRotations[row].RotateInverse(vector: offset));

                local = new FixedVector3(
                    X: FusedArithmetic.MultiplyDivide(local.X, m_attachedScales[row], m_previousAttachedScales[row]),
                    Y: FusedArithmetic.MultiplyDivide(local.Y, m_attachedScales[row], m_previousAttachedScales[row]),
                    Z: FusedArithmetic.MultiplyDivide(local.Z, m_attachedScales[row], m_previousAttachedScales[row]));
                displacement = ((m_attachedOrigins[row] + (sameRotation ? local : m_attachedRotations[row].Rotate(vector: local))) - carriedPoint);
                turn = (sameRotation ? FixedQuaternion.Identity : (m_attachedRotations[row] * m_previousAttachedRotations[row].Conjugate()).Normalize());
            }
        }
        if (!found) {
            // A newly born solid has no previous surface. Descend onto its new surface from above its bounds.
            for (var index = 0; (index < m_attachedColliders.Count); index++) {
                var row = m_attachedColliderRows[index];

                if (Excludes(row: row) || !m_previousAttachedResolved[row] || (m_previousAttachedScales[row] > FixedQ4816.Zero)) { continue; }
                var collider = m_attachedColliders[index];

                if (!collider.WorldBox().Intersects(other: FixedAabb.FromCenter(center: position, extent: FixedVector3.Zero).Grow(margin: skin))) { continue; }
                var box = collider.WorldBox();

                if (box.IsEverywhere) { continue; }
                var corner = new FixedVector3(X: ((up.X >= FixedQ4816.Zero) ? box.Maximum.X : box.Minimum.X),
                    Y: ((up.Y >= FixedQ4816.Zero) ? box.Maximum.Y : box.Minimum.Y), Z: ((up.Z >= FixedQ4816.Zero) ? box.Maximum.Z : box.Minimum.Z));
                var bottom = FixedQ4816.MaxValue;

                foreach (ref readonly var volume in volumes) {
                    bottom = FixedQ4816.Min(x: bottom, y: FixedColliderBounds.MinimumProjection(normal: up, orientation: orientation, position: position, volume: volume));
                }
                var lift = (FixedQ4816.Max(x: FixedQ4816.Zero, y: (FixedVector3.Dot(left: corner, right: up) - bottom)) + skin);
                var above = (position + (up * lift));

                m_bornSupportSet.Refresh(colliders: [collider]);
                if (m_solver.TrySupportDistance(m_bornSupportSet, EmptyColliders, above, orientation, volumes, up, lift, out var descent)) {
                    displacement = (up * (lift - descent));
                    supportRow = row;
                    found = true;
                    break;
                }
            }
        }
        // A rider on a turning carrier's axis moves nowhere and still turns with it.
        return (found && ((displacement != FixedVector3.Zero) || (turn != FixedQuaternion.Identity)));
    }

    // Every solve runs the static field's own query with the attached solids as its per-tick colliders: RefreshAttached
    // recomputes them once per tick, never here, since a solve runs once per body.

    // The attached set a query starts from, with the scatter cells its bounds can reach composed after it: the
    // composition the caller's scratch context keeps.
    private FixedStaticColliderSet QuerySetFor(in FixedAabb bounds, ScratchContext scratch) =>
        (m_scatter?.Query(baseSet: QueryAttachedSet, baseVersion: m_dynamicVersion, bounds: in bounds, scratch: scratch)?.Set ?? QueryAttachedSet);
    // The holdable subset a probe starts from, with the holdable scatter cells its bounds can reach, their grip overrides
    // parallel, and the composition that names each collider's identity (null when no cell was composed).
    private FixedStaticColliderSet HoldableQuerySetFor(in FixedAabb bounds, ScratchContext scratch, out IReadOnlyList<bool> dynamicGripOverrides, out WorldScatterContact.Composed? composed) {
        if (m_excluding) { EnsureExcludedHoldable(); }
        var baseSet = (m_excluding ? m_excludedHoldableSet : m_movingHoldableSet);
        var baseGrips = (m_excluding ? m_excludedGripOverrides : m_movingGripOverrides);

        composed = m_scatter?.Query(baseGrips: baseGrips, baseSet: baseSet, baseVersion: m_dynamicVersion, bounds: in bounds, scratch: scratch);
        dynamicGripOverrides = ((composed is null) ? baseGrips : composed.Grips);
        return (composed?.Set ?? baseSet);
    }
    // A candidate whose dynamic collider is a composed scatter collider, renamed by that collider's stable identity, so
    // two probes that composed different cells name one face alike.
    private static FixedSurfaceAttachCandidate Identified(in FixedSurfaceAttachCandidate candidate, WorldScatterContact.Composed? composed) =>
        (((composed is null) || (candidate.Source == FixedSurfaceColliderSource.Static)) ? candidate : (candidate with { ColliderIndex = composed.Identity(index: candidate.ColliderIndex) }));
    private static FixedAabb VolumesAabb(
        in FixedVector3 position,
        in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes,
        FixedQ4816 padding
    ) {
        if (volumes.IsEmpty) {
            return FixedAabb.Around(center: position, radius: padding);
        }

        var box = FixedAabb.Empty;

        for (var i = 0; (i < volumes.Length); i++) {
            ref readonly var volume = ref volumes[i];

            switch (volume.Kind) {
                case FixedBodyColliderKind.Sphere: {
                        var center = (position + orientation.Rotate(vector: volume.Center));

                        box = box.Enclose(other: FixedAabb.Around(center: center, radius: volume.Radius));
                        break;
                    }
                case FixedBodyColliderKind.Capsule: {
                        var a = (position + orientation.Rotate(vector: volume.Center));
                        var b = (position + orientation.Rotate(vector: volume.Endpoint));

                        box = box.Enclose(point: a).Enclose(point: b).Enclose(other: FixedAabb.Around(center: a, radius: volume.Radius)).Enclose(other: FixedAabb.Around(center: b, radius: volume.Radius));
                        break;
                    }
                case FixedBodyColliderKind.Polyhedron: {
                        var center = (position + orientation.Rotate(vector: volume.Center));

                        box = box.Enclose(other: FixedAabb.Around(center: center, radius: volume.HalfExtents.X));
                        break;
                    }
                default: {
                        var center = (position + orientation.Rotate(vector: volume.Center));
                        var worldRot = (orientation * volume.Rotation);
                        var oriented = FixedAabb.AboutOriented(center: center, halfExtent: volume.HalfExtents, rotation: in worldRot);

                        box = box.Enclose(other: oriented);
                        break;
                    }
            }
        }

        return box.Grow(margin: padding);
    }

    /// <inheritdoc/>
    public ContactResolution Resolve(ref FixedVector3 position, ref FixedVector3 velocity, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up,
        ScratchContext scratch) {
        if (m_scatter is null) {
            return (m_excluding
                ? m_static.Resolve(dynamicColliders: m_attachedSet, dynamicFilter: new ActiveRowFilter(owner: this), orientation: in orientation, position: ref position, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes)
                : m_static.Resolve(dynamicColliders: m_attachedSet, orientation: in orientation, position: ref position, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes));
        }

        var dynamic = QuerySetFor(bounds: VolumesAabb(orientation: in orientation, padding: (m_solver.ContactSkin + FixedQ4816.One), position: in position, volumes: volumes), scratch: scratch);

        return m_static.Resolve(dynamicColliders: dynamic, orientation: in orientation, position: ref position, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes);
    }
    /// <inheritdoc/>
    public int CollectContacts(in FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume, FixedQ4816 margin,
        Span<FixedSurfaceContact> destination, ScratchContext scratch) {
        if (m_scatter is null) {
            return (m_excluding
                ? m_static.CollectContacts(destination: destination, dynamicColliders: m_attachedSet, dynamicFilter: new ActiveRowFilter(owner: this), margin: margin, orientation: in orientation, position: in position, scratch: scratch, volume: in volume)
                : m_static.CollectContacts(destination: destination, dynamicColliders: m_attachedSet, margin: margin, orientation: in orientation, position: in position, scratch: scratch, volume: in volume));
        }

        var dynamic = QuerySetFor(bounds: VolumesAabb(orientation: in orientation, padding: ((m_solver.ContactSkin + FixedQ4816.Max(x: FixedQ4816.Zero, y: margin)) + FixedQ4816.One), position: in position, volumes: new ReadOnlySpan<FixedBodyColliderVolume>(reference: in volume)),
            scratch: scratch);

        return m_static.CollectContacts(destination: destination, dynamicColliders: dynamic, margin: margin, orientation: in orientation, position: in position, scratch: scratch, volume: in volume);
    }
    /// <inheritdoc/>
    /// <remarks>A static collider is named by its row and its ordinal among the row's colliders, never by its index in
    /// the set, so a rebuild that changes another row's colliders
    /// (a door swap) leaves every other collider's name, and the warm start a rigid body's surface slots keep for it,
    /// standing. A dynamic collider keeps the complement of its index.</remarks>
    public int SurfaceIdentity(in FixedSurfaceContact contact) =>
        (((contact.Source == FixedSurfaceColliderSource.Static) && (((uint)contact.ColliderIndex) < ((uint)m_identities.Length)))
            ? m_identities[contact.ColliderIndex]
            : ~contact.ColliderIndex);
    // A static collider's identity, a function of the document alone: the row that compiles it (a placement's index, or a
    // screen's, each in a namespace of its own) above StaticOrdinalBits, and its ordinal among that row's colliders
    // below. It is positive and at least 1 << StaticOrdinalBits, so it never names a sweep's surface
    // (WorldRigidContacts.GroundSource, ObstructionSource) or a dynamic collider (negative). A row past the key space, or
    // an ordinal past the ordinal space, wraps: two colliders then share a name, which a slot tells apart by its feature
    // and normal as it tells any two surfaces apart.
    private const int StaticOrdinalBits = 10;
    private const int StaticKeyMask = ((1 << (31 - StaticOrdinalBits)) - 1);
    private static int StaticIdentity(int row, int ordinal, bool screen) {
        var key = unchecked(((row * 2) + (screen ? 1 : 0) + 1) & StaticKeyMask);

        return ((Math.Max(val1: key, val2: 1) << StaticOrdinalBits) | (ordinal & ((1 << StaticOrdinalBits) - 1)));
    }
    /// <inheritdoc/>
    public ContactSupportWitness? SupportWitness(ReadOnlySpan<FixedSurfaceContact> contacts, in FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, in FixedVector3 up, ScratchContext scratch) {
        var dynamic = ((m_scatter is null)
            ? m_attachedSet
            : QuerySetFor(bounds: VolumesAabb(orientation: in orientation, padding: (m_solver.ContactSkin + FixedQ4816.One), position: in position, volumes: new ReadOnlySpan<FixedBodyColliderVolume>(reference: in volume)),
                scratch: scratch));

        return m_static.SupportWitness(contacts: contacts, dynamicColliders: dynamic, orientation: in orientation, position: in position, up: in up, volume: in volume);
    }
    /// <inheritdoc/>
    public ContactResolution ResolveSweep(in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, ScratchContext scratch) {
        if (m_scatter is null) {
            return (m_excluding
                ? m_static.ResolveSweep(dynamicColliders: m_attachedSet, dynamicFilter: new ActiveRowFilter(owner: this), orientation: in orientation, position: ref position, previousPosition: in previousPosition, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes)
                : m_static.ResolveSweep(dynamicColliders: m_attachedSet, orientation: in orientation, position: ref position, previousPosition: in previousPosition, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes));
        }

        var pad = (m_solver.ContactSkin + FixedQ4816.One);
        var sweepBox = VolumesAabb(orientation: in orientation, padding: pad, position: in previousPosition, volumes: volumes)
            .Enclose(other: VolumesAabb(orientation: in orientation, padding: pad, position: in position, volumes: volumes));
        var dynamic = QuerySetFor(bounds: in sweepBox, scratch: scratch);

        return m_static.ResolveSweep(dynamicColliders: dynamic, orientation: in orientation, position: ref position, previousPosition: in previousPosition,
            scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes);
    }
    /// <inheritdoc/>
    public bool TrySupportDistance(in FixedVector3 position, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes,
        in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent, ScratchContext scratch) {
        if (m_scatter is null) {
            return (m_excluding
                ? m_static.TrySupportDistance(descent: out descent, dynamicColliders: m_attachedSet, dynamicFilter: new ActiveRowFilter(owner: this), orientation: in orientation, position: in position, reach: reach, scratch: scratch, up: in up, volumes: volumes)
                : m_static.TrySupportDistance(descent: out descent, dynamicColliders: m_attachedSet, orientation: in orientation, position: in position, reach: reach, scratch: scratch, up: in up, volumes: volumes));
        }

        var dynamic = QuerySetFor(bounds: VolumesAabb(orientation: in orientation, padding: ((m_solver.ContactSkin + FixedQ4816.Max(x: FixedQ4816.Zero, y: reach)) + FixedQ4816.One), position: in position, volumes: volumes),
            scratch: scratch);

        return m_static.TrySupportDistance(descent: out descent, dynamicColliders: dynamic, orientation: in orientation, position: in position,
            reach: reach, scratch: scratch, up: in up, volumes: volumes);
    }
    /// <summary>Casts a ray to the first solid surface facing it among every static and moving collider, naming the
    /// placement whose solid a static surface is.</summary>
    /// <param name="origin">The ray's origin, in open space.</param>
    /// <param name="direction">The ray's direction; need not be unit length.</param>
    /// <param name="maxDistance">The ray's length, in metres.</param>
    /// <param name="candidate">The surface the ray meets, or the default when it meets none.</param>
    /// <param name="placement">The id of the placement or screen whose static solid the surface is, or
    /// <see langword="null"/> for a moving solid's or none.</param>
    /// <param name="scratch">The scratch the cast borrows from: the caller's.</param>
    /// <returns><see langword="true"/> when the ray meets a surface within <paramref name="maxDistance"/>.</returns>
    public bool TrySurfaceAlong(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, out FixedSurfaceAttachCandidate candidate, out string? placement,
        ScratchContext scratch) {
        bool hit;

        if (m_scatter is null) {
            hit = (m_excluding
                ? m_static.TryCast(candidate: out candidate, direction: in direction, dynamicColliders: m_attachedSet, filter: new ActiveRowFilter(owner: this), maxDistance: maxDistance, origin: in origin, scratch: scratch)
                : m_static.TryCast(candidate: out candidate, direction: in direction, dynamicColliders: m_attachedSet, maxDistance: maxDistance, origin: in origin, scratch: scratch));
        } else {
            var dirNorm = ((direction.LengthSquared > FixedQ4816.Zero) ? direction.Normalize() : FixedVector3.Zero);
            var end = (origin + (dirNorm * FixedQ4816.Max(x: FixedQ4816.Zero, y: maxDistance)));
            var rayBox = new FixedAabb(Maximum: FixedVector3.Max(left: origin, right: end), Minimum: FixedVector3.Min(left: origin, right: end)).Grow(margin: FixedQ4816.One);
            var dynamic = QuerySetFor(bounds: rayBox, scratch: scratch);

            hit = m_static.TryCast(candidate: out candidate, direction: in direction, dynamicColliders: dynamic, maxDistance: maxDistance, origin: in origin, scratch: scratch);
        }

        if (!hit) {
            placement = null;
            return false;
        }

        placement = (((candidate.Source == FixedSurfaceColliderSource.Static) && (((uint)candidate.ColliderIndex) < ((uint)DiagnosticColliders.Count)))
            ? DiagnosticColliders[candidate.ColliderIndex].Stamp
            : null);
        return true;
    }
    /// <inheritdoc/>
    // A ray cast over the static and sampled moving holdable subsets: the first holdable surface the ray meets,
    // whatever angle it meets it at, as the field provider's march answers. A net row whose mesh opens wider than the
    // asking body's girth is passed over (OpeningFilter), so a body small enough to slip through a net never takes it.
    public bool TryHoldableSurfaceAlongDirection(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 girth, out FixedSurfaceAttachCandidate candidate, out bool grantedByOverride,
        ScratchContext scratch) {
        if (m_scatter is null) {
            var hit = (m_excluding
                ? m_holdable.TryCast(candidate: out candidate, direction: in direction, dynamicColliders: m_movingHoldableSet,
                    filter: new FilteredOpeningFilter(girth: girth, openings: m_rowOpenings, owner: this), maxDistance: maxDistance, origin: in origin, scratch: scratch)
                : m_holdable.TryCast(candidate: out candidate, direction: in direction, dynamicColliders: m_movingHoldableSet,
                    filter: new OpeningFilter(Girth: girth, Openings: m_rowOpenings), maxDistance: maxDistance, origin: in origin, scratch: scratch));

            if (!hit) {
                candidate = default;
                grantedByOverride = false;
                return false;
            }

            grantedByOverride = ((candidate.Source == FixedSurfaceColliderSource.Static)
                ? m_holdableGrantedByOverride[candidate.ColliderIndex]
                : m_movingGripOverrides[candidate.ColliderIndex]);
            return true;
        }

        var dirNorm = ((direction.LengthSquared > FixedQ4816.Zero) ? direction.Normalize() : FixedVector3.Zero);
        var end = (origin + (dirNorm * FixedQ4816.Max(x: FixedQ4816.Zero, y: maxDistance)));
        var rayBox = new FixedAabb(Maximum: FixedVector3.Max(left: origin, right: end), Minimum: FixedVector3.Min(left: origin, right: end))
            .Grow(margin: (FixedQ4816.Max(x: FixedQ4816.Zero, y: girth) + FixedQ4816.One));
        var dynamicSet = HoldableQuerySetFor(bounds: in rayBox, composed: out var composed, dynamicGripOverrides: out var dynamicGrips, scratch: scratch);

        if (!m_holdable.TryCast(
            candidate: out candidate,
            direction: in direction,
            dynamicColliders: dynamicSet,
            filter: new OpeningFilter(Girth: girth, Openings: m_rowOpenings),
            maxDistance: maxDistance,
            origin: in origin,
            scratch: scratch
        )) {
            candidate = default;
            grantedByOverride = false;

            return false;
        }

        grantedByOverride = ((candidate.Source == FixedSurfaceColliderSource.Static)
            ? m_holdableGrantedByOverride[candidate.ColliderIndex]
            : dynamicGrips[candidate.ColliderIndex]);
        candidate = Identified(candidate: in candidate, composed: composed);

        return true;
    }
    /// <inheritdoc/>
    /// <remarks>Declines during a ride sweep, whose left-out support no stamp names.</remarks>
    public bool TryHoldableStamp(out ContactStamp stamp) {
        stamp = new ContactStamp(Mask: m_heldPasses, Revision: m_contentRevision, Sides: m_passedSidesName);

        return (m_rideExcludedRow < 0);
    }
    /// <inheritdoc/>
    /// <remarks>A support distance reads the static field, which never changes, the attached set less the rows the body
    /// in progress leaves out, and the scatter cells near the query: the content revision moves with every change to
    /// the attached content, every restore and every scatter override change, and the mask and sides name what is left
    /// out. A scatter cell's lattice inputs are the population's contact-field version's, which a caller keys on beside
    /// this stamp. Declines during a ride sweep, whose left-out support no stamp names.</remarks>
    public bool TrySupportStamp(out ContactStamp stamp) {
        stamp = new ContactStamp(Mask: m_heldPasses, Revision: m_contentRevision, Sides: m_passedSidesName);

        return (m_rideExcludedRow < 0);
    }
    /// <inheritdoc/>
    public bool TryNearestSurfaceAlongDirection(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 assistHalfAngle, out FixedSurfaceAttachCandidate candidate,
        ScratchContext scratch) {
        var composed = m_scatter?.Query(baseSet: QueryAttachedSet, baseVersion: m_dynamicVersion,
            bounds: FixedAabb.Around(center: origin, radius: (FixedQ4816.Max(x: FixedQ4816.Zero, y: maxDistance) + FixedQ4816.One)), scratch: scratch);

        if (!FixedSurfaceQuery.TryNearestDirectedSet(
            assistHalfAngle: assistHalfAngle,
            candidate: out candidate,
            colliders: m_static.Set,
            direction: in direction,
            dynamicColliders: (composed?.Set ?? QueryAttachedSet).Colliders,
            maxDistance: maxDistance,
            origin: in origin
        )) {
            return false;
        }
        candidate = Identified(candidate: in candidate, composed: composed);
        return true;
    }
    /// <inheritdoc/>
    public bool TryUp(in FixedVector3 position, out FixedVector3 up) {
        _ = position;
        up = FixedVector3.UnitY;

        return true;
    }
}


