using System.Numerics;
using Puck.World.Authoring;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;

namespace Puck.World.Server;

/// <summary>
/// The SDF-backed <see cref="IContactField"/> — the second provider behind the same seam the analytic
/// <see cref="WorldColliderSet"/> answers. It compiles solid screens as axis-aligned boxes and solid placements as
/// their emitted creation primitives into one <see cref="SdfProgram"/>, reads it through a fixed-point
/// <see cref="SdfFieldEvaluator"/>, and hands both to <see cref="FixedFieldContactSolver"/>, so the contact surface a
/// body solves against is the rendered geometry — smooth-union blends are solid where they are drawn.
/// </summary>
/// <remarks>
/// <para>This type owns the document half: which rows are solid, how they compile, and the read-backs
/// <c>world.collision.status</c> reports. Contact resolution itself belongs to the solver.</para>
/// <para>A world authoring <c>collision.gridCellSize</c> reads the program through an
/// <see cref="SdfBandedFieldEvaluator"/> over an <see cref="SdfDistanceGrid"/>: exact within the band a body's
/// contact can reach — the largest kit collider extent at the world's largest body scale, plus the contact skin,
/// plus the grid's own slack — and the grid's corner bound beyond it. The grid covers every finite instance bound in
/// the program padded by <see cref="GridPadding"/>; a query outside it reads the exact program. The band is read
/// from the kits and the scale row at build; a live whole-row upsert raising the scale row's ceiling past the band
/// takes effect at the next solid rebuild, and until then a body scaled beyond the old ceiling can be pushed out of
/// a surface by up to the grid's slack more than its exact penetration, never less.</para>
/// <para>A solid screen's contact box is axis-aligned because the renderer only ever <c>Translate</c>s a screen slab —
/// a screen's right/up is a UV frame only, never a geometry rotation (see <see cref="SdfProgramBuilder"/>'s
/// <c>ScreenSlab</c> overload doc). Orienting a screen volume for real is a two-surface arc — render and contact must
/// both rotate together — and neither does today.</para>
/// <para>The field's ambient "up" is world <c>+Y</c> unless the world authors
/// <see cref="WorldContactRequirement.GradientDerivedUp"/>, which derives it from the field gradient instead (a
/// planetoid, an inverted ceiling, or the inside of a sphere are all walkable). Contact resolution receives the
/// body's already-resolved ambient up separately, so authored gravity may still define another walkability axis.</para>
/// <para>Per-revision: it holds no per-body state, so one instance is shared by reference across the bodies and
/// installing a rebuild is a single reference swap on <see cref="WorldServer"/>. A bounded <see cref="SdfBoundsCache"/>
/// reuses identical sweep boxes over the immutable program. The lattice remains outside that cache and is read
/// afresh; replacing the field also replaces its cache. Neither needs disposal.</para>
/// <para>The "which op can be solid" ceiling is <see cref="SdfFieldEvaluator"/>'s warp-free excluded-op set:
/// <see cref="TryBuild"/> forwards the constructor's <see cref="ArgumentException"/> message verbatim as its reject
/// reason, so <see cref="WorldServer"/> turns an unsupported solid into a loud apply-time rejection instead of a
/// constructor throw at install time. Every moving body's step is proved clear of the solids by a certified sweep over
/// the evaluator's bounds before the contact solve runs.</para>
/// </remarks>
public sealed class WorldSolidField : IRegionalContactField {
    // Keep the description of one snapshot. Navigation may still hold a bake
    // several generations behind, so compare those two programs directly.
    private sealed record Snapshot(SdfProgram Program, FixedWorldCollision Tuning, FixedQ4816 KitReach) : IFieldSnapshot {
        public bool TryDifference(IFieldSnapshot previous, out FixedAabb changed) {
            changed = FixedAabb.Everywhere;
            if (previous is not Snapshot source || source.Tuning != Tuning || source.KitReach != KitReach) { return false; }
            var gradient = Tuning.GradientProbe > FixedQ4816.Zero ? Tuning.GradientProbe : FixedColliderField.DefaultGradientStep;
            changed = SdfEditReach.Between(source.Program, Program, KitReach + Tuning.ContactSkin + gradient);
            return !changed.IsEverywhere;
        }
    }

    public IContactField Within(in FixedAabb region) => this;

    public bool TryDifference(IContactField other, out FixedAabb changed) {
        changed = FixedAabb.Everywhere;
        return other is WorldSolidField previous && m_regions.Count == 0 && previous.m_regions.Count == 0 &&
            !MovingSolids.HasLiveGeometry && !previous.MovingSolids.HasLiveGeometry &&
            ((IRegionalContactField)StaticField).TryDifference(previous.StaticField, out changed);
    }

    // The same float-safety margin the client stamper adds around a placement's render reach, in world units.
    private const float InstanceBoundMargin = 0.4f;

    /// <summary>How far the distance grid extends past the outermost finite instance bound, in world units — the open
    /// air around the solids where a body or a sight line is far from every surface and a corner bound answers.</summary>
    public const float GridPadding = 32f;

