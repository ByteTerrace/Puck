using System.Numerics;

namespace Puck.SignedDistance;

public sealed partial class SdfProgramBuilder {
    // The instances the open object has declared (BeginObject), or -1 while no object is open: every instance after an
    // object's first joins it (SdfInstanceRange.JoinsPreviousObject).
    private int m_objectInstances = -1;
    // The key the open object's emitter names it by across programs (BeginObject), zero for none.
    private ulong m_objectKey;
    // The instances declared since the open bake union began (BeginBakeUnion), its members and those standing apart, or -1
    // while none is open; the instruction the last of them ended at, where the next must begin; and the unions begun,
    // whose count less one is the open union's ordinal (SdfInstanceRange.BakeUnion).
    private int m_bakeUnionMembers = -1;
    private int m_bakeUnionEnd;
    private int m_bakeUnions;
    // Which object the open union's members belong to (m_objectEpoch when it began or last split), and the count of object
    // boundaries crossed so far: every BeginObject and EndObject moves it, so two instances share an owner exactly when no
    // boundary lies between them.
    private int m_bakeUnionOwner;
    private int m_objectEpoch;
    private bool m_openInstanceBakesSeparately;
    private bool m_openInstanceBoundInSlotFrame;
    private bool m_openInstanceRestPoseSkin;
    private SdfInstancePart[] m_openInstanceParts = [];
    private SdfInstancePart[] m_openInstanceOperands = [];
    // The slot m_openInstanceGlyphs holds once the open instance's runs have ridden more than one frame.
    private const int GlyphFramesMixed = -2;

    /// <summary>Reads a registered material while composing local material frames.</summary>
    public SdfMaterial MaterialAt(int index) => m_materials[(index - m_materialBase)];
    /// <summary>Adds a material to the program palette.</summary>
    /// <param name="material">The material to add.</param>
    /// <returns>The zero-based material identifier used by shape instructions.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A material component or layer is invalid.</exception>
    /// <exception cref="InvalidOperationException">The composed palette already holds <see cref="ScreenMaterialId"/>
    /// materials (see the ceiling check below).</exception>
    public int AddMaterial(SdfMaterial material) {
        // Packed shading inputs retain their authored values; the material's own admission door refuses invalid domains
        // before either the view or indirect transport can propagate a non-finite or negative color into its output.
        material.Require(paramName: nameof(material));

        // THE PALETTE/SENTINEL COLLISION GATE. A shape's material id is a plain composed index below ScreenMaterialId,
        // or a screen sentinel AT OR ABOVE it (ScreenMaterialId itself, or ScreenMaterialId + 1 + screenIndex — see
        // ScreenSlab) — and Build()'s own palette-range gate deliberately EXEMPTS every id >= ScreenMaterialId rather
        // than refusing it (that range is legitimately screen shading, not an out-of-palette row). So a caller whose
        // OWN ordinal is perfectly in range (e.g. a puck.sdf.v1 document naming ordinal 0) can still have it translate,
        // once composed onto a shared builder alongside enough EARLIER materials from another contributor, into a raw
        // index at or past ScreenMaterialId — silently reinterpreted downstream as a screen-surface reference instead
        // of refused as out-of-range. Refuse the growth HERE, at the one place that assigns the composed index, naming
        // the ceiling, rather than let a document's palette-local ordinal reach another host table.
        if (MaterialEnd >= ScreenMaterialId) {
            throw new SdfProgramCapacityException(
                capacity: "materials",
                limit: ScreenMaterialId,
                message: $"A program's composed material palette may declare at most {ScreenMaterialId} materials (ScreenMaterialId) — material index {ScreenMaterialId} would collide with the reserved screen-material sentinel range. Register fewer materials."
            );
        }

        m_materials.Add(item: material);

        return (MaterialEnd - 1);
    }

