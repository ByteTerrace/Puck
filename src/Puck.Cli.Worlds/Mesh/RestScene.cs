using System.Numerics;

using Puck.Commands;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.Text;
using Puck.World;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;
using Puck.World.Authoring;

namespace Puck.Cli.Mesh;

/// <summary>A body the rest scene stands: its index, the creation it wears, its pose, its look's scale and the first of its
/// motion-owner slots.</summary>
/// <param name="BodyIndex">The body's entity index.</param>
/// <param name="Creation">The prototype whose creation the body wears.</param>
/// <param name="Origin">The body's world position.</param>
/// <param name="Scale">The look's uniform render scale.</param>
/// <param name="RootSlot">The body's root transform slot.</param>
/// <param name="SlotCount">The transform slots its stamp registration reserves from the root.</param>
public sealed record RestBody(int BodyIndex, WorldPrototype Creation, Vector3 Origin, float Scale, int RootSlot, int SlotCount) {
    /// <summary>Gets each authored shape's actual motion-owner slot relative to the root.</summary>
    public int[] ShapeSlots { get; init; } = [];

    /// <summary>Returns a world point in the creation's frame: about the body, unscaled.</summary>
    /// <param name="world">The world point, in metres.</param>
    /// <returns>The point as the creation's document spells it.</returns>
    public Vector3 ToCreation(Vector3 world) => ((world - Origin) / Scale);
}
/// <summary>One bake group of a rest scene, named by the hash of the geometry it seals at its finest tier
/// (<see cref="RestScene.PlanKeys"/>).</summary>
/// <param name="Digest">The hash of the group's geometry (<see cref="SdfMeshGeometry.Hash"/>).</param>
/// <param name="Label">The group's label (<see cref="RestScene.Label"/>).</param>
public sealed record RestGroupKey(UInt128 Digest, string Label);
/// <summary>
/// A world's presentation at rest, composed offline as a World composes its frame (<see cref="WorldSceneEmitter"/> through
/// <see cref="SdfCompositionFrameSource"/>), with no device: one body per creation look that no earlier body keeps
/// resident beside its own (<see cref="WorldRowAssignment.ResidentBeside"/>), standing unturned at rest, so
/// the program and transforms a World's first frame bakes are those its groups are planned from. It names each bake
/// group and each shape instruction by its body's motion owner and authored rest offset.
/// </summary>
public sealed class RestScene {
    // The spacing, in metres, between the bodies the scene stands, past any creation's reach.
    private const float BodySpacing = 8f;

    // The frame's instances by the placements and prototypes they stand for.
    private readonly ISdfPickMap? m_picks;
    private readonly Dictionary<int, RestBody> m_rigidTemplates = [];

    private readonly IReadOnlyList<SdfMeshInstance> m_copies;
    // Every pool registration's slots: a body's named creation and the other forms it keeps, and each animated placement.
    private readonly IReadOnlyList<WorldCreationInstances.RegistrationSlots> m_registrations;

    private RestScene(SdfProgram program, IReadOnlyList<DynamicTransform> transforms, IReadOnlyList<RestBody> bodies, ISdfPickMap? picks, IReadOnlyList<SdfMeshInstance> copies, IReadOnlyList<WorldCreationInstances.RegistrationSlots> registrations) {
        m_picks = picks;
        m_copies = copies;
        m_registrations = registrations;
        Program = program;
        Transforms = transforms;
        Bodies = bodies;
        foreach (var copy in copies) {
            if ((copy.Identity is not WorldPickTarget { BodyIndex: { } index }) || (bodies.FirstOrDefault(body => (body.BodyIndex == index)) is not { } body)) { continue; }
            m_rigidTemplates.TryAdd(copy.AssetSlot, body);
            foreach (var slot in copy.OtherAssetSlots) { m_rigidTemplates.TryAdd(slot, body); }
        }
    }

    /// <summary>Gets the composed program.</summary>
    public SdfProgram Program { get; }
    /// <summary>Gets the atlas bound for the scene's glyphs.</summary>
    public FontAtlasImageData? GlyphAtlas { get; private init; }
    /// <summary>Gets the frame's dynamic transforms.</summary>
    public IReadOnlyList<DynamicTransform> Transforms { get; }
    /// <summary>Gets the bodies the scene stands.</summary>
    public IReadOnlyList<RestBody> Bodies { get; }