    private readonly SdfBandedFieldEvaluator? m_banded;
    private readonly IFieldEvaluator m_contactField;
    private readonly bool m_defaultGrip;
    private readonly SdfFieldEvaluator m_evaluator;
    private readonly IReadOnlyList<IFieldBounds> m_extraBounds;
    private readonly IReadOnlyList<IFieldEvaluator> m_extraFields;
    // The field every query reads: the banded evaluator when a grid is authored, the exact program otherwise.
    private readonly IFieldEvaluator m_field;
    private readonly bool[] m_holdableGrantedByOverride;
    private readonly bool[] m_holdableMaterials;
    // The largest extent any kit collider volume reaches from its own sample point, at the world's largest body
    // scale, in world units; the contact skin is added per tuning.
    private readonly FixedQ4816 m_kitReach;
    private readonly IReadOnlyList<WorldFieldRegion> m_regions;
    private sealed record RowEmission(WorldPrototype Prototype, CompiledPlacementStamp Stamp, WorldSolid Solid,
        SdfProgramBuilder.Emission Emission, long Shapes) {
        public bool Matches(WorldPrototype creation, CompiledPlacementStamp stamp, WorldSolid solid) =>
            Solid == solid && (ReferenceEquals(Prototype.EngineDocument, creation.EngineDocument) ||
                (Prototype.CanonicalHash == creation.CanonicalHash && !WorldStateDocumentValues.HasReference(creation.Document))) &&
            (ReferenceEquals(Stamp, stamp) || Stamp.FixedRotation == stamp.FixedRotation &&
                Stamp.Frame.FixedScale == stamp.Frame.FixedScale && Stamp.Instances.SequenceEqual(stamp.Instances));
    }
    private IReadOnlyDictionary<string, RowEmission> m_emissions = new Dictionary<string, RowEmission>();

    /// <summary>Rows linked from the preceding snapshot without running the stamp emitter.</summary>
    public int ReusedEmissions { get; private init; }
    public int EmissionCount => m_emissions.Count;
    public int ReusedInstructions => m_evaluator.ReusedInstructions;
    private readonly SdfProgram m_program;
    private readonly IWorldQuery m_query;
    private readonly IFieldEvaluator m_queryField;
    private readonly FixedFieldContactSolver m_solver;

    /// <summary>The moving roots sampled by either contact provider.</summary>
    public WorldColliderSet MovingSolids { get; }

    // The hold policy per compiled material id — TryBuild adds exactly one material per solid screen and per solid
    // placement, so a probe's reported material id IS the row that composed it. A material id outside these (the
    // field lattice's own terrain, which no placement row owns) falls back to the world's collision.defaultHold.
    // How far back along a grip ray the surface gradient is sampled. A hit point sits ON the isosurface, where the
    // sign of the field is exactly what is in question; one contact-skin-scale step back into open space gives the
    // gradient a side to face. Small enough that no authored surface curves meaningfully across it.
    private static readonly FixedQ4816 GradientBackoff = FixedQ4816.FromDouble(value: 0.02);

    /// <summary>Gets the parts of the document this field's program was compiled from
    /// (<see cref="WorldDocumentReads"/>); a field re-wrapped with new regions or tuning keeps its program's.</summary>
    public WorldDocumentInputs BuiltFrom { get; private set; }

