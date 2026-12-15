using System.Globalization;
using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// One group of a program's baked-mesh path, as <see cref="Plan{T}"/> forms it: the instances it selects, the frame its mesh
/// is stored in, the geometry it is keyed by (<see cref="SdfMeshGeometryBuilder"/>) and the box its first lattice covers.
/// <see cref="SdfMeshPathBake"/> bakes the groups this plans, and the mesh audit (<see cref="SdfMeshAudit"/>) plans the same
/// groups to find their stored meshes and the field each was sampled from.
/// <para>A dynamic group is the instances riding one slot, in that slot's frame; instances marked
/// <see cref="SdfInstanceRange.BakesSeparately"/> keep their own group while sharing that frame. A static group is one instance, or the
/// run of adjacent static instances of one bake union (<see cref="SdfInstanceRange.BakeUnion"/>), in world space; the
/// world group (<see cref="IsWorld"/>) is every segment no instance owns.</para>
/// </summary>
/// <param name="selector">The dynamic slot the group rides when non-negative; <c>-(index + 1)</c> of its first separate
/// instance otherwise; <see cref="WorldSelector"/> for the world group.</param>
/// <param name="dynamic">Whether the group bakes in its slot's frame.</param>
public class SdfMeshBakeGroup(int selector, bool dynamic) {
    /// <summary>The selector of the group of segments no instance owns, which the bake kernel samples with every instance
    /// masked out and the world segments kept. KEEP IN SYNC with sdf-mesh-bake.comp.hlsl.</summary>
    public const int WorldSelector = int.MinValue;

    private readonly List<int> m_instances = [];

    /// <summary>Gets the group's selector: its slot, <c>-(index + 1)</c> of its first separate instance, or
    /// <see cref="WorldSelector"/>.</summary>
    public int Selector { get; } = selector;
    /// <summary>Gets whether the group bakes in its slot's frame rather than in world space.</summary>
    public bool Dynamic { get; } = dynamic;

    /// <summary>Gets whether the group is the program's segments no instance owns.</summary>
    public bool IsWorld => (Selector == WorldSelector);
    internal int FieldInstructions { get; private set; }

    /// <summary>Gets the slot a dynamic group rides.</summary>
    public int Slot { get; private set; } = selector;
    /// <summary>Gets the instances a static group's run holds, from <c>-(Selector + 1)</c> on.</summary>
    public int Instances { get; internal set; } = 1;

    /// <summary>Gets the program ordinal of the first instance the group holds, or -1 for the world group, which holds
    /// none: the instance a host names the group's draw by.</summary>
    public int FirstInstance => ((m_instances.Count > 0) ? m_instances[0] : -1);
    /// <summary>Gets what the group is, as its emitter names it across programs: its first instance's part key
    /// (<see cref="SdfInstanceRange.Part"/>), zero for a group of no keyed object. Unlike <see cref="Selector"/>, which
    /// addresses the group within its own program, it stays the same when instances or slots before the group come or go.</summary>
    public ulong Part { get; private set; }

    /// <summary>Returns whether another program's group is bound where this one is: the same selector, kind, slot and
    /// instances, which a bake still running samples and the dresser binds, so only such a group keeps another's bake.</summary>
    /// <param name="other">The other group.</param>
    /// <returns>Whether the bindings agree.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    public bool SameBinding(SdfMeshBakeGroup other) {
        ArgumentNullException.ThrowIfNull(argument: other);