    /// <summary>Returns the scene with each operand a group reads (<see cref="SdfMeshGeometryBuilder.Operands"/>) moved to
    /// a pose in that group's frame, so a plan of it keys, and a bake of it cuts, each such group where its operand stands
    /// there: an operand is part of its group's geometry, never a skin member a mesh is posed by.</summary>
    /// <param name="groups">The groups planned from this scene whose operands to move.</param>
    /// <param name="poses">The poses, by an operand slot's offset from its group's slot, in the group's frame and
    /// units.</param>
    /// <param name="moved">Receives the selectors of the groups an operand of which moved.</param>
    /// <returns>The scene with those slots' transforms replaced; this scene when none moved.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="groups"/> or <paramref name="poses"/> is
    /// <see langword="null"/>.</exception>
    public RestScene WithOperandPoses(IEnumerable<SdfMeshBakeGroup> groups, IReadOnlyDictionary<int, DynamicTransform> poses, out HashSet<int> moved) {
        ArgumentNullException.ThrowIfNull(argument: groups);
        ArgumentNullException.ThrowIfNull(argument: poses);

        moved = [];
        DynamicTransform[]? transforms = null;

        foreach (var group in groups) {
            if (!group.Dynamic || (group.Slot >= Transforms.Count)) { continue; }
            var (framePosition, frameOrientation) = SdfMeshGeometryBuilder.PoseOf(transform: Transforms[group.Slot]);
            var units = SdfMeshGeometryBuilder.UnitsOf(transform: Transforms[group.Slot]);

            foreach (var (slot, _, _) in group.Geometry.Operands) {
                if ((slot >= Transforms.Count) || !poses.TryGetValue(key: (slot - group.Slot), value: out var pose)) { continue; }

                transforms ??= [.. Transforms];
                // The inverse of the geometry's relative pose: the slot's world pose that reads as `pose` in the group's frame.
                transforms[slot] = (Transforms[slot] with {
                    Orientation = Quaternion.Normalize(value: (frameOrientation * pose.Orientation)),
                    Position = (framePosition + Vector3.Transform(rotation: frameOrientation, value: (pose.Position * units))),
                });
                _ = moved.Add(item: group.Selector);
            }
        }

        return ((transforms is null) ? this : new RestScene(bodies: Bodies, copies: m_copies, picks: m_picks, program: Program, registrations: m_registrations, transforms: transforms) { GlyphAtlas = GlyphAtlas });
    }