    private WorldSolidField(SdfProgram program, SdfFieldEvaluator evaluator, SdfDistanceGrid? grid, FixedQ4816 kitReach, IReadOnlyList<WorldFieldRegion> regions, long placementShapeCount, WorldContactCensus census, FixedWorldCollision tuning, bool[] holdableMaterials, bool[] holdableGrantedByOverride, bool defaultGrip, WorldColliderSet movingSolids, IReadOnlyList<IFieldEvaluator> extraFields, IReadOnlyList<IFieldBounds> extraBounds) {
        MovingSolids = movingSolids;
        m_program = program;
        m_evaluator = evaluator;
        m_extraFields = extraFields;
        m_extraBounds = extraBounds;
        m_kitReach = kitReach;
        m_regions = regions;
        m_holdableMaterials = holdableMaterials;
        m_holdableGrantedByOverride = holdableGrantedByOverride;
        m_defaultGrip = defaultGrip;
        InstructionCount = program.Instructions.Count;
        PlacementShapeCount = placementShapeCount;

        if (grid is null) {
            m_field = evaluator;
            m_query = evaluator;
        } else {
            m_banded = new SdfBandedFieldEvaluator(
                contactReach: (kitReach + tuning.ContactSkin),
                exact: evaluator,
                grid: grid
            );
            m_field = m_banded;
            m_query = m_banded;
        }

        Census = (census with {
            SolidBakeHash = BakeHash(
            cellSize: tuning.GridCellSize,
            contactReach: (kitReach + tuning.ContactSkin),
            program: program
        ),
        });
        // A field lattice's height columns union with the authored solids for contact and for the certified sweep
        // that proves how far a body moves; ray casts and line of sight still march the authored program alone. The
        // sweep proves clearance of the exact program, never the grid's corner bound, so it stops a body at geometry
        // rather than at the grid's slack.
        IFieldEvaluator? latticeSolid = null;
        IFieldBounds? latticeBounds = null;

        foreach (var region in regions) {
            var solid = new FieldLatticeSolid(lattice: region.Lattice);

            latticeSolid = ((latticeSolid is null) ? solid : new UnionField(a: latticeSolid, b: solid));
            latticeBounds = ((latticeBounds is null) ? solid : new FieldBoundsUnion(a: latticeBounds, b: solid));
        }
        IFieldEvaluator? extraField = null;

        foreach (var extra in extraFields) {
            extraField = ((extraField is null) ? extra : new UnionField(a: extraField, b: extra));
        }

        IFieldBounds? extraBound = null;

        foreach (var bound in extraBounds) {
            extraBound = ((extraBound is null) ? bound : new FieldBoundsUnion(a: extraBound, b: bound));
        }

        var sweepBounds = (evaluator.HasShape ? new SdfBoundsCache(field: evaluator) : null);
        var baseBounds = (sweepBounds, extraBound) switch {
            ( { } bounds, null) => ((IFieldBounds?)bounds),
            ( { } bounds, { } extra) => new FieldBoundsUnion(a: bounds, b: extra),
            (null, { } extra) => extra,
            (null, null) => null,
        };
        var baseContactField = ((extraField is null) ? m_field : new UnionField(a: m_field, b: extraField));
        var baseQueryField = ((extraField is null) ? ((IFieldEvaluator)evaluator) : new UnionField(a: evaluator, b: extraField));

        // One certified box reading of the contact field's solids, the program's and the lattice's: the sweep proves its
        // steps with it and the endpoint solve proves bodies clear with it.
        var contactBounds = (baseBounds, latticeBounds) switch {
            ( { } bounds, null) => ((IFieldBounds?)bounds),
            ( { } bounds, { } solid) => new FieldBoundsUnion(a: bounds, b: solid),
            (null, { } solid) => solid,
            (null, null) => null,
        };

        m_contactField = ((latticeSolid is null)
            ? baseContactField
            : new UnionField(
                a: baseContactField,
                b: latticeSolid
            )
        );
        m_contactField = new UnionField(a: m_contactField, b: movingSolids.MovingField);
        m_queryField = new UnionField(a: baseQueryField, b: movingSolids.MovingQuery);
        m_query = new FieldWorldQuery(field: m_queryField);
        contactBounds = ((contactBounds is null) ? (IFieldBounds)movingSolids.MovingField : new FieldBoundsUnion(a: contactBounds, b: ((IFieldBounds)movingSolids.MovingField)));
        m_solver = new FixedFieldContactSolver(
            contactSkin: tuning.ContactSkin,
            field: m_contactField,
            gradientProbe: tuning.GradientProbe,
            gradientUp: tuning.GradientUp,
            groundedThreshold: tuning.GroundedThreshold,
            maxIterations: tuning.MaxIterations,
            query: m_query,
            // No geometry for a body to cross: the endpoint solve finds nothing either.
            sweep: ((contactBounds is null) ? null : new CertifiedFieldSweep(field: contactBounds)),
            bounds: contactBounds,
            sweepBoundsQueryBudget: FixedFieldContactSolver.DefaultSweepBoundsQueryBudget,
            sweepWork: FixedContactSweepWork.Process
        );
        // The authored program alone, without the lattice's columns or the moving roots: geometry that never changes
        // while this field lives, so navigation can bake against it off the authority's tick.
        StaticField = new FixedFieldContactSolver(
            contactSkin: tuning.ContactSkin,
            field: baseContactField,
            gradientProbe: tuning.GradientProbe,
            gradientUp: tuning.GradientUp,
            groundedThreshold: tuning.GroundedThreshold,
            maxIterations: tuning.MaxIterations,
            query: ((extraField is null) ? (((IWorldQuery?)m_banded) ?? evaluator) : new FieldWorldQuery(field: baseContactField)),
            sweep: ((baseBounds is null) ? null : new CertifiedFieldSweep(field: baseBounds)),
            bounds: baseBounds,
            sweepBoundsQueryBudget: FixedFieldContactSolver.DefaultSweepBoundsQueryBudget,
            sweepWork: FixedContactSweepWork.Process
        ) { Snapshot = extraFields.Count == 0 ? new Snapshot(program, tuning, kitReach) : null };
    }