        return ((Selector == other.Selector) && (Dynamic == other.Dynamic) && (Slot == other.Slot) && (Instances == other.Instances) &&
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_instances).SequenceEqual(other: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: other.m_instances)));
    }
    /// <summary>Gets whether the group's shapes all carry glass materials (<see cref="SdfProgram.IsGlassRange"/>): its
    /// mesh draws in the glass pass over the opaque image rather than in the mesh pass, casts its authored shadow and lights no
    /// probe. A glass instance never bakes with an opaque one, so a static group is glass or opaque whole; a dynamic
    /// group is glass only while every instance riding its slot is, and the world group never is.</summary>
    public bool Glass { get; private set; }
    /// <summary>Gets whether the group's shapes all carry materials that cast no shadow
    /// (<see cref="SdfProgram.IsShadowlessRange"/>): its draws are drawn by every view and selected by no shadow drawing
    /// (<see cref="SdfMeshDraw.CastsNoShadow"/>). Such an instance never bakes with one that casts, so a static group casts
    /// or not whole; a dynamic group casts none only while no instance riding its slot casts, and the world group always
    /// casts.</summary>
    public bool CastsNoShadow { get; private set; }
    /// <summary>Gets the displacement a static group of a displaced instance is moved by as it is drawn
    /// (<see cref="SdfProgram.Displacements"/>), with the handle of the program the group was planned of; <see langword="null"/>
    /// for a group drawn as it was baked. A displaced instance bakes alone: no instance bakes with it.</summary>
    public SdfMeshDisplacement? Displacement { get; private set; }

    /// <summary>Gets each member of the group's union, in the group's frame: a static instance, a dynamic instance, or each
    /// part an instance declares (<see cref="SdfInstanceRange.Parts"/>). Each carries its bounding sphere, which a
    /// union of several sizes its lattice by, the finest feature it declares (<see cref="SdfInstanceRange.Detail"/>),
    /// which refines its lattice, and the box that refinement covers: the sphere's cube, narrowed to a static instance's
    /// own box where it declares one (<see cref="SdfInstanceRange.Box"/>), or a part's box. A group of more than one
    /// member bakes on a union's final lattice, static or dynamic alike.</summary>
    public List<(Vector3 Center, float Radius, float Detail, Vector3 Low, Vector3 High)> Members { get; } = [];

    // Derived from the same instructions the group's geometry keys. Replanning a tier keeps the separation geometry.
    internal List<(Vector3 Center, Vector3 Half, Quaternion Rotation, float Round)> Boxes { get; } = [];
    // The boxes of the members that are parts an instance declares (SdfInstanceRange.Parts), in the group's frame: support
    // each part's surface lies inside, which a coarse search keeps where its samples missed the part (SdfMeshPathBake.Refine).
    internal List<(Vector3 Low, Vector3 High)> PartBoxes { get; } = [];
    internal SdfMeshBakeSurface? Surface { get; private set; }
    internal Vector3? ChartSphereCenter { get; private set; }
    internal (Vector3 Low, Vector3 High)? ClosingBox { get; private set; }
    internal ReadOnlyMemory<(Vector3 Low, Vector3 High)> SiblingFaces { get; private set; }

    /// <summary>Gets the finest feature, in world units, any of the group's instances declares
    /// (<see cref="SdfInstanceRange.Detail"/>); zero for none.</summary>
    public float Detail { get; private set; }
    /// <summary>Gets the low corner of the box the group's detailed instances' bounds cover, in the group's frame: the
    /// region a lattice of one instance or slot refines toward <see cref="Detail"/>.</summary>
    public Vector3 DetailLow { get; private set; }
    /// <summary>Gets the high corner of the box the group's detailed instances' bounds cover, in the group's frame.</summary>
    public Vector3 DetailHigh { get; private set; }
    /// <summary>Gets the group's static instances' glyphs joined (<see cref="SdfInstanceRange.Glyphs"/>), in the group's
    /// frame: the box whose field is a bound its lattice refines cell by cell, at their detail; <see langword="null"/>
    /// for none.</summary>
    public SdfGlyphSpan? Glyphs { get; private set; }

    /// <summary>Gets the geometry the group bakes while its instances are appended: a world group's names its segments'
    /// materials as they are, an instance group's by their place in <see cref="MaterialOrder"/>.</summary>
    public SdfMeshGeometryBuilder Geometry { get; } = new(dynamic: dynamic);

    /// <summary>Gets the program ordinals of the instances the group holds, in program order; none for the world
    /// group.</summary>
    public IReadOnlyList<int> InstanceIndices => m_instances;
    /// <summary>Gets the instances every lattice of the group samples (<see cref="SdfMeshBakeRequest.Selection"/>):
    /// <see cref="InstanceIndices"/> as runs, set when the group is sealed, so the bake kernel's mask selects the instances
    /// the geometry hashed and the CPU excerpt reads, and never another instance riding the group's slot (one that bakes
    /// separately); none for the world group.</summary>
    public SdfMeshBakeSelection Selection { get; private set; } = SdfMeshBakeSelection.None;

    /// <summary>Gets what a skinned group's influences and rigid fallback read (<see cref="SdfMeshSkinSource"/>), taken
    /// from the program the group was planned from when it was sealed; <see langword="null"/> for a group whose geometry
    /// reads no slot besides its own.</summary>
    public SdfMeshSkinSource? Skin { get; private set; }

    /// <summary>Gets the geometry the group was sealed with, which keys its mesh.</summary>
    public SdfMeshGeometry Sealed { get; private set; }
    /// <summary>Gets the form the group was sealed with (<see cref="SdfMeshGeometryBuilder.Form"/>): its geometry without
    /// the poses of the slots besides its own.</summary>
    public UInt128 Form { get; private set; }
    /// <summary>Returns the form the group would seal at another tier, held to its rungs as its own is
    /// (<see cref="FinestTier"/>, <see cref="CoarsestTier"/>): its shape with that tier and its operands keyed where they
    /// snap at that tier's cell. No instruction is hashed again, so a ladder of rungs is asked of the store at the cost
    /// of its operands.</summary>
    /// <param name="tier">The tier asked.</param>
    /// <param name="transforms">The frame's dynamic transforms the operands are keyed at.</param>
    /// <returns>The form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transforms"/> is <see langword="null"/>.</exception>
    public UInt128 FormAt(int tier, IReadOnlyList<DynamicTransform> transforms) {
        var held = SdfMeshTier.Clamp(coarsest: CoarsestTier, finest: FinestTier, tier: tier);

        return Geometry.FormAt(cell: SdfMeshTier.Cell(tier: held), tier: held, transforms: transforms);
    }
    /// <summary>Gets the group's geometry at its floor tier (<see cref="SealedAt"/>): what every rung of its ladder shares
    /// but the tier, which names the ladder whatever tier the group was planned at; <see langword="null"/> before the group
    /// is sealed and for a group that reads an operand.</summary>
    public SdfMeshGeometry? LadderKey { get; private set; }
    /// <summary>Returns the geometry the group would seal at another tier, held to its rungs as its own is, or
    /// <see langword="null"/> for a group that reads an operand, whose snapped pose moves with the tier's cell, so only
    /// planning it again answers.</summary>
    /// <param name="tier">The tier asked.</param>
    /// <returns>The geometry, or <see langword="null"/>.</returns>
    public SdfMeshGeometry? SealedAt(int tier) =>
        (Geometry.ReadsOperands ? null : Geometry.GeometryAt(tier: SdfMeshTier.Clamp(coarsest: CoarsestTier, finest: FinestTier, tier: tier)));
    /// <summary>Gets the group's shape: what its geometry hashes before its tier and its operands' poses join it, so a
    /// group planned again at another tier, or whose operand moved, keeps its shape, and a group whose instructions,
    /// members or box an edit changed takes another.</summary>
    public UInt128 Shape { get; private set; }

    /// <summary>Gets the materials the group's shapes carry, in the order its geometry numbers them.</summary>
    public int[] MaterialOrder { get; private set; } = [];

    /// <summary>Gives the group the material ids a later program numbers its shapes with, place for place: the geometry
    /// names each material by its place (<see cref="SdfMeshGeometryBuilder.Materials"/>), so the group's geometry and form
    /// stay as they were.</summary>
    /// <param name="materials">The ids, as many as <see cref="MaterialOrder"/> holds.</param>
    /// <exception cref="ArgumentNullException"><paramref name="materials"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="materials"/> holds another count of ids.</exception>
    protected void Renumber(int[] materials) {
        ArgumentNullException.ThrowIfNull(argument: materials);

        if (materials.Length != MaterialOrder.Length) {
            throw new ArgumentException(message: $"A group of {MaterialOrder.Length} materials is renumbered by as many ids, not {materials.Length}.", paramName: nameof(materials));
        }

        MaterialOrder = materials;
    }

    /// <summary>Gets the first slot of <see cref="PoseRows"/>.</summary>
    public int PoseFirst { get; private set; }

    /// <summary>Gets the poses the group bakes through (<see cref="SdfMeshGeometryBuilder.StagePoseRows"/>): the turn from
    /// world axes into its frame where its geometry keys it, then from its first slot three rows a slot as the
    /// dynamic-transform table lays one out, each row hashed into its geometry as staged, so its samples never read the
    /// frame's transforms and its mesh is a function of its geometry, whatever frame each lattice dispatches in. A slot
    /// between two the group reads holds the identity.</summary>
    public Vector4[] PoseRows { get; private set; } = [];

    /// <summary>Gets the snapshots the group bakes through, each with its field's handle in the program the group's lattices
    /// sample (<see cref="SdfProgram.SampledFields"/>): what its geometry hashed (<see cref="SdfMeshGeometryBuilder.Sampled"/>),
    /// which a bake job writes into the table its kernel reads, so its samples never read another snapshot.</summary>
    public (int Handle, SdfSampledSnapshot Snapshot)[] SampledSnapshots { get; private set; } = [];

    /// <summary>Takes what a group another program planned at this group's place with the same geometry read of that
    /// program beyond the geometry: its snapshots and displacement, whose handles are that program's, its field's
    /// instruction count, and the flags its materials set (<see cref="Glass"/>, <see cref="CastsNoShadow"/>). A group kept
    /// from one program into the next samples, prices and draws as the next program's plan of it does; glass is in the
    /// geometry, so a kept group's never moves, while the shadow flag is the draw's alone and may.</summary>
    /// <param name="planned">The group the next program planned.</param>
    /// <exception cref="ArgumentNullException"><paramref name="planned"/> is <see langword="null"/>.</exception>
    internal void AdoptPlanned(SdfMeshBakeGroup planned) {
        ArgumentNullException.ThrowIfNull(argument: planned);

        SampledSnapshots = planned.SampledSnapshots;
        Displacement = planned.Displacement;
        FieldInstructions = planned.FieldInstructions;
        Glass = planned.Glass;
        CastsNoShadow = planned.CastsNoShadow;
    }

    /// <summary>Gets or sets the low corner of the group's box: its members' bounds when planned, then what the bake's
    /// lattices narrow it to.</summary>
    public Vector3 Low { get; set; }
    /// <summary>Gets or sets the high corner of the group's box.</summary>
    public Vector3 High { get; set; }
    /// <summary>Gets the low corner of the box the group was planned with, before its glyph cell grew it
    /// (<see cref="GlyphCell"/>) and any lattice narrowed <see cref="Low"/>:
    /// the box a plan of the same instances at another sampled set or pose covers (<see cref="Refresh{T}"/>).</summary>
    public Vector3 PlannedLow { get; private set; }
    /// <summary>Gets the high corner of the box the group was planned with.</summary>
    public Vector3 PlannedHigh { get; private set; }
    /// <summary>Gets whether a member's bound passed the reach, so the group's box, and its geometry, hold the reach.</summary>
    public bool Clamped { get; internal set; }
    /// <summary>Gets whether the group's box is fitted to its surface: every instance it holds declares so
    /// (<see cref="SdfInstanceRange.Fitted"/>), and <see cref="Low"/> and <see cref="High"/> were planned as the box
    /// its members' boxes span rather than its bounds' cube. The bake contours such a group over that box as it
    /// stands, with no lattice searching it for the surface.</summary>
    public bool Fitted { get; private set; }

    /// <summary>Gets the tier the group bakes at (<see cref="SdfMeshTier"/>): the one its planner asked for, held between
    /// <see cref="FinestTier"/> and <see cref="CoarsestTier"/>, whose cell floors every spacing its refinement aims for.
    /// Part of the sealed geometry.</summary>
    public int Tier { get; private set; }
    /// <summary>Gets the finest tier that changes the group's mesh as sealed: the rung at or under the finest spacing any
    /// member asks (<see cref="SdfMeshTier.Finest"/>), at the group's <see cref="ScaleSteps"/>
    /// (<see cref="FinestTierAt"/>).</summary>
    public int FinestTier { get; private set; }
    /// <summary>Gets the steps the group's slot scale moved the bake's metre spacings by when it was sealed
    /// (<see cref="SdfMeshTier.ScaleSteps"/>): a dynamic group's slot's, zero for any other. Part of the sealed geometry
    /// and form where it is not zero.</summary>
    public int ScaleSteps { get; private set; }
    /// <summary>Gets the length, in the group's lattice units, of a metre the bake states a spacing in, at its
    /// <see cref="ScaleSteps"/> (<see cref="SdfMeshTier.Metre"/>).</summary>
    public float Metre => SdfMeshTier.Metre(scaleSteps: ScaleSteps);
    // The finest spacing the group's instances declare (Detail, a member's detail, its glyphs'), in its lattice units;
    // infinity for none. Set when sealed.
    private float m_declaredFinest = float.PositiveInfinity;

    /// <summary>Returns the finest tier that would change the group's mesh were it sealed at a scale's steps: the rung at
    /// or under the finer of the spacing its instances declare and <see cref="SdfMeshPathBake.FineCell"/> at those steps'
    /// metre. The demand asks it at the steps the group's slot stands at now, so a body scaled up can be asked a tier
    /// finer than the one it was sealed with.</summary>
    /// <param name="scaleSteps">The steps (<see cref="SdfMeshTier.ScaleSteps"/>).</param>
    /// <returns>The tier.</returns>
    public int FinestTierAt(int scaleSteps) =>
        SdfMeshTier.Finest(spacing: MathF.Min(x: (SdfMeshPathBake.FineCell * SdfMeshTier.Metre(scaleSteps: scaleSteps)), y: m_declaredFinest));
    /// <summary>Gets the coarsest tier that changes the group's mesh: the last rung whose cell still fits a few times
    /// along its planned box (<see cref="SdfMeshTier.Coarsest"/>), at or past <see cref="FloorTier"/>.</summary>
    public int CoarsestTier { get; private set; }
    /// <summary>Gets the group's floor tier: the first rung at or past its unrefined final lattice's cell
    /// (<see cref="SdfMeshTier.Floor"/>). A tier past it coarsens the lattice itself.</summary>
    public int FloorTier { get; private set; }
    /// <summary>Gets whether the group bakes at or past its floor tier, so its own product is its floor and it holds no
    /// finer detail than one.</summary>
    public bool AtFloor => (Tier >= FloorTier);
    /// <summary>Gets the cell the bake's lettering stroke rule thickens the group's glyphs to (<c>sdfGlyph</c>): its
    /// tier's cell (<see cref="SdfMeshTier.Cell"/>) for a group holding a glyph, which every lattice of the group carries
    /// (<see cref="SdfMeshBakeRequest.Glyphs"/>), so its coarse and fine samples read one field; zero for any other
    /// group.</summary>
    public float GlyphCell { get; private set; }

    /// <summary>Plans the groups of a program: one per dynamic slot and per run of static instances baked together (one
    /// rigid copy), unions of several static shapes first, so among groups the demand points rank alike their long
    /// lattices and contours lead each frame's round, and the group of the segments no instance owns last. Each is sealed: its geometry, materials and poses fixed.</summary>
    /// <typeparam name="T">The group type the caller keeps.</typeparam>
    /// <param name="program">The program.</param>
    /// <param name="transforms">The frame's dynamic transforms.</param>
    /// <param name="farDistance">The frame's far distance, which clamps a bound past it.</param>
    /// <param name="create">Makes a group of a selector and whether it is dynamic.</param>
    /// <param name="sampled">The frame's sampled set; the program's own (<see cref="SdfProgram.Sampled"/>) when
    /// <see langword="null"/>.</param>
    /// <param name="tier">The tier each group bakes at (<see cref="SdfMeshTier"/>), asked of the group once its box,
    /// members and slot are set and before it is sealed, and held to the rungs that change its mesh; a residency's bake
    /// passes the tier its demand points ask, and <see langword="null"/> plans each group at its finest tier, the
    /// geometry's own detail, as an offline plan does.</param>
    /// <returns>The groups, in the order the bake takes them.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/>, <paramref name="transforms"/> or
    /// <paramref name="create"/> is <see langword="null"/>.</exception>
    public static List<T> Plan<T>(SdfProgram program, IReadOnlyList<DynamicTransform> transforms, float farDistance, Func<int, bool, T> create, SdfSampledSet? sampled = null, Func<SdfMeshBakeGroup, int>? tier = null) where T : SdfMeshBakeGroup {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentNullException.ThrowIfNull(argument: create);

        sampled ??= program.Sampled;
        return Ordered(
            create: create,
            groups: PlanGroups(create: create, farDistance: farDistance, program: program, sampled: sampled, instances: null, tier: tier, transforms: transforms),
            program: program,
            reach: Reach(farDistance: farDistance),
            sampled: sampled,
            tier: tier,
            transforms: transforms
        );
    }
    /// <summary>Plans again, at a frame's transforms and sampled set, the groups of a plan <see cref="Plan{T}"/> made of the
    /// same program at other transforms, snapshots or demand that a caller cannot keep as they stand: each group the
    /// predicate names (a dynamic group's box, poses and geometry read the transforms; a static or world group's geometry
    /// reads a slot (<see cref="SdfMeshGeometryBuilder.ReadsSlots"/>) or its tier moved), and every group whose geometry
    /// hashed a snapshot the set no longer holds (<see cref="SdfMeshGeometryBuilder.SampledMatches"/>), whatever the
    /// predicate says. Which groups a program has, the instances each holds and their order read neither, so each group
    /// planned again is the one <see cref="Plan{T}"/> makes at the frame's transforms, set and tiers, at its place in the
    /// list; every other group stays as it was planned.</summary>
    /// <typeparam name="T">The group type the caller keeps.</typeparam>
    /// <param name="groups">The plan, changed in place.</param>
    /// <param name="program">The program the plan was made of.</param>
    /// <param name="transforms">The frame's dynamic transforms.</param>
    /// <param name="farDistance">The far distance the plan was made at.</param>
    /// <param name="stale">Whether the caller needs a group planned again.</param>
    /// <param name="create">Makes a group of a selector and whether it is dynamic.</param>
    /// <param name="sampled">The frame's sampled set.</param>
    /// <param name="tier">The tier each replanned group bakes at, as <see cref="Plan{T}"/> takes it.</param>
    /// <returns>How many groups were planned again.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static int Refresh<T>(List<T> groups, SdfProgram program, IReadOnlyList<DynamicTransform> transforms, float farDistance, Func<T, bool> stale, Func<int, bool, T> create, SdfSampledSet sampled, Func<SdfMeshBakeGroup, int>? tier = null) where T : SdfMeshBakeGroup {
        ArgumentNullException.ThrowIfNull(argument: groups);
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentNullException.ThrowIfNull(argument: stale);
        ArgumentNullException.ThrowIfNull(argument: create);
        ArgumentNullException.ThrowIfNull(argument: sampled);

        var reach = Reach(farDistance: farDistance);
        var refreshed = 0;
        // The instances of the dynamic groups planned again, each group's own: a slot's other groups, which bake
        // separately, stay as they were planned, and the program's other instances are never visited.
        List<int>? instances = null;
        HashSet<int>? selectors = null;

        for (var index = 0; (index < groups.Count); index++) {
            var group = groups[index];
            var resampled = !group.Geometry.SampledMatches(sampled: sampled);

            if (!resampled && !stale(arg: group)) { continue; }
            if (group.Dynamic) {
                (instances ??= []).AddRange(collection: group.m_instances);
                (selectors ??= []).Add(item: group.Selector);

                continue;
            }

            groups[index] = (group.IsWorld
                ? WorldGroup(create: create, program: program, reach: reach, sampled: sampled, tier: tier, transforms: transforms)!
                : Replanned(create: create, group: group, program: program, reach: reach, sampled: sampled, tier: tier, transforms: transforms));
            refreshed++;
        }

        if (instances is null) { return refreshed; }

        // A plan visits instances in program order, which decides a group's members and geometry.
        instances.Sort();

        var planned = PlanGroups(create: create, farDistance: farDistance, program: program, sampled: sampled, instances: instances, tier: tier, transforms: transforms);
        var bySelector = new Dictionary<int, T>(capacity: planned.Count);

        foreach (var group in planned) { bySelector[group.Selector] = group; }
        for (var index = 0; (index < groups.Count); index++) {
            if (groups[index].Dynamic && selectors!.Contains(item: groups[index].Selector) && bySelector.TryGetValue(key: groups[index].Selector, value: out var group)) {
                groups[index] = group;
                refreshed++;
            }
        }

        return refreshed;
    }

    // A static group planned again at a frame's transforms: the same instances, members and box, its geometry appended
    // anew.
    private static T Replanned<T>(T group, SdfProgram program, IReadOnlyList<DynamicTransform> transforms, SdfSampledSet sampled, float reach, Func<int, bool, T> create, Func<SdfMeshBakeGroup, int>? tier) where T : SdfMeshBakeGroup {
        var replanned = create(arg1: group.Selector, arg2: false);

        replanned.Instances = group.Instances;
        replanned.Part = group.Part;
        // The planned box: a group the bake has begun has narrowed Low and High to the surface it last sampled, which a
        // moved field can leave.
        replanned.Low = group.PlannedLow;
        replanned.High = group.PlannedHigh;
        replanned.Glass = group.Glass;
        replanned.CastsNoShadow = group.CastsNoShadow;
        replanned.Displacement = group.Displacement;
        replanned.Clamped = group.Clamped;
        replanned.Fitted = group.Fitted;
        replanned.Detail = group.Detail;
        replanned.DetailLow = group.DetailLow;
        replanned.DetailHigh = group.DetailHigh;
        replanned.Glyphs = group.Glyphs;
        replanned.Members.AddRange(collection: group.Members);
        replanned.PartBoxes.AddRange(collection: group.PartBoxes);
        replanned.Boxes.AddRange(collection: group.Boxes);
        replanned.Surface = group.Surface;
        replanned.ChartSphereCenter = group.ChartSphereCenter;
        replanned.ClosingBox = group.ClosingBox;
        replanned.SiblingFaces = group.SiblingFaces;

        foreach (var index in group.m_instances) {
            replanned.m_instances.Add(item: index);
            replanned.Geometry.AppendInstance(instance: index, program: program, sampled: sampled, transforms: transforms);
        }

        if (replanned.Clamped) { replanned.Geometry.AppendReach(reach: reach); }
        replanned.Seal(program: program, tier: tier, transforms: transforms);

        return replanned;
    }

    /// <summary>Plans the groups of some of a program's instances, as <see cref="Plan{T}"/> plans them, and the group of
    /// the segments no instance owns when asked: a plan of what a change of the program reaches, whose cost is those
    /// instances' and never the program's (the world group's excepted, which reads every instruction).</summary>
    /// <typeparam name="T">The group type the caller keeps.</typeparam>
    /// <param name="program">The program.</param>
    /// <param name="instances">The instances, ascending, each group's whole: every instance of a static run that bakes
    /// together, and every instance riding a dynamic slot that bakes with its slot.</param>
    /// <param name="world">Whether to plan the group of the segments no instance owns.</param>
    /// <param name="transforms">The frame's dynamic transforms.</param>
    /// <param name="farDistance">The frame's far distance, which clamps a bound past it.</param>
    /// <param name="create">Makes a group of a selector and whether it is dynamic.</param>
    /// <param name="sampled">The frame's sampled set.</param>
    /// <param name="tier">The tier each group bakes at, as <see cref="Plan{T}"/> takes it.</param>
    /// <returns>The groups, in the order of their first instances, the world group last.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static List<T> PlanInstances<T>(SdfProgram program, IReadOnlyList<int> instances, bool world, IReadOnlyList<DynamicTransform> transforms, float farDistance, Func<int, bool, T> create, SdfSampledSet sampled, Func<SdfMeshBakeGroup, int>? tier = null) where T : SdfMeshBakeGroup {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: instances);
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentNullException.ThrowIfNull(argument: create);
        ArgumentNullException.ThrowIfNull(argument: sampled);

        var groups = PlanGroups(create: create, farDistance: farDistance, instances: instances, program: program, sampled: sampled, tier: tier, transforms: transforms);

        if (world && (WorldGroup(create: create, program: program, reach: Reach(farDistance: farDistance), sampled: sampled, tier: tier, transforms: transforms) is { } planned)) {
            groups.Add(item: planned);
        }
        return groups;
    }

    private static float Reach(float farDistance) => MathF.Max(x: 1f, y: farDistance);
    // Plans every group, or with `instances` the groups of those instances alone (ascending, each a whole group's: a static
    // run's instances, a slot's instances baked together, or one baked separately), each sealed and listed at its first
    // instance.
    private static List<T> PlanGroups<T>(SdfProgram program, IReadOnlyList<DynamicTransform> transforms, SdfSampledSet sampled, float farDistance, IReadOnlyList<int>? instances, Func<int, bool, T> create, Func<SdfMeshBakeGroup, int>? tier) where T : SdfMeshBakeGroup {
        var groups = new List<T>();
        var bySlot = new Dictionary<int, T>();
        var all = program.Instances;
        var reach = Reach(farDistance: farDistance);
        // The static group the last instance joined, which a following instance that bakes with its previous one extends
        // while the run stays unbroken.
        T? staticRun = null;
        var count = (instances?.Count ?? all.Count);

        for (var at = 0; (at < count); at++) {
            var index = (instances?[at] ?? at);
            var instance = all[index];

            if (!instance.Active) { continue; }

            var radius = (float.IsFinite(f: instance.Radius) ? MathF.Min(x: instance.Radius, y: reach) : reach);
            // A dynamic bound is a sphere about the slot's position offset along world axes; about the slot's origin in its
            // own frame, its center is that offset turned back by the slot's orientation in this frame.
            // An explicitly slot-local bound already lies in that frame, whatever pose the owner starts in.
            // Round the world-axis offset after carrying it through the same turn the bake's shader reads.
            var center = ((instance.IsDynamic && !instance.BoundInSlotFrame)
                ? Rounded(value: Vector3.Transform(value: instance.Center, rotation: SdfMeshGeometryBuilder.BoundTurnOf(slot: instance.Slot, transforms: transforms)))
                : instance.Center);
            var glass = program.IsGlassRange(end: instance.End, first: instance.First);
            var shadowless = program.IsShadowlessRange(end: instance.End, first: instance.First);
            T group;

            if (instance.IsDynamic && instance.BakesSeparately) {
                group = create(-(index + 1), true);
                group.Slot = instance.Slot;
                group.Low = (center - new Vector3(radius));
                group.High = (center + new Vector3(radius));
                group.Glass = glass;
                group.CastsNoShadow = shadowless;
                groups.Add(group);
            } else if (instance.IsDynamic) {
                if (!bySlot.TryGetValue(key: instance.Slot, value: out group!)) {
                    group = create(arg1: instance.Slot, arg2: true);
                    group.Low = (center - new Vector3(value: radius));
                    group.High = (center + new Vector3(value: radius));
                    group.Glass = glass;
                    group.CastsNoShadow = shadowless;
                    bySlot.Add(key: instance.Slot, value: group);
                    groups.Add(item: group);
                } else {
                    group.Low = Vector3.Min(value1: group.Low, value2: (center - new Vector3(value: radius)));
                    group.High = Vector3.Max(value1: group.High, value2: (center + new Vector3(value: radius)));
                    group.Glass &= glass;
                    group.CastsNoShadow &= shadowless;
                }
            } else if ((instance.BakeUnion >= 0) && (instance.Displacement is null) && (staticRun is { } run) && !glass && !run.Glass && (shadowless == run.CastsNoShadow) && (run.Displacement is null) && ((-(run.Selector + 1) + run.Instances) == index) && (all[(index - 1)].BakeUnion == instance.BakeUnion)) {
                var (low, high) = StaticBound(instance: instance, radius: radius);

                group = run;
                group.Instances++;
                group.Low = Vector3.Min(value1: group.Low, value2: low);
                group.High = Vector3.Max(value1: group.High, value2: high);
            } else {
                var (low, high) = StaticBound(instance: instance, radius: radius);

                group = create(arg1: -(index + 1), arg2: false);
                group.Low = low;
                group.High = high;
                group.Glass = glass;
                group.CastsNoShadow = shadowless;
                group.Displacement = ((instance.Displacement is null) ? null : DisplacementOf(program: program, instance: index));
                groups.Add(item: group);
            }
            if (!instance.IsDynamic) {
                var (low, high) = StaticBound(instance: instance, radius: radius);

                if (instance.Parts.Count > 0) {
                    AddStaticMembers(group: group, instance: instance, low: low, high: high);
                } else {
                    if (instance.Box is { } box) {
                        low = Vector3.Min(value1: high, value2: Vector3.Max(value1: low, value2: box.Low));
                        high = Vector3.Max(value1: low, value2: Vector3.Min(value1: high, value2: box.High));
                    }
                    group.Members.Add(item: (instance.Center, radius, instance.Detail, low, high));
                }
                group.ReadBoxes(instance: instance, program: program);
                if (instance.Glyphs is { } glyphs) { group.Glyphs = ((group.Glyphs is { } held) ? held.Join(other: glyphs) : glyphs); }
            }
            if (instance.Detail > 0f) {
                var low = (center - new Vector3(value: radius));
                var high = (center + new Vector3(value: radius));
                var first = (group.Detail <= 0f);

                group.DetailLow = (first ? low : Vector3.Min(value1: group.DetailLow, value2: low));
                group.DetailHigh = (first ? high : Vector3.Max(value1: group.DetailHigh, value2: high));
                group.Detail = (first ? instance.Detail : MathF.Min(x: group.Detail, y: instance.Detail));
            }
            staticRun = (instance.IsDynamic ? null : group);
            // A bound past the reach bakes over the reach instead, which the geometry then holds.
            group.Clamped |= (radius != instance.Radius);
            if (group.m_instances.Count == 0) { group.Part = instance.Part; }
            group.ClosingBox = ((group.m_instances.Count == 0) && instance.HasClosingBox) ? instance.Box : null;
            group.SiblingFaces = group.ClosingBox.HasValue ? instance.SiblingFaces : default;
            group.m_instances.Add(item: index);
            group.Geometry.AppendInstance(instance: index, program: program, sampled: sampled, transforms: transforms);
            if (instance.IsDynamic) {
                AddDynamicMembers(center: center, group: group, instance: instance, radius: radius);
            }
        }

        foreach (var group in groups) {
            if (group.Clamped) { group.Geometry.AppendReach(reach: reach); }
            group.Fit(program: program);
            group.Seal(program: program, tier: tier, transforms: transforms);
        }

        return groups;
    }

    // A long box can fall between the coarse samples along its thin axis. Keep a cell beyond the
    // faces the search would clip. A single large radius can clamp the whole union, even where the
    // boxes and folded copies themselves are in reach. In that case keep just their known support
    // inside the planned bounds, without expanding the lattice to a loose sphere.
    internal void KeepBoxSupport(Vector3 cell, ref Vector3 low, ref Vector3 high) {
        if (Boxes.Count == 0 && (Dynamic || !Clamped || PartBoxes.Count == 0)) { return; }

        var boxLow = new Vector3(float.PositiveInfinity);
        var boxHigh = new Vector3(float.NegativeInfinity);
        foreach (var (center, half, rotation, _) in Boxes) {
            var extent = SdfMeshBox.Turned(Vector3.Zero, half, rotation, Vector3.Zero).AxisHalf;

            boxLow = Vector3.Min(boxLow, center - extent);
            boxHigh = Vector3.Max(boxHigh, center + extent);
        }

        if (Clamped) {
            // AddStaticMembers already intersects these copies with their instance's limited reach.
            foreach (var (partLow, partHigh) in PartBoxes) {
                boxLow = Vector3.Min(boxLow, partLow);
                boxHigh = Vector3.Max(boxHigh, partHigh);
            }
            boxLow = Vector3.Max(PlannedLow, boxLow);
            boxHigh = Vector3.Min(PlannedHigh, boxHigh);
            if (boxLow.X > boxHigh.X || boxLow.Y > boxHigh.Y || boxLow.Z > boxHigh.Z) { return; }
        }

        for (var axis = 0; axis < 3; axis++) {
            if (boxLow[axis] > low[axis] && boxHigh[axis] < high[axis]) { continue; }

            var supportLow = boxLow[axis];
            var supportHigh = boxHigh[axis];
            if (!Clamped) {
                foreach (var member in Members) {
                    supportLow = MathF.Min(supportLow, member.Low[axis]);
                    supportHigh = MathF.Max(supportHigh, member.High[axis]);
                }
            }
            var from = supportLow - cell[axis];
            var to = supportHigh + cell[axis];
            low[axis] = MathF.Min(low[axis], Clamped ? MathF.Max(PlannedLow[axis], from) : from);
            high[axis] = MathF.Max(high[axis], Clamped ? MathF.Min(PlannedHigh[axis], to) : to);
        }
    }

    // A straight box chain has an exact slab between each pair of offset faces. Appends the instance's boxes that stay
    // whole in the union the bake contours, each in world axes. A box is a Box shape that hard-unions into its scope after
    // a pose of translations, rotations and uniform scales alone (the builder's stamp prefix and the shape's own pose), so
    // one instance holds many: a creation emitted as one scoped instance draws each shape on a segment of its own
    // (ResetPoint). Anything else that moves the point before a shape, or edits the field its scope has accumulated, leaves
    // the faces unproved, so the boxes it reaches are not kept. A scope that pops by other than Union cuts or blends its
    // boxes into the scope around it, so its boxes go with it.
    // The invariant is that a kept box's faces are the shape's faces in world axes; this one pass over the stream is the
    // only door a box enters the group by.
    private void ReadBoxes(SdfInstanceRange instance, SdfProgram program) {
        var boxes = Boxes;
        var instructions = program.Instructions;
        var scopes = default(List<int>);
        SdfMeshBakeSurface? surface = null;
        var readsSurfaces = SdfMeshBakeReport.ReadsSurfaces;
        var floor = boxes.Count;
        var center = Vector3.Zero;
        var rotation = Quaternion.Identity;
        var scale = 1f;
        var rigid = true;
        var shaped = false;
        // Whether the chain since its last shape (or reset) holds an op that is no pose and drew no shape yet: it warps
        // the shape that follows, or else it edits the field, which the next structural op shows.
        var edited = false;

        for (var at = instance.First; (at < instance.End); at++) {
            var instruction = instructions[at];

            switch (instruction.Op) {
                case SdfOp.ResetPoint: {
                        Settle();
                        (center, rotation, scale, rigid, shaped) = (Vector3.Zero, Quaternion.Identity, 1f, true, false);
                        break;
                    }
                case SdfOp.Translate: {
                        center += Vector3.Transform(value: (scale * new Vector3(instruction.Data0.X, instruction.Data0.Y, instruction.Data0.Z)), rotation: rotation);
                        break;
                    }
                case SdfOp.Rotate: {
                        rotation = Quaternion.Normalize(value: (rotation * Quaternion.Normalize(value: new Quaternion(instruction.Data0.X, instruction.Data0.Y, instruction.Data0.Z, instruction.Data0.W))));
                        break;
                    }
                case SdfOp.Scale: {
                        var factor = instruction.Data0;

                        if ((factor.X > 0f) && (factor.X == factor.Y) && (factor.Y == factor.Z)) { scale *= factor.X; } else { rigid = false; }

                        break;
                    }
                case SdfOp.PushField: {
                        Settle();
                        (scopes ??= []).Add(item: boxes.Count);
                        break;
                    }
                case SdfOp.PopField: {
                        Settle();
                        if (scopes is not { Count: > 0 }) { break; }

                        var start = scopes[^1];

                        scopes.RemoveAt(index: (scopes.Count - 1));
                        if (instruction.Blend != (uint)SdfBlendOp.Union) { boxes.RemoveRange(index: start, count: (boxes.Count - start)); }

                        break;
                    }
                case SdfOp.ShapeBlend: {
                        edited = false;
                        shaped = true;
                        if (rigid && readsSurfaces) {
                            var blend = (SdfBlendOp)instruction.Blend;

                            if ((instruction.Shape == (uint)SdfShapeType.Box) && (blend == SdfBlendOp.Intersection) && (instruction.Data0.W == 0f)) {
                                (surface ??= new()).Cuts.Add(item: (center, scale * new Vector3(instruction.Data0.X, instruction.Data0.Y, instruction.Data0.Z), Quaternion.Conjugate(rotation)));
                            } else if (instruction.Shape == (uint)SdfShapeType.Sphere) {
                                if ((blend == SdfBlendOp.Union) || (blend == SdfBlendOp.Subtraction)) {
                                    (surface ??= new()).AddSphere(center: center, radius: (scale * instruction.Data0.X), subtracts: (blend == SdfBlendOp.Subtraction));
                                }
                            }
                        }
                        if (!rigid || instruction.Detail || (instruction.Shape != (uint)SdfShapeType.Box) || (instruction.Blend != (uint)SdfBlendOp.Union)) { break; }

                        var half = (scale * new Vector3(instruction.Data0.X, instruction.Data0.Y, instruction.Data0.Z));
                        var round = (scale * instruction.Data0.W);

                        if (round < float.Min(half.X, float.Min(half.Y, half.Z))) { boxes.Add(item: (center, half, rotation, round)); }

                        break;
                    }
                default: {
                        rigid = false;
                        if (shaped) { Drop(); } else { edited = true; }

                        break;
                    }
            }
        }
        Settle();
        ChartSphereCenter = (m_instances.Count == 0) ? surface?.SphereCenter : null;
        Surface = ((m_instances.Count == 0) && (surface is { HasClasses: true })) ? surface : null;

        // A chain whose non-pose ops drew no shape edited the field its scope holds.
        void Settle() {
            if (edited) { Drop(); }
            edited = false;
        }
        // Forgets the boxes the open scope holds, which an edit of its field has moved.
        void Drop() {
            var start = ((scopes is { Count: > 0 }) ? scopes[^1] : floor);

            boxes.RemoveRange(index: start, count: (boxes.Count - start));
        }
    }
    // Gives a group whose every instance is fitted to its surface (SdfInstanceRange.Fitted) the box its members' boxes
    // span, in place of its bounds' cube. A group clamped to the reach, or with no member, keeps the cube.
    // A static instance's bound in world axes: its sphere's cube, held to its box where the instance closes its field with
    // that box (SdfInstanceRange.HasClosingBox), since nothing of its field lies outside it. A source tile's sphere holds its
    // box's corners, so its cube is the box's diagonal wide, and a demand measured to it reads the tile as near as that.
    private static (Vector3 Low, Vector3 High) StaticBound(SdfInstanceRange instance, float radius) {
        var low = (instance.Center - new Vector3(value: radius));
        var high = (instance.Center + new Vector3(value: radius));

        if (instance.HasClosingBox && (instance.Box is { } box)) {
            low = Vector3.Min(value1: high, value2: Vector3.Max(value1: low, value2: box.Low));
            high = Vector3.Max(value1: low, value2: Vector3.Min(value1: high, value2: box.High));
        }
        return (low, high);
    }
    private void Fit(SdfProgram program) {
        if (Clamped || (Members.Count == 0)) { return; }
        foreach (var instance in m_instances) {
            if (!program.Instances[instance].Fitted) { return; }
        }

        var low = new Vector3(value: float.PositiveInfinity);
        var high = new Vector3(value: float.NegativeInfinity);

        foreach (var member in Members) {
            low = Vector3.Min(value1: low, value2: member.Low);
            high = Vector3.Max(value1: high, value2: member.High);
        }
        Low = low;
        High = high;
        Fitted = true;
    }
    // A static instance's members of its group's union lattice, in world axes: each part it declares, its box held to the
    // instance's bound cube (low..high), so a creation emitted as one instance refines each shape's box at its own detail.
    private static void AddStaticMembers(SdfMeshBakeGroup group, SdfInstanceRange instance, Vector3 low, Vector3 high) {
        foreach (var part in instance.Parts) {
            // A part reaches no further than its instance's bound, which the instance's whole field lies inside.
            var partLow = Vector3.Min(value1: high, value2: Vector3.Max(value1: low, value2: part.Low));
            var partHigh = Vector3.Max(value1: partLow, value2: Vector3.Min(value1: high, value2: part.High));
            var reach = (0.5f * (partHigh - partLow));

            group.Members.Add(item: ((partLow + reach), reach.Length(), part.Detail, partLow, partHigh));
            group.PartBoxes.Add(item: (partLow, partHigh));
        }
    }
    // A dynamic instance's members of its group's union lattice, in the group's frame: each part it declares, its box
    // carried from its own slot's frame through the pose the geometry hashed for that slot (so the members are a function
    // of the geometry, snapped poses included), or else the instance's own bound sphere. A part on a slot the frame held
    // no transform for, which the geometry keeps no pose of, adds nothing.
    private static void AddDynamicMembers(SdfMeshBakeGroup group, SdfInstanceRange instance, Vector3 center, float radius) {
        if (instance.Parts.Count == 0) {
            group.Members.Add(item: (center, radius, instance.Detail, (center - new Vector3(value: radius)), (center + new Vector3(value: radius))));

            return;
        }

        var poses = group.Geometry.Poses;

        foreach (var part in instance.Parts) {
            if (!poses.TryGetValue(key: part.Slot, value: out var pose)) { continue; }

            var box = SdfMeshBox.OfPart(part: part, pose: pose);
            var reach = box.AxisHalf;

            group.Members.Add(item: (box.Center, reach.Length(), part.Detail, (box.Center - reach), (box.Center + reach)));
            group.PartBoxes.Add(item: ((box.Center - reach), (box.Center + reach)));
        }
    }
    // Puts a whole plan's groups, listed at their first instances, in the order the bake takes them, and adds the world
    // group.
    private static List<T> Ordered<T>(List<T> groups, SdfProgram program, IReadOnlyList<DynamicTransform> transforms, SdfSampledSet sampled, float reach, Func<int, bool, T> create, Func<SdfMeshBakeGroup, int>? tier) where T : SdfMeshBakeGroup {
        // A union of several static shapes bakes the largest lattice and contours longest, so among groups of equal
        // priority its lattices go first in each frame's round, and its contour overlaps the other groups' sampling rather
        // than running after them.
        var unions = groups.Where(predicate: static group => (group.Members.Count > 1)).ToArray();

        if (unions.Length > 0) {
            _ = groups.RemoveAll(match: static group => (group.Members.Count > 1));
            groups.InsertRange(collection: unions, index: 0);
        }

        // The segments no instance owns, which every instance group's walk omits, bake as one group of their own, over a
        // cube the frame's far distance wide about the origin.
        if (WorldGroup(create: create, program: program, reach: reach, sampled: sampled, tier: tier, transforms: transforms) is { } world) {
            groups.Add(item: world);
        }

        return groups;
    }

    /// <summary>Returns which of a program's instructions a group's field holds, in program order: its instances' slices,
    /// or for the world group every instruction no instance owns.</summary>
    /// <param name="program">The program the group was planned from.</param>
    /// <returns>The instruction indices.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    public IReadOnlyList<int> InstructionIndices(SdfProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);

        var indices = new List<int>();

        if (IsWorld) {
            var owned = Owned(program: program);

            for (var index = 0; (index < owned.Length); index++) {
                if (!owned[index]) { indices.Add(item: index); }
            }
        } else {
            foreach (var instance in m_instances) {
                var range = program.Instances[instance];

                for (var index = range.First; (index < range.End); index++) { indices.Add(item: index); }
            }
        }

        return indices;
    }

    /// <summary>Gets the group's keys as every report prints them, from the one place they are written: its shape
    /// (<see cref="Shape"/>), which every tier and pose of the group shares, then its geometry (<see cref="Sealed"/>), the
    /// key its mesh is stored under, which adds the tier and the poses its operands and skin members stand at.</summary>
    public string Keys => string.Create(provider: CultureInfo.InvariantCulture, handler: $"shape={Shape:x32} geometry={Sealed.Hash:x32}");
    /// <summary>Gets the frame inputs the group's geometry reads, comma-separated: <c>poses</c> (a static or world group
    /// that reads a slot), <c>operands</c> and <c>sampled</c>; <c>none</c> for a group whose geometry reads none.</summary>
    public string Reads {
        get {
            var reads = string.Join(separator: ",", values: new[] {
                ((!Dynamic && Geometry.ReadsSlots) ? "poses" : null),
                (Geometry.ReadsOperands ? "operands" : null),
                (Geometry.ReadsSampled ? "sampled" : null),
            }.Where(predicate: static read => (read is not null)));

            return ((reads.Length == 0) ? "none" : reads);
        }
    }

    /// <summary>Describes the group as <c>world.residency groups</c> lists it: its selector and kind (the world segments, a
    /// dynamic slot, or a static run of instances), the name its host gives its first instance, its keys
    /// (<see cref="Keys"/>), tier and rungs, its materials and instructions, the inputs it reads and the facts that
    /// split it from its neighbours (glass, casting no shadow, displaced, clamped, fitted); then, with
    /// <paramref name="instructions"/>, one line for each instruction its field holds, in program order
    /// (<see cref="SdfInstruction.Describe"/>), a shape's material followed by its place among the group's materials and a
    /// transform into a slot by that slot's offset from the group's own, as its geometry hashes them.</summary>
    /// <param name="program">The program the group was planned from.</param>
    /// <param name="name">The host's name for the group's first instance (<see cref="ISdfPickMap.Name"/>), or
    /// <see langword="null"/> for none.</param>
    /// <param name="instructions">Whether to list the instructions.</param>
    /// <param name="output">The text to append to; each line ends with a newline.</param>
    /// <param name="standing">Text the bake that holds the group appends to its line (where its demand stands), starting
    /// with a space, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> or <paramref name="output"/> is
    /// <see langword="null"/>.</exception>
    public void Describe(SdfProgram program, string? name, bool instructions, System.Text.StringBuilder output, string? standing = null) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: output);

        var indices = InstructionIndices(program: program);
        var kind = (IsWorld ? "world"
            : Dynamic ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"dynamic slot={Slot}{((Selector < 0) ? " separate" : string.Empty)}")
            : string.Create(provider: CultureInfo.InvariantCulture, handler: $"{((Instances > 1) ? "union" : "static")} instances={FirstInstance}+{Instances}"));
        var facts = string.Concat(values: new[] {
            (Glass ? " glass" : null),
            (CastsNoShadow ? " shadowless" : null),
            ((Displacement is not null) ? " displaced" : null),
            (Clamped ? " clamped" : null),
            (Fitted ? " fitted" : null),
        }.Where(predicate: static fact => (fact is not null)));

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"group={Selector} {kind} {(string.IsNullOrEmpty(value: name) ? "unnamed" : name)} {Keys} tier={Tier} rungs={FinestTier}-{CoarsestTier} materials={MaterialOrder.Length} instructions={indices.Count} reads={Reads}{facts}{standing}\n");
        if (!instructions) { return; }

        var rows = program.Instructions;

        foreach (var index in indices) {
            var instruction = rows[index];

            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  {index}: {instruction.Describe()}");
            if ((instruction.Op == SdfOp.ShapeBlend) && (Array.IndexOf(array: MaterialOrder, value: ((int)instruction.Material)) is >= 0 and var place)) {
                output.Append(provider: CultureInfo.InvariantCulture, handler: $" place={place}");
            }
            if ((SdfFieldOps.ResourcesOf(instruction: instruction) & SdfFieldResource.DynamicSlot) != 0) {
                var slot = ((int)instruction.Data0.X);

                output.Append(value: ((Dynamic && (slot == Slot)) ? " slot=own" : Dynamic ? string.Create(provider: CultureInfo.InvariantCulture, handler: $" slot={(slot - Slot):+0;-0}") : string.Create(provider: CultureInfo.InvariantCulture, handler: $" slot={slot}")));
            }
            output.Append(value: '\n');
        }
    }

    // Seals the group: its tier, its operands' poses snapped to that tier's cell, its geometry, its materials, the pose
    // rows its lattices read, the snapshots they sample and, for a skinned group, the instructions its CPU readings read,
    // taken from the program it was planned from. The tier is asked of the planner here, with the box and members set,
    // and held to the rungs that change the mesh; every sealed geometry holds one.
    private void Seal(SdfProgram program, Func<SdfMeshBakeGroup, int>? tier, IReadOnlyList<DynamicTransform> transforms) {
        // The instructions the bake kernel's instance mask leaves its lattices to walk: the world segments for the world
        // group, the selected instances' (Selection, the group's own) for any other, never another instance riding the
        // slot. The take prices a lattice by them (SdfMeshPathBake.BakePrice) and the job line reports them.
        FieldInstructions = (IsWorld ? program.WorldInstructionCount : 0);
        if (!IsWorld) {
            foreach (var index in m_instances) {
                var instance = program.Instances[index];
                FieldInstructions += instance.End - instance.First;
            }
        }

        // Counted before AppendOperands keeps the operands' poses: an operand is never a skin member.
        var members = (Dynamic ? Geometry.Poses.Keys.Count(slot => (slot != Slot)) : 0);

        if (members > SdfMesh.MaxMembers) {
            throw new InvalidOperationException($"Mesh group at instance {FirstInstance} needs {members} skin members; the representation holds {SdfMesh.MaxMembers}.");
        }
        // Every vertex of an operand's cut face lies on the group's own slot; a skin member's would ride away from the cut.
        if ((members > 0) && Geometry.ReadsOperands) {
            throw new InvalidOperationException($"Mesh group at instance {FirstInstance} reads an operand beside {members} skin members; a group that reads an operand rides its own slot alone.");
        }
        Skin = ((members > 0) ? new SdfMeshSkinSource(group: this, program: program) : null);
        // A glass group lands whole and uncollapsed, so its mesh differs from the same shapes' opaque mesh.
        if (Glass) { Geometry.AppendGlass(); }

        var declared = ((Detail > 0f) ? Detail : float.PositiveInfinity);

        foreach (var (_, _, detail, _, _) in Members) {
            if (detail > 0f) { declared = MathF.Min(x: declared, y: detail); }
        }
        if (Glyphs is { Detail: > 0f } glyphs) { declared = MathF.Min(x: declared, y: glyphs.Detail); }

        var longest = VectorFunctions.MaxComponent(value: (High - Low));

        m_declaredFinest = declared;
        ScaleSteps = ((Dynamic && (Slot >= 0) && (Slot < transforms.Count)) ? SdfMeshTier.ScaleSteps(units: SdfMeshGeometryBuilder.UnitsOf(transform: transforms[Slot])) : 0);
        // The steps change what every spacing stated in metres is in the group's units, so the lattice and the ladder
        // with them: a group of another scale's steps is another shape.
        if (ScaleSteps != 0) { Geometry.AppendScaleSteps(steps: ScaleSteps); }
        FinestTier = FinestTierAt(scaleSteps: ScaleSteps);
        FloorTier = SdfMeshTier.Floor(longestExtent: longest, metre: Metre);
        CoarsestTier = SdfMeshTier.Coarsest(longestExtent: longest, metre: Metre);
        // Read before the tier is asked: the planner decides a group's first tier by whether its shape is new.
        Shape = Geometry.Form;
        Tier = SdfMeshTier.Clamp(coarsest: CoarsestTier, finest: FinestTier, tier: (tier?.Invoke(arg: this) ?? 0));
        PlannedLow = Low;
        PlannedHigh = High;
        GlyphCell = (Geometry.ContainsGlyph ? SdfMeshTier.Cell(tier: Tier) : 0f);
        // The lettering stroke rule raises a glyph's relief to at most the cell it bakes at (sdfGlyph), past the box its
        // emitter declared: the box grows by that cell, a function of the tier the geometry holds. The planned box stays
        // the declared one, so a plan of the group at another tier grows it from there.
        if (GlyphCell > 0f) {
            Low -= new Vector3(value: GlyphCell);
            High += new Vector3(value: GlyphCell);
        }
        Geometry.AppendOperands(cell: SdfMeshTier.Cell(tier: Tier), transforms: transforms);
        Geometry.AppendTier(tier: Tier);
        // What the bake kernel reads beside the program words of the group's own instructions, staged from the geometry
        // and keyed by it before it seals: the pose rows (hashed as staged) and the instances its lattices select, the
        // same list whose instructions the geometry hashed. The sealed geometry is the one closure the group's mesh key,
        // its checkpoints and in-flight reuse all read.
        PoseRows = Geometry.StagePoseRows(first: out var poseFirst);
        PoseFirst = Math.Max(val1: 0, val2: poseFirst);
        Selection = (IsWorld ? SdfMeshBakeSelection.None : SdfMeshBakeSelection.Of(instances: m_instances));
        Geometry.Seal();
        Sealed = Geometry.Geometry;
        LadderKey = SealedAt(tier: FloorTier);
        Form = Geometry.Form;
        MaterialOrder = [.. Geometry.Materials];
        SampledSnapshots = [.. Geometry.Sampled.Select(selector: static entry => (entry.Key, entry.Value))];
    }
    // The displacement a program's instance is drawn through.
    private static SdfMeshDisplacement DisplacementOf(SdfProgram program, int instance) {
        foreach (var binding in program.Displacements) {
            if (binding.Instance == instance) { return SdfMeshDisplacement.Of(binding: binding); }
        }
        throw new InvalidOperationException(message: $"Instance {instance} carries a displacement its program binds no handle for.");
    }
    // A position rounded to the steps a metre the geometry rounds a slot's position to.
    private static Vector3 Rounded(Vector3 value) => new(x: Rounded(value: value.X), y: Rounded(value: value.Y), z: Rounded(value: value.Z));
    private static float Rounded(float value) =>
        ((float)(Math.Round(mode: MidpointRounding.ToEven, value: (((double)value) * SdfMeshGeometryBuilder.PositionSteps)) / SdfMeshGeometryBuilder.PositionSteps));
    // Which instructions an instance owns.
    private static bool[] Owned(SdfProgram program) {
        var owned = new bool[program.Instructions.Count];

        foreach (var instance in program.Instances) {
            for (var index = instance.First; (index < instance.End); index++) { owned[index] = true; }
        }

        return owned;
    }
    // The group of the shapes the program's segments outside every instance hold, keyed by every such instruction (the
    // transforms ahead of the first drawn shape place it too) with its absolute materials; null when no segment holds a
    // drawn shape. Its box is the reach about the origin, which its geometry holds.
    private static T? WorldGroup<T>(SdfProgram program, IReadOnlyList<DynamicTransform> transforms, SdfSampledSet sampled, float reach, Func<int, bool, T> create, Func<SdfMeshBakeGroup, int>? tier) where T : SdfMeshBakeGroup {
        var instructions = program.Instructions;
        var owned = Owned(program: program);
        var drawn = false;

        for (var index = 0; (!drawn && (index < instructions.Count)); index++) {
            drawn = (!owned[index] && (instructions[index].Op == SdfOp.ShapeBlend) && !instructions[index].Detail);
        }

        if (!drawn) { return null; }

        var world = create(arg1: WorldSelector, arg2: false);

        for (var index = 0; (index < instructions.Count); index++) {
            if (!owned[index]) { world.Geometry.AppendInstruction(index: index, program: program, sampled: sampled, transforms: transforms); }
        }

        world.Geometry.AppendReach(reach: reach);
        world.High = new Vector3(value: reach);
        world.Low = new Vector3(value: -reach);
        world.Seal(program: program, tier: tier, transforms: transforms);

        return world;
    }
}