    /// <summary>Gets the number of instances closed so far — the count <see cref="Build"/> would report in
    /// <see cref="SdfProgram.Instances"/>; an instance still open (see <see cref="BeginInstance"/>) is not
    /// counted until <see cref="EndInstance"/> closes it.</summary>
    public int InstanceCount => (m_instanceBase + m_instances.Count);
    /// <summary>Gets the number of materials registered so far — the count <see cref="Build"/> would report in
    /// <see cref="SdfProgram.MaterialCount"/>.</summary>
    public int MaterialCount => MaterialEnd;
    /// <summary>Gets the number of instructions emitted so far, before <see cref="Build"/> shares or compiles any.</summary>
    public int InstructionCount => m_instructions.Count;
    /// <summary>Gets the number of convex-polygon profiles emitted so far.</summary>
    public int ConvexPolygonCount => m_convexPolygonProfiles.Count;

    /// <summary>Opens a static per-object instance: every instruction until the matching <see cref="EndInstance"/>
    /// belongs to it, bounded by <paramref name="boundCenter"/>/<paramref name="boundRadius"/> (a world-space bounding
    /// sphere, <see cref="SdfInstanceRange"/>). Instructions declared outside any instance are the world set: always
    /// evaluated, unmasked (floors/walls/unbounded shapes).</summary>
    /// <param name="boundCenter">The instance's world-space bounding-sphere center.</param>
    /// <param name="boundRadius">The instance's world-space bounding-sphere radius.</param>
    /// <param name="detail">The finest feature, in world units, the instance carries that its bound does not imply; zero
    /// for none, and a negative or non-finite value reads as zero (<see cref="SdfInstanceRange.Detail"/>).</param>
    /// <param name="box">The instance's world-axis box where it is tighter than the sphere's cube
    /// (<see cref="SdfInstanceRange.Box"/>); <see langword="null"/> for none. A box with a non-finite or inverted corner
    /// reads as none.</param>
    /// <param name="parts">The shapes the instance holds, each its world-axis box and its detail, with
    /// <see cref="SdfInstancePart.StaticSlot"/> for a slot (<see cref="SdfInstanceRange.Parts"/>); <see langword="null"/>
    /// or empty for none. A part that is not valid (<see cref="SdfInstancePart.IsValid"/>) or names a slot is left out.</param>
    /// <param name="apart">Whether the instance stands apart from the open bake union (<see cref="BeginBakeUnion"/>):
    /// emitted among the union's members, in the order its source gives, it bakes alone. The field graph schedules it
    /// past the union's later members where that order cannot be observed, and otherwise keeps it in place, splitting the
    /// union there (<see cref="SdfFieldGraph"/>). Meaningless outside a union, where every instance bakes alone.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="boundCenter"/> is not finite, or
    /// <paramref name="boundRadius"/> is not finite and non-negative.</exception>
    /// <exception cref="InvalidOperationException">An instance is already open, or a bake union is open and a world row
    /// was emitted since its last instance.</exception>
    /// <param name="core">A ball certified wholly inside the solid the instance's object draws
    /// (<see cref="SdfInstanceRange.Core"/>); <see langword="null"/> for none. A ball with a non-finite center or a radius
    /// that is not finite and positive reads as none.</param>
    public SdfProgramBuilder BeginInstance(Vector3 boundCenter, float boundRadius, float detail = 0f, (Vector3 Low, Vector3 High)? box = null, IReadOnlyList<SdfInstancePart>? parts = null, bool apart = false, SdfSolidCore? core = null) {
        RequireInstanceBound(
            center: boundCenter,
            centerParamName: nameof(boundCenter),
            radius: boundRadius,
            radiusParamName: nameof(boundRadius)
        );
        BeginInstanceCore(
            apart: apart,
            isDynamic: false,
            center: boundCenter,
            radius: boundRadius,
            slot: 0
        );
        m_openInstanceDetail = ((float.IsFinite(f: detail) && (detail > 0f)) ? detail : 0f);
        m_openInstanceBox = (((box is { } value) && float.IsFinite(f: value.Low.X) && float.IsFinite(f: value.Low.Y) && float.IsFinite(f: value.Low.Z) && float.IsFinite(f: value.High.X) && float.IsFinite(f: value.High.Y) && float.IsFinite(f: value.High.Z) && (value.Low.X <= value.High.X) && (value.Low.Y <= value.High.Y) && (value.Low.Z <= value.High.Z)) ? box : null);
        m_openInstanceParts = ((parts is { Count: > 0 }) ? [.. parts.Where(predicate: static part => (part.IsValid && (part.Slot == SdfInstancePart.StaticSlot)))] : []);
        m_openInstanceCore = (((core is { } ball) && float.IsFinite(f: ((ball.Center.X + ball.Center.Y) + ball.Center.Z)) && float.IsFinite(f: ball.Radius) && (ball.Radius > 0f)) ? core : null);

        return this;
    }
    /// <summary>Opens a dynamic per-object instance: like <see cref="BeginInstance"/>, but the bound center resolves
    /// on the GPU each frame as (dynamic-transform <paramref name="slot"/>'s position + <paramref name="boundOffset"/>)
    /// by default; <paramref name="boundInSlotFrame"/> rotates the offset with the slot. Otherwise orientation is folded into the host-baked <paramref name="boundRadius"/>
    /// (as the per-shape/segment bounds gate already does). Pairs with a <see cref="SdfOp.TransformDynamic"/> the
    /// instance's own instructions apply.</summary>
    /// <param name="slot">The dynamic-transform slot index (0-based) this instance's bound tracks.</param>
    /// <param name="boundOffset">The bound's pre-dynamic offset (added to the slot's per-frame position).</param>
    /// <param name="boundRadius">The instance's bounding-sphere radius (post-dynamic geometry folded in).</param>
    /// <param name="active">Whether the instance contributes to the field. An inactive entry remains addressable,
    /// but contributes no field and bakes nothing (<see cref="SdfInstanceRange.Active"/>).</param>
    /// <param name="detail">The finest feature, in world units, the instance carries that its bound does not imply; zero
    /// for none, and a negative or non-finite value reads as zero (<see cref="SdfInstanceRange.Detail"/>).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside the dynamic-transform slot
    /// range, <paramref name="boundOffset"/> is not finite, or <paramref name="boundRadius"/> is not finite and
    /// non-negative.</exception>
    /// <exception cref="InvalidOperationException">An instance is already open.</exception>
    /// <param name="separateBake">Keep this geometry's lattice separate from other instances on its motion slot.</param>
    /// <param name="boundInSlotFrame">Rotate the bound offset with its slot, for geometry authored in that slot's frame.</param>
    /// <param name="parts">The shapes the instance holds, each its box in its own slot's frame and its detail
    /// (<see cref="SdfInstanceRange.Parts"/>); <see langword="null"/> or empty for none. A part that is not valid
    /// (<see cref="SdfInstancePart.IsValid"/>) or names no slot is left out.</param>
    /// <param name="restPoseSkin">Referenced slots carry rigid deltas from authored rest; bake them at identity.</param>
    /// <param name="operands">The cutters the instance holds on slots of their own, each its box in its slot's frame
    /// (<see cref="SdfInstanceRange.Operands"/>): the bake reads each where its slot stands rather than at rest, and plans
    /// the group again as it moves; <see langword="null"/> or empty for none. An entry that is not valid
    /// (<see cref="SdfInstancePart.IsValid"/>) or names no slot is left out.</param>
    public SdfProgramBuilder BeginInstanceDynamic(int slot, Vector3 boundOffset, float boundRadius, bool active = true, float detail = 0f, bool separateBake = false, bool boundInSlotFrame = false, IReadOnlyList<SdfInstancePart>? parts = null, bool restPoseSkin = false, IReadOnlyList<SdfInstancePart>? operands = null) {
        RequireInstanceBound(
            center: boundOffset,
            centerParamName: nameof(boundOffset),
            radius: boundRadius,
            radiusParamName: nameof(boundRadius)
        );
        BeginInstanceCore(
            active: active,
            center: boundOffset,
            isDynamic: true,
            radius: boundRadius,
            slot: slot
        );
        m_openInstanceDetail = ((float.IsFinite(f: detail) && (detail > 0f)) ? detail : 0f);
        m_openInstanceBakesSeparately = separateBake;
        m_openInstanceBoundInSlotFrame = boundInSlotFrame;
        m_openInstanceRestPoseSkin = restPoseSkin;
        m_openInstanceParts = ((parts is { Count: > 0 }) ? [.. parts.Where(predicate: static part => (part.IsValid && (part.Slot >= 0)))] : []);
        m_openInstanceOperands = ((operands is { Count: > 0 }) ? [.. operands.Where(predicate: static part => (part.IsValid && (part.Slot >= 0)))] : []);

        return this;
    }
    /// <summary>Opens a material-authoring scope (see <see cref="SdfMaterialScope"/>): while open, any positional
    /// material recolor from <see cref="WallpaperFold"/>/<see cref="RepeatPolar"/> is clamped so it can only ever
    /// reach a material this scope itself added (via <see cref="AddMaterial"/>) — never a material an outer scope, or
    /// a different emitter sharing this builder, added. Dispose the returned scope (a <see langword="using"/> block)
    /// to close it; scopes nest strictly LIFO, and the innermost open scope is the one every positional stride
    /// resolves against. Opening no scope at all (the default for every caller that existed before this mechanism)
    /// leaves every positional recolor exactly as unclamped as before — this call is the only thing that changes
    /// emission behavior.</summary>
    /// <returns>The opened scope — dispose it to close.</returns>
    public SdfMaterialScope BeginMaterialScope() {
        var scope = new SdfMaterialScope(
            builder: this,
            materialBase: MaterialEnd
        );

        m_materialScopes.Add(item: scope);

        return scope;
    }
    /// <summary>Declares a dynamic per-object instance with balanced begin/end handling around <paramref name="emit"/>.
    /// If <paramref name="emit"/> throws, the builder is left with the instance open and partial state — discard it
    /// (no builder path rolls back on a throw).</summary>
    /// <param name="slot">The dynamic-transform slot index (0-based) this instance's bound tracks.</param>
    /// <param name="boundOffset">The bound's pre-dynamic offset (added to the slot's per-frame position).</param>
    /// <param name="boundRadius">The instance's bounding-sphere radius (post-dynamic geometry folded in).</param>
    /// <param name="emit">The instructions that belong to the instance.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside the dynamic-transform slot
    /// range, <paramref name="boundOffset"/> is not finite, or <paramref name="boundRadius"/> is not finite and
    /// non-negative.</exception>
    public SdfProgramBuilder DynamicInstance(int slot, Vector3 boundOffset, float boundRadius, Action<SdfProgramBuilder> emit) {
        RequireInstanceBound(
            center: boundOffset,
            centerParamName: nameof(boundOffset),
            radius: boundRadius,
            radiusParamName: nameof(boundRadius)
        );
        ScopedInstance(
            center: boundOffset,
            emit: emit,
            isDynamic: true,
            radius: boundRadius,
            slot: slot
        );

        return this;
    }
    /// <summary>Closes the currently open instance (see <see cref="BeginInstance"/>/<see cref="BeginInstanceDynamic"/>).</summary>
    /// <exception cref="InvalidOperationException">No instance is open.</exception>
    public SdfProgramBuilder EndInstance() => CloseInstance(hasClosingBox: false);