    /// <summary>Gets the authored solids alone as a contact field, without the field lattice's columns or the moving
    /// roots: geometry that never changes while this field lives and may be read from any thread, so navigation bakes
    /// against it off the authority's tick.</summary>
    public IContactField StaticField { get; }
    /// <summary>Gets the analytic collider census measured from the same definition, so the read-back is comparable
    /// whichever provider the world selected, carrying this field's <see cref="WorldContactCensus.SolidBakeHash"/>.</summary>
    public WorldContactCensus Census { get; }
    /// <summary>Gets the field value below which every query reads the exact program: the contact band when a grid is
    /// authored, zero otherwise.</summary>
    public FixedQ4816 ContactBand => (m_banded?.Band ?? FixedQ4816.Zero);
    /// <summary>Gets the field evaluator the <c>world.collision.probe</c> verb reads distance/material/gradient from, so the
    /// surface the simulation itself solves against is directly observable — beyond <see cref="ContactBand"/> it
    /// reads the grid's corner bound, as the simulation does.</summary>
    public IFieldEvaluator Evaluator => m_contactField;
    /// <summary>Gets a value indicating whether this field's collision tuning authors <see cref="WorldContactRequirement.GradientDerivedUp"/>.</summary>
    public bool GradientUp => m_solver.GradientUp;
    /// <summary>Gets the baked distance grid, or <see langword="null"/> when the world authors no cell size or the
    /// program has nothing finite to cover.</summary>
    public SdfDistanceGrid? Grid => m_banded?.Grid;
    /// <summary>Gets the compiled program's instruction count — the <c>world.collision.status</c> read-back (a rough size of
    /// the solid field the solver walks).</summary>
    public int InstructionCount { get; }
    /// <summary>Gets the placement primitive-shape emissions in the compiled field.</summary>
    public long PlacementShapeCount { get; }
    /// <summary>Gets the deterministic gameplay-query view over the same compiled solid program.</summary>
    public IWorldQuery Query => m_query;

    // The bake's inputs, folded so two fields with equal hashes carry equal grids: the program's field key (its
    // appearance moves no distance, and reading the key keeps the authority's solid field from packing GPU words), the
    // cell size, and the contact reach the band starts from. Zero when no grid is authored.
    private static ulong BakeHash(SdfProgram program, FixedQ4816 cellSize, FixedQ4816 contactReach) {
        if (cellSize <= FixedQ4816.Zero) {
            return 0UL;
        }

        var hash = ProbeHash.Create();

        hash.Add(value: ((ulong)program.FieldKey));
        hash.Add(value: ((ulong)(program.FieldKey >> 64)));
        hash.Add(value: cellSize.Value);
        hash.Add(value: contactReach.Value);

        return hash.Value;
    }
    private static SdfDistanceGrid? CoverGrid(SdfFieldEvaluator evaluator, SdfProgram program, FixedQ4816 cellSize) =>
        ((cellSize > FixedQ4816.Zero)
            ? SdfDistanceGrid.TryCover(
                cellSize: cellSize,
                exact: evaluator,
                padding: FixedQ4816.FromDouble(value: GridPadding),
                program: program
            )
            : null
        );
    // The compiled material id's hold verdict — one material per solid screen and per solid placement, so an id
    // outside the recorded range is the field lattice's own terrain and falls back to the world-level policy.
    private bool Holdable(int material, out bool grantedByOverride) {
        if (material < 0) { return MovingSolids.MovingHoldable(grantedByOverride: out grantedByOverride, row: (-material - 1)); }
        grantedByOverride = ((material >= 0) && (material < m_holdableGrantedByOverride.Length) && m_holdableGrantedByOverride[material]);

        return (((material >= 0) && (material < m_holdableMaterials.Length))
            ? m_holdableMaterials[material]
            : m_defaultGrip
        );
    }
    // The farthest any kit's contact sample compares the field against, at the largest scale a body can wear: a
    // sphere's or capsule's radius, a box's half-extent length. A world naming no scale register reads scale 1, so
    // the register's ceiling never shrinks the reach below the unscaled collider.
    private static FixedQ4816 KitReach(WorldDefinition definition) {
        var reach = FixedQ4816.Zero;

        foreach (var kit in definition.Kits) {
            if (FixedWorldCollider.Compile(
                collider: kit.Collider,
                creations: definition.Creations
            ) is not { } collider) {
                continue;
            }

            foreach (var volume in collider.Volumes) {
                reach = FixedQ4816.Max(
                    x: reach,
                    y: volume.Kind switch {
                        FixedBodyColliderKind.Box or FixedBodyColliderKind.Ellipsoid => volume.HalfExtents.Length,
                        FixedBodyColliderKind.Polyhedron => volume.HalfExtents.X,
                        _ => volume.Radius,
                    }
                );
            }
        }

        var scale = FixedQ4816.One;
        var scaleSlot = WorldBodyStateReads.PlanFor(definition: definition).Scale;

        if (
            (scaleSlot >= 0) &&
            (scaleSlot < definition.BodyState.Count) &&
            (definition.BodyState[scaleSlot].Envelope is ActionStateEnvelope.Range scaleRange)
        ) {
            scale = FixedQ4816.Max(
                x: scale,
                y: FixedQ4816.FromDouble(value: scaleRange.Maximum)
            );
        }

        return (reach * scale);
    }
    // The one directed march both grip and anchor queries read: the first surface along the ray, with the surface
    // orientation read from the field gradient one step back into open space (a march reports WHERE, never which
    // way -- RayHit.Normal is documented zero).
    private bool TryCast(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, out FixedSurfaceAttachCandidate candidate) =>
        FixedSurfaceQuery.TryRaycast(m_query, m_queryField, origin, direction, maxDistance, GradientBackoff,
            out candidate, out _);