    /// <summary>Composes a world's rest scene.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="sourcePath">The path the world was read from, which its text resolves beside.</param>
    /// <param name="prototypes">The prototypes whose groups the caller reads, or <see langword="null"/> (or empty) for
    /// the whole world. A named set is composed alone: a body for each look that wears one of them or keeps one resident
    /// beside it, and the placements that show one of them with the placements they hang from (<see cref="Only"/>); the
    /// rest of the world is never emitted, so its groups are never planned.</param>
    /// <param name="choose">The whole values each body's registers hold, by register name, in place of their initial
    /// values, or <see langword="null"/> for none: what a look's attachment choices read, so a body wears the composition
    /// they pick (<see cref="WorldLook.Attachments"/>).</param>
    /// <returns>The scene.</returns>
    public static RestScene Compose(WorldDefinition definition, string sourcePath, IReadOnlyCollection<string>? prototypes = null, IReadOnlyDictionary<string, long>? choose = null) {
        if (prototypes is { Count: > 0 }) { definition = Only(definition: definition, prototypes: prototypes); }

        var routes = new WorldSeatAuthorityRouter();
        var inert = new Inert();
        var client = new WorldClient(
            composition: new WorldCompositionState(),
            definition: definition,
            roster: new PlayerRoster(definition: definition, link: inert, seatBindings: new WorldSeatBindings(definition: definition)),
            seatRouter: routes
        );
        var pool = new WorldCreationInstances();
        var text = new WorldTextCatalog(source: new WorldDefinitionSource(Definition: definition, SourcePath: sourcePath));

        text.Reconcile(definition: definition);
        var emitter = new WorldSceneEmitter(
            animator: pool,
            client: client,
            continuum: new WorldContinuum(client, routes, inert),
            text: text
        );
        var dresser = new KeptFrame();
        using var frames = new SdfCompositionFrameSource(dresser: dresser, emitters: [emitter]);
        var looks = definition.Looks;
        var entries = new List<EntitySnapshot>();
        // Each body's register file as a server births it, so a stamp scale the world keeps in a register
        // (bodies.scale) reads its authored initial value rather than the zero an undelivered register reads as.
        var file = FixedWorldKit.CompileActionStateFile(bodyState: definition.BodyState, identityState: definition.IdentityState);
        var state = new long[file.Length];

        for (var slot = 0; (slot < file.Length); slot++) {
            state[slot] = WorldBodyStateReads.Presented(kind: file[slot].Kind, raw: WorldActionStateLane.InitialRaw(definition: in file[slot]));
        }
        foreach (var (register, value) in (choose ?? new Dictionary<string, long>())) {
            if (WorldBodyStateReads.TryResolveSlot(definition: definition, kind: out _, name: register, slot: out var slot) && (slot < state.Length)) {
                state[slot] = Puck.Maths.FixedQ4816.FromInteger(value: value).Value;
            }
        }
        // A look a stood body keeps resident beside the one it wears is planned and baked on that body, as in a World, so
        // it is not stood again: each creation's groups are planned once.
        var resident = new HashSet<string>(comparer: StringComparer.Ordinal);

        // A named set stands only the looks that wear one of its prototypes or keep one resident beside them.
        bool Stands(WorldLook look) {
            if ((prototypes is not { Count: > 0 }) || ((look.Source is WorldLookSource.Creation worn) && prototypes.Contains(value: worn.PrototypeId.Value))) { return true; }
            foreach (var kept in definition.LookAssignment.ResidentBeside(look: look.Name.Value)) {
                if (looks.FirstOrDefault(predicate: row => (row.Name.Reference is null) && string.Equals(a: row.Name.Value, b: kept, comparisonType: StringComparison.Ordinal)) is { Source: WorldLookSource.Creation beside } &&
                    prototypes.Contains(value: beside.PrototypeId.Value)) {
                    return true;
                }
            }
            return false;
        }

        for (var look = 0; ((look < looks.Count) && (look < WorldDefinitionRows.MaxLookRows)); look++) {
            if ((looks[look].Source is not WorldLookSource.Creation) || ((looks[look].Name.Reference is null) && resident.Contains(item: looks[look].Name.Value)) || !Stands(look: looks[look])) { continue; }
            if (WorldCreationInstances.FormCreation(creations: definition.Creations, look: looks[look]) is not null) {
                foreach (var kept in definition.LookAssignment.ResidentBeside(look: looks[look].Name.Value)) {
                    if (looks.FirstOrDefault(predicate: row => (row.Name.Reference is null) && string.Equals(a: row.Name.Value, b: kept, comparisonType: StringComparison.Ordinal)) is { } row &&
                        (WorldCreationInstances.FormCreation(creations: definition.Creations, look: row) is not null)) {
                        _ = resident.Add(item: kept);
                    }
                }
            }
            entries.Add(item: new EntitySnapshot(
                Active: true,
                BodyColor: Vector3.One,
                Continuity: EntityContinuity.Teleport,
                Generation: 1,
                Index: entries.Count,
                Kit: 0,
                Look: ((ushort)look),
                Orientation: Quaternion.Identity,
                Position: new Vector3(x: (entries.Count * BodySpacing), y: 0f, z: 0f),
                State: state
            ));
        }

        client.DeliverSnapshot(snapshot: new WorldSnapshot(Authority: "rest", Entries: entries.ToArray(), Revision: 1, StepTicks: 1UL, Tick: 1UL), stream: WorldStreamStamp.Unspanned);
        client.UpdateRenderPoses(alpha: 1f);

        // A World composes a body's attachments on a worker and draws it once they land; offline, each stood body's
        // composition is made here first, and held through the frames, so the census finds it composed.
        var composed = Compositions(definition: client.Definition, entries: entries, state: state);
        ISdfPickMap? picks = null;
        SdfFrame? captured = null;

        // Two frames: the first registers the bodies' stamps, the second packs their poses.
        for (var frame = 0; (frame < 2); frame++) {
            emitter.Tick(deltaSeconds: 0f);
            captured = (frames.CaptureOfflineFrame(deltaSeconds: 0f, height: 64, interpolationAlpha: 1f, width: 64) ?? throw new InvalidOperationException(message: $"the rest scene's composition filmed nothing: {frames.Waiting}"));
            picks = captured.PickMap;
        }

        var bodies = new List<RestBody>();

        foreach (var entry in entries) {
            if (!pool.TryBodyTransformSlot(bodyIndex: entry.Index, transformSlot: out var root, slotCount: out var slots)) { continue; }

            var look = looks[entry.Look];
            var prototype = ((WorldLookSource.Creation)look.Source).PrototypeId.Value;

            // A body wears what the pool registered for it: a composition where the look's attachment choices pick one.
            var creation = (pool.TryBodyCreation(bodyIndex: entry.Index, creation: out var worn)
                ? worn
                : definition.Creations.FirstOrDefault(predicate: row => string.Equals(a: row.Id, b: prototype, comparisonType: StringComparison.Ordinal)));

            if (creation is null) { continue; }
            bodies.Add(item: new RestBody(BodyIndex: entry.Index, Creation: creation, Origin: entry.Position, RootSlot: root, Scale: look.Scale, SlotCount: slots) { ShapeSlots = CreationMotionPlan.Of(rig: creation.Rig.Follow(partDynamics: look.Motion.PartDynamics)).ShapeSlots });
        }

        var registrations = new List<WorldCreationInstances.RegistrationSlots>(capacity: pool.RegistrationCount);

        for (var index = 0; (index < pool.RegistrationCount); index++) {
            if (pool.TryRegistrationSlots(index: index, registration: out var registration)) { registrations.Add(item: registration); }
        }

        GC.KeepAlive(obj: composed);

        return new RestScene(bodies: bodies, picks: picks, program: dresser.Program!, transforms: dresser.Transforms, copies: captured!.MeshInstances, registrations: registrations) { GlyphAtlas = text.Catalog?.ImageData };
    }
    // The composition each stood body's attachment choices pick from its register file, made now and returned so the
    // caller holds it while the census reads it (WorldLookAttachmentPlan holds its compositions weakly).
    private static List<WorldPrototype> Compositions(WorldDefinition definition, List<EntitySnapshot> entries, long[] state) {
        var composed = new List<WorldPrototype>();

        foreach (var entry in entries) {
            if ((entry.Look >= definition.Looks.Count) || (WorldLookAttachments.PlanFor(definition: definition, look: definition.Looks[entry.Look]) is not { } plan)) { continue; }

            var slots = new int[plan.Choices.Count];
            var cases = new int[plan.Choices.Count];

            for (var choice = 0; (choice < slots.Length); choice++) {
                slots[choice] = (WorldBodyStateReads.TryResolveSlot(definition: definition, kind: out _, name: plan.Choices[choice].BodyState, slot: out var slot) ? slot : -1);
            }
            if (plan.Choose(cases: cases, registers: new StateRegisters(Slots: slots, State: state))) { composed.Add(item: plan.Compose(cases: cases)); }
        }

        return composed;
    }
    // A stood body's attachment registers, read from the register file the rest scene births every body with.
    private readonly record struct StateRegisters(int[] Slots, long[] State) : WorldLookAttachmentPlan.IRegisters {
        public bool TryRead(int choice, out long raw) {
            var slot = Slots[choice];

            raw = ((((uint)slot) < ((uint)State.Length)) ? State[slot] : 0L);

            return (((uint)slot) < ((uint)State.Length));
        }
    }
    /// <summary>Returns a world with only the placements that can show one of a set of prototypes (as authored, by a
    /// response, or as a scatter variant) and the placements they hang from (<see cref="WorldPlacement.Parent"/>,
    /// <see cref="WorldPlacement.PresentationFrame"/>), so a rest scene of it emits no other placement. A placement's
    /// geometry is its own creation's, posed by its own frame, so each kept placement is planned and keyed as in the whole
    /// world.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="prototypes">The prototypes to keep.</param>
    /// <returns>The world with those placements alone.</returns>
    public static WorldDefinition Only(WorldDefinition definition, IReadOnlyCollection<string> prototypes) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: prototypes);

        var placements = definition.Placements;
        var byId = new Dictionary<string, WorldPlacement>(comparer: StringComparer.Ordinal);

        foreach (var placement in placements) { _ = byId.TryAdd(key: placement.Id, value: placement); }

        var kept = new HashSet<string>(comparer: StringComparer.Ordinal);
        var pending = new Stack<WorldPlacement>(collection: placements.Where(predicate: placement =>
            prototypes.Contains(value: placement.PrototypeId) ||
            prototypes.Contains(value: placement.ShownPrototypeId) ||
            (placement.Respond?.Any(predicate: response => prototypes.Contains(value: response.PrototypeId)) ?? false) ||
            (placement.Scatter?.Variants?.Any(predicate: variant => prototypes.Contains(value: variant.PrototypeId)) ?? false)));

        while (pending.TryPop(result: out var placement)) {
            if (!kept.Add(item: placement.Id)) { continue; }
            foreach (var above in (ReadOnlySpan<string?>)[placement.Parent, placement.PresentationFrame]) {
                if ((above is not null) && byId.TryGetValue(key: above, value: out var hung)) { pending.Push(item: hung); }
            }
        }

        return (definition with { PlacementRowsRaw = [.. placements.Where(predicate: placement => kept.Contains(item: placement.Id))] });
    }
    /// <summary>Plans the scene's bake groups as a World's first frame plans them.</summary>
    /// <param name="farDistance">The far distance the world renders to (<see cref="WorldRenderFarDistance.Resolve"/>).</param>
    /// <param name="tier">The tier each group bakes at (<see cref="SdfMeshBakeGroup.Plan{T}"/>); <see langword="null"/>
    /// plans each at its finest, the geometry's own detail.</param>
    /// <returns>The groups, in plan order.</returns>
    public List<SdfMeshBakeGroup> Plan(float farDistance, Func<SdfMeshBakeGroup, int>? tier = null) =>
        SdfMeshBakeGroup.Plan(create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector), farDistance: farDistance, program: Program, tier: tier, transforms: Transforms);
    /// <summary>Names each bake group the scene plans at its finest tier by the hash of its sealed geometry, which moves
    /// when a document change moves the group's surface and when the bake's code changes how geometry is hashed. Two
    /// plans of the same documents under the same bake code list the same keys, on any machine.</summary>
    /// <param name="farDistance">The far distance the world renders to (<see cref="WorldRenderFarDistance.Resolve"/>).</param>
    /// <returns>Each group's key, in plan order.</returns>
    public IReadOnlyList<RestGroupKey> PlanKeys(float farDistance) =>
        [.. Plan(farDistance: farDistance).Select(selector: group => new RestGroupKey(Digest: group.Sealed.Hash, Label: Label(group: group, owner: Owner(group: group))))];
    /// <summary>Returns the placement a group's first instance was emitted for, or <see langword="null"/> for a shared
    /// template, a body's group or anonymous world geometry.</summary>
    /// <param name="group">The bake group.</param>
    /// <returns>The placement's id, or <see langword="null"/>.</returns>
    public string? Placement(SdfMeshBakeGroup group) => Pick(group.FirstInstance)?.Placement;
    /// <summary>Returns the body whose pool carries a dynamic group's slot, or <see langword="null"/> for a static
    /// group.</summary>
    /// <param name="group">The group.</param>
    /// <returns>The body, or <see langword="null"/>.</returns>
    public RestBody? Owner(SdfMeshBakeGroup group) => (group.Dynamic ? (m_rigidTemplates.GetValueOrDefault(group.Slot) ?? BodyOf(slot: group.Slot)) : null);
    /// <summary>Returns the prototype captured with a group's emission, including static and animated placements.</summary>
    /// <param name="group">The bake group.</param>
    /// <returns>The prototype, or null for anonymous world geometry.</returns>
    public string? Prototype(SdfMeshBakeGroup group) => Owner(group)?.Creation.Id.Value ?? Pick(group.FirstInstance)?.Prototype;
    /// <summary>Returns a group's label: its slot and the creation, body or placement and shape the slot carries, its first
    /// instance, or the world segments.</summary>
    /// <param name="group">The group.</param>
    /// <param name="owner">The body that carries it, or <see langword="null"/>.</param>
    /// <returns>The label.</returns>
    public string Label(SdfMeshBakeGroup group, RestBody? owner) {
        if (group.IsWorld) { return "world segments"; }
        if (!group.Dynamic) { return $"instance {-(group.Selector + 1)}{((group.Instances > 1) ? $"+{(group.Instances - 1)}" : string.Empty)}{Placed(instance: -(group.Selector + 1))}"; }

        var registration = ((owner is null) ? RegistrationAt(slot: group.Slot) : null);

        if ((owner is null) && (registration is null)) { return $"slot {group.Slot}{Placed(group.FirstInstance)}"; }

        var first = ((group.FirstInstance >= 0) ? Program.Instances[group.FirstInstance].First : 0);
        var end = ((group.FirstInstance >= 0) ? Program.Instances[group.FirstInstance].End : Program.Instructions.Count);
        var shape = Enumerable.Range(first, (end - first)).FirstOrDefault(index => (Program.Instructions[index].Op == SdfOp.ShapeBlend), -1);
        var creation = (owner?.Creation ?? registration!.Value.Creation);
        var rooted = ((owner is not null) ? $"body {owner.BodyIndex}" : ((registration!.Value.Placement is { } placement) ? $"placement {placement}" : $"body {registration.Value.BodyIndex}"));

        return $"slot {group.Slot} {creation.Id} {rooted} {((shape >= 0) ? ShapeName(group, shape) : "root")}";
    }
    /// <summary>Returns the name of the creation shape a shape instruction draws: the shape whose pool slot its chain's
    /// dynamic transform reads, or the instruction's index where its chain reads none.</summary>
    /// <param name="group">The group the instruction belongs to.</param>
    /// <param name="instruction">The instruction's index in <see cref="Program"/>.</param>
    /// <returns>The name.</returns>
    public string ShapeName(SdfMeshBakeGroup group, int instruction) {
        var instructions = Program.Instructions;

        var position = Vector3.Zero;
        var positioned = false;

        for (var index = (instruction - 1); (index >= 0); index--) {
            var op = instructions[index].Op;

            if (op == SdfOp.ResetPoint) { break; }
            if ((op == SdfOp.Translate) && !positioned) { position = new Vector3(instructions[index].Data0.X, instructions[index].Data0.Y, instructions[index].Data0.Z); positioned = true; }
            if (op != SdfOp.TransformDynamic) { continue; }

            var slot = ((int)instructions[index].Data0.X);

            // The creation a slot belongs to: its body's (or rigid copy's), else the pool registration that reserves it
            // (a form a body keeps beside the one it wears, or an animated placement).
            var rigid = m_rigidTemplates.TryGetValue(slot, out var body);

            body ??= BodyOf(slot);

            WorldPrototype creation;
            IReadOnlyList<int> shapeSlots;
            int root;
            float scale;

            if (body is not null) {
                creation = body.Creation;
                root = (rigid ? slot : body.RootSlot);
                scale = body.Scale;
                shapeSlots = body.ShapeSlots;
            } else if (RegistrationAt(slot: slot) is { } registration) {
                creation = registration.Creation;
                root = registration.RootSlot;
                scale = ((root < Transforms.Count) ? Transforms[root].Scale : 1f);
                shapeSlots = registration.ShapeSlots;
            } else { return $"slot {slot}"; }

            var shapes = (creation.EngineDocument.Shapes ?? []);
            var matches = Enumerable.Range(0, shapes.Count).Where(shape =>
                (((root + shapeSlots[shape]) == slot) &&
                (Vector3.DistanceSquared((shapes[shape].Position.Value * ((rigid || (shapes[shape].Domain is { Count: > 0 })) ? 1f : scale)), position) < 0.000001f))).ToArray();

            return ((matches.Length > 0) ? string.Join("/", matches.Select(shape => (shapes[shape].Name?.Value ?? $"shape {shape}"))) : $"slot {slot}");
        }

        return $"shape {instruction}";
    }
    /// <summary>Returns the map from a group's frame to world space: its slot's transform for a dynamic group, the
    /// identity for a static one.</summary>
    /// <param name="group">The group.</param>
    /// <returns>The map.</returns>
    public Func<Vector3, Vector3> ToWorld(SdfMeshBakeGroup group) {
        if (!group.Dynamic || (group.Slot >= Transforms.Count)) { return static point => point; }

        var rigid = m_rigidTemplates.GetValueOrDefault(group.Slot);
        var transform = Transforms[(rigid?.RootSlot ?? group.Slot)];
        var turn = SdfMeshGeometryBuilder.PoseOf(transform: transform).Orientation;

        return point => (transform.Position + Vector3.Transform(value: (point * (rigid?.Scale ?? transform.Scale)), rotation: turn));
    }

    /// <summary>Returns the instance that owns an instruction, with the placement and prototype the frame's pick map names
    /// for it, or the world set's name for an instruction no instance owns.</summary>
    /// <param name="instruction">The instruction's index in <see cref="Program"/>.</param>
    /// <returns>The owner's description.</returns>
    public string OwnerOf(int instruction) {
        var instances = Program.Instances;

        for (var index = 0; (index < instances.Count); index++) {
            if ((instruction >= instances[index].First) && (instruction < instances[index].End)) { return $"instance {index}{Placed(instance: index)}"; }
        }

        return "world segments";
    }
    // The placement and prototype a static instance stands for, as the frame's pick map names it: both for an instance a
    // placement emitted itself, the prototype alone for a shared template many placements copy; empty where it names none.
    private string Placed(int instance) =>
        (Pick(instance) switch {
            WorldPickTarget { Placement: { } placement } target => $" {placement} ({target.Prototype})",
            WorldPickTarget { Prototype: { } prototype } => $" ({prototype})",
            _ => string.Empty,
        });
    private WorldPickTarget? Pick(int instance) => (instance < 0 ? null :
        m_picks?.Resolve(identity: SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Sdf, source: ((uint)(instance + 1)))) as WorldPickTarget);
    private WorldCreationInstances.RegistrationSlots? RegistrationAt(int slot) {
        foreach (var registration in m_registrations) {
            if ((slot >= registration.RootSlot) && (slot < (registration.RootSlot + registration.SlotCount))) { return registration; }
        }

        return null;
    }
    private RestBody? BodyOf(int slot) => Bodies.FirstOrDefault(predicate: body => ((slot >= body.RootSlot) && (slot < (body.RootSlot + body.SlotCount))));

    // Keeps the program and transforms of the frame it last dressed.
    private sealed class KeptFrame : ISdfFrameDresser {
        public SdfProgram? Program { get; private set; }
        public DynamicTransform[] Transforms { get; private set; } = [];

        public SdfFrame Dress(SdfProgram program, DynamicTransform[] transforms, SdfMovedTransforms moved, SdfMeshDrawList meshDraws, uint width, uint height, float deltaSeconds, float interpolationAlpha) {
            Program = program;
            Transforms = [.. transforms];

            return new SdfFrame(Program: program, ProgramChanged: false, Time: 0f, Views: []) {
                DynamicTransforms = transforms,
                MeshDraws = meshDraws.Draws,
                MeshDrawsRevision = meshDraws.Revision,
                MeshDrawChanges = meshDraws.Changes,
                MeshDrawChangesSerial = meshDraws.Serial,
                MovedTransforms = moved,
            };
        }
    }

    /// <summary>The world around a rest scene, which has none: a server link that sends nothing and is answered nothing,
    /// an audio sink that plays nothing, and no neighbouring worlds.</summary>
    public sealed class Inert : IServerLink, IWorldAudioCueSink, IWorldAdjacencySource {
        /// <inheritdoc/>
        public void Query(WorldQuery query, Principal principal, Action<QueryAnswer> completion) { }
        /// <inheritdoc/>
        public long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal) => 0L;
        /// <inheritdoc/>
        public void SubmitIntent(in IntentSubmission submission) { }
        /// <inheritdoc/>
        public void SubmitSession(SessionRequest request, Action<SessionReply> completion) { }
        /// <inheritdoc/>
        public void SubmitCue(string eventToken, Vector3? site) { }
        /// <inheritdoc/>
        public WorldAdjacencyRead Visuals() => new([]);
    }
}