    /// <summary>Intersects a static instance's open field scope with its declared box, then closes both.</summary>
    /// <param name="material">The material of the box's faces.</param>
    /// <param name="siblingFaces">Regions of this box's faces inside adjacent pieces of the same field.</param>
    /// <returns>This builder.</returns>
    public SdfProgramBuilder EndBoxedInstance(int material, ReadOnlySpan<(Vector3 Low, Vector3 High)> siblingFaces = default) {
        if (m_openInstanceIsDynamic || m_openInstanceBox is not { } box ||
            m_fieldScopes is not { Count: 1 } || m_fieldScopes.Peek().Blend != SdfBlendOp.Union) {
            throw new InvalidOperationException(message: "A boxed instance needs a static box and one open union scope.");
        }
        _ = ResetPoint().Translate(offset: ((box.Low + box.High) * 0.5f)).Box(
            blend: SdfBlendOp.Intersection, halfExtents: ((box.High - box.Low) * 0.5f), material: material, round: 0f
        ).PopField();
        return CloseInstance(hasClosingBox: true, siblingFaces);
    }

    private SdfProgramBuilder CloseInstance(bool hasClosingBox, ReadOnlySpan<(Vector3 Low, Vector3 High)> siblingFaces = default) {
        if (m_openInstanceFirst < 0) {
            throw new InvalidOperationException(message: "EndInstance was called with no open instance (unbalanced Begin/EndInstance).");
        }

        if (m_fieldScopes is { Count: > 0 }) {
            throw new InvalidOperationException(message: "EndInstance was called with a field scope still open (PushField without its PopField). Close every scope opened inside the instance before EndInstance.");
        }

        if ((m_instanceBase + m_instances.Count) >= MaxInstances) {
            throw new SdfProgramCapacityException(
                capacity: "instances",
                limit: MaxInstances,
                message: $"A program may declare at most {MaxInstances} instances."
            );
        }

        // An instance of text alone is fitted to the box its glyphs span: a static one's box, or a dynamic one's part
        // on the slot the glyphs ride. An emitter that declared a box or parts of its own keeps them.
        var box = m_openInstanceBox;
        var parts = m_openInstanceParts;
        var fitted = false;
        // A static instance's glyphs, alone or among shapes they carve or stand on, keep the box they span.
        var glyphSpan = (((m_openInstanceGlyphs is { } held) && !m_openInstanceIsDynamic && (held.Slot == -1)) ? new SdfGlyphSpan(Detail: held.Detail, High: held.High, Low: held.Low) : (SdfGlyphSpan?)null);

        if ((m_openInstanceGlyphs is { } glyphs) && (glyphs.Instructions == (m_instructions.Count - m_openInstanceFirst))) {
            if (!m_openInstanceIsDynamic && (glyphs.Slot == -1) && (box is null)) {
                box = (glyphs.Low, glyphs.High);
                fitted = true;
            } else if (m_openInstanceIsDynamic && (glyphs.Slot >= 0) && (parts.Length == 0)) {
                parts = [new SdfInstancePart(Slot: glyphs.Slot, Low: glyphs.Low, High: glyphs.High, Detail: m_openInstanceDetail)];
                fitted = true;
            }
        }

        m_instances.Add(item: new SdfInstanceRange(
            First: m_openInstanceFirst,
            End: m_instructions.Count,
            IsDynamic: m_openInstanceIsDynamic,
            Center: m_openInstanceCenter,
            Radius: m_openInstanceRadius,
            Slot: m_openInstanceSlot,
            Active: m_openInstanceActive,
            BakeUnion: m_openInstanceBakeUnion,
            Detail: m_openInstanceDetail
        ) { BakesSeparately = m_openInstanceBakesSeparately, BoundInSlotFrame = m_openInstanceBoundInSlotFrame, Box = box, Fitted = fitted, Glyphs = glyphSpan, Displacement = m_openInstanceDisplacement, HasClosingBox = hasClosingBox, SiblingFaces = siblingFaces.IsEmpty ? default : siblingFaces.ToArray(), JoinsPreviousObject = (m_objectInstances > 0), Operands = m_openInstanceOperands, Part = PartKey(objectKey: m_objectKey, ordinal: m_objectInstances), Parts = parts, RestPoseSkin = m_openInstanceRestPoseSkin, Core = m_openInstanceCore });

        if (m_objectInstances >= 0) {
            m_objectInstances++;
        }
        if (m_bakeUnionMembers >= 0) {
            m_bakeUnionMembers++;
            m_bakeUnionEnd = m_instructions.Count;
        }
        ResetOpenInstance();

        return this;
    }
    /// <summary>Emits a height field (<see cref="SdfHeightField"/>) as a static instance of its own: its reference lattice
    /// as the instance's sampled instruction, which the mesh bake samples and keys, and its heights as the instance's
    /// displacement, which the renderer draws the baked reference through. A height change publishes a snapshot and
    /// rebuilds no program and keys no mesh.</summary>
    /// <param name="field">The height field.</param>
    /// <param name="material">The surface material.</param>
    /// <param name="blend">The field composition.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">An instance is already open.</exception>
    public SdfProgramBuilder HeightField(SdfHeightField field, int material, SdfBlendOp blend = SdfBlendOp.Union) {
        ArgumentNullException.ThrowIfNull(argument: field);

        var boxMin = field.ReferenceMin;
        var extent = field.ReferenceExtent;

        _ = BeginInstance(boundCenter: (boxMin + (extent * 0.5f)), boundRadius: (extent.Length() * 0.5f), box: (boxMin, (boxMin + extent)));
        m_openInstanceDisplacement = field;
        return ResetPoint().SampledValues(
            blend: blend,
            boundaryFloor: (field.Cell * SdfSampledField.DistanceScale),
            boxMin: boxMin,
            cellSize: field.Cell,
            field: field.Reference,
            material: material
        ).EndInstance();
    }
    /// <summary>Opens a displacement scope: every static instance opened until the matching <see cref="EndDisplaced"/>
    /// carries <paramref name="displacement"/> (<see cref="SdfInstanceRange.Displacement"/>), so the meshes its shapes bake
    /// into are moved by it as they are drawn, with no new program or mesh when it moves. A placed net emits its creation
    /// inside one (<see cref="SdfSheetDisplacement"/>). Dynamic instances opened inside it carry none.</summary>
    /// <param name="displacement">The displacement.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="displacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A scope is already open, or an instance is open.</exception>
    public SdfProgramBuilder BeginDisplaced(SdfDisplacement displacement) {
        ArgumentNullException.ThrowIfNull(argument: displacement);
        if (m_displacementScope is not null) { throw new InvalidOperationException(message: "BeginDisplaced was called with a displacement scope already open."); }
        if (m_openInstanceFirst >= 0) { throw new InvalidOperationException(message: "BeginDisplaced was called with an instance open."); }
        m_displacementScope = displacement;
        return this;
    }
    /// <summary>Closes the displacement scope <see cref="BeginDisplaced"/> opened.</summary>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">No scope is open, or an instance is open.</exception>
    public SdfProgramBuilder EndDisplaced() {
        if (m_displacementScope is null) { throw new InvalidOperationException(message: "EndDisplaced was called with no displacement scope open."); }
        if (m_openInstanceFirst >= 0) { throw new InvalidOperationException(message: "EndDisplaced was called with an instance open."); }
        m_displacementScope = null;
        return this;
    }