    /// <summary>Queries the wrapped deterministic SDF evaluator for an unobstructed segment.</summary>
    /// <param name="from">The segment start.</param>
    /// <param name="to">The segment end.</param>
    /// <returns><see langword="true"/> when nothing solid lies between the two points.</returns>
    public bool LineOfSight(in FixedVector3 from, in FixedVector3 to) =>
        m_solver.LineOfSight(
            from: in from,
            to: in to
        );
    /// <summary>Reads the compiled field at a point — the <c>world.collision.probe</c> verb's observation.</summary>
    /// <param name="position">The world-space point to read.</param>
    /// <param name="distance">The signed nearest-surface distance, when the field answered.</param>
    /// <param name="material">The nearest surface's material id, when the field answered.</param>
    /// <param name="gradient">The unit-length field gradient, or zero where none exists.</param>
    /// <returns><see langword="true"/> when the field answered.</returns>
    public bool Probe(in FixedVector3 position, out FixedQ4816 distance, out int material, out FixedVector3 gradient) =>
        m_solver.Probe(
            distance: out distance,
            gradient: out gradient,
            material: out material,
            position: in position
        );
    /// <summary>Reads the compiled field at a point without a surface solve (<see cref="FixedFieldContactSolver.Read"/>):
    /// the reading the scene diagnostics judge the authored solid by.</summary>
    /// <param name="position">The world-space point to read.</param>
    /// <param name="distance">The signed reading, negative inside: exact in sign, a lower bound on the distance to the
    /// authored surface in magnitude, when the field answered.</param>
    /// <param name="material">The material id read there, when the field answered.</param>
    /// <param name="gradient">The unit-length outward direction, or zero where none exists.</param>
    /// <returns><see langword="true"/> when the field answered.</returns>
    public bool Read(in FixedVector3 position, out FixedQ4816 distance, out int material, out FixedVector3 gradient) =>
        m_solver.Read(
            distance: out distance,
            gradient: out gradient,
            material: out material,
            position: in position
        );
    /// <inheritdoc/>
    public ContactResolution Resolve(ref FixedVector3 position, ref FixedVector3 velocity, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up,
        ScratchContext scratch) =>
        m_solver.Resolve(
            orientation: in orientation,
            position: ref position,
            scratch: scratch,
            up: in up,
            velocity: ref velocity,
            volumes: volumes
        );
    /// <inheritdoc/>
    public ContactResolution ResolveSweep(in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, ScratchContext scratch) =>
        m_solver.ResolveSweep(
            orientation: in orientation,
            position: ref position,
            previousPosition: in previousPosition,
            scratch: scratch,
            up: in up,
            velocity: ref velocity,
            volumes: volumes
        );
    /// <inheritdoc/>
    public bool TrySupportDistance(in FixedVector3 position, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes,
        in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent, ScratchContext scratch) =>
        m_solver.TrySupportDistance(descent: out descent, orientation: in orientation, position: in position, reach: reach, scratch: scratch, up: in up, volumes: volumes);
    /// <summary>Builds the SDF contact field from a definition without installing it, or reports the offending op by name.</summary>
    /// <param name="definition">The world definition supplying the collision tuning and solid rows.</param>
    /// <param name="built">The built field on success; <see langword="null"/> on failure.</param>
    /// <param name="reason">The forwarded <see cref="SdfFieldEvaluator"/> reject reason when a solid names an op the
    /// warp-free evaluator cannot interpret; empty on success.</param>
    /// <param name="regions">The field lattice whose height columns union with the solids for contact, or <see langword="null"/>.</param>
    /// <param name="posed">Attached solid rows to union in at the given poses (an attached row of
    /// <paramref name="definition"/> is otherwise left to the moving set, which follows its body), or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the field compiled, <see langword="false"/> with a named reason otherwise.</returns>
    /// <param name="previous">The previous immutable field snapshot, if present, for carrying certified grid pages.</param>
    public static bool TryBuild(WorldDefinition definition, out WorldSolidField? built, out string reason, IReadOnlyList<WorldFieldRegion>? regions = null, IReadOnlyList<WorldPosedSolid>? posed = null, WorldSolidField? previous = null) {
        var recording = WorldDocumentReads.Begin();
        WorldSolidField? product = null;

        try {
            var compiled = TryBuildCore(previous: previous, built: out product, definition: definition, posed: posed, reason: out reason, regions: regions);

            built = product;
            return compiled;
        } catch (ArgumentException exception) {
            built = null;
            reason = exception.Message.ReplaceLineEndings(replacementText: " ");
            return false;
        } finally {
            var inputs = recording.End();

            product?.BuiltFrom = inputs;
        }
    }

    private static bool TryBuildCore(WorldDefinition definition, out WorldSolidField? built, out string reason, IReadOnlyList<WorldFieldRegion>? regions, IReadOnlyList<WorldPosedSolid>? posed, WorldSolidField? previous) {
        built = null;
        reason = string.Empty;

        var tuning = FixedWorldCollision.Compile(collision: definition.Collision);
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        var builder = new SdfProgramBuilder();
        var emissions = new Dictionary<string, RowEmission>(StringComparer.Ordinal);
        var reused = 0;
        var placementShapeCount = 0L;
        var spaces = WorldPlacementFrameCompilation.MovingSpaces(definition: definition);
        var local = new Dictionary<string, (SdfProgramBuilder Builder, List<int> Materials)>(comparer: StringComparer.Ordinal);
        var frames = definition.PlacementFrames;

        var defaultGrip = definition.Collision.DefaultHold;
        var holdableMaterials = new List<bool>();
        var holdableGrantedByOverride = new List<bool>();
        var extraFields = new List<IFieldEvaluator>();
        var extraBounds = new List<IFieldBounds>();

        void RecordGrip(int material, bool holdable, bool grantedByOverride) {
            while (holdableMaterials.Count <= material) {
                holdableMaterials.Add(item: defaultGrip);
                holdableGrantedByOverride.Add(item: false);
            }

            holdableMaterials[material] = holdable;
            holdableGrantedByOverride[material] = grantedByOverride;
        }

        foreach (var screen in definition.Screens) {
            if (screen.Solid is not { } solid) {
                continue;
            }

            var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            // A screen carries no grip facet of its own, so only the world-level policy can admit it.
            RecordGrip(
                grantedByOverride: false,
                holdable: defaultGrip,
                material: material
            );
            // The same center derivation the frame source and picker bake: the geometry box sits one HalfDepth behind the
            // lit face along the face normal.
            var normal = Vector3.Normalize(value: Vector3.Cross(
                vector1: screen.Right,
                vector2: screen.Up
            ));
            var center = (screen.Origin - (normal * screen.HalfDepth));

            var target = builder;

            if (screen.Parent is { } parent) {
                if (!local.TryGetValue(key: parent, value: out var entry)) { local.Add(key: parent, value: entry = (new SdfProgramBuilder(), [])); }
                target = entry.Builder;
                var index = target.AddMaterial(material: new SdfMaterial(Vector3.One));

                while (entry.Materials.Count <= index) { entry.Materials.Add(item: 0); }
                entry.Materials[index] = material;
                material = index;
            }
            _ = target
                .Translate(offset: center)
                .Rotate(rotation: VectorFunctions.FromBasis(forward: normal, right: Vector3.Normalize(value: screen.Right), up: Vector3.Normalize(value: screen.Up)))
                .Box(
                halfExtents: new Vector3(
                    x: (screen.HalfWidth + solid.Margin),
                    y: (screen.HalfHeight + solid.Margin),
                    z: (screen.HalfDepth + solid.Margin)
                ),
                // The drawn slab dilated by the margin rounds its edges by the margin too, as the analytic provider's
                // collider does (WorldColliderSet.ScreenCollider).
                round: MathF.Max(x: 0f, y: (screen.Round + solid.Margin)),
                material: material
            )
                .ResetPoint();
        }

        foreach (var placement in definition.Placements) {
            // A dealt template collides with nothing itself; its solid facet is what its dealt children carry. A scatter
            // placement streams through the moving set's WorldScatterContact, never into the static program.
            if (
                (placement.Scatter is not null) ||
                (placement.Solid is not { } solid) ||
                (placement.Deal is not null) ||
                (WorldDefinitionRows.FindCreation(
                creations: definition.Creations,
                id: placement.ShownPrototypeId
            ) is not { } creation) ||
                !CreationStampEmitter.EmitsContact(document: creation.EngineDocument)
            ) {
                continue;
            }

            // A row that moves (sized by state, attached to a body, or turning) is a root of the moving set
            // (WorldColliderSet.Build's movingOnly rows), which this field unions in at its live pose. Compiling it here
            // too would leave a second, standing copy at its authored pose.
            if (WorldPlacementStamp.CollidesLive(creation: creation, placement: placement)) { continue; }
            var stamp = WorldPlacementStamp.Resolve(definition, placement, worldSeed: worldSeed);
            var target = builder;
            List<int>? materialMap = null;

            if (spaces.TryGetValue(key: placement.Id, value: out var root) && (placement.Surface is null)) {
                if (!local.TryGetValue(key: root, value: out var entry)) { local.Add(key: root, value: entry = (new SdfProgramBuilder(), [])); }
                (target, materialMap) = entry;
                stamp = stamp.RelativeTo(parent: frames[root]);
            }
            // The stamp includes the resolved parent frame, projection, seed
            // and copies. A row reused by name alone could be at a new pose.
            var retained = materialMap is null ? previous?.m_emissions.GetValueOrDefault(placement.Id) : null;
            var fixedRotation = stamp.FixedRotation;
            var scale = stamp.Frame.FixedScale;

            var (material, reach) = BeginRow(creation: creation, placement: placement, scale: ((float)((double)scale)), solid: solid);
            if (materialMap is not null) {
                var id = target.AddMaterial(material: new SdfMaterial(Vector3.One));

                while (materialMap.Count <= id) { materialMap.Add(item: 0); }
                materialMap[id] = material;
                material = id;
            }

            if (retained is { } priorRow && priorRow.Matches(creation, stamp, solid) &&
                target.CanAppendEmission(priorRow.Emission, material)) {
                target.AppendEmission(priorRow.Emission, material);
                placementShapeCount += priorRow.Shapes;
                emissions.Add(placement.Id, priorRow);
                reused++;
                continue;
            }
            var mark = target.MarkEmission();
            var firstShape = placementShapeCount;
            var firstExtra = extraFields.Count;
            stamp.ForEachFixed(visitor: instance => EmitCopy(target: target, creation: creation, material: material, reach: reach, solid: solid,
                transform: new FixedCreationStampTransform(
                    Origin: instance.Origin,
                    Rotation: fixedRotation,
                    Scale: scale,
                    ReflectionNormal: instance.ReflectionNormal
                )));
            if (materialMap is null && firstExtra == extraFields.Count) {
                emissions.Add(placement.Id, new(creation, stamp, solid, target.RetainEmission(mark, material), placementShapeCount - firstShape));
            }
        }
        foreach (var pose in (posed ?? [])) {
            if ((pose.Placement.Solid is not { } solid) || !CreationStampEmitter.EmitsContact(document: pose.Creation.EngineDocument)) {
                continue;
            }

            var (material, reach) = BeginRow(placement: pose.Placement, creation: pose.Creation, solid: solid, scale: ((float)((double)pose.Scale)));

            EmitCopy(target: builder, creation: pose.Creation, material: material, reach: reach, solid: solid, transform: pose.Transform);
        }

        // A row's material, its grip, and the bound of each of its copies: the creation's render reach at the copy's
        // scale plus the contact margin the shapes are dilated by. Each placed copy is one program instance carrying
        // that bound; the evaluator's exact cull skips a hard-union instance the bound proves cannot win a query, so
        // the bound decides only which work runs, never what distance results; a plane is never culled whatever its
        // bound.
        (int Material, float Reach) BeginRow(WorldPlacement placement, WorldPrototype creation, WorldSolid solid, float scale) {
            var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            RecordGrip(
                holdable: (placement.Grip?.Holdable ?? defaultGrip),
                grantedByOverride: (placement.Grip is not null),
                material: material
            );
            return (material, ((CreationStampEmitter.RenderReach(document: creation.EngineDocument, scale: scale, fontFor: null) +
                ((solid.Margin > 0f) ? solid.Margin : 0f)) + InstanceBoundMargin));
        }
        void EmitCopy(SdfProgramBuilder target, WorldPrototype creation, WorldSolid solid, int material, float reach, FixedCreationStampTransform transform) {
            if (CreationStampEmitter.HasFieldBackedJitter(document: creation.EngineDocument)) {
                if (!ReferenceEquals(objA: target, objB: builder)) {
                    throw new ArgumentException(message: "A moving-root placement cannot carry a field-backed jitter shape.", paramName: nameof(definition));
                }

                if (CreationStampEmitter.EmitsNonFieldJitterContact(document: creation.EngineDocument)) {
                    _ = target.BeginInstance(boundCenter: transform.Origin.ToVector3(), boundRadius: reach);
                    CreationStampEmitter.EmitContact(target, creation.EngineDocument, transform, material, solid.Margin, omitFieldBackedJitter: true);
                    _ = target.EndInstance();
                }

                foreach (var jf in CreationStampEmitter.BuildFieldBackedJitterFields(document: creation.EngineDocument, transform: transform, margin: solid.Margin, materialId: material, unbounded: out _, worldBounds: out _)) {
                    extraFields.Add(item: jf);
                    extraBounds.Add(item: jf);
                }

                placementShapeCount += (creation.Document.Shapes?.Count ?? 0);

                return;
            }

            _ = target.BeginInstance(boundCenter: transform.Origin.ToVector3(), boundRadius: reach);
            CreationStampEmitter.EmitContact(target, creation.EngineDocument, transform, material, solid.Margin);
            _ = target.EndInstance();
            placementShapeCount += (creation.Document.Shapes?.Count ?? 0);
        }

        var program = builder.Build(replaces: previous?.m_program);

        WorldBootWork.Count(kind: WorldBootWork.ShapeBuilds);
        var evaluator = previous is null ? new SdfFieldEvaluator(program) :
            previous.m_evaluator.UpdateContact(previous.m_program, program);

        var moving = WorldColliderSet.Build(definition, movingOnly: true);
        var contactSpaces = new List<WorldContactSpace>(capacity: local.Count);
        var kitReach = KitReach(definition: definition);

        foreach (var (root, entry) in local) {
            var body = entry.Builder.Build();
            var exact = new SdfFieldEvaluator(program: body);
            var grid = CoverGrid(exact, body, tuning.GridCellSize);
            var localBounds = new SdfBoundsCache(field: exact);
            int[] materials = [.. entry.Materials];
            var query = new WorldContactSpace(root, exact, localBounds, materials);

            contactSpaces.Add(item: ((grid is null) ? query : new WorldContactSpace(root,
                new SdfBandedFieldEvaluator(exact: exact, grid: grid, contactReach: (kitReach + tuning.ContactSkin)), localBounds, materials, query)));
        }
        moving.PlaceSpaces(definition: definition, spaces: contactSpaces);
        var coverage = CoverGrid(evaluator, program, tuning.GridCellSize);
        if (coverage is not null && previous?.Grid is { } held) {
            var reach = SdfEditReach.Between(previous.m_program, program, kitReach + tuning.ContactSkin);
            _ = coverage.CarryPages(held, reach);
        }
        built = new WorldSolidField(
            evaluator: evaluator,
            grid: coverage,
            kitReach: kitReach,
            regions: (regions ?? []),
            placementShapeCount: placementShapeCount,
            program: program,
            census: WorldColliderSet.Measure(definition: definition),
            holdableGrantedByOverride: [.. holdableGrantedByOverride],
            holdableMaterials: [.. holdableMaterials],
            defaultGrip: defaultGrip,
            movingSolids: moving,
            tuning: tuning,
            extraFields: extraFields,
            extraBounds: extraBounds
        ) { m_emissions = emissions, ReusedEmissions = reused };

        return true;
    }