    /// <summary>Opens an object: every instance declared until the matching <see cref="EndObject"/> belongs to one object,
    /// such as one placed creation whose shapes, text and glass bake into several groups
    /// (<see cref="SdfInstanceRange.JoinsPreviousObject"/>). An instance declared outside any object is an object of its
    /// own.</summary>
    /// <param name="key">The key the emitter names the object by across the programs it emits, such as a hash of the
    /// placement or registration it is: every instance of the object carries it mixed with its place among the object's
    /// instances (<see cref="SdfInstanceRange.Part"/>). Zero, the default, keys none.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">An object is already open.</exception>
    public SdfProgramBuilder BeginObject(ulong key = 0UL) {
        if (m_objectInstances >= 0) {
            throw new InvalidOperationException(message: "BeginObject was called with an object already open (unbalanced Begin/EndObject).");
        }
        m_objectInstances = 0;
        m_objectKey = key;
        m_objectEpoch++;
        return this;
    }
    /// <summary>Returns the part key (<see cref="SdfInstanceRange.Part"/>) of an instance: its object's key mixed with
    /// its place among the object's instances, through the SplitMix64 finalizer (a bijection, so distinct places of one
    /// object never share a key). An emitter that keyed an object names its instances in a built program by it.</summary>
    /// <param name="objectKey">The key the object was opened with (<see cref="BeginObject(ulong)"/>).</param>
    /// <param name="ordinal">The instance's place among the object's instances, from zero.</param>
    /// <returns>The key; zero for an object keyed nothing or a negative place.</returns>
    public static ulong PartKey(ulong objectKey, int ordinal) =>
        (((objectKey == 0UL) || (ordinal < 0)) ? 0UL : Puck.Maths.InvertibleBitMix.Mix64(value: unchecked(objectKey + (((ulong)(ordinal + 1)) * Puck.Maths.SplitMix64.GoldenGamma))));
    /// <summary>Closes the object <see cref="BeginObject"/> opened.</summary>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">No object is open.</exception>
    public SdfProgramBuilder EndObject() {
        if (m_objectInstances < 0) {
            throw new InvalidOperationException(message: "EndObject was called with no open object (unbalanced Begin/EndObject).");
        }
        m_objectInstances = -1;
        m_objectKey = 0UL;
        m_objectEpoch++;
        return this;
    }
    /// <summary>Opens a bake union: the static instances declared until the matching <see cref="EndBakeUnion"/> each keep
    /// their own tight bound and bake as one mesh, their union (<see cref="SdfInstanceRange.BakeUnion"/>), so two that
    /// share a face draw it once. The union is the dependency: membership, never the order the members are emitted in,
    /// decides the group, and the field graph orders members that commute by their content (<see cref="SdfFieldGraph"/>).
    /// An instance declared outside any union, or apart from it (<see cref="BeginInstance"/>), bakes alone. Every static
    /// instance joins the open union by the same rule whichever entry point opens it (<see cref="BeginInstance"/> or
    /// <see cref="Instance"/>), and a union's members share one object (<see cref="BeginObject"/>): an instance of another
    /// object than the union's members begins a union of its own, since the union's mesh is drawn as its first member's
    /// and the field graph reorders a union's members, which the host may do only within the place one object holds. So
    /// a union left open across <see cref="BeginObject"/> or <see cref="EndObject"/> splits there, and every union lies
    /// wholly within one object or wholly outside any.</summary>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">A union or an instance is already open.</exception>
    public SdfProgramBuilder BeginBakeUnion() {
        if ((m_bakeUnionMembers >= 0) || (m_openInstanceFirst >= 0)) {
            throw new InvalidOperationException(message: "BeginBakeUnion was called with a bake union or an instance already open.");
        }
        m_bakeUnionMembers = 0;
        m_bakeUnionEnd = m_instructions.Count;
        m_bakeUnionOwner = m_objectEpoch;
        m_bakeUnions++;
        return this;
    }
    /// <summary>Closes the bake union <see cref="BeginBakeUnion"/> opened.</summary>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">No union is open, or an instance is open.</exception>
    public SdfProgramBuilder EndBakeUnion() {
        if ((m_bakeUnionMembers < 0) || (m_openInstanceFirst >= 0)) {
            throw new InvalidOperationException(message: "EndBakeUnion was called with no bake union open, or with an instance open.");
        }
        m_bakeUnionMembers = -1;
        return this;
    }
    // Closes the open instance's per-emission state: the instance's first instruction, its box and the flags only
    // BeginInstanceDynamic sets. EndInstance and Clear both run it, so no emission inherits a previous one's.
    private void ResetOpenInstance() {
        m_openInstanceFirst = -1;
        m_openInstanceBox = null;
        m_openInstanceCore = null;
        m_openInstanceGlyphs = null;
        m_openInstanceDisplacement = null;
        m_openInstanceBakesSeparately = false;
        m_openInstanceBoundInSlotFrame = false;
        m_openInstanceRestPoseSkin = false;
        m_openInstanceParts = [];
        m_openInstanceOperands = [];
    }

    /// <summary>Declares a static per-object instance with balanced begin/end handling around <paramref name="emit"/>.
    /// If <paramref name="emit"/> throws, the builder is left with the instance open and partial state — discard it
    /// (no builder path rolls back on a throw).</summary>
    /// <param name="boundCenter">The instance's world-space bounding-sphere center.</param>
    /// <param name="boundRadius">The instance's world-space bounding-sphere radius.</param>
    /// <param name="emit">The instructions that belong to the instance.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="boundCenter"/> is not finite, or
    /// <paramref name="boundRadius"/> is not finite and non-negative.</exception>
    /// <exception cref="InvalidOperationException">An instance is already open, or a bake union is open and a world row
    /// was emitted since its last instance.</exception>
    public SdfProgramBuilder Instance(Vector3 boundCenter, float boundRadius, Action<SdfProgramBuilder> emit) {
        RequireInstanceBound(
            center: boundCenter,
            centerParamName: nameof(boundCenter),
            radius: boundRadius,
            radiusParamName: nameof(boundRadius)
        );
        ScopedInstance(
            center: boundCenter,
            emit: emit,
            isDynamic: false,
            radius: boundRadius,
            slot: 0
        );

        return this;
    }
}