    /// <inheritdoc/>
    /// <remarks>A ray, not a nearest-point search: the field's own deterministic march reports the FIRST surface
    /// along the direction, which is what makes a grip immune to the nearer geometry beside it (the floor under a
    /// wall's foot, the underside of the ledge above). A hit inside geometry cannot arise from a grip that never
    /// lets itself embed, so no inside-out case is invented here. The march meets a net's strands as drawn, so the
    /// girth chooses nothing here. The march keeps no candidate list, so it borrows nothing from the scratch.</remarks>
    public bool TryHoldableSurfaceAlongDirection(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 girth, out FixedSurfaceAttachCandidate candidate, out bool grantedByOverride,
        ScratchContext scratch) {
        _ = scratch;
        candidate = default;
        grantedByOverride = false;

        if (!TryCast(
            candidate: out candidate,
            direction: in direction,
            maxDistance: maxDistance,
            origin: in origin
        )) {
            return false;
        }
        if (!Holdable(
            grantedByOverride: out grantedByOverride,
            material: candidate.ColliderIndex
        )) {
            candidate = default;
            grantedByOverride = false;

            return false;
        }

        return true;
    }
    /// <inheritdoc/>
    /// <remarks>The aim-assist cone is not honoured: a field has no candidate LIST to score bearings over, only the
    /// one surface its own march reaches. A caller wanting assisted aim against a field has to widen its own sweep.
    /// The march keeps no candidate list, so it borrows nothing from the scratch.</remarks>
    public bool TryNearestSurfaceAlongDirection(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 assistHalfAngle, out FixedSurfaceAttachCandidate candidate,
        ScratchContext scratch) {
        _ = assistHalfAngle;
        _ = scratch;

        return TryCast(
            candidate: out candidate,
            direction: in direction,
            maxDistance: maxDistance,
            origin: in origin
        );
    }
    /// <inheritdoc/>
    public bool TryUp(in FixedVector3 position, out FixedVector3 up) =>
        m_solver.TryUp(
            position: in position,
            up: out up
        );
    /// <summary>Reuses immutable authored solids with the population's live physical regions.</summary>
    public WorldSolidField WithRegions(IReadOnlyList<WorldFieldRegion> regions, FixedWorldCollision tuning, WorldColliderSet? movingSolids = null) =>
        new(
            program: m_program, evaluator: m_evaluator, grid: m_banded?.Grid, kitReach: m_kitReach, regions: regions,
            placementShapeCount: PlacementShapeCount, census: Census, tuning: tuning, holdableMaterials: m_holdableMaterials,
            holdableGrantedByOverride: m_holdableGrantedByOverride, defaultGrip: m_defaultGrip, movingSolids: (movingSolids ?? MovingSolids),
            extraFields: m_extraFields, extraBounds: m_extraBounds) { BuiltFrom = BuiltFrom, m_emissions = m_emissions, ReusedEmissions = ReusedEmissions };

    /// <summary>Re-wraps this field's already-compiled program with fresh solver scalars, reusing the wrapped
    /// <see cref="SdfFieldEvaluator"/> (safe to share by reference — it holds only an immutable instruction array) and
    /// the distance grid when the cell size is unchanged. A <c>SetCollision</c> edit touches only the collision tuning
    /// row, never the geometry the program bakes (screens and placements), so a slope/skin/probe/iteration tweak
    /// reuses the program instead of recompiling it; a new cell size bakes a new grid over the same program. The
    /// result is a distinct instance (per-revision immutability) so the install-time reference swap still bumps the
    /// revision.</summary>
    /// <param name="tuning">The recompiled collision tuning to adopt.</param>
    /// <returns>A new field over the same evaluator with the new scalars.</returns>
    public WorldSolidField WithTuning(FixedWorldCollision tuning) =>
        new(
            evaluator: m_evaluator,
            grid: (((m_banded is { } banded) && (banded.Grid.CellSize == tuning.GridCellSize))
            ? banded.Grid
            : CoverGrid(
                    cellSize: tuning.GridCellSize,
                    evaluator: m_evaluator,
                    program: m_program
                )),
            kitReach: m_kitReach,
            regions: m_regions,
            placementShapeCount: PlacementShapeCount,
            program: m_program,
            census: Census,
            holdableGrantedByOverride: m_holdableGrantedByOverride,
            holdableMaterials: m_holdableMaterials,
            defaultGrip: m_defaultGrip,
            movingSolids: MovingSolids,
            tuning: tuning,
            extraFields: m_extraFields,
            extraBounds: m_extraBounds
        ) { BuiltFrom = BuiltFrom, m_emissions = m_emissions, ReusedEmissions = ReusedEmissions };
}
